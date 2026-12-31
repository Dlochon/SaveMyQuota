using System.Text.Json;
using System.Text.Json.Serialization;

namespace Reserve;

// The host supplies a separate explicit quota handoff. Hook delivery or turn completion
// alone is never permission to start another turn.
public record ResumeSample(string Account, string Target, Reading Quota, bool Allowed, string? Session = null);
public record Handoff(bool OptedIn, bool QuotaPause, bool Unfinished, [property:JsonRequired] bool ApprovalPending, Observation Last);
public enum ResumeDecision { Denied, Waiting, Ready, Claimed, AlreadyUsed, Unavailable, Cancelled }

public sealed record ResumeTicket(string Account, string Target, DateTimeOffset Issued,
    DateTimeOffset Reset, [property:JsonRequired] int Remaining, int Threshold, [property:JsonRequired] int WeekFloor,
    [property:JsonRequired] string? Session)
{
    static bool Digest(string? value) => value is {Length:64} && value.All(char.IsAsciiHexDigitUpper);
    static Window? Find(Reading q, int minutes) =>
        q?.Windows!=null && q.Windows.Count(w=>w?.Minutes==minutes)==1 ? q.Windows.First(w=>w?.Minutes==minutes) : null;

    public static ResumeTicket? Arm(ResumeSample sample, Settings policy, bool consent, DateTimeOffset now)
    {
        if (!consent || sample?.Quota==null || !policy.Valid || !policy.Enabled || (policy.Target!=null && policy.Target!=sample.Session) || !sample.Allowed ||
            !sample.Quota.Fresh(now) || Find(sample.Quota,300) is not {} five ||
            !five.Reached(policy,now)) return null;
        var ticket=new ResumeTicket(sample.Account,sample.Target,now,five.Reset,
            five.Remaining,policy.Five,policy.Week,sample.Session);
        return ticket.Valid ? ticket : null;
    }

    internal bool Valid => Digest(Account) && Digest(Target) && (Session==null || Digest(Session)) && Threshold is >0 and <100 &&
        Remaining>=0 && Remaining<=Threshold && WeekFloor is >=0 and <100 &&
        Reset>Issued && Reset-Issued<=TimeSpan.FromHours(5);

    public ResumeDecision Evaluate(Handoff proof, ResumeSample first, ResumeSample last, DateTimeOffset now)
    {
        if(!Valid || first?.Quota==null || last?.Quota==null || proof==null || !proof.OptedIn || !proof.QuotaPause || !proof.Unfinished || proof.ApprovalPending ||
            proof.Last.State!=Phase.Completed || proof.Last.End<Issued.ToUnixTimeSeconds() ||
            proof.Last.End>=Reset.ToUnixTimeSeconds() || proof.Last.Duration<0 ||
            now<Issued || now-Reset>=TimeSpan.FromHours(1) ||
            !first.Allowed || !last.Allowed || first.Session!=Session || last.Session!=Session || first.Account!=Account || last.Account!=Account || first.Target!=Target || last.Target!=Target)
            return ResumeDecision.Denied;
        return Recovery(first,last,now,Reset,Threshold,WeekFloor);
    }

    internal static ResumeDecision Recovery(ResumeSample first,ResumeSample last,DateTimeOffset now,DateTimeOffset Reset,int Threshold,int WeekFloor)
    {
        // A completely unused window can report a moving horizon until the
        // first charged turn. Only allow this at 100%, very close to +300 min.
        static bool FullHorizon(Reading q,Window w)=>w.Remaining==100 &&
            Math.Abs((w.Reset-q.Sampled).TotalSeconds-18000)<=2;
        static bool SameWindow(Reading a,Reading b)
        {
            var earlier=Find(a,300)!;
            var later=Find(b,300)!;
            if(earlier.Reset==later.Reset) return true;
            var delta=later.Reset-earlier.Reset;
            return FullHorizon(a,earlier) && FullHorizon(b,later) && delta>TimeSpan.Zero &&
                Math.Abs((delta-(b.Sampled-a.Sampled)).TotalSeconds)<=2;
        }
        bool Recovered(ResumeSample s)
        {
            var q=s.Quota;
            return q.Fresh(now) && q.Sampled>=Reset &&
                Find(q,300) is {} five && five.Remaining>Threshold && five.Remaining<=100 &&
                five.Reset>now && five.Reset>Reset && (five.Reset-q.Sampled<=TimeSpan.FromHours(5) || FullHorizon(q,five)) &&
                Find(q,10080) is {} week && week.Remaining>WeekFloor && week.Remaining<=100 &&
                week.Reset>now && week.Reset-q.Sampled<=TimeSpan.FromDays(7);
        }
        if (!Recovered(first) || !Recovered(last) ||
            last.Quota.Sampled-first.Quota.Sampled<TimeSpan.FromSeconds(2) ||
            !SameWindow(first.Quota,last.Quota) ||
            Find(first.Quota,10080)!.Reset!=Find(last.Quota,10080)!.Reset)
            return ResumeDecision.Waiting;
        return ResumeDecision.Ready;
    }
}

// One directory per explicit grant. Retain the claim even when dispatch fails or
// its outcome is unknown. Cancellation competes for the same exclusive claim.
public sealed class ResumeStore(string directory)
{
    string Pending => Path.Combine(directory,"pending.json");
    string Used => Path.Combine(directory,"closed");
    public void Save(ResumeTicket ticket)
    {
        if(!ticket.Valid) throw new InvalidDataException();
        if(Directory.CreateDirectory(directory).Attributes.HasFlag(FileAttributes.ReparsePoint) || File.Exists(Used))
            throw new IOException("Unavailable grant directory");
        using var file=new FileStream(Pending,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        JsonSerializer.Serialize(file,ticket);
        file.Flush(true);
    }
    internal ResumeDecision ClaimVerifiedLimit()=>Close("limit");
    public ResumeDecision Cancel() => Close("cancelled");
    public bool Closed => File.Exists(Used);

    ResumeDecision Close(string reason)
    {
        try
        {
            using var file=new FileStream(Used,FileMode.CreateNew,FileAccess.Write,FileShare.None);
            file.Write(System.Text.Encoding.ASCII.GetBytes(reason));
            file.Flush(true);
            return reason=="cancelled"?ResumeDecision.Cancelled:ResumeDecision.Claimed;
        }
        catch(IOException) { return File.Exists(Used)?ResumeDecision.AlreadyUsed:ResumeDecision.Unavailable; }
        catch(UnauthorizedAccessException) { return ResumeDecision.Unavailable; }
    }
    public ResumeDecision Claim(Handoff proof, ResumeSample first, ResumeSample last, DateTimeOffset now,
        ResumeTicket? expected=null)
    {
        try
        {
            if(File.Exists(Used)) return ResumeDecision.AlreadyUsed;
            if(File.GetAttributes(directory).HasFlag(FileAttributes.ReparsePoint) ||
                File.GetAttributes(Pending).HasFlag(FileAttributes.ReparsePoint)) return ResumeDecision.Unavailable;
            using var file=File.OpenRead(Pending);
            if(file.Length>4096) return ResumeDecision.Unavailable;
            var ticket=JsonSerializer.Deserialize<ResumeTicket>(file);
            if(ticket==null || (expected!=null && expected!=ticket)) return ResumeDecision.Unavailable;
            var decision=ticket.Evaluate(proof,first,last,now);
            if(decision==ResumeDecision.Denied) Close("denied");
            return decision==ResumeDecision.Ready ? Close("claimed") : decision;
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or JsonException)
        { return ResumeDecision.Unavailable; }
    }
}

