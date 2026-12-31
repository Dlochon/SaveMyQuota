using Reserve;

static class AutomaticTests
{
    internal static void Run(Action<bool,string> check)
    {
        check(AutoContinue.IsCheckpoint(AutoContinue.EnglishMarker+"\n")&&
            AutoContinue.IsCheckpoint(AutoContinue.Marker)&&!AutoContinue.IsCheckpoint(null)&&
            !AutoContinue.IsCheckpoint(AutoContinue.EnglishMarker+" canceled"),"bilingual exact checkpoint suffix");
        var now=DateTimeOffset.UtcNow;
        var id=new TurnRef(Guid.NewGuid(),Guid.NewGuid());
        var settings=new Settings(true,15,5);
        Reading Q(int left,int reset=5,int week=55)=>new Reading(now,[new(300,left,now.AddHours(reset)),new(10080,week,now.AddDays(4))])
            {AccountStamp=new string('A',64),OrdinaryAllowed=true};
        AutoContinue Plan(bool repeat=true)=>new(id,settings,Q(30),false,repeat,now);
        var done=new AutoHead(id,Phase.Completed,now.ToUnixTimeSeconds(),false,true);
        Reading Weekly(int n)=>Q(50) with{Windows=[new(10080,n,now.AddDays(4))]};
        var prior=System.Text.Json.JsonSerializer.SerializeToElement(new {content=new[]{new{text="start"}}});
        var change=System.Text.Json.JsonSerializer.SerializeToElement(new {content=new[]{new{text="5%"}}});
        string stamp=Codex.InputDigest([prior,change]);
        check(stamp!=Codex.InputDigest([change,prior])&&stamp!=Codex.InputDigest([prior]),"ordered user inputs");
        foreach(bool edit in new[]{false,true})
        {
            var grant=new AutoContinue(id,settings,Q(30),false,false,now,authorizedInputs:stamp);
            grant.Written(id,Q(10),now);
            grant.Step(done with{InputStamp=edit?Codex.InputDigest([prior,change,prior]):stamp},Q(10),now);
            check(grant.Closed==edit&&(grant.VerifiedTerminal!=null)==!edit,
                edit?"new steering cancels continuation":"steering before permission accepted");
        }
        {
            var batch=new ResumeGroup(settings,Q(50),false,now);
            var peer=new TurnRef(Guid.NewGuid(),Guid.NewGuid());
            var natural=new TurnRef(Guid.NewGuid(),Guid.NewGuid());
            var other=new TurnRef(Guid.NewGuid(),Guid.NewGuid());
            var batchLow=Q(13);
            check(!batch.Written(other,Q(30),now)&&!batch.Written(other,batchLow with{Incomplete=true},now)&&
                !batch.Written(other,batchLow with{AccountStamp=new string('C',64)},now),"batch accepts only valid same-account low receipts");
            Parallel.For(0,24,n=>batch.Written(n%2==0?id:peer,batchLow,now));
            check(batch.Count==2&&!batch.Written(new(id.Thread,Guid.NewGuid()),batchLow,now),"batch de-duplicates concurrent receipts and pins each turn");
            batch.Written(natural,batchLow,now);
            var members=batch.Observe(batchLow,now);
            foreach(var p in members)
                p.Step(done with{Id=p.Current,State=p.Current==peer?Phase.Changed:Phase.Completed,
                    Unfinished=p.Current!=natural},batchLow,now);
            var high=Q(100,6);
            var survivor=batch.Observe(high,now).Single();
            check(survivor.Current==id&&!batch.Written(other,batchLow,now),"manual change and natural end excluded; admission closes on recovery");
            var batchLater=now.AddSeconds(5);
            var second=high with{Sampled=batchLater};
            check(survivor.Step(done,high,now)==null&&survivor.Step(done,second,batchLater) is {} msg&&
                survivor.BeginSubmit(msg,second,batchLater),"surviving batch task eligible after stable recovery");
            survivor.Queued();
            survivor.Step(new(new(id.Thread,Guid.NewGuid()),Phase.Running),second,batchLater);
            check(batch.Finished&&batch.Count==0,"single batch closes after acknowledgements");
            var missed=new ResumeGroup(settings,Q(50),false,now);
            missed.Observe(batchLow,now);
            missed.Observe(high,now);
            check(missed.Finished&&!missed.Written(other,batchLow,now),"empty episode cannot spill into future tasks");
            var chain=new ResumeGroup(settings,Q(50),true,now);
            chain.Written(id,batchLow,now);
            var original=chain.Observe(high,now).Single();
            original.Step(done,high,now);
            var follow=original.Step(done,second,batchLater)!;
            check(follow!=null&&original.BeginSubmit(follow,second,batchLater),"continuous group submit");
            original.Queued();
            var resumed=new TurnRef(id.Thread,Guid.NewGuid());
            original.Step(new(resumed,Phase.Running),second,batchLater);
            check(!chain.Finished&&chain.Written(resumed,batchLow with{Sampled=batchLater},batchLater)&&
                !chain.Written(other,batchLow with{Sampled=batchLater},batchLater),"continuous group only follows original chain");
            var selected=new ResumeGroup(settings with{Target=TurnRef.Fingerprint(id.Thread)},Q(50),false,now);
            check(!selected.Written(other,batchLow,now)&&selected.Written(id,batchLow,now),"batch respects protected target");
            var selectedPlan=selected.Observe(batchLow,now).Single();
            selected.Cancel("cancel");
            check(selectedPlan.Closed&&!selected.Written(other,batchLow,now),"withdraw batch before submission");
            var weeklyBatch=new ResumeGroup(settings,Weekly(80),true,now);
            check(weeklyBatch.Written(peer,Weekly(5),now)&&weeklyBatch.Written(id,Weekly(5),now),"weekly group captures two");
            weeklyBatch.Observe(Weekly(90) with{AccountStamp=new string('D',64)},now);
            check(weeklyBatch.Finished&&weeklyBatch.Count==0,"account switch cancels batch");
        }
        var earlyRules=new EarlyStops();
        earlyRules.Set("low",settings,Q(70),300,30,false,now);
        check(!earlyRules.Take("high","a",settings,Q(29),now)&&
            !earlyRules.Take("low","a",settings,Q(31),now),"priority leaves other turns untouched");
        check(Enumerable.Range(0,32).AsParallel().Count(_=>earlyRules.Take("low","a",settings,Q(30),now))==1,
            "early line is consumed only once");
        earlyRules.Set("jump",settings,Q(70),300,30,false,now);
        var safety=new Gate();
        check(!earlyRules.Take("jump","a",settings,Q(14),now)&&safety.Request("jump",Q(14),settings,now)&&
            safety.Request("low",Q(14),settings,now),"global floor always survives early requests");
        earlyRules.Set("taper",settings,Q(70),300,35,true,now);
        var half=now.AddMinutes(150);
        check(earlyRules.Label("taper",half)=="5h 25% ↓"&&
            !earlyRules.Take("taper","a",settings,Q(26) with{Sampled=half},half)&&
            earlyRules.Take("taper","a",settings,Q(25) with{Sampled=half},half),"dynamic early floor tapers linearly");
        earlyRules.Set("weekly",settings,Weekly(30),10080,12,false,now);
        check(!earlyRules.Take("weekly","a",settings,Weekly(11) with{Incomplete=true},now)&&
            earlyRules.Take("weekly","a",settings,Weekly(11),now),"weekly priority ignores partial samples");
        foreach(var changed in new[]{Q(100),Q(12) with{AccountStamp="other"},Weekly(50)})
        {
            earlyRules.Set("cancel",settings,Q(70),300,40,false,now);
            earlyRules.Observe(changed,now);
            check(earlyRules.Label("cancel",now)=="","priority revoked after reset, switch or missing window");
        }
        earlyRules.Set("cancel",settings,Q(70),300,40,false,now);
        earlyRules.Remove("cancel");
        check(!earlyRules.Take("cancel","a",settings,Q(35),now),"manual cancellation");
        earlyRules.Set("fullStart",settings,Q(100),300,30,true,now);
        earlyRules.Observe(Q(75),now);
        earlyRules.Observe(Q(100),now);
        check(earlyRules.Label("fullStart",now)=="","early refill after initial full sample");
        foreach(int bad in new[]{0,15,101})
        {
            bool rejected=false;
            try{earlyRules.Set("invalid",settings,Q(70),300,bad,false,now);}catch(InvalidOperationException){rejected=true;}
            check(rejected,"early stop cannot weaken ordinary threshold "+bad);
        }
        var advanced=settings with{FiveAgain=10,WeekAgain=2};
        var gate=new Gate();
        check(!((advanced with{FiveAgain=15}).Valid)&&!((advanced with{WeekAgain=6}).Valid),"second stage strictly lower");
        check(gate.Decide("a",Q(15),advanced,now)==StopLevel.First&&gate.Decide("a",Q(11),advanced,now)==StopLevel.None&&
            gate.Decide("a",Q(10),advanced,now)==StopLevel.Again&&gate.Decide("a",Q(1),advanced,now)==StopLevel.None,"two stages once");
        check(gate.Decide("b",Q(100,5,1),advanced,now)==StopLevel.Again&&gate.Decide("b",Q(14),advanced,now)==StopLevel.None,"skip straight to highest stage");
        Reading At(Reading q,int seconds)=>q with{Sampled=now.AddSeconds(seconds)};
        void Observe(Reading q,int seconds)=>gate.Observe(At(q,seconds),now.AddSeconds(seconds));
        check(gate.Request("long",Q(10),advanced,now),"long turn initially urgent");
        Observe(Q(99,6),4);Observe(Q(99,6),10);
        check(!gate.Request("long",At(Q(10),11),advanced,now.AddSeconds(11)),"changing horizon alone cannot rearm");
        Observe(Q(100),12);Observe(Q(100) with{Incomplete=true},18);Observe(Q(100),23);
        check(!gate.Request("long",At(Q(10),24),advanced,now.AddSeconds(24)),"interrupted high samples cannot rearm");
        Observe(Q(100),26);Observe(Q(100),32);
        check(!gate.Request("long",At(Q(10),25),advanced,now.AddSeconds(32)),"old hook cannot consume new cycle");
        check(Enumerable.Range(0,32).AsParallel().Count(_=>gate.Request("long",At(Q(14),34),advanced,now.AddSeconds(34)))==1,
            "same long turn rearms exactly once after confirmed full refill");
        check(gate.Decide("long",At(Q(9),35),advanced,now.AddSeconds(35))==StopLevel.Again,"second stage rearms too");
        gate.Request("dual",Q(10,5,1),advanced,now);
        Observe(Q(100,6,1),38);Observe(Q(100,6,1),44);
        check(!gate.Request("dual",At(Q(9,6,1),45),advanced,now.AddSeconds(45)),"one blocked window prevents rearming");
        Observe(Q(100,6,100) with{AccountStamp="other"},46);Observe(Q(100,6,100) with{AccountStamp="other"},52);
        check(!gate.Request("dual",At(Q(9,6,1),53),advanced,now.AddSeconds(53)),"foreign account cannot rearm");
        gate.Request("weekly",Weekly(1),advanced,now);
        Observe(Weekly(100),54);Observe(Weekly(100),60);
        check(gate.Request("weekly",At(Weekly(4),61),advanced,now.AddSeconds(61)),"weekly-only turn rearms");
        gate.Request("natural",Q(9),advanced,now);
        Observe(Q(93,10),18001);Observe(Q(92,10),18010);
        check(gate.Request("natural",At(Q(14,10),18015),advanced,now.AddSeconds(18015)),"natural reset with spending before sample");
        var pause=new ProtectionBreak(Q(20).AccountStamp!,id.Key,now.AddMinutes(5),Q(20));
        check(pause.Suppress(id.Key,Q(12),now)&&!pause.Suppress("other",Q(12),now)&&
            !pause.Suppress(id.Key,Q(12),now.AddMinutes(5))&&!pause.Suppress(id.Key,Q(12) with{AccountStamp="x"},now),"pause scoped and expires");
        check(!(pause with{Key=null}).Suppress("any",Q(100),now),"early refill cancels global pause");
        var drift=Plan();
        drift.Written(id,Q(10),now);
        drift.Step(new(id,Phase.Completed,now.ToUnixTimeSeconds(),false,true),Q(100),now);
        var laterTime=now.AddSeconds(30);
        var fullMoving=Q(100) with{Sampled=laterTime,Windows=[new(300,100,laterTime.AddHours(5)),new(10080,50,now.AddDays(4))]};
        check(drift.Step(new(id,Phase.Completed,now.ToUnixTimeSeconds(),false,true),fullMoving,laterTime)!=null,"moving full horizon after reset");
        var trial=new DesktopCheck(Weekly(60),now);
        check(trial.Claim(trial.Digest,Weekly(59),now),"weekly-only desktop acceptance");
        var weekly=new AutoContinue(id,settings,Weekly(50),false,true,now);
        weekly.Written(id,Weekly(1),now);
        check(weekly.Receipt&&!weekly.Eligible(Weekly(4),now),"weekly-only protection");
        var restored=Weekly(100);
        check(weekly.Step(done,restored,now)==null &&
            weekly.Step(done,restored with{Sampled=now.AddSeconds(4)},now.AddSeconds(4))!=null,"weekly-only early refill");
        var both=Plan();
        both.Written(id,Q(100,5,1),now);
        check(both.Receipt&&!both.Eligible(Q(100,6,1),now)&&both.Eligible(Q(100,6,100),now),"weekly low even with full five");
        both=Plan();both.Written(id,Q(10,5,1),now);
        check(!both.Eligible(Q(100,6,30),now)&&!both.Eligible(Weekly(100),now)&&both.Eligible(Q(100,6,100),now),"both blocked require both restored");
        check(!both.Eligible(Q(100,6,100) with{Incomplete=true},now),"incomplete response blocks resume");
        var plan=Plan();
        var low=Q(12);
        var full=Q(100,6);
        var future=new TurnRef(id.Thread,Guid.NewGuid());
        AutoContinue Idle()=>new(id,settings,Q(45),false,false,now,true);
        var idle=Idle();
        check(idle.Step(done,full,now)==null && idle.Waiting && !idle.Closed,"idle does not restart old work");
        check(!idle.Matches(TurnRef.Fingerprint(Guid.NewGuid()),future.Key)&&
            !idle.Matches(TurnRef.Fingerprint(id.Thread),id.Key),"ignore other sessions and old turn");
        idle.Written(future,low,now);
        idle.Step(done with{Id=future,Started=now.ToUnixTimeSeconds()},full,now);
        check(!idle.Waiting&&idle.Current==future&&idle.Receipt&&!idle.Closed,"early receipt before idle poll");
        idle=Idle();
        idle.Step(new(future,Phase.Changed),full,now);
        check(idle.Closed,"skipped task cancels idle authorization");
        idle=Idle();
        idle.Step(done with{Id=future,Started=now.ToUnixTimeSeconds()},full,now);
        check(idle.Closed,"natural completion consumes idle authorization");
        var blank=AutoAnchor.Parse(id.Thread,System.Text.Json.JsonSerializer.SerializeToElement(new {data=Array.Empty<object>()}),now);
        check(blank.Waiting&&blank.Id.Turn==Guid.Empty,"empty thread waits for first task");
        var running=AutoAnchor.Parse(id.Thread,System.Text.Json.JsonSerializer.SerializeToElement(new {data=new[]{
            new {id=id.Turn,itemsView="notLoaded",items=Array.Empty<object>(),status="interrupted",startedAt=now.ToUnixTimeSeconds(),completedAt=(long?)null,durationMs=(long?)null}}}),now);
        check(!running.Waiting&&running.Id==id,"incomplete interruption is not idle");
        plan.Written(id,low,now);
        check(plan.Step(done,full,now)==null && plan.Step(done,full,now.AddSeconds(5))==null,"same sample cannot resume");
        check(plan.Eligible(Q(100,4),now),"full early refill with earlier next reset");
        var later=full with{Sampled=now.AddSeconds(5)};
        check(plan.Step(done,later,later.Sampled)!=null && plan.Eligible(later,later.Sampled) &&
            plan.Step(done,later,later.Sampled)==null,"early refill, final check and no duplicate");
        foreach(var head in new[]{done with{Unfinished=false},done with{State=Phase.Changed},
            done with{State=Phase.Interrupted},done with{Id=new(Guid.NewGuid(),Guid.NewGuid())}})
        {
            plan=Plan();plan.Written(id,low,now);
            check(plan.Step(head,full,now)==null&&plan.Closed,"no dispatch for "+head.State+" or another session");
        }
        plan=Plan();plan.Written(id,low,now);
        check(!plan.Eligible(Q(40),now)&&!plan.Eligible(Q(100,6,4),now)&&!plan.Eligible(full with{OrdinaryAllowed=false},now),
            "no clock drift, weekly block or disallowed usage");
        plan.Step(done,full with{AccountStamp="wrong"},now);
        check(plan.Closed,"account switch cancels");
        plan=Plan();plan.Written(id,low,now);plan.Close("cancel");
        check(plan.Step(done,full,now)==null&&plan.Step(done,later,later.Sampled)==null,"cancel prevents dispatch");
        plan=new(id,new Settings(false),Q(1),true,false,now);
        var failed=done with{State=Phase.Failed,Limit=true,Unfinished=false};
        plan.Step(failed,full,now);
        var pending=plan.Step(failed,later,later.Sampled)!;
        check(pending!=null&&plan.Sent==null,"explicit usage limit failure");
        plan.PreflightFailed();
        check(plan.Step(failed,later,later.Sampled) is {} retry && plan.BeginSubmit(retry,later,later.Sampled) &&
            !plan.BeginSubmit(retry,later,later.Sampled)&&plan.Sent==null,"retry only before submit");
        plan.Queued();
        plan.Step(new(new(id.Thread,Guid.NewGuid()),Phase.Running),later,later.Sampled);
        check(plan.Closed,"single dispatch ends authorization");
        foreach(var hazard in new[]{"cancel","expired","account","low","missing"})
        {
            var preparing=Plan();
            preparing.Written(id,low,now);
            preparing.Step(done,full,now);
            var text=preparing.Step(done,later,later.Sampled)!;
            if(hazard=="cancel")preparing.Close("已撤销");
            var final=hazard switch{
                "account"=>later with{AccountStamp="other"},
                "low"=>At(Q(10,6),5),
                "missing"=>later with{Incomplete=true},
                _=>later};
            check(!preparing.BeginSubmit(text,final,later.Sampled.AddSeconds(hazard=="expired"?75:0)) &&
                preparing.Closed&&!preparing.Submitting&&preparing.Sent==null,"last moment stop before queue: "+hazard);
        }
        AutoContinue Queued()
        {
            var pendingPlan=Plan();
            pendingPlan.Written(id,low,now);
            pendingPlan.Step(done,full,now);
            var text=pendingPlan.Step(done,later,later.Sampled)!;
            if(!pendingPlan.BeginSubmit(text,later,later.Sampled))throw new Exception();
            pendingPlan.Queued();
            return pendingPlan;
        }
        var delayed=Queued();
        var after=At(full,126);
        check(delayed.Step(done,after,after.Sampled)==null && delayed.Status.Contains("2 分钟") &&
            !delayed.Closed && !delayed.BeginSubmit(delayed.Sent!,after,after.Sampled),"slow queue no duplicate");
        delayed.Step(new(future,Phase.Running),after,after.Sampled);
        check(delayed.Current==future&&!delayed.Closed&&delayed.Sent==null,"late acknowledgement resumes continuous plan");
        foreach(var observed in new[]{after,after with{AccountStamp="other"}})
        {
            var queued=Queued();
            queued.Step(done with{State=observed==after?Phase.Changed:Phase.Completed},observed,after.Sampled);
            check(queued.Closed && queued.Status.Contains("无法撤回"),"change after enqueue blocks followup without promising recall");
        }
        var revoked=Queued();revoked.Close("已撤销");
        check(revoked.Step(new(future,Phase.Running),after,after.Sampled)==null&&revoked.Current==id,"late delivery cannot revive cancelled plan");
        plan=Plan();
        for(int n=0;n<6;n++)
        {
            plan.Written(id,Q(13),now);
            var stop=new AutoHead(id,Phase.Completed,now.ToUnixTimeSeconds(),false,true);
            now=now.AddHours(5);
            plan.Step(stop,Q(96),now);
            now=now.AddSeconds(5);
            var ready=Q(95) with{Windows=[new(300,95,now.AddHours(5).AddSeconds(-5)),new(10080,55,now.AddDays(4))]};
            check(plan.Step(stop,ready,now) is {} prepared && plan.BeginSubmit(prepared,ready,now),"continuous cycle "+n);
            plan.Queued();
            id=new(id.Thread,Guid.NewGuid());
            plan.Step(new(id,Phase.Running),Q(94),now);
        }
    }

