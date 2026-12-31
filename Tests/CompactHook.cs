using Reserve;

static class CompactHook
{
    public static async Task Serve(string engine)
    {
        string home=Directory.GetCurrentDirectory();
        if(Environment.GetEnvironmentVariable("CODEX_HOME")!=home || !Path.GetFileName(home).StartsWith("tmp-") ||
            !File.ReadAllText("config.toml").Contains("http://127.0.0.1:") ||
            File.Exists("hooks.json") || File.Exists("auth.json")) throw new InvalidOperationException();
        bool family=File.Exists("fixture-only");
        string hook=Path.Combine(home,"copy","CodexReserve.exe");
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(55));
        var t=timeout.Token;
        bool post=Environment.GetEnvironmentVariable("SMQ_POST_FIXTURE")=="1";
        using(var file=new FileStream("hooks.json",FileMode.CreateNew,FileAccess.Write))
            file.Write(System.Text.Encoding.UTF8.GetBytes(Hook.Configuration(hook)));
        using(var client=new Codex(engine,home))
        {
            var plan=await client.Prepare(hook,home,t);
            if(await client.Confirm(plan,hook,home,t)!=Review.Ready) throw new IOException();
        }
        if(post)
        {
            CompactConfig.Set(home,hook,true);
            using var client=new Codex(engine,home);
            var plan=await client.Prepare(hook,home,t,true);
            if(await client.Confirm(plan,hook,home,t,true)!=Review.Ready ||
                await client.ReviewHook(hook,home,t)!=Review.Ready) throw new IOException();
        }
        int receipts=0,signals=0,followups=0;
        var gate=new Gate();
        var reminder=new CompactReminder();
        string? selected=null;
        var policy=new Settings(true);
        int mainReceipts=0;
        var written=new System.Collections.Concurrent.ConcurrentBag<TurnRef>();
        HookSnapshot Capture()
        {
            string? parent=null;
            return new((session,key)=>{
                var view=Snapshot();
                return gate.Request(key,view,policy with{Target=selected},view.Sampled,parent??session);
            },(_,_)=>false,_=>Interlocked.Increment(ref mainReceipts),ChildScope:value=>parent=value);
        }
        var reset=DateTimeOffset.UtcNow.AddHours(1);
        Reading Snapshot()=>new(DateTimeOffset.UtcNow,[new Window(300,15,reset)])
            { AccountStamp=new string('D',64), OrdinaryAllowed=true };
        var server=Hook.Serve(Hook.PipeName(hook),(session,key)=>{
            var view=Snapshot();
            return gate.Request(key,view,policy,view.Sampled,session);
        },t,id=>{written.Add(id);Interlocked.Increment(ref receipts);},ordinaryReceipt:id=>{
            var view=Snapshot();
            reminder.Written(id,policy,view,view.Sampled);
        },compacted:(session,key)=>{
            if(reminder.Signal(session,key)) Interlocked.Increment(ref signals);
        },reminder:(session,key)=>{
            var view=Snapshot();
            return reminder.Follow(session,key,policy,view,view.Sampled);
        },reminded:_=>Interlocked.Increment(ref followups),capture:family?Capture:null);
        if(server.IsFaulted) await server;
        Console.WriteLine("fixture ready");
        if(family)
        {
            var choice=await Console.In.ReadLineAsync(t);
            if(choice!="all")selected=TurnRef.Fingerprint(Guid.Parse(choice!));
            Console.WriteLine("armed");
        }
        await Console.In.ReadLineAsync(t);
        if(family)
        {
            var expected=System.Text.Json.JsonSerializer.Deserialize<TurnRef[]>(await Console.In.ReadLineAsync(t)??throw new EndOfStreamException())!;
            if(!written.ToHashSet().SetEquals(expected)||written.Count!=expected.Length||mainReceipts!=expected.Length-1)
                throw new IOException("incorrect owner or receipt");
        }
        if(!family && (receipts!=1 || followups!=(post?1:0))) throw new IOException("receipt routing");
        Console.WriteLine("receipts "+(receipts+followups));
        if(post)
        {
            CompactConfig.Set(home,hook,false);
            using var client=new Codex(engine,home);
            if(await client.ReviewHook(hook,home,t)!=Review.Ready ||
                await client.ReviewHook(hook,home,t,true)!=Review.Missing) throw new IOException("disable");
            Console.WriteLine(signals==1?"matched auto":"unexpected count");
        }
        timeout.Cancel();
        try {await server;} catch(OperationCanceledException) {}
    }
}
