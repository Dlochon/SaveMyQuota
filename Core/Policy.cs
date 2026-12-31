using System.Text.Json;

namespace Reserve;

public record Settings(bool Enabled = false, int Five = 15, int Week = 0, string? Target = null)
{
    public int FiveAgain {get;init;}
    public int WeekAgain {get;init;}
    public int Again(int minutes)=>minutes==300?FiveAgain:minutes==10080?WeekAgain:0;
    public bool Valid => FiveAgain>=0 && WeekAgain>=0 &&
        (FiveAgain==0||FiveAgain<Five)&&(WeekAgain==0||WeekAgain<Week)&& Five is >= 0 and <= 100 && Week is >= 0 and <= 100 &&
        (Target == null || (Target.Length == 64 && Target.All(char.IsAsciiHexDigitUpper)));
    public int Threshold(int minutes) => minutes switch { 300 => Five, 10080 => Week, _ => 0 };
}

public record Window(int Minutes, int Remaining, DateTimeOffset Reset)
{
    public bool Reached(Settings policy, DateTimeOffset now) =>
        Reset > now && policy.Threshold(Minutes) is > 0 and var limit && Remaining <= limit;
}

public record Reading(DateTimeOffset Sampled, IReadOnlyList<Window> Windows, long? ResetCards = null,
    DateTimeOffset? CardExpiry = null)
{
    [System.Text.Json.Serialization.JsonIgnore] public string? AccountStamp {get; init;}
    [System.Text.Json.Serialization.JsonIgnore] public bool OrdinaryAllowed {get; init;}
    [System.Text.Json.Serialization.JsonIgnore] public bool Incomplete {get;init;}
    public bool WeeklyOnly=>!Incomplete && Windows.Count==1 && Windows[0].Minutes==10080;
    public string CardLabel(DateTimeOffset now) => Fresh(now) && ResetCards > 0
        ? Ui.F("重置卡 {0} 张",ResetCards) + (CardExpiry is {} at && at > now
            ? Ui.F("\n{0:MM/dd HH:mm} 到期",at.LocalDateTime) : "") : "";
    public bool Fresh(DateTimeOffset now) => now >= Sampled && now - Sampled < TimeSpan.FromSeconds(75);

    public Window? Trigger(Settings policy, DateTimeOffset now) =>
        policy.Valid && policy.Enabled && Fresh(now) ? Windows.FirstOrDefault(w => w.Reached(policy, now)) : null;

    // Only the Codex bucket. Never substitute a model-specific bucket for missing data.
    public static Reading Parse(JsonElement result, DateTimeOffset sampled)
    {
        JsonElement bucket;
        if (result.TryGetProperty("rateLimitsByLimitId", out var all) && all.ValueKind != JsonValueKind.Null)
            bucket = all.GetProperty("codex");
        else
            bucket = result.GetProperty("rateLimits");
        if (bucket.TryGetProperty("limitId", out var id) && id.ValueKind != JsonValueKind.Null && id.GetString() != "codex")
            throw new InvalidDataException();

        var windows = new List<Window>();
        int supplied=0;
        foreach (string field in new[] { "primary", "secondary" })
        {
            if (!bucket.TryGetProperty(field, out var w) || w.ValueKind==JsonValueKind.Null) continue;
            supplied++;
            if(w.ValueKind!=JsonValueKind.Object)continue;
            if (!Number(w, "windowDurationMins", out long duration) || duration is not (300 or 10080)
                || !Number(w, "usedPercent", out long used) || used is < 0 or > 100
                || !Number(w, "resetsAt", out long reset) || reset <= sampled.ToUnixTimeSeconds()
                || reset > DateTimeOffset.MaxValue.ToUnixTimeSeconds()) continue;
            if (windows.Any(x => x.Minutes == duration)) throw new InvalidDataException();
            windows.Add(new((int)duration, 100 - (int)used, DateTimeOffset.FromUnixTimeSeconds(reset)));
        }
        if (windows.Count == 0) throw new InvalidDataException();
        // The optional detail list can be truncated. Use only the available count.
        long? cards = result.TryGetProperty("rateLimitResetCredits", out var summary)
            && summary.ValueKind == JsonValueKind.Object && Number(summary,"availableCount",out var n)
            && n >= 0 ? n : null;
        DateTimeOffset? expiry = null;
        if (cards > 0 && summary.TryGetProperty("credits",out var rows) && rows.ValueKind==JsonValueKind.Array)
        {
            foreach(var credit in rows.EnumerateArray())
            {
                if(credit.ValueKind != JsonValueKind.Object || !credit.TryGetProperty("status",out var status)
                    || status.ValueKind!=JsonValueKind.String || status.GetString()!="available"
                    || !Number(credit,"expiresAt",out var timestamp) || timestamp<=sampled.ToUnixTimeSeconds()
                    || timestamp>DateTimeOffset.MaxValue.ToUnixTimeSeconds()) continue;
                var at=DateTimeOffset.FromUnixTimeSeconds(timestamp);
                if(expiry==null || at<expiry) expiry=at;
            }
        }
        return new(sampled, windows, cards, expiry)
        {
            Incomplete=supplied!=windows.Count || !windows.Any(x=>x.Minutes==10080),
            AccountStamp=Codex.AccountStamp(result),
            OrdinaryAllowed=result.TryGetProperty("ordinaryUsageAllowed",out var usage) && usage.ValueKind==JsonValueKind.True
        };
    }

    static bool Number(JsonElement w, string field, out long n)
    {
        n = 0;
        return w.TryGetProperty(field, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out n);
    }
}


