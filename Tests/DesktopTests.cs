using System.Text.Json;

namespace Reserve;

static class DesktopTests
{
    public static void Run(Action<bool,string> check)
    {
        var reset=DateTimeOffset.FromUnixTimeSeconds(1800000000);
        var register=reset.AddHours(-2);
        var at=reset.AddMinutes(-12);
        var now=reset.AddMinutes(4);
        var target=new TurnRef(Guid.NewGuid(),Guid.NewGuid());
        var wake=new TurnRef(target.Thread,Guid.NewGuid());
        var session=TurnRef.Fingerprint(target.Thread);
        var settings=new Settings(true,15,5,session);
        string account=new string('D',64);
        Reading View(DateTimeOffset time,int left,DateTimeOffset cut)=>new(time,
            [new(300,left,cut),new(10080,45,reset.AddDays(2))]) {AccountStamp=account,OrdinaryAllowed=true};
        ResumeSample Sample(Reading q)=>new(account,target.Key,q,true,session);
        var high=Sample(View(register,61,reset));
        var low=View(at,15,reset);
        var a=Sample(View(now.AddSeconds(-4),96,reset.AddHours(5)));
        var b=Sample(View(now,95,reset.AddHours(5)));
        long started=now.ToUnixTimeSeconds()-10;
        var head=new {id=wake.Turn,startedAt=started,status="interrupted",itemsView="notLoaded",items=Array.Empty<int>(),
            completedAt=(long?)null,durationMs=(long?)null};
        var tail=new {id=target.Turn,startedAt=register.ToUnixTimeSeconds(),status="completed",itemsView="notLoaded",
            items=Array.Empty<int>(),completedAt=at.ToUnixTimeSeconds()+3,durationMs=60000};
        DesktopHead Parse(params object[] rows)=>DesktopHead.Parse(target.Thread,
            JsonSerializer.SerializeToElement(new {data=rows}),now);
        var seen=Parse(head,tail);
        check(seen.Previous==target && seen.Candidate==wake && seen.Outcome.State==Phase.Completed,"exact predecessor");
        var failure=new {id=target.Turn,startedAt=register.ToUnixTimeSeconds(),status="failed",itemsView="notLoaded",
            items=Array.Empty<int>(),completedAt=at.ToUnixTimeSeconds()+3,durationMs=60000,
            error=new {codexErrorInfo="usageLimitExceeded"}};
        var failed=Parse(head,failure);
        check(failed.LimitFailure && !Parse(head,tail with {status="failed"}).LimitFailure,"explicit quota error only");
        foreach(bool limit in new[]{false,true})
        foreach(string scenario in new[]{"two","cancel","normal","expired","bad-session","no-proof"})
        {
            var temp=Directory.CreateTempSubdirectory("cycle-");
            string path=temp.FullName;
            try
            {
                var series=new Cycle(register,2);
                var mode=limit?new Settings():settings;
                var initial=limit?failed:seen;
                if(limit)new ExhaustionPass(path,target).Prepare(high,mode,register,series);
                else
                {
                    var start=new DesktopPass(path,target);
                    start.Prepare(mode,high,register,true,series);
                    check(start.Receipt(mode,low,at),"initial quota notice");
                    start.Record(Result.Completed);
                }
                var next=Cycle.Advance(path,mode,limit,series,register,initial,initial,a,b,now);
                check(next.Decision==ResumeDecision.Claimed&&next.Next==reset.AddHours(5),"first reset issues child");
                var replay=Cycle.Advance(path,mode,limit,series,register,initial,initial,a,b,now);
                check(replay.Decision!=ResumeDecision.Claimed&&replay.Next==null,"parent replay refused");
                var second=new DesktopPass(path,wake);
                var child=limit?new ExhaustionPass(path,wake).Read().Series:second.Schedule(mode).Series;
                check(child==new Cycle(register,1),"child retains original deadline");
                var stop2=at.AddHours(5);
                if(!limit&&scenario!="no-proof")
                {
                    check(second.Receipt(mode,View(stop2,12,reset.AddHours(5)),stop2),"second notice");
                    second.Record(Result.Completed);
                }
                if(scenario=="cancel")check(DesktopPass.CancelAll(path)==1,"child cancelled");
                var later=now.AddHours(5);
                var nextTurn=new TurnRef(target.Thread,Guid.NewGuid());
                var state=initial with {Candidate=nextTurn,Previous=wake,Started=later.ToUnixTimeSeconds()-9,
                    Outcome=new Observation(limit?Phase.Failed:Phase.Completed,stop2.ToUnixTimeSeconds(),1000)};
                if(scenario=="bad-session")state=state with {Candidate=new(Guid.NewGuid(),nextTurn.Turn)};
                if(scenario=="normal")state=state with {LimitFailure=false,Outcome=new Observation(Phase.Interrupted)};
                if(scenario=="no-proof"&&limit)state=state with {LimitFailure=false};
                var first=Sample(View(later.AddSeconds(-3),98,reset.AddHours(10))) with {Target=wake.Key};
                var last=Sample(View(later,97,reset.AddHours(10))) with {Target=wake.Key};
                var done=Cycle.Advance(path,mode,limit,child,now,state,state,first,last,
                    scenario=="expired"?register.AddHours(12):later);
                check((done.Decision==ResumeDecision.Claimed)==(scenario=="two"),$"cycle limit={limit} {scenario}");
                check(done.Next==null&&!new DesktopPass(path,nextTurn).Exists,"no third check");
            }
            finally {temp.Delete(true);}
        }
        foreach(string scenario in new[]{"ready","cancel","wrongAccount","otherError","changed","notReset","interrupted","sameSample","policy"})
        {
            var temp=Directory.CreateTempSubdirectory("limit-");
            try
            {
                var pass=new ExhaustionPass(temp.FullName,target);
                var off=new Settings();
                pass.Prepare(high,off,register);
                if(scenario=="cancel")DesktopPass.CancelAll(temp.FullName);
                var initial=scenario switch{
                    "otherError"=>Parse(head,failure with {error=new {codexErrorInfo="other"}}),
                    "interrupted"=>Parse(head,failure with {status="interrupted"}),_=>failed};
                var decision=pass.Claim(initial,scenario=="changed"?seen:initial,scenario=="policy"?settings:off,
                    scenario=="wrongAccount"?a with {Account=new string('E',64)}:a,
                    scenario=="notReset"?high:scenario=="sameSample"?a:b,now);
                check((decision==ResumeDecision.Claimed)==(scenario=="ready"),"explicit limit "+scenario);
                if(scenario=="ready")check(pass.Claim(initial,initial,off,a,b,now)==ResumeDecision.AlreadyUsed,"limit replay refused");
            }
            finally{temp.Delete(true);}
        }
        check(Parse(head).Previous==default,"first turn has no predecessor");
        check(Parse(head,tail with {status="interrupted"}).Outcome.State==Phase.Interrupted,"real interruption");
        foreach(object bad in new object[]{head with {status="completed"},head with {completedAt=started},
            head with {itemsView="full"},head with {items=new[]{1}},head with {id=target.Turn}})
        {
            try { Parse(bad,tail); throw new Exception("accepted invalid head"); }
            catch(InvalidDataException) {check(true,"invalid wake candidate refused");}
        }
        var report=tail with {id=Guid.NewGuid(),startedAt=started-50,completedAt=started-45};
        var detail=report with {id=Guid.NewGuid(),startedAt=started-30,completedAt=started-20};
        var reference=ConversationCheckpoint.Reference(target);
        DesktopHead Resolve(params object[] history)=>ConversationCheckpoint.Resolve(target.Thread,
            JsonSerializer.SerializeToElement(new {data=history}),now,reference,r=>r==target);
        var resumed=Resolve(head,detail,report,tail);
        check(resumed.Intervening==2 && resumed.Previous==target && resumed.Outcome==seen.Outcome,
            "two replies retain the original quota handoff");
        check(resumed==Resolve(head,detail,report,tail),"stable history");
        check(resumed!=Resolve(head,detail with {id=Guid.NewGuid()},report,tail),"history replacement changes proof");
        check(ConversationCheckpoint.FindCompletion(target,JsonSerializer.SerializeToElement(
            new {data=new[]{detail,report,tail}}),now)==seen.Outcome,"quick reply before second stop observation");
        void Reject(Action act,string label)
        {
            try {act();throw new Exception("accepted "+label);}
            catch(InvalidDataException){check(true,label);}
        }
        foreach(string state in new[]{"failed","interrupted","inProgress","unknown"})
            Reject(()=>Resolve(head,report with {status=state},tail),"reject intervening "+state);
        Reject(()=>Resolve(head,report,report,tail),"duplicate discussion");
        Reject(()=>Resolve(head,report,detail,tail),"out of order");
        Reject(()=>Resolve(head,report with {itemsView="full"},tail),"no chat content");
        Reject(()=>Resolve(head,detail,report),"anchor missing");
        Reject(()=>ConversationCheckpoint.Resolve(target.Thread,
            JsonSerializer.SerializeToElement(new {data=new object[]{head,report,tail}}),now,reference,_=>true),
            "newer registration supersedes earlier authorization");
        foreach(var scenario in new[]{"confirmed","legacy","history-changed","no-review","revoked"})
        {
            var tmp=Directory.CreateTempSubdirectory("discussion-");
            try
            {
                var pass=new DesktopPass(tmp.FullName,target);
                pass.Prepare(settings,high,register,scenario!="legacy");
                if(!pass.Receipt(settings,low,at)) throw new Exception("no receipt");
                pass.Record(Result.Completed);
                if(scenario=="revoked") DesktopPass.CancelAll(tmp.FullName);
                var latest=scenario=="history-changed"?Resolve(head,report,tail):resumed;
                var result=pass.Claim(settings,resumed,latest,a,b,scenario!="no-review",now);
                check((result==ResumeDecision.Claimed)==(scenario=="confirmed"),"conversation claim "+scenario);
                if(result==ResumeDecision.Claimed)
                    check(pass.Claim(settings,resumed,resumed,a,b,true,now)==ResumeDecision.AlreadyUsed,
                        "no second continuation after discussion");
            }
            finally {tmp.Delete(true);}
        }
        foreach(string test in new[]{"ready","no-request","wrong-account","late-start","no-proof","cancel","changed",
            "same-thread-new-turn","manual","wrong-status","other-thread","before-reset","too-old","no-handoff",
            "settings","no-usage","invalid-proof","no-consent"})
        {
            var root=Directory.CreateTempSubdirectory("desktop-claim-");
            try
            {
                DesktopPass Load()=>new(root.FullName,target);
                var grant=Load();
                if(test!="no-consent") grant.Prepare(settings,high,register);
                var data=test switch {
                    "wrong-account"=>low with {AccountStamp=session},
                    "late-start"=>low with {Sampled=register.AddSeconds(-1)},
                    "no-usage"=>low with {OrdinaryAllowed=false},
                    "no-request"=>View(at,16,reset),
                    _=>low
                };
                var receipt=grant.Receipt(settings,data,at);
                if(test=="ready") check(receipt,"bound receipt saved");
                if(test!="no-proof") grant.Record(test=="manual"?Result.Interrupted:Result.Completed);
                if(test=="cancel") check(DesktopPass.CancelAll(root.FullName)==1 &&
                    DesktopPass.CancelAll(root.FullName)==0,"cancel all is idempotent");
                if(test=="invalid-proof")
                    File.WriteAllBytes(Path.Combine(root.FullName,"once",target.Key,"verified"),[]);
                var current=test switch {
                    "same-thread-new-turn"=>seen with {Previous=wake},
                    "wrong-status"=>seen with {Outcome=new(Phase.Interrupted,tail.completedAt,1000)},
                    "other-thread"=>seen with {Candidate=new TurnRef(Guid.NewGuid(),Guid.NewGuid())},
                    "before-reset"=>seen with {Started=reset.ToUnixTimeSeconds()-1},
                    _=>seen
                };
                var other=test=="changed"?seen with {Started=started+2}:current;
                var active=test=="settings"?settings with {Five=18}:settings;
                ResumeDecision Attempt()=>Load().Claim(active,current,other,a,b,test!="no-handoff",
                    test=="too-old"?reset.AddHours(1):now);
                try
                {
                    check((Attempt()==ResumeDecision.Claimed)==(test=="ready"),"desktop "+test);
                    if(test=="ready") check(Attempt()==ResumeDecision.AlreadyUsed,"same grant cannot be replayed");
                }
                catch(InvalidDataException) when(test=="settings"){check(true,"settings changed");}
                var text=string.Join("",Directory.EnumerateFiles(root.FullName,"*",SearchOption.AllDirectories)
                    .Select(File.ReadAllText));
                if(text.Contains(target.Turn.ToString()) || text.Contains(target.Thread.ToString()))
                    throw new Exception("raw identity persisted");
            }
            finally {root.Delete(true);}
        }
    }
}
