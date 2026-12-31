namespace Reserve;

static class CoordinatorTests
{
    // Advance virtual time at each requested delay. No network, scheduler or wall-clock sleep.
    sealed class FastClock(DateTimeOffset start):TimeProvider
    {
        DateTimeOffset now=start;
        public override DateTimeOffset GetUtcNow()=>now;
        public override ITimer CreateTimer(TimerCallback callback,object? state,TimeSpan dueTime,TimeSpan period)
        {
            now+=dueTime;
            return new Timer(callback,state,TimeSpan.Zero,Timeout.InfiniteTimeSpan);
        }
    }

    public static async Task Run(Action<bool,string> check)
    {
        foreach(string test in new[]{"ok","low","retry","changed","revoked","late","cancel","approval","closed","interrupted"})
        {
            var directory=Directory.CreateTempSubdirectory("quota-wake-");
            try
            {
                var reset=DateTimeOffset.FromUnixTimeSeconds(1800000000);
                var issue=reset.AddMinutes(-5);
                var clock=new FastClock(test=="late"?reset.AddMinutes(16):issue);
                var store=new ResumeStore(directory.FullName);
                var account=new string('A',64);
                var target=new string('C',64);
                var low=new ResumeSample(account,target,new Reading(issue,[new(300,15,reset)]),true);
                var ticket=ResumeTicket.Arm(low,new Settings(true,15,20),true,issue)!;
                store.Save(ticket);
                if(test=="closed") store.Cancel();
                var runner=new ResumeCoordinator(store,clock);
                using var cancel=new CancellationTokenSource();
                int reads=0;
                Task<ResumeSample> Read(CancellationToken token)
                {
                    var now=clock.GetUtcNow();
                    if(now<reset) throw new Exception("read too early");
                    reads++;
                    var left=test=="low" || test=="retry" && reads<3 ? 15 : 98;
                    if(test=="cancel") cancel.Cancel();
                    var q=new Reading(now,[new(300,left,reset.AddHours(5)),new(10080,49,reset.AddDays(2))]);
                    return Task.FromResult(low with {Quota=q,Account=test=="changed" && reads==2?target:account});
                }
                Handoff Evidence()=>new(test!="revoked",true,true,test=="approval",
                    new(test=="interrupted"?Phase.Interrupted:Phase.Completed,issue.ToUnixTimeSeconds()+8,4000));
                ResumeDecision actual;
                try {actual=await runner.WaitAndClaim(ticket,Read,Evidence,_=>{},cancel.Token);}
                catch(OperationCanceledException) when(test=="cancel" && store.Closed) { actual=ResumeDecision.Cancelled; }
                (ResumeDecision decision,int count)=test switch
                {
                    "ok"=>(ResumeDecision.Claimed,2),
                    "retry"=>(ResumeDecision.Claimed,4),
                    "low"=>(ResumeDecision.Unavailable,12),
                    "cancel"=>(ResumeDecision.Cancelled,1),
                    "closed"=>(ResumeDecision.AlreadyUsed,0),
                    "late"=>(ResumeDecision.Unavailable,0),
                    _=>(ResumeDecision.Denied,2)
                };
                check(actual==decision && reads==count,"scheduled wake "+test);
            }
            finally {directory.Delete(true);}
        }
    }
}
