using System.Text.Json;
using System.Security.Cryptography;

namespace Reserve;

public readonly record struct TurnRef(Guid Thread, Guid Turn)
{
    public static string Fingerprint(Guid session) =>
        Convert.ToHexString(SHA256.HashData(session.ToByteArray()));
    public byte[] Bytes() => [..Thread.ToByteArray(), ..Turn.ToByteArray()];
    public string Key => Convert.ToHexString(SHA256.HashData(Bytes()));
    public byte[] Header() => [..SHA256.HashData(Thread.ToByteArray()), ..SHA256.HashData(Bytes())];
    public static TurnRef Decode(byte[] pair) => new(new Guid(pair.AsSpan(0,16)), new Guid(pair.AsSpan(16,16)));
}

public enum Phase { Unknown, Running, Completed, Failed, Interrupted, Changed }

public readonly record struct Observation(Phase State, long End = 0, long Duration = 0)
{
    // An observer can infer "interrupted" for an active request. Require recorded
    // timing information, an exact turn match and no item content.
    public static Observation Parse(TurnRef target, JsonElement response, DateTimeOffset now)
    {
        if (!response.TryGetProperty("data", out var page) || page.ValueKind != JsonValueKind.Array
            || page.GetArrayLength() != 1) return default;
        var row = page[0];
        if (!row.TryGetProperty("itemsView",out var view) || view.GetString() != "notLoaded"
            || !row.TryGetProperty("items",out var items) || items.ValueKind != JsonValueKind.Array
            || items.GetArrayLength() != 0 || !row.TryGetProperty("id",out var id)
            || !id.TryGetGuid(out var turn)) return default;
        if (turn != target.Turn) return new(Phase.Changed);
        if (!row.TryGetProperty("status", out var status)) return default;
        var phase = status.GetString() switch {
            "completed" => Phase.Completed, "failed" => Phase.Failed,
            "interrupted" => Phase.Interrupted, "inProgress" => Phase.Running, _ => Phase.Unknown
        };
        if (phase is Phase.Unknown or Phase.Running) return new(phase);
        if (!Number("startedAt",out long start) || !Number("completedAt",out long end)
            || !Number("durationMs",out long duration) || duration < 0 || start <= 0 ||
            end < start || end > now.ToUnixTimeSeconds() + 1) return default;
        return new(phase,end,duration);

        bool Number(string field, out long value)
        {
            value = 0;
            return row.TryGetProperty(field,out var v) && v.ValueKind == JsonValueKind.Number &&
                v.TryGetInt64(out value);
        }
    }
}

public enum Result { Waiting, Completed, Failed, Interrupted, Changed, Unconfirmed }

public sealed class Verification(TurnRef target, DateTimeOffset requested)
{
    Observation previous;
    DateTimeOffset first;
    public TurnRef Target { get; } = target;
    public Result State { get; private set; }

    public Result Accept(Observation sample, DateTimeOffset now)
    {
        if (State != Result.Waiting) return State;
        if (now < requested || now - requested >= TimeSpan.FromMinutes(5))
            return State = Result.Unconfirmed;
        if (sample.State == Phase.Changed) return State = Result.Changed;
        if (sample.State is Phase.Unknown or Phase.Running || sample.End < requested.ToUnixTimeSeconds())
        {
            previous = default;
            return State;
        }
        if (sample != previous)
        {
            previous = sample;
            first = now;
            return State;
        }
        if (now - first < TimeSpan.FromSeconds(2)) return State;
        return State = sample.State switch
        {
            Phase.Completed => Result.Completed, Phase.Interrupted => Result.Interrupted,
            Phase.Failed => Result.Failed, _ => Result.Unconfirmed
        };
    }
}
