using System.Text.Json;

namespace Reserve;

// One in-progress turn and its immediate predecessor, queried without chat items.
// Some observers show a phantom interruption until an active turn is persisted.
// Such a row may identify the candidate, but never proves a stop or authorizes work.
public readonly record struct DesktopHead(TurnRef Candidate, long Started, TurnRef Previous, Observation Outcome)
{
    public bool LimitFailure {get;init;}
    public int Intervening {get;init;}
    public string? Trail {get;init;}
    public static DesktopHead Parse(Guid thread, JsonElement page, DateTimeOffset now)
    {
        var rows=page.GetProperty("data");
        if(thread==Guid.Empty || rows.GetArrayLength() is <1 or >2) throw new InvalidDataException();
        var head=rows[0];
        var candidate=new TurnRef(thread,head.GetProperty("id").GetGuid());
        long started=head.GetProperty("startedAt").GetInt64();
        if(candidate.Turn==Guid.Empty || started<=0 || started>now.ToUnixTimeSeconds()+1 ||
            head.GetProperty("itemsView").GetString()!="notLoaded" || head.GetProperty("items").GetArrayLength()!=0 ||
            head.GetProperty("status").GetString() is not ("inProgress" or "interrupted") ||
            head.GetProperty("completedAt").ValueKind!=JsonValueKind.Null ||
            head.GetProperty("durationMs").ValueKind!=JsonValueKind.Null) throw new InvalidDataException();
        if(rows.GetArrayLength()==1) return new(candidate,started,default,default);
        var last=rows[1];
        var previous=new TurnRef(thread,last.GetProperty("id").GetGuid());
        if(previous.Turn==Guid.Empty || previous==candidate || last.GetProperty("itemsView").GetString()!="notLoaded"
            || last.GetProperty("items").GetArrayLength()!=0) throw new InvalidDataException();
        var outcome=Observation.Parse(previous,JsonSerializer.SerializeToElement(new {data=new[]{last}}),now);
        return new(candidate,started,previous,outcome) {
            LimitFailure=outcome.State==Phase.Failed && last.TryGetProperty("error",out var error) &&
                error.ValueKind==JsonValueKind.Object && error.TryGetProperty("codexErrorInfo",out var code) &&
                code.ValueKind==JsonValueKind.String && code.GetString()=="usageLimitExceeded"
        };
    }
}

public sealed partial class Codex
{
    public async Task<DesktopHead> Head(Guid thread,CancellationToken cancel)
    {
        await Initialize(cancel);
        var result=await Call("thread/turns/list",new {threadId=thread,limit=2,
            sortDirection="desc",itemsView="notLoaded"},cancel);
        return DesktopHead.Parse(thread,result,DateTimeOffset.UtcNow);
    }
}

public record DesktopIntent(string Account, string Target, string Session, DateTimeOffset Reset,
    DateTimeOffset Created, Settings Policy,bool Discussion=false,Cycle? Series=null);

// Explicit device-local opt-in. No dispatch capability: only the authorized
// desktop heartbeat can use the result after checking the user's handoff.
public sealed class DesktopPass(string root,TurnRef turn)
{
    string DirectoryName=>Path.Combine(root,"once",turn.Key);
    string IntentName=>Path.Combine(DirectoryName,"intent.json");
    string VerifiedName=>Path.Combine(DirectoryName,"verified");
    string Session=>TurnRef.Fingerprint(turn.Thread);
    ResumeStore Store=>new(DirectoryName);
    public bool Exists=>File.Exists(IntentName);
    public static bool Usable(Settings policy,string session)=>policy.Valid && policy.Enabled &&
        policy.Five is >0 and <100 && (policy.Target==null || policy.Target==session);

