using System.Text.Json;

namespace Reserve;

public sealed partial class Codex
{
    public async Task<List<SessionChoice>> Recent(CancellationToken token)
    {
        await Initialize(token);
        var result=await Call("thread/list",new {limit=50,currentAccountOnly=true,archived=false},token);
        var choices=new List<SessionChoice>();
        foreach(var row in result.GetProperty("data").EnumerateArray())
        {
            if(!row.TryGetProperty("id",out var id)||!id.TryGetGuid(out var thread)||thread==Guid.Empty ||
                row.TryGetProperty("parentThreadId",out var parent)&&parent.ValueKind!=JsonValueKind.Null ||
                row.TryGetProperty("ephemeral",out var tmp)&&tmp.ValueKind==JsonValueKind.True)continue;
            string name=row.TryGetProperty("name",out var n)&&n.ValueKind==JsonValueKind.String?n.GetString()!:"";
            name=new string(name.Where(c=>!char.IsControl(c)).Take(90).ToArray()).Trim();
            string date=row.TryGetProperty("updatedAt",out var at)&&at.TryGetInt64(out long seconds)?
                DateTimeOffset.FromUnixTimeSeconds(seconds).LocalDateTime.ToString("MM/dd HH:mm"):"";
            choices.Add(new(TurnRef.Fingerprint(thread),name.Length==0?Ui.T("未命名会话"):name,date){Thread=thread});
        }
        return choices;
    }
}
public record SessionChoice(string Fingerprint,string Name,string Updated) {public Guid Thread {get;init;} }

// Distinct from a cooperative handoff. A hard limit must be reported by Codex
// for the exact preceding failed turn. No interruption or generic error suffices.
public sealed record ExhaustionIntent(string Account,string Target,string Session,DateTimeOffset Created,
    DateTimeOffset Reset,Settings Policy,Cycle? Series=null);

public sealed class ExhaustionPass(string root,TurnRef turn)
{
    string Folder=>Path.Combine(root,"once",turn.Key);
    string FileName=>Path.Combine(Folder,"intent.json");
    void CheckPath()
    {
        foreach(string path in new[]{root,Path.Combine(root,"once"),Folder})
            if(File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))throw new IOException();
    }
    string Session=>TurnRef.Fingerprint(turn.Thread);
    public DateTimeOffset Prepare(ResumeSample sample,Settings policy,DateTimeOffset now,Cycle? series=null)
    {
        var five=sample.Quota.Windows.Single(x=>x.Minutes==300);
        var week=sample.Quota.Windows.Single(x=>x.Minutes==10080);
        if(!policy.Valid||policy.Enabled&&policy.Five>0||!sample.Allowed||sample.Target!=turn.Key||
           sample.Session!=Session||sample.Account.Length!=64||!sample.Account.All(char.IsAsciiHexDigitUpper)||
           !sample.Quota.Fresh(now)||five.Remaining<=0||week.Remaining<=(policy.Enabled?policy.Week:0)||
           five.Reset<=now.AddMinutes(2)||five.Reset>now.AddHours(5)||week.Reset<=now)throw new InvalidDataException();
        Directory.CreateDirectory(Folder);
        CheckPath();
        using var file=new FileStream(FileName,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        JsonSerializer.Serialize(file,new ExhaustionIntent(sample.Account,turn.Key,Session,now,five.Reset,policy,series));
        return five.Reset;
    }

    public ExhaustionIntent Read()
    {
        CheckPath();
        if(File.GetAttributes(FileName).HasFlag(FileAttributes.ReparsePoint))throw new InvalidDataException();
        using var file=File.OpenRead(FileName);
        if(file.Length>4096)throw new InvalidDataException();
        return JsonSerializer.Deserialize<ExhaustionIntent>(file)??throw new InvalidDataException();
    }
    public ResumeDecision Claim(DesktopHead before, DesktopHead after,Settings policy, ResumeSample a,ResumeSample b,DateTimeOffset now,Cycle? series=null)
    {
        var auth=Read();
        if(auth.Series!=series || series!=null && !series.Active(auth.Created,now) ||auth.Session!=Session||auth.Target!=turn.Key||!policy.Valid||policy.Enabled&&policy.Five>0||
            auth.Policy!=policy||auth.Reset<=auth.Created||auth.Reset>auth.Created.AddHours(5)||
            !before.LimitFailure||before!=after||before.Previous!=turn||before.Candidate.Thread!=turn.Thread||
            before.Outcome.State!=Phase.Failed||before.Outcome.End<auth.Created.ToUnixTimeSeconds()||
            before.Outcome.End>=auth.Reset.ToUnixTimeSeconds()||before.Started<auth.Reset.ToUnixTimeSeconds()||
            before.Started>a.Quota.Sampled.ToUnixTimeSeconds()||now<auth.Reset||now>=auth.Reset.AddHours(1)||
            new[]{a,b}.Any(x=>x.Session!=Session||x.Target!=turn.Key||x.Account!=auth.Account||!x.Allowed))
            return ResumeDecision.Denied;
        if(ResumeTicket.Recovery(a,b,now,auth.Reset,0,policy.Enabled?policy.Week:0)!=ResumeDecision.Ready)
            return ResumeDecision.Waiting;
        return new ResumeStore(Folder).ClaimVerifiedLimit();
    }
}
