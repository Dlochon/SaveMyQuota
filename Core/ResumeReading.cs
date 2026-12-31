using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Reserve;

public sealed partial class Codex
{
    // Capture identity and windows in ONE response, without an account/profile call.
    // Do not use account email, tokens, plan name or a fallback workspace.
    public async Task<ResumeSample> ReadForResume(TurnRef target,CancellationToken cancel)
    {
        await Initialize(cancel);
        var at=DateTimeOffset.UtcNow;
        var data=await Call("account/rateLimits/read",new {excludeResetCreditDetails=true},cancel);
        return ParseForResume(data,at,target);
    }

    internal static string? AccountStamp(JsonElement data)
    {
        if(!data.TryGetProperty("accountId",out var id) || id.ValueKind!=JsonValueKind.String ||
            !id.TryGetGuid(out var account) || account==Guid.Empty) return null;
        return Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(account.ToString("D"))));
    }

    public static ResumeSample ParseForResume(JsonElement data,DateTimeOffset at,TurnRef target)
    {
        var reading=Reading.Parse(data,at);
        if(target.Thread==Guid.Empty || target.Turn==Guid.Empty || reading.AccountStamp==null)
            throw new InvalidDataException();
        return new(reading.AccountStamp,target.Key,new Reading(at,reading.Windows),
            reading.OrdinaryAllowed,TurnRef.Fingerprint(target.Thread));
    }
}
