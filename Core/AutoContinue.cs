using System.Diagnostics;
using System.Text.Json;

namespace Reserve;

public sealed partial class Codex
{
    // A terminal record anchors a future task. Never revive that record itself.
    public async Task<AutoAnchor> Anchor(Guid thread,CancellationToken token)
    {
        await Initialize(token);
        var page=await Call("thread/turns/list",new {threadId=thread,limit=1,
            sortDirection="desc",itemsView="notLoaded"},token);
        return AutoAnchor.Parse(thread,page,DateTimeOffset.UtcNow);
    }

    // Bind the ordered user inputs already present when the user grants permission.
    // Preserve the single-input digest format for saved checkpoints from earlier builds.
    public static string InputDigest(JsonElement[] users)
    {
        if(users.Length==0)throw new InvalidDataException();
        byte[] bytes=users.Length==1?JsonSerializer.SerializeToUtf8Bytes(users[0].GetProperty("content")):
            JsonSerializer.SerializeToUtf8Bytes(users.Select(x=>x.GetProperty("content")).ToArray());
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes));
    }

    public async Task<string> CaptureInputs(TurnRef current,CancellationToken token)
    {
        await Initialize(token);
        var page=await Call("thread/turns/list",new {threadId=current.Thread,limit=1,
            sortDirection="desc",itemsView="full"},token);
        var row=page.GetProperty("data")[0];
        if(row.GetProperty("id").GetGuid()!=current.Turn||row.GetProperty("itemsView").GetString()!="full"||
           row.GetProperty("completedAt").ValueKind!=JsonValueKind.Null)throw new InvalidDataException();
        return InputDigest(row.GetProperty("items").EnumerateArray()
            .Where(x=>x.GetProperty("type").GetString()=="userMessage").ToArray());
    }

    // Summary omits same-turn steering. Read a single full turn only to bind or
    // confirm a new task, or to verify a checkpoint. No transcript is logged.
    public async Task<AutoHead> Inspect(TurnRef current,string? sent,bool receipt,CancellationToken token,bool waiting=false,AutoHead? verified=null,string? authorizedInputs=null)
    {
        await Initialize(token);
        var page=await Call("thread/turns/list",new {threadId=current.Thread,limit=2,
            sortDirection="desc",itemsView="notLoaded"},token);
        var rows=page.GetProperty("data");
        if(waiting && current.Turn==Guid.Empty && rows.GetArrayLength()==0)return new(current,Phase.Unknown);
        var row=rows[0];
        var id=new TurnRef(current.Thread,row.GetProperty("id").GetGuid());
        if(id.Turn==Guid.Empty)throw new InvalidDataException();
        bool next=id!=current;
        if(waiting && !next)return new(current,Phase.Unknown);
        bool adjacent=current.Turn==Guid.Empty ? rows.GetArrayLength()==1 :
            rows.GetArrayLength()==2 && rows[1].GetProperty("id").GetGuid()==current.Turn;
        if(next && (!adjacent || sent==null&&!waiting))
            return new(id,Phase.Changed);
        var obs=Observation.Parse(id,JsonSerializer.SerializeToElement(new {data=new[]{row}}),DateTimeOffset.UtcNow);
        var limit=obs.State==Phase.Failed && row.TryGetProperty("error",out var e) &&
            e.ValueKind==JsonValueKind.Object && e.TryGetProperty("codexErrorInfo",out var code) &&
            code.ValueKind==JsonValueKind.String && code.GetString()=="usageLimitExceeded";
        // During a long wait reuse only the terminal verdict. The dispatch
        // preflight never supplies this cache and always checks the full turn.
        if(!next && sent==null && verified!=null && verified.End>0 && verified.Id==id &&
            verified.End==obs.End && verified.State==obs.State && verified.Limit==limit)return verified;
        string? inputStamp=null;
        bool unfinished=false;
        // Steering can append a second user message without changing the turn ID.
        if(next || sent==null && (limit || receipt && obs.State==Phase.Completed))
        {
            var detail=await Call("thread/turns/list",new {threadId=current.Thread,limit=1,
                sortDirection="desc",itemsView="full"},token);
            var last=detail.GetProperty("data")[0];
            if(last.GetProperty("id").GetGuid()!=id.Turn ||
                !last.TryGetProperty("itemsView",out var view) || view.GetString()!="full")
                return new(id,Phase.Changed);
            var items=last.GetProperty("items").EnumerateArray().ToArray();
            var users=items.Where(x=>x.GetProperty("type").GetString()=="userMessage").ToArray();
            if(users.Length>0)inputStamp=InputDigest(users);
            if(!next && (authorizedInputs==null?users.Length!=1:authorizedInputs!=inputStamp))
            {
                if(users.Length==0 && obs.End==0)return new(current,Phase.Unknown);
                return new(id,Phase.Changed);
            }
            if(next)
            {
                // The new turn header can precede its items on disk. Never infer a
                // match from missing content or enqueue twice while waiting.
                if(users.Length==0)return new(current,Phase.Unknown);
                if(users.Length!=1 || !waiting && (users[0].GetProperty("content").GetArrayLength()!=1 ||
                    users[0].GetProperty("content")[0].GetProperty("text").GetString()!=sent))
                    return new(id,Phase.Changed);
            }
            unfinished=items.Length>0 && items[^1].GetProperty("type").GetString()=="agentMessage" &&
                AutoContinue.IsCheckpoint(items[^1].GetProperty("text").GetString());
        }
        return new(id,obs.State,obs.End,limit,unfinished){InputStamp=inputStamp,Started=waiting?row.GetProperty("startedAt").GetInt64():0};
    }

    // No --resume: the existing writer consumes the message. Never start a second owner.
    public static async Task Enqueue(string exe,Guid session,string text,CancellationToken token)
    {
        var info=new ProcessStartInfo(exe){UseShellExecute=false,CreateNoWindow=true,
            WorkingDirectory=Path.GetDirectoryName(exe)!,RedirectStandardOutput=true,RedirectStandardError=true};
        foreach(var arg in new[]{"queue","--thread",session.ToString("D"),"--message",text})info.ArgumentList.Add(arg);
        token.ThrowIfCancellationRequested();
        using var p=Process.Start(info)??throw new IOException();
        var stdout=p.StandardOutput.ReadToEndAsync(token);
        var stderr=p.StandardError.BaseStream.CopyToAsync(Stream.Null,token);
        using var registration=token.Register(()=>{try{if(!p.HasExited)p.Kill();}catch{}});
        await p.WaitForExitAsync(token);
        await stderr;
        var output=await stdout;
        if(p.ExitCode!=0 || !output.Contains(session.ToString("D"),StringComparison.OrdinalIgnoreCase))
            throw new IOException();
    }
}

