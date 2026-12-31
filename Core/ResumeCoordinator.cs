namespace Reserve;

// Run only within the client that owns an exclusive session. The caller must
// supply authoritative handoff evidence, cancellation and the actual dispatch.
public sealed class ResumeCoordinator(ResumeStore store, TimeProvider clock)
{
    public async Task<ResumeDecision> WaitAndClaim(ResumeTicket ticket,
        Func<CancellationToken,Task<ResumeSample>> read, Func<Handoff> current,
        Action<string> trace, CancellationToken cancel)
    {
        if(!ticket.Valid) return ResumeDecision.Denied;
        using var registration=cancel.Register(()=>store.Cancel());
        if(store.Closed) return ResumeDecision.AlreadyUsed;
        var due=ticket.Reset.AddSeconds(15);
        var expires=ticket.Reset.AddMinutes(15);
        while (due>clock.GetUtcNow())
        {
            if(store.Closed) return ResumeDecision.AlreadyUsed;
            var left=due-clock.GetUtcNow();
            if (left>TimeSpan.FromMinutes(301)) return ResumeDecision.Denied;
            if (left>TimeSpan.Zero) await Task.Delay(left>TimeSpan.FromMinutes(1)
                ? TimeSpan.FromMinutes(1):left,clock,cancel);
        }

        for(int attempt=0;attempt<6 && clock.GetUtcNow()<expires;attempt++)
        {
            cancel.ThrowIfCancellationRequested();
            if(store.Closed) return ResumeDecision.AlreadyUsed;
            var first=await read(cancel);
            await Task.Delay(TimeSpan.FromSeconds(4),clock,cancel);
            if(store.Closed) return ResumeDecision.AlreadyUsed;
            var last=await read(cancel);
            var evidence=current();
            cancel.ThrowIfCancellationRequested();
            var now=clock.GetUtcNow();
            if(now>=expires) return ResumeDecision.Denied;
            var decision=store.Claim(evidence,first,last,now,ticket);
            cancel.ThrowIfCancellationRequested();
            trace($"复工判断 {decision}");
            if(decision!=ResumeDecision.Waiting) return decision;
            if(attempt<5) await Task.Delay(TimeSpan.FromSeconds(30),clock,cancel);
        }
        return ResumeDecision.Unavailable;
    }
}
