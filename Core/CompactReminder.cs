namespace Reserve;

// One optional follow-up per acknowledged turn after an automatic compaction.
// Only automatic PostCompact events can mark a pending receipt.
public sealed class CompactReminder
{
    sealed record Receipt(string Session, Settings Policy, string Account, int Minutes, DateTimeOffset Reset);
    readonly Dictionary<string,Receipt> pending=new();
    readonly HashSet<string> consumed=new();
    readonly HashSet<string> signaled=new();
    public bool Signal(string session,string key)
    {
        lock(pending)
            return pending.TryGetValue(key,out var r) && session==r.Session && signaled.Add(key);
    }

    public bool Follow(string session,string key,Settings policy,Reading? data,DateTimeOffset now)
    {
        lock(pending)
            return signaled.Contains(key) && NextTool(session,key,key,"auto",policy,data,now);
    }
    readonly Queue<string> order=new();

    public void Written(TurnRef id,Settings policy,Reading? data,DateTimeOffset now)
    {
        var session=TurnRef.Fingerprint(id.Thread);
        if(id.Thread==Guid.Empty || id.Turn==Guid.Empty || policy.Target!=null && policy.Target!=session ||
            data?.AccountStamp is not {Length:64} account || !data.OrdinaryAllowed ||
            data.Trigger(policy,now) is not {} window) return;
        lock(pending)
        {
            if(consumed.Contains(id.Key) || pending.ContainsKey(id.Key)) return;
            pending.Add(id.Key,new(session,policy,account,window.Minutes,window.Reset));
            order.Enqueue(id.Key);
            if(order.Count>4096)
            {
                var oldest=order.Dequeue();
                pending.Remove(oldest);
                signaled.Remove(oldest);
                consumed.Remove(oldest);
            }
        }
    }

    internal bool NextTool(string session,string key,string compactedKey,string trigger,Settings policy,
        Reading? data,DateTimeOffset now)
    {
        if(trigger!="auto" || key!=compactedKey) return false;
        lock(pending)
        {
            if(!pending.TryGetValue(key,out var receipt) || session!=receipt.Session) return false;
            signaled.Remove(key);
            pending.Remove(key);
            consumed.Add(key);
            return receipt.Policy==policy && data?.OrdinaryAllowed==true && data.AccountStamp==receipt.Account &&
                data.Trigger(policy,now) is {} window && window.Minutes==receipt.Minutes && window.Reset==receipt.Reset;
        }
    }
}