public readonly record struct AutoAnchor(TurnRef Id,bool Waiting)
{
    public static AutoAnchor Parse(Guid thread,JsonElement page,DateTimeOffset now)
    {
        if(thread==Guid.Empty)throw new InvalidDataException();
        var rows=page.GetProperty("data");
        if(rows.GetArrayLength()==0)return new(new(thread,Guid.Empty),true);
        var id=new TurnRef(thread,rows[0].GetProperty("id").GetGuid());
        if(id.Turn==Guid.Empty)throw new InvalidDataException();
        var obs=Observation.Parse(id,page,now);
        if(obs.End>0)return new(id,true);
        // Independent observers can report an active turn as interrupted without timing.
        return new(DesktopHead.Parse(thread,page,now).Candidate,false);
    }
}

public record AutoHead(TurnRef Id,Phase State,long End=0,bool Limit=false,bool Unfinished=false)
{
    public string? InputStamp {get;init;}
    public long Started {get;init;}
}

// Admit only acknowledged stops from the first low-quota episode. Continuous
// permission follows the resulting chains, never newly opened conversations.
public sealed class ResumeGroup
{
    readonly object sync=new();
    readonly Dictionary<string,AutoContinue> members=new();
    readonly Settings settings;
    readonly Reading grant;
    readonly DateTimeOffset armed;
    bool sawLow,sealedGroup,cancelled;
    public string EndReason {get;private set;}="本批复工安排已结束，请查看停工记录。";
    public bool Repeat {get;}
    public bool Finished {get{lock(sync)return cancelled||sealedGroup&&members.Values.All(p=>p.Closed);}}
    public int Count {get{lock(sync)return members.Values.Count(p=>!p.Closed);}}
    public ResumeGroup(Settings policy,Reading sample,bool repeat,DateTimeOffset now)
    {
        if(!policy.Enabled||!policy.Valid||sample.AccountStamp is not {Length:64}||
            !sample.Fresh(now)||sample.Incomplete||!sample.OrdinaryAllowed||
            !sample.Windows.Any(w=>w.Minutes==10080)||
            !sample.Windows.Any(w=>policy.Threshold(w.Minutes)>0)||
            sample.Windows.Any(w=>w.Reset<=now||w.Remaining<=policy.Threshold(w.Minutes)))
            throw new InvalidDataException();
        settings=policy;grant=sample;armed=now;Repeat=repeat;
    }
    public bool Matches(string session,string key,Reading? q,DateTimeOffset now)
    {
        lock(sync)
        {
            if(cancelled||q==null||q.AccountStamp!=grant.AccountStamp||q.Incomplete||
                q.WeeklyOnly!=grant.WeeklyOnly||q.Sampled<grant.Sampled||
                q.Trigger(settings,now)==null||settings.Target!=null&&settings.Target!=session)return false;
            return members.TryGetValue(session,out var plan)?plan.Matches(session,key):!sealedGroup;
        }
    }
    public bool Written(TurnRef id,Reading q,DateTimeOffset now)
    {
        lock(sync)
        {
            string session=TurnRef.Fingerprint(id.Thread);
            if(!Matches(session,id.Key,q,now))return false;
            if(!members.TryGetValue(session,out var plan))
            {
                plan=new(id,settings with{Target=session},grant,false,Repeat,armed);
                members.Add(session,plan);
            }
            sawLow=true;
            plan.Written(id,q,now);
            return plan.Receipt;
        }
    }
    public AutoContinue[] Observe(Reading sample,DateTimeOffset now)
    {
        lock(sync)
        {
            if(sample.AccountStamp!=null && sample.AccountStamp!=grant.AccountStamp)
                Cancel("账号已变化，已取消");
            if(cancelled||sample.AccountStamp==null||!sample.Fresh(now)||sample.Incomplete||
               sample.WeeklyOnly!=grant.WeeklyOnly)return [];
            if(sample.Trigger(settings,now)!=null)sawLow=true;
            else if(sawLow)
            {
                sealedGroup=true;
                if(members.Count==0)EndReason="本次没有收到可复工的停工回执。";
            }
            return members.Values.Where(p=>!p.Closed).ToArray();
        }
    }
    public bool Cancel(string reason)
    {
        lock(sync)
        {
            EndReason=reason;
            cancelled=true;
            foreach(var p in members.Values)p.Close(reason);
            return members.Values.Any(p=>p.Submitting||p.Sent!=null);
        }
    }
}