    internal static async Task BatchFixture(string exe)
    {
        if(Environment.GetEnvironmentVariable("CODEX_HOME")!=Environment.CurrentDirectory||
            !File.Exists("fixture-only"))throw new IOException();
        using var timeout=new CancellationTokenSource(85000);
        var token=timeout.Token;
        using var client=new Codex(exe,Environment.CurrentDirectory);
        var origin=DateTimeOffset.UtcNow.AddMinutes(-2);
        Reading Sample(int percent,DateTimeOffset at)=>new Reading(at,
            [new(300,percent,origin.AddHours(percent==100?6:1)),new(10080,70,origin.AddDays(4))])
            {AccountStamp=new string('A',64),OrdinaryAllowed=true};
        var batch=new ResumeGroup(new(true,15,5),Sample(50,origin),false,origin);
        for(int i=0;i<2;i++)
        {
            var id=new TurnRef(Guid.Parse(Console.ReadLine()!),Guid.Parse(Console.ReadLine()!));
            var now=DateTimeOffset.UtcNow;
            if(!batch.Written(id,Sample(14,now),now))throw new Exception("receipt missing");
        }
        var first=DateTimeOffset.UtcNow;
        var members=batch.Observe(Sample(100,first),first);
        if(members.Length!=2)throw new Exception("missing task");
        foreach(var p in members)
        {
            var h=await client.Inspect(p.Current,null,true,token);
            if(!h.Unfinished||h.State!=Phase.Completed||p.Step(h,Sample(100,first),first)!=null)
                throw new Exception("unsafe batch start");
        }
        await Task.Delay(3100,token);
        foreach(var p in members)
        {
            var h=await client.Inspect(p.Current,null,true,token);
            var now=DateTimeOffset.UtcNow;
            var q=Sample(100,now);
            var prompt=p.Step(h,q,now)??throw new Exception(p.Status);
            if(!p.BeginSubmit(prompt,q,now)||p.BeginSubmit(prompt,q,now))throw new Exception("duplicate");
            await Codex.Enqueue(exe,p.Current.Thread,prompt,token);
            p.Queued();
        }
        foreach(var p in members)
        {
            AutoHead next;
            do
            {
                await Task.Delay(350,token);
                next=await client.Inspect(p.Current,p.Sent,false,token);
                if(next.State==Phase.Changed)throw new Exception("wrong task");
            }while(next.Id==p.Current||next.State!=Phase.Completed);
            p.Step(next,Sample(100,DateTimeOffset.UtcNow),DateTimeOffset.UtcNow);
        }
        if(!batch.Finished)throw new Exception("group still active");
    }

