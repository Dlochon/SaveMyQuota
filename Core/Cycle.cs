

namespace Reserve;

// One registration may cover the next two windows. A child can only be
// issued while claiming its parent. It inherits the original deadline.
public sealed record Cycle(DateTimeOffset Start,int Remaining)
{
    public DateTimeOffset End=>Start.AddHours(12);
    public bool Active(DateTimeOffset created,DateTimeOffset now)=>
        Remaining is 1 or 2 && Start<=created && (Remaining==1 || Start==created) && created<=now && now<End;

    public static IDisposable Lock()
    {
        var mutex=new Mutex(false,"SaveMyQuota.Cycle.v1");
        try
        {
            if(!mutex.WaitOne(TimeSpan.FromSeconds(5)))throw new IOException();
        }
        catch(AbandonedMutexException){}
        catch {mutex.Dispose();throw;}
        return new Guard(mutex);
    }

    sealed class Guard(Mutex mutex):IDisposable
    {
        public void Dispose(){mutex.ReleaseMutex();mutex.Dispose();}
    }

    public static (ResumeDecision Decision,DateTimeOffset? Next) Advance(
        string root,Settings policy,bool limit,Cycle? cycle,DateTimeOffset created,
        DesktopHead before,DesktopHead after,ResumeSample first,ResumeSample last,DateTimeOffset now)
    {
        if(cycle==null||!cycle.Active(created,now)||before!=after||before.Candidate==before.Previous||
           before.Candidate.Thread!=before.Previous.Thread||before.Candidate.Turn==Guid.Empty)
            return (ResumeDecision.Denied,null);
        var decision=limit
            ?new ExhaustionPass(root,before.Previous).Claim(before,after,policy,first,last,now,cycle)
            :new DesktopPass(root,before.Previous).Claim(policy,before,after,first,last,true,now,cycle);
        if(decision!=ResumeDecision.Claimed||cycle.Remaining==1)return(decision,null);

        var reset=last.Quota.Windows.Single(x=>x.Minutes==300).Reset;
        if(reset.AddMinutes(4)>=cycle.End || reset<=now.AddMinutes(2))return(decision,null);
        var child=cycle with {Remaining=1};
        var target=before.Candidate;
        var sample=last with {Target=target.Key};
        var next=limit?new ExhaustionPass(root,target).Prepare(sample,policy,now,child)
                      :new DesktopPass(root,target).Prepare(policy,sample,now,true,child);
        return(decision,next);
    }
}

