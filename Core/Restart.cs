namespace Reserve;

// A checkpoint describes one verified stop, never a general right to start work.
// Recovered quota observations and any in-flight queue requests are deliberately absent.
public sealed record RestartStop(AutoHead Head,Settings Policy,string Account,DateTimeOffset Sampled,
    Window[] Windows,bool Exhaust,bool Repeat,long Armed);

public sealed partial class AutoContinue
{
    AutoHead? expected;
    public bool SameAccount(Reading sample)=>sample.AccountStamp==account;

    public RestartStop? Checkpoint()
    {
        lock(sync)
        {
            if(Closed||Waiting||Submitting||Sent!=null||terminal is not {End:>0,InputStamp.Length:64} head ||
               head.Id!=Current || !Exhaust&&!Receipt)return null;
            return new(head,Policy,account,baseline.Sampled,baseline.Windows.ToArray(),Exhaust,Repeat,armed);
        }
    }

    public static AutoContinue RestoreStop(RestartStop s,Settings saved,DateTimeOffset now)
    {
        var id=s.Head.Id;
        if(id.Thread==Guid.Empty||id.Turn==Guid.Empty||s.Head.InputStamp is not {Length:64}||
            s.Head.End<=0||s.Armed<=0||s.Head.End<s.Armed||s.Head.End>now.ToUnixTimeSeconds()||
            s.Sampled>now||s.Account is not {Length:64}||!saved.Valid||
            saved.Target!=null&&saved.Target!=TurnRef.Fingerprint(id.Thread)||
            s.Policy!=(saved with{Enabled=!s.Exhaust,Target=TurnRef.Fingerprint(id.Thread)})||
            s.Windows.Length is <1 or >2 || s.Windows.Count(w=>w.Minutes==10080)!=1 ||
            s.Windows.Count(w=>w.Minutes==300)>1 ||
            s.Windows.Any(w=>w.Minutes is not (300 or 10080)||w.Remaining is <0 or >100||w.Reset<=s.Sampled))
            throw new InvalidDataException();
        var baseline=new Reading(s.Sampled,s.Windows){AccountStamp=s.Account};
        if(s.Exhaust ? saved.Enabled||!s.Head.Limit||s.Head.State!=Phase.Failed :
            !s.Head.Unfinished||s.Head.State!=Phase.Completed||baseline.Trigger(s.Policy,s.Sampled)==null)
            throw new InvalidDataException();
        return new AutoContinue(s,baseline);
    }

    AutoContinue(RestartStop s,Reading before)
    {
        Current=s.Head.Id;Policy=s.Policy;account=s.Account;baseline=before;
        Exhaust=s.Exhaust;Repeat=s.Repeat;armed=s.Armed;Receipt=!Exhaust;
        // Never prime the terminal cache from disk. Inspect must fetch the actual full turn.
        expected=s.Head;
        AuthorizedInputs=s.Head.InputStamp;
        Status="正在重新核对停工记录";
    }
}