    public DateTimeOffset Prepare(Settings policy,ResumeSample snapshot,DateTimeOffset now,bool discussion=false,Cycle? series=null)
    {
        var five=snapshot.Quota.Windows.Single(w=>w.Minutes==300);
        var week=snapshot.Quota.Windows.Single(w=>w.Minutes==10080);
        if(!Usable(policy,Session) || !snapshot.Allowed || snapshot.Target!=turn.Key || snapshot.Session!=Session ||
            snapshot.Account.Length!=64 || !snapshot.Account.All(char.IsAsciiHexDigitUpper) ||
            !snapshot.Quota.Fresh(now) || five.Remaining<=policy.Five || week.Remaining<=policy.Week ||
            five.Reset<=now.AddMinutes(2) || five.Reset>now.AddHours(5) || week.Reset<=now)
            throw new InvalidDataException();
        Directory.CreateDirectory(DirectoryName);
        CheckPath();
        var intent=new DesktopIntent(snapshot.Account,turn.Key,Session,five.Reset,now,policy,discussion,series);
        using var file=new FileStream(IntentName,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        JsonSerializer.Serialize(file,intent);
        file.Flush(true);
        return five.Reset;
    }

    void CheckPath()
    {
        foreach(var dir in new[]{root,Path.Combine(root,"once"),DirectoryName})
            if(File.GetAttributes(dir).HasFlag(FileAttributes.ReparsePoint)) throw new IOException();
    }

    DesktopIntent Intent(Settings policy)
    {
        CheckPath();
        if(File.GetAttributes(IntentName).HasFlag(FileAttributes.ReparsePoint)) throw new IOException();
        using var file=File.OpenRead(IntentName);
        if(file.Length>4096) throw new InvalidDataException();
        var intent=JsonSerializer.Deserialize<DesktopIntent>(file);
        if(intent==null || intent.Target!=turn.Key || intent.Session!=Session || intent.Policy!=policy ||
            !Usable(policy,Session) || Store.Closed) throw new InvalidDataException();
        return intent;
    }

    public (Cycle? Series,DateTimeOffset Created) Schedule(Settings policy)
    {
        var intent=Intent(policy);
        return (intent.Series,intent.Created);
    }

    public bool TrackOriginal(Settings policy)
    {
        try {return Exists && Intent(policy).Discussion;}
        catch(Exception e) when(e is IOException or JsonException or UnauthorizedAccessException or InvalidDataException)
        {return false;}
    }

    public bool Receipt(Settings policy,Reading? current,DateTimeOffset now)
    {
        if(!Exists || current?.AccountStamp is not string account || !current.OrdinaryAllowed) return false;
        var intent=Intent(policy);
        if(intent.Account!=account || current.Sampled<intent.Created || now>=intent.Reset) return false;
        var ticket=ResumeTicket.Arm(new(account,turn.Key,current,true,Session),policy,true,now);
        if(ticket==null || ticket.Reset!=intent.Reset) return false;
        Store.Save(ticket);
        return true;
    }

    public void Record(Result result)
    {
        if(!Exists) return;
        CheckPath();
        if(result!=Result.Completed) { Store.Cancel(); return; }
        using var file=new FileStream(VerifiedName,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        file.WriteByte(1);
        file.Flush(true);
    }

    public ResumeDecision Claim(Settings policy,DesktopHead before,DesktopHead after,ResumeSample first,
        ResumeSample last,bool confirmedHandoff,DateTimeOffset now,Cycle? series=null)
    {
        if(!Exists || !File.Exists(VerifiedName)) return ResumeDecision.Denied;
        if(Store.Closed) return ResumeDecision.AlreadyUsed;
        var intent=Intent(policy);
        if(intent.Series!=series || series!=null && (!intent.Discussion || !series.Active(intent.Created,now)))
            return ResumeDecision.Denied;
        var proofFile=new FileInfo(VerifiedName);
        if(proofFile.Attributes.HasFlag(FileAttributes.ReparsePoint) || proofFile.Length!=1 ||
            File.ReadAllBytes(VerifiedName)[0]!=1) return ResumeDecision.Denied;
        var evidence=after.Outcome;
        if(before!=after || (after.Trail!=null && !intent.Discussion) ||
            (after.Intervening!=0 && after.Trail==null) || after.Candidate.Thread!=turn.Thread || after.Previous!=turn ||
            after.Started<intent.Reset.ToUnixTimeSeconds() || after.Started>now.ToUnixTimeSeconds()+1 ||
            evidence.End<intent.Created.ToUnixTimeSeconds() || evidence.End>=intent.Reset.ToUnixTimeSeconds() ||
            first.Account!=intent.Account || last.Account!=intent.Account || !confirmedHandoff ||
            first.Quota.Sampled.ToUnixTimeSeconds()<after.Started)
        {
            Store.Cancel();
            return ResumeDecision.Denied;
        }
        var proof=new Handoff(true,true,true,false,evidence);
        return Store.Claim(proof,first,last,now);
    }

    public static string PlanRequest(string helper,bool limit,bool twice=false) =>
        (twice?"我授权本会话的同一任务在接下来 12 小时内最多自动复工两次，每次核验后才可安排下一次。":"请为本会话的任务安排一次自动继续。")+(limit?"仅在本轮因额度耗尽失败时继续。":"仅在因保护额度停工且仍有未完成步骤时继续。")+
        $"先执行 PowerShell 命令\r\n& '{helper}' prepare "+(limit?"--limit":"--discussion")+(twice?" --twice":"")+
        "\r\n仅在成功返回 PREPARED 后，按返回的时间和安全条件创建本会话的一次性 Codex 计划并确认。无法安排请告诉我，不使用替代调度。继续原任务，停工时留下进度和下一步。";

    public static int CancelAll(string root)
    {
        using var gate=Cycle.Lock();
        string parent=Path.Combine(root,"once");
        if(!Directory.Exists(parent)) return 0;
        if(File.GetAttributes(parent).HasFlag(FileAttributes.ReparsePoint)) throw new IOException();
        var count=0;
        foreach(var dir in Directory.EnumerateDirectories(parent))
        {
            string key=Path.GetFileName(dir);
            if(key.Length!=64 || !key.All(char.IsAsciiHexDigitUpper) ||
                File.GetAttributes(dir).HasFlag(FileAttributes.ReparsePoint) ||
                !File.Exists(Path.Combine(dir,"intent.json"))) continue;
            var result=new ResumeStore(dir).Cancel();
            if(result==ResumeDecision.Unavailable) throw new IOException();
            if(result==ResumeDecision.Cancelled) count++;
        }
        return count;
    }
}

public static class DesktopCheckIn
{
    // This runs in the new, explicitly scheduled check. It authorizes work
    // within that check, never a second dispatch to the desktop thread.
    public static async Task<ResumeDecision> Verify(string folder,DesktopHead head,Settings policy,
        Func<Settings?> reload, Func<CancellationToken,Task<DesktopHead>> readHead,
        Func<TurnRef,CancellationToken,Task<ResumeSample>> readQuota, bool handoff, CancellationToken t)
    {
        if(!handoff || head.Previous==default || head.Outcome.State!=Phase.Completed)
            return ResumeDecision.Denied;
        var pass=new DesktopPass(folder,head.Previous);
        if(!pass.Exists) return ResumeDecision.Denied;
        var first=await readQuota(head.Previous,t).ConfigureAwait(false);
        await Task.Delay(3500,t).ConfigureAwait(false);
        var last=await readQuota(head.Previous,t).ConfigureAwait(false);
        var after=await readHead(t).ConfigureAwait(false);
        t.ThrowIfCancellationRequested();
        if(reload()!=policy) return ResumeDecision.Denied;
        return pass.Claim(policy,head,after,first,last,handoff,DateTimeOffset.UtcNow);
    }
}
