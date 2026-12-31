using System.Text.Json;
namespace Reserve;

static class ResumeTests
{
    public static void Run(Action<bool,string> check)
    {
        var reset=DateTimeOffset.FromUnixTimeSeconds(1800000000);
        var issue=reset.AddMinutes(-30);
        var account=new string('A',64);
        var pair=new TurnRef(Guid.NewGuid(), Guid.NewGuid());
        var target=pair.Key;
        var id=Guid.NewGuid();
        var source=new {accountId=id,ordinaryUsageAllowed=true,rateLimits=new {primary=new {
            usedPercent=85,windowDurationMins=300,resetsAt=reset.ToUnixTimeSeconds()}}};
        var parsed=Codex.ParseForResume(JsonSerializer.SerializeToElement(source),issue,pair);
        check(parsed.Allowed && parsed.Target==target && parsed.Session==TurnRef.Fingerprint(pair.Thread) &&
            parsed.Quota.Windows.Single().Remaining==15 && !JsonSerializer.Serialize(parsed).Contains(id.ToString()),"bound quota without raw identifiers");
        var disabled=Codex.ParseForResume(JsonSerializer.SerializeToElement(new {accountId=id,source.rateLimits}),issue,pair);
        check(!disabled.Allowed,"no affirmative usage permission");
        try {Codex.ParseForResume(JsonSerializer.SerializeToElement(new {source.rateLimits}),issue,pair);
            throw new Exception("missing identity");}
        catch(InvalidDataException){check(true,"reject absent account");}
        var settings=new Settings(true,15,10);
        var low=new ResumeSample(account,target,new Reading(issue,[new(300,15,reset)]),true);
        ResumeTicket? Arm(ResumeSample r, bool opt=true)=>ResumeTicket.Arm(r,settings,opt,issue);
        check(Arm(low,false)==null,"resume requires opt-in");
        check(Arm(low with {Account=""})==null,"missing account");
        check(Arm(low with {Allowed=false})==null,"usage forbidden");
        check(Arm(low with {Quota=new Reading(issue,[new(300,16,reset)])})==null,"no pause at 16");
        check(Arm(low with {Quota=new Reading(issue.AddSeconds(-80),low.Quota.Windows)})==null,"old trigger");
        check(ResumeTicket.Arm(low,settings with {Target=account},true,issue)==null,"not selected");
        var session=TurnRef.Fingerprint(pair.Thread);
        var quota=low.Quota with {AccountStamp=account,OrdinaryAllowed=true};
        var reminder=new CompactReminder();
        bool Follow(string trigger="auto",Reading? view=null,Settings? current=null,string? compacted=null)=>
            reminder.NextTool(session,target,compacted??target,trigger,current??settings,view??quota,issue);
        check(!Follow(),"no reminder without receipt");
        reminder.Written(pair,settings,quota,issue);
        check(!Follow("manual") && !Follow(compacted:account),"manual and unrelated compaction ignored");
        check(Enumerable.Range(0,16).AsParallel().Count(_=>Follow())==1,"one reminder after automatic compaction");
        reminder.Written(pair,settings,quota,issue);
        check(!Follow(),"second receipt cannot rearm");
        foreach(string reason in new[]{"disabled","account","reset","stale","threshold"})
        {
            reminder=new CompactReminder();
            reminder.Written(pair,settings,quota,issue);
            var sample=reason switch
            {
                "account"=>quota with {AccountStamp=session},
                "stale"=>quota with {Sampled=issue.AddMinutes(-2)},
                "reset"=>quota with {Windows=[new(300,15,reset.AddHours(1))]},
                _=>quota
            };
            var config=reason switch
            {
                "disabled"=>settings with {Enabled=false},
                "threshold"=>settings with {Five=5},
                _=>settings
            };
            check(!Follow(view:sample,current:config) && !Follow(),"suppress follow-up "+reason);
        }
        var ticket=Arm(low)!;
        var proof=new Handoff(true,true,true,false,new(Phase.Completed,issue.ToUnixTimeSeconds()+5,1000));
        var now=reset.AddMinutes(4);
        var five=new Window(300,97,reset.AddHours(5));
        var week=new Window(10080,51,reset.AddDays(1));
        var a=low with {Quota=new Reading(now.AddSeconds(-3),[five,week])};
        var b=a with {Quota=new Reading(now,[week,five])};
        bool Ready(Handoff? p=null,ResumeSample? x=null,ResumeSample? y=null,DateTimeOffset? t=null)=>
            ticket.Evaluate(p??proof,x??a,y??b,t??now)==ResumeDecision.Ready;
        check(Ready(),"new five-hour window, two samples");
        check(!Ready(proof with {OptedIn=false}),"revoked");
        check(!Ready(proof with {QuotaPause=false}),"natural completion");
        check(!Ready(proof with {Unfinished=false}),"no work");
        check(!Ready(proof with {ApprovalPending=true}),"approval pending");
        foreach(var phase in Enum.GetValues<Phase>().Where(p=>p!=Phase.Completed))
            check(!Ready(proof with {Last=proof.Last with {State=phase}}),"reject "+phase);
        check(!Ready(proof with {Last=proof.Last with {End=0}}),"no timing evidence");
        check(!Ready(x:a with {Session=target}),"changed session");
        check(!Ready(y:b with {Quota=new Reading(now,null!)}),"invalid window list");
        check(!Ready(x:a with {Quota=null!}),"invalid quota");
        check(!Ready(x:a with {Target=account}),"changed task");
        check(!Ready(y:b with {Account=target}),"changed account");
        check(!Ready(y:b with {Allowed=false}),"usage no longer allowed");
        check(!Ready(x:b),"single reading");
        check(!Ready(t:now.AddMinutes(2)),"stale proof");
        check(!Ready(t:reset.AddHours(1)),"expired ticket");
        check(!Ready(x:a with {Quota=a.Quota with {Sampled=now.AddSeconds(-1)}}),"too close");
        check(!Ready(x:low,y:low),"time alone");
        bool Reject(params Window[] windows)=>!Ready(y:b with {Quota=new Reading(now,windows)});
        check(Reject(five),"missing week");
        check(Reject(five,week,week),"duplicate window");
        check(Reject(five with {Remaining=15},week),"still low");
        check(Reject(five,week with {Remaining=10}),"week floor");
        check(Reject(five with {Reset=reset},week),"old reset");
        check(Reject(five with {Reset=five.Reset.AddSeconds(1)},week),"unstable window");
        ResumeSample Horizon(DateTimeOffset at,int offset,int left=100)=>
            low with {Quota=new Reading(at,[new Window(300,left,at.AddHours(5).AddSeconds(offset)),week])};
        var early=now.AddSeconds(-5);
        check(Ready(x:Horizon(early,-1),y:Horizon(now,0)),"idle full quota moves with query time");
        check(Ready(x:Horizon(early,0),y:Horizon(now,1)),"one second request delay at full quota");
        check(!Ready(x:Horizon(early,-1),y:Horizon(now,0,99)),"moving partially used window refused");
        check(!Ready(x:Horizon(early,-3),y:Horizon(now,0)),"unrelated reset drift refused");
        check(!Ready(x:Horizon(early,-2),y:Horizon(now,2)),"horizon progression inconsistent");
        check(!Ready(x:Horizon(early,-1),y:Horizon(now,0) with {Account=target}),"account mismatch on full quota");
        check(!Ready(x:Horizon(early,-1),y:Horizon(now,0) with {Allowed=false}),"usage disallowed on full quota");
        var dir=Directory.CreateTempSubdirectory("quota-claim-");
        try
        {
            ResumeStore Store()=>new(dir.FullName);
            ResumeDecision Claim()=>Store().Claim(proof,a,b,now);
            check(Claim()==ResumeDecision.Unavailable,"no ticket");
            Store().Save(ticket);
            check(Store().Claim(proof,a,b,now,ticket with {Threshold=16})==ResumeDecision.Unavailable,
                "persisted grant must match the original");
            try { Store().Save(ticket); throw new Exception("re-armed"); } catch(IOException) {}
            check(Store().Claim(proof,a,a,now)==ResumeDecision.Waiting,"wait preserves grant");
            check(Enumerable.Range(0,24).AsParallel().Count(_=>Claim()==ResumeDecision.Claimed)==1,"one claim across simultaneous readers");
            check(Claim()==ResumeDecision.AlreadyUsed,"no retry after uncertain dispatch");
            File.Delete(Path.Combine(dir.FullName,"closed"));
            check(Store().Cancel()==ResumeDecision.Cancelled,"cancel acknowledged");
            check(Claim()==ResumeDecision.AlreadyUsed,"cancel survives restart");
            File.Delete(Path.Combine(dir.FullName,"closed"));
            check(Store().Claim(proof with {Unfinished=false},a,b,now)==ResumeDecision.Denied &&
                Claim()==ResumeDecision.AlreadyUsed,"denial terminal");
            File.Delete(Path.Combine(dir.FullName,"closed"));
            var truncated=JsonSerializer.Serialize(ticket).Replace("\"WeekFloor\":10,","");
            File.WriteAllText(Path.Combine(dir.FullName,"pending.json"),truncated);
            check(Claim()==ResumeDecision.Unavailable,"missing week guard");
            File.WriteAllText(Path.Combine(dir.FullName,"pending.json"),"{");
            check(Claim()==ResumeDecision.Unavailable,"torn ticket");
        }
        finally {dir.Delete(true);}
    }
}