    internal static async Task Fixture(string exe,Guid thread)
    {
        if(Environment.GetEnvironmentVariable("CODEX_HOME")!=Environment.CurrentDirectory ||
            !File.Exists("fixture-only"))throw new IOException();
        using var token=new CancellationTokenSource(110000);
        using var client=new Codex(exe,Environment.CurrentDirectory);
        var id=new TurnRef(thread,Guid.Parse(Console.ReadLine()!));
        var t=DateTimeOffset.UtcNow.AddSeconds(-1);
        Reading Q(int left,int reset,DateTimeOffset at)=>new Reading(at,[new(300,left,t.AddHours(reset)),new(10080,70,t.AddDays(4))])
            {AccountStamp=new string('B',64),OrdinaryAllowed=true};
        var anchor=await client.Anchor(thread,token.Token);
        if(!anchor.Waiting||anchor.Id!=id)throw new Exception("idle anchor");
        var plan=new AutoContinue(id,new Settings(true,Target:TurnRef.Fingerprint(thread)),Q(60,1,t),false,true,t,true);
        var old=await client.Inspect(id,null,false,token.Token,true);
        plan.Step(old,Q(60,1,t),t);
        if(!plan.Waiting||plan.Closed)throw new Exception("old task");
        await Codex.Enqueue(exe,thread,"TEST_SIMULATED_NEXT_TASK",token.Token);
        AutoHead first;
        do
        {
            await Task.Delay(350,token.Token);
            first=await client.Inspect(id,null,false,token.Token,true);
            if(first.State==Phase.Changed)throw new Exception("unexpected task");
        }while(first.Id==id||first.State!=Phase.Completed);
        id=first.Id;
        plan.Written(id,Q(12,1,t),t);
        plan.Step(first,Q(12,1,t),t);
        if(plan.Current!=id||plan.Closed||plan.Waiting)throw new Exception("next task");
        Console.WriteLine("idle -> new task confirmed");
        for(int cycle=0;cycle<3;cycle++)
        {
            var stopped=await client.Inspect(id,null,true,token.Token);
            if(!stopped.Unfinished || stopped.State!=Phase.Completed)throw new Exception("no checkpoint");
            var at=DateTimeOffset.UtcNow;
            plan.Written(id,Q(12,cycle+1,at),at);
            if(cycle!=0)
            {
                plan.Step(stopped,Q(12,cycle+1,at),at);
                var checkpoint=plan.Checkpoint()??throw new Exception("missing restart checkpoint");
                plan=AutoContinue.RestoreStop(checkpoint,new Settings(true),at);
                if(plan.VerifiedTerminal!=null)throw new Exception("stale terminal");
                stopped=await client.Inspect(id,null,true,token.Token);
                Console.WriteLine("restored verified stop for cycle "+cycle);
            }
            if(plan.Step(stopped,Q(100,cycle+2,at),at)!=null)throw new Exception();
            await Task.Delay(3100);
            at=DateTimeOffset.UtcNow;
            var live=Q(100,cycle+2,at);
            var cached=await client.Inspect(id,null,true,token.Token,verified:plan.VerifiedTerminal);
            if(cached!=stopped || !ReferenceEquals(plan.VerifiedTerminal,cached))throw new Exception("terminal verdict not reused");
            var prompt=plan.Step(cached,live,at)??throw new Exception(plan.Status);
            var checkedAgain=await client.Inspect(id,null,true,token.Token,authorizedInputs:plan.AuthorizedInputs);
            if((await client.Inspect(id,null,true,token.Token,authorizedInputs:new string('C',64))).State!=Phase.Changed)
                throw new Exception("wrong authorization stamp accepted");
            if(checkedAgain!=stopped || ReferenceEquals(checkedAgain,cached))throw new Exception("fresh checkpoint required");
            if(!plan.Eligible(live,at))throw new Exception();
            if(!plan.BeginSubmit(prompt,live,at))throw new Exception();
            await Codex.Enqueue(exe,thread,prompt,token.Token);
            plan.Queued();
            AutoHead next;
            do
            {
                await Task.Delay(250,token.Token);
                next=await client.Inspect(id,prompt,false,token.Token);
                if(next.State==Phase.Changed)throw new Exception("unrelated turn");
            }while(next.Id==id||next.State!=Phase.Completed);
            plan.Step(next with{State=Phase.Running},live,DateTimeOffset.UtcNow);
            id=next.Id;
            if(plan.Current!=id || plan.Closed)throw new Exception();
            Console.WriteLine("confirmed "+cycle);
        }
    }
}
