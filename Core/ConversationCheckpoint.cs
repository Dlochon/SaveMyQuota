using System.Security.Cryptography;
using System.Text.Json;

namespace Reserve;

// The schedule carries a short, non-secret reference, never an instruction
// to resume whichever task happens to be newest in this thread.
public static class ConversationCheckpoint
{
    public const int Limit=32;
    public static string Reference(TurnRef turn)=>turn.Key[..24];
    public static bool Valid(string reference)=>reference.Length==24 && reference.All(char.IsAsciiHexDigitUpper);

    public static DesktopHead Resolve(Guid thread,JsonElement page,DateTimeOffset now,
        string reference,Func<TurnRef,bool> registered)
    {
        if(!Valid(reference)) throw new InvalidDataException();
        var rows=page.GetProperty("data");
        if(rows.GetArrayLength() is <2 or >Limit) throw new InvalidDataException();
        var head=DesktopHead.Parse(thread,JsonSerializer.SerializeToElement(new {data=new[]{rows[0]}}),now);
        var seen=new HashSet<Guid>{head.Candidate.Turn};
        long boundary=head.Started;
        using var trail=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        for(var i=1;i<rows.GetArrayLength();i++)
        {
            var row=rows[i];
            var turn=new TurnRef(thread,row.GetProperty("id").GetGuid());
            if(turn.Turn==Guid.Empty || !seen.Add(turn.Turn)) throw new InvalidDataException();
            var outcome=Observation.Parse(turn,JsonSerializer.SerializeToElement(new {data=new[]{row}}),now);
            if(outcome.State!=Phase.Completed || outcome.End>boundary) throw new InvalidDataException();
            boundary=row.GetProperty("startedAt").GetInt64();
            trail.AppendData(turn.Bytes());
            foreach(long value in new[]{boundary,outcome.End,outcome.Duration})
                trail.AppendData(BitConverter.GetBytes(value));
            // Any newer registration (including a revoked one) supersedes the older plan.
            if(!registered(turn)) continue;
            if(Reference(turn)!=reference) throw new InvalidDataException();
            return head with {Previous=turn,Outcome=outcome,Intervening=i-1,
                Trail=Convert.ToHexString(trail.GetHashAndReset())};
        }
        throw new InvalidDataException();
    }

    public static Observation FindCompletion(TurnRef target,JsonElement page,DateTimeOffset now)
    {
        var rows=page.GetProperty("data");
        if(rows.GetArrayLength() is <1 or >Limit) return default;
        foreach(var row in rows.EnumerateArray())
        {
            if(!row.GetProperty("id").TryGetGuid(out var id)) return default;
            if(id==target.Turn)
                return Observation.Parse(target,JsonSerializer.SerializeToElement(new {data=new[]{row}}),now);
        }
        return new(Phase.Changed);
    }
}

public sealed partial class Codex
{
    public async Task<DesktopHead> Checkpoint(string root,Guid thread,string reference,CancellationToken cancel)
    {
        await Initialize(cancel);
        var page=await Call("thread/turns/list",new {threadId=thread,limit=ConversationCheckpoint.Limit,
            sortDirection="desc",itemsView="notLoaded"},cancel);
        return ConversationCheckpoint.Resolve(thread,page,DateTimeOffset.UtcNow,reference,
            turn=>new DesktopPass(root,turn).Exists);
    }
}