// Consent for one task. Poll is serialized by the Windows monitor.
// Hook callbacks only attach the stop receipt for the exact turn.
public sealed partial class AutoContinue
{
    // Protocol constants also cover older hook executables and language changes between turns.
    public const string Marker="因额度暂停，任务未完成。";
    public const string EnglishMarker="Paused for quota. Task unfinished.";
    public static bool IsCheckpoint(string? value)=>value?.TrimEnd() is {} text &&
        (text.EndsWith(Marker,StringComparison.Ordinal)||text.EndsWith(EnglishMarker,StringComparison.Ordinal));
    public TurnRef Current {get; private set;}
    string? prepared;
    int retries;
    public bool Submitting {get;private set;}
    public bool BeginSubmit(string message,Reading final,DateTimeOffset now)
    {
        lock(sync)
        {
            if(Closed||Submitting||Sent!=null||prepared==null||prepared!=message)return false;
            if(!Eligible(final,now))
            {Close("额度已变化或过期，未提交");return false;}
            expected=null;Submitting=true;armed=now.ToUnixTimeSeconds();Status="正在提交";return true;
        }
    }
    public void Queued()
    {
        lock(sync)
        {
            if(Closed||!Submitting)return;
            Sent=prepared;prepared=null;Submitting=false;retries=0;Status="已排队 · 等待确认";
        }
    }
    public void PreflightFailed()
    {
        lock(sync)
        {
            if(Closed||Submitting||Sent!=null)return;
            prepared=null;
            if(++retries>=3)Close("核对失败，未提交复工");
            else Status="核对失败 · 等待重查";
        }
    }
    public string? Sent {get; private set;}
    public bool Waiting {get;private set;}
    TurnRef? pendingReceipt;
    public string? AuthorizedInputs {get;private set;}
    public bool Repeat {get;}
    public bool Exhaust {get;}
    public readonly Settings Policy;
    readonly string account;
    readonly object sync=new();
    Reading baseline;
    Reading? recovered;
    AutoHead? terminal;
    public AutoHead? VerifiedTerminal {get{lock(sync)return terminal;}}
    long armed;
    public volatile bool Receipt;
    public bool Closed {get;private set;}
    public string Status {get;private set;}="等待停工";
    public AutoContinue(TurnRef id,Settings policy,Reading data,bool exhaust,bool repeat,DateTimeOffset now,bool waiting=false,string? authorizedInputs=null)
    {
        if(id.Thread==Guid.Empty||!waiting&&id.Turn==Guid.Empty||!policy.Valid||data.AccountStamp is not {Length:64} stamp||
            !data.OrdinaryAllowed||!data.Fresh(now)||!Available(data,policy,now)||
            policy.Target!=null&&policy.Target!=TurnRef.Fingerprint(id.Thread)||
            exhaust==(policy.Enabled && data.Windows.Any(w=>policy.Threshold(w.Minutes)>0)))throw new InvalidDataException();
        if(authorizedInputs!=null&&(waiting||authorizedInputs.Length!=64))throw new InvalidDataException();
        AuthorizedInputs=authorizedInputs;
        Waiting=waiting;
        if(waiting)Status="等待下一条任务";
        Current=id; Policy=policy;account=stamp;baseline=data;Exhaust=exhaust;Repeat=repeat;armed=now.ToUnixTimeSeconds();
    }
    static bool Available(Reading q,Settings p,DateTimeOffset now)=>!q.Incomplete &&
        q.Windows.Any(w=>w.Minutes==10080) && q.Windows.All(w=>w.Reset>now &&
        w.Remaining>(p.Enabled?p.Threshold(w.Minutes):0));
    static bool SameShape(Reading a,Reading b)=>!a.Incomplete&&!b.Incomplete &&
        a.Windows.Count==b.Windows.Count&&a.Windows.All(x=>b.Windows.Any(y=>y.Minutes==x.Minutes));
    public bool Matches(string session,string key)
    {
        lock(sync)return !Closed && !Exhaust && Sent==null &&
            session==TurnRef.Fingerprint(Current.Thread) && (Waiting?Current.Key!=key:Current.Key==key);
    }
    public void Written(TurnRef id,Reading? q,DateTimeOffset now)
    {
        lock(sync)
        {
            if(!Matches(TurnRef.Fingerprint(id.Thread),id.Key)||q==null||q.AccountStamp!=account||!q.Fresh(now)||
                !SameShape(q,baseline)||q.Trigger(Policy,now)==null)return;
            if(Waiting)
            {
                if(pendingReceipt!=null && pendingReceipt!=id){Close("会话有多条任务，已取消");return;}
                pendingReceipt=id;
            }
            baseline=q;Receipt=true;
        }
    }
    public void Close(string reason){lock(sync){Closed=true;Status=reason;}}
    public bool Eligible(Reading q,DateTimeOffset now)
    {
        if(q.AccountStamp!=account || !q.Fresh(now) || !q.OrdinaryAllowed || !Available(q,Policy,now))return false;
        if(!SameShape(baseline,q)|| (prepared!=null||Sent!=null)&&recovered!=null&&!Stable(recovered,q))return false;
        var blocked=baseline.Windows.Where(Blocked).ToArray();
        // A quota error may arrive between samples. Without a low sample require
        // evidence of actual recovery of at least one window, never a clock alone.
        return blocked.Length>0 ? blocked.All(Restored) : Exhaust&&baseline.Windows.Any(Restored);
        bool Restored(Window before)
        {
            var after=q.Windows.Single(w=>w.Minutes==before.Minutes);
            return after.Reset>before.Reset && (q.Sampled>=before.Reset||after.Remaining>before.Remaining) ||
                after.Remaining==100 && before.Remaining<100;
        }
    }
    bool Blocked(Window w)=>Exhaust?w.Remaining==0:w.Remaining==0||
        Policy.Threshold(w.Minutes)>0&&w.Remaining<=Policy.Threshold(w.Minutes);
    bool Stable(Reading first,Reading last)=>baseline.Windows.Where(x=>Exhaust||Blocked(x))
        .All(x=>
        {
            var a=first.Windows.Single(w=>w.Minutes==x.Minutes);
            var b=last.Windows.Single(w=>w.Minutes==x.Minutes);
            if(a.Reset==b.Reset)return true;
            bool Full(Window w,Reading q)=>w.Remaining==100 &&
                Math.Abs((w.Reset-q.Sampled).TotalSeconds-w.Minutes*60)<=2;
            return Full(a,first)&&Full(b,last)&&b.Reset>a.Reset &&
                Math.Abs(((b.Reset-a.Reset)-(last.Sampled-first.Sampled)).TotalSeconds)<=2;
        });
    public string? Step(AutoHead head,Reading q,DateTimeOffset now)
    {
        lock(sync)
        {
            if(Closed||Submitting||prepared!=null)return null;
            if(expected!=null && head!=expected)
            {Close("停工记录已变化，已取消");return null;}
            if(q.AccountStamp!=account||head.State==Phase.Changed||head.Id.Thread!=Current.Thread)
            {Close(Sent==null?"账号或任务已变化，已取消":"后续复工已取消，已排队消息无法撤回");return null;}
            if(!q.Fresh(now)||!SameShape(baseline,q)){recovered=null;return null;}
            if(Waiting)
            {
                if(head.Id==Current)return null;
                if(head.Started<armed || pendingReceipt!=null&&pendingReceipt!=head.Id)
                {Close("未能确认下一条任务，已取消");return null;}
                AuthorizedInputs=head.InputStamp;
                Current=head.Id;Waiting=false;Status="任务已开始 · 等待停工";
                head=head with{Started=0};
            }
            if(Sent!=null)
            {
                if(head.Id==Current)
                {
                    if(now.ToUnixTimeSeconds()-armed>=120)Status="排队超过 2 分钟 · 未确认复工";
                    return null;
                }
                if(!Repeat){Close("已确认新一轮，单次授权结束");return null;}
                AuthorizedInputs=head.InputStamp;
                Current=head.Id;baseline=q;Receipt=false;Sent=null;terminal=null;recovered=null;
                Status="已复工 · 连续保护中";
            }
            if(head.Id!=Current){Close("任务已变化，已取消");return null;}
            if(head.State is Phase.Unknown or Phase.Running)
            {
                terminal=null;recovered=null;
                if(Exhaust&&(head.State==Phase.Running||q.Windows.Any(w=>w.Remaining==0)))baseline=q;
                return null;
            }
            if(AuthorizedInputs!=null&&head.InputStamp!=AuthorizedInputs)
            {Close("用户消息已变化，已取消复工");return null;}
            if(head.End<armed || !(Exhaust?head.Limit&&head.State==Phase.Failed:
                Receipt&&head.State==Phase.Completed&&head.Unfinished))
            {Close("已结束或未确认额度停工");return null;}
            Status="已停工 · 等待额度恢复";
            if(terminal!=head){terminal=head;recovered=null;}
            if(!Eligible(q,now)||q.Sampled.ToUnixTimeSeconds()<head.End){recovered=null;return null;}
            if(recovered==null || !recovered.Fresh(now)||!Stable(recovered,q))
            {recovered=q;return null;}
            if(q.Sampled-recovered.Sampled<TimeSpan.FromSeconds(3))return null;
            Status="正在核对复工条件";
            return prepared=Ui.F("Save My Quota（{0:MM/dd HH:mm:ss}）：额度已恢复。仅在上一轮因额度暂停、任务未完成且用户没有新指示时继续原任务，否则请停止。保留原审批要求。",now.LocalDateTime);
        }
    }
}