// In-memory only. Never carry an exemption across accounts or program restarts.
public sealed record ProtectionBreak(string Account,string? Key,DateTimeOffset Until,Reading Original)
{
    public bool Active(Reading? q,DateTimeOffset now)
    {
        if(now>=Until||q==null||q.AccountStamp!=Account)return false;
        if(Key!=null)return true;
        return Original.Windows.All(old=>q.Windows.Any(w=>w.Minutes==old.Minutes &&
            !(old.Remaining<100 && (w.Remaining==100 || w.Reset>old.Reset&&w.Remaining>old.Remaining))));
    }
    public bool Suppress(string key,Reading? q,DateTimeOffset now)=>Active(q,now)&&(Key==null||Key==key);
}

public enum StopLevel { None,First,Again }
public sealed class Gate
{
    sealed class Alert(StopLevel level,Settings policy,Reading low)
    {
        public readonly Settings Policy=policy;
        public readonly StopLevel Level=level;
        public readonly Reading Low=low;
        public DateTimeOffset? Candidate;
        public DateTimeOffset? Restored;
    }
    readonly Dictionary<string,Alert> sent=new();

    // Observe the high interval even when the model calls no tools during it.
    // Timer drift alone must never re-arm a turn that already received a request.
    public void Observe(Reading? sample,DateTimeOffset now)
    {
        lock(sent)
        {
            foreach(var alert in sent.Values)
            {
                if(alert.Restored!=null)continue;
                var before=alert.Low;
                if(sample==null || sample.Incomplete || !sample.Fresh(now) || before.Incomplete ||
                    sample.AccountStamp==null || sample.AccountStamp!=before.AccountStamp ||
                    sample.Windows.Count!=before.Windows.Count || sample.Sampled<=before.Sampled ||
                    !before.Windows.All(old=>sample.Windows.Any(w=>w.Minutes==old.Minutes &&
                        w.Reset>now && !w.Reached(alert.Policy,now) &&
                        (!old.Reached(alert.Policy,before.Sampled) || w.Remaining==100 ||
                            w.Reset>old.Reset && sample.Sampled>=old.Reset))))
                {alert.Candidate=null;continue;}
                if(alert.Candidate is not {} first || sample.Sampled-first>=TimeSpan.FromSeconds(75))
                    alert.Candidate=sample.Sampled;
                else if(sample.Sampled-first>=TimeSpan.FromSeconds(3))alert.Restored=sample.Sampled;
            }
        }
    }
    readonly Queue<string> order=new();
    public bool Request(string key,Reading? data,Settings settings,DateTimeOffset now,string? session=null)=>
        Decide(key,data,settings,now,session)!=StopLevel.None;
    public StopLevel Decide(string key,Reading? data,Settings settings,DateTimeOffset now,string? session=null)
    {
        if(settings.Target!=null&&settings.Target!=session||data?.Trigger(settings,now)==null)return StopLevel.None;
        var level=data.Windows.Any(w=>w.Reached(settings,now)&&settings.Again(w.Minutes)>0&&
            w.Remaining<=settings.Again(w.Minutes))?StopLevel.Again:StopLevel.First;
        lock(sent)
        {
            var prior=sent.GetValueOrDefault(key);
            if(prior==null)order.Enqueue(key);
            else if(prior.Restored is {} restored && data.AccountStamp==prior.Low.AccountStamp)
            {
                if(data.Sampled<=restored || data.Incomplete)return StopLevel.None;
            }
            else
            {
                prior.Candidate=null;
                if(prior.Level>=level)return StopLevel.None;
            }
            sent[key]=new(level,settings,data);
            if(order.Count>4096)sent.Remove(order.Dequeue());
            return level;
        }
    }
}
