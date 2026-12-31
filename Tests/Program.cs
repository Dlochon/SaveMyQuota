using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Reserve;

if(args is ["install-check",var signedCli])
{
    var resolvedCli=Installation.VerifiedPath(signedCli);
    if(resolvedCli.Length==0)throw new Exception("signature not verified");
    var temp=Directory.CreateTempSubdirectory("smq-path-").FullName;
    try
    {
        var local=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if(Installation.Resolve(local).Length==0)throw new Exception("automatic discovery failed");
        var fake=Path.Combine(temp,"codex.exe");
        File.WriteAllText(fake,"not a binary");
        if(Installation.Trusted(fake)||Installation.Resolve(temp)!="")throw new Exception("untrusted discovery");
        Installation.Select(temp,signedCli);
        if(Installation.Resolve(temp)!=resolvedCli)throw new Exception("manual selection");
        try{Installation.Select(temp,fake);throw new Exception("unsigned");}catch(InvalidDataException){}
        if(Installation.Resolve(temp)!=resolvedCli)throw new Exception("lost setting");
        File.WriteAllText(Installation.Preference(temp),fake);
        if(Installation.Resolve(temp)!="")throw new Exception("unsigned override");
        Installation.Select(temp,null);
        if(File.Exists(Installation.Preference(temp)))throw new Exception("reset");
        Console.WriteLine("signature, unsigned rejection, selection and reset passed");
    }
    finally{Directory.Delete(temp,true);}
    return;
}
if(args is ["hook"])
{
    string probeHome=Path.GetDirectoryName(Path.GetDirectoryName(Environment.ProcessPath!))!;
    if(!Path.GetFileName(probeHome).StartsWith("tmp-")||!File.Exists(Path.Combine(probeHome,"fixture-only")))return;
    var probeInput=await Console.In.ReadToEndAsync();
    using var parsed=JsonDocument.Parse(probeInput);
    var fields=parsed.RootElement;
    string Tag(string field)=>fields.TryGetProperty(field,out var v)&&v.ValueKind==JsonValueKind.String?
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(v.GetString()!)))[..10]:"-";
    var record=new {session=Tag("session_id"),turn=Tag("turn_id"),agent=Tag("agent_id"),role=Tag("agent_type"),
        keys=fields.EnumerateObject().Select(x=>x.Name).ToArray()};
    File.WriteAllText(Path.Combine(probeHome,Guid.NewGuid()+".probe"),JsonSerializer.Serialize(record));
    await Hook.Run(Hook.PipeName(Environment.ProcessPath!),new MemoryStream(Encoding.UTF8.GetBytes(probeInput)),Console.Out);
    return;
}
if(args is ["batch-fixture",var batchExe])
{
    await AutomaticTests.BatchFixture(batchExe);return;
}
if(args is ["auto-fixture",var pathAuto,var autoId])
{
    await AutomaticTests.Fixture(pathAuto,Guid.Parse(autoId));return;
}
if(args is ["compact-fixture",var compactCli])
{
    await CompactHook.Serve(compactCli);
    return;
}

if (args is ["resume-reading",var readerPath])
{
    try
    {
        var reference=JsonSerializer.Deserialize<TurnRef>(Console.ReadLine()!);
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(25));
        using var reader=new Codex(readerPath,Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
        Console.WriteLine(JsonSerializer.Serialize(await reader.ReadForResume(reference,deadline.Token)));
    }
    catch(Exception) { Environment.ExitCode=2; }
    return;
}

if (args is ["resume",var op,var folder,var payload])
{
    Environment.ExitCode=ResumeBridge.Run(op,folder,payload);
    return;
}

if (args is ["stage-live",var engine])
{
    await Codex.Stages(engine);
    return;
}

if (args is ["review",var reviewCli,var appPath])
{
    using var timeout=new CancellationTokenSource(15000);
    var home=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),".codex");
    using var c=new Codex(reviewCli,Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
    await c.Prepare(appPath,home,timeout.Token);
    Console.WriteLine("Review available; no write");
    return;
}
if(args is ["consent-test",var binary])
{
    var home=Directory.CreateDirectory(Path.GetFullPath("tmp-"+Guid.NewGuid().ToString("N"))).FullName;
    var dummy=Path.Combine(home,"CodexReserve.exe");
    File.WriteAllText(dummy,"not executable");
    var file=Path.Combine(home,"config.toml");
    File.WriteAllText(file,"[hooks.state.other]\nenabled=false\n");
    File.WriteAllText(Path.Combine(home,"hooks.json"),Hook.Configuration(dummy));
    Environment.SetEnvironmentVariable("CODEX_HOME",home);
    using var timeout=new CancellationTokenSource(15000);
    var t=timeout.Token;
    using (var c=new Codex(binary,home))
    {
        var proposed=await c.Prepare(dummy,home,t);
        try {await c.Confirm(proposed with { Hash="wrong" },dummy,home,t); throw new Exception();}
        catch(IOException){}
        if(File.ReadAllText(file).Contains("trusted_hash")) throw new Exception();
        if(await c.Confirm(proposed,dummy,home,t)!=Review.Ready) throw new Exception();
    }
    using(var c=new Codex(binary,home))
        if(await c.ReviewHook(dummy,home,t)!=Review.Ready || !File.ReadAllText(file).Contains("other")) throw new Exception();
    Console.WriteLine("PASS isolated consent, modified hash refused, persisted on restart, other entry preserved");
    Directory.Delete(home,true);
    return;
}

if (args is ["accept-reset",var officialCli])
{
    var grant=Path.GetFullPath("one-reset");
    if(Directory.Exists(grant)) throw new IOException("Existing experiment");
    using var limit=new CancellationTokenSource(TimeSpan.FromMinutes(320));
    using var timer=new System.Threading.Timer(_=>{
        if(File.Exists(Path.Combine(grant,"cancel"))) limit.Cancel();
    },null,1000,1000);
    try { await Codex.RunTrial(officialCli,m=>Console.WriteLine($"{DateTime.Now:HH:mm:ss} {m}"),limit.Token,grant); }
    catch(Exception ex)
    {
        Console.WriteLine(ex.GetType().Name + (ex is IOException ? " " + ex.Message : ""));
        Environment.ExitCode=1;
    }
    return;
}

if (args is ["accept-live",var official])
{
    using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(240));
    try { await Codex.RunTrial(official,Console.WriteLine,limit.Token); }
    catch (Exception ex)
    {
        Console.WriteLine(ex.GetType().Name + (ex is IOException ? " " + ex.Message : ""));
        Environment.ExitCode=1;
    }
    return;
}

var now = DateTimeOffset.UtcNow;
var reset = now.AddHours(1).ToUnixTimeSeconds();
var policy = new Settings(true, 15, 10);
var sample = new Reading(now, new Window[] { new(300, 15, now.AddHours(1)) });
if (args is ["observe-fixture", var cliPath])
{
    // Read-only verifier for the temporary loopback experiment. Inputs are never echoed.
    string cwd = Directory.GetCurrentDirectory();
    if (Environment.GetEnvironmentVariable("CODEX_HOME") != cwd ||
        !Path.GetFileName(cwd).StartsWith("tmp-") || !File.ReadAllText("config.toml").Contains("http://127.0.0.1:"))
        throw new InvalidOperationException("Requires isolated fixture");
    var request = JsonSerializer.Deserialize<TurnRef>(Console.ReadLine()!);
    using var observer = new Codex(cliPath, cwd);
    var verify = new Verification(request,now);
    using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(35));
    while (Console.ReadLine() is {} operation)
    {
        if(operation=="steer-check")
        {
            var checkHead=await observer.Inspect(request,null,true,deadline.Token);
            Console.WriteLine(checkHead.State);
            continue;
        }
        if(operation!="read")break;
        var observed = await observer.Observe(request,deadline.Token);
        Console.WriteLine($"{observed.State}/{verify.Accept(observed, DateTimeOffset.UtcNow)}");
    }
    return;
}
if (args is ["simulate", var raw])
{
    var remaining = int.Parse(raw);
    if (remaining is < 0 or > 100) throw new ArgumentOutOfRangeException();
    var scenario = new Reading(now, new[] { sample.Windows[0] with { Remaining = remaining } });
    if (new Gate().Request("fixture", scenario, policy, now)) Console.WriteLine(Hook.Message);
    return;
}
int passed = 0;
AutomaticTests.Run(Check);
void Check(bool result, string name)
{
    if (!result) throw new Exception(name);
    Console.WriteLine("PASS " + name);
    passed++;
}
object W(int duration, int used) => new { windowDurationMins = duration, usedPercent = used, resetsAt = reset };
Reading Parse(object data) => Reading.Parse(JsonSerializer.SerializeToElement(data), now);
void Reject(object data, string name)
{
    try { Parse(data); }
    catch (Exception e) when (e is KeyNotFoundException or InvalidDataException) { Check(true, name); return; }
    throw new Exception(name);
}
var both = Parse(new { rateLimits = new { primary = W(300, 0) },
    rateLimitsByLimitId = new { codex = new { primary = W(10080, 89), secondary = W(300, 85) } } });
Check(both.Trigger(policy,now)?.Minutes == 300, "15% inclusive, reordered multi-bucket");
Check(both.Trigger(policy with {Five=14},now) == null, "above threshold");
Check(both.Trigger(policy with {Five=0},now) == null, "five disabled");
var week = Parse(new { rateLimits = new { primary = W(10080, 93) } });
Reading Cards(object? summary) => Parse(new { rateLimits = new { primary = W(300, 85) }, rateLimitResetCredits=summary });
Check(Cards(new {availableCount=1}).CardLabel(now)=="重置卡 1 张","single available card");
var expiring=Cards(new {availableCount=2,credits=new[]{
    new{status="redeemed",expiresAt=reset-100},new{status="available",expiresAt=reset+100},
    new{status="available",expiresAt=reset}}});
Check(expiring.CardExpiry?.ToUnixTimeSeconds()==reset,"earliest available expiry in seconds");
Check(expiring.CardLabel(now).Contains("到期"),"show local expiry");
Check(!Cards(new {availableCount=1,credits=new[]{new{status="available",expiresAt=reset-7200}}}).CardLabel(now).Contains("到期"),"ignore expired card");
Check(Cards(new {availableCount=0,credits=new[]{new{status="available",expiresAt=reset}}}).CardLabel(now)=="","zero overrides old detail");
Check(Cards(new {availableCount=3,credits=Array.Empty<int>()}).CardLabel(now)=="重置卡 3 张","ignore detail length");
Check(Cards(new {availableCount=0}).CardLabel(now)=="" && Cards(null).CardLabel(now)=="" && week.CardLabel(now)=="","no placeholder");
Check(Cards(new {availableCount="bad"}).CardLabel(now)=="" && Cards(new {availableCount=-1}).CardLabel(now)=="","invalid count hidden");
Check(Cards(new {availableCount=1}).CardLabel(now.AddSeconds(75))=="","stale cards hidden");
Check(!Hook.Response.Contains("WRAP-") && !Hook.Response.Contains("QATEST-") &&
    JsonDocument.Parse(Hook.Response).RootElement.GetProperty("hookSpecificOutput").GetProperty("additionalContext").GetString()==Hook.Message,
    "normal response contains only the fixed wrap-up instruction");
Check(week.Trigger(policy,now)?.Remaining == 7, "weekly only and skips threshold");
Check(week.Trigger(policy with {Week=0},now) == null, "week disabled");
Check(week.Trigger(new Settings(),now) == null, "disabled by default");
Check(week.Trigger(policy with {Week=101},now) == null, "invalid config");
Check(week.Trigger(policy,now.AddSeconds(75)) == null, "stale");
Check(week.Trigger(policy,now.AddSeconds(-1)) == null, "clock jump");
Check(!new Window(300, 0, now).Reached(policy, now), "reset boundary");
Reject(new { rateLimitsByLimitId = new { other = new { primary=W(300,99) } } }, "unknown bucket");
Reject(new { rateLimits = new { primary=W(600,99) } }, "unknown window");
Reject(new { rateLimits = new { primary=W(300,101) } }, "bad percentage");
Reject(new { rateLimits = new { primary=W(300,90),secondary=W(300,80) } }, "ambiguous");
Reject(new { rateLimits = new { primary=new { usedPercent=100, windowDurationMins=300 } } }, "no reset");
var gate = new Gate();
var good = new Reading(now, new[] {new Window(300,60,now.AddHours(2))});
var demo = new DesktopCheck(good, now);
Check(!demo.Prompt.Contains(demo.Expected),"test prompt never reveals reply code");
var challenge = DesktopCheck.Find(JsonSerializer.SerializeToElement(new {tool_input=new { command=demo.Prompt }}));
Check(Convert.ToHexString(challenge)==demo.Digest, "recognize trial input");
Check(!demo.Claim("wrong",good,now), "unrelated tool not affected");
Check(!demo.Claim(demo.Digest,sample,now), "low quota blocks trial");
Check(!demo.Claim(demo.Digest,good,now.AddSeconds(80)), "stale trial");
Check(!demo.Claim(demo.Digest,good with {Sampled=now.AddMinutes(5)},now.AddMinutes(5)), "trial expires");
Check(Enumerable.Range(0,16).AsParallel().Count(_=>demo.Claim(demo.Digest,good,now))==1, "challenge single use");
var pair = new TurnRef(Guid.NewGuid(), Guid.NewGuid());
var selected = policy with { Target = TurnRef.Fingerprint(pair.Thread) };
Check(!gate.Request("selected",sample,selected,now,TurnRef.Fingerprint(Guid.NewGuid())), "other session ignored");
Check(gate.Request("selected",sample,selected,now,selected.Target), "selected session");
Check(!gate.Request("invalid",sample,selected with {Target = ""},now,""), "invalid selection cannot broaden scope");
Check(TurnRef.Decode(pair.Bytes()) == pair, "id pair");
long start = now.ToUnixTimeSeconds();
Observation Observe(string status, long? end, long? duration, Guid? id = null, string view = "notLoaded") =>
    Observation.Parse(pair, JsonSerializer.SerializeToElement(new {data = new[] { new {
        id = id ?? pair.Turn, status, itemsView = view, items = Array.Empty<int>(),
        startedAt = start - 30, completedAt = end, durationMs = duration
    }}}), now);
Check(Observe("interrupted",null,null) == default, "reject phantom interruption");
Check(Observe("completed",start,null) == default, "missing duration");
Check(Observe("completed",start + 60,100) == default, "future end");
Check(Observe("completed",start,100,null,"full") == default, "refuse full history");
var verified = new Verification(pair,now);
var complete = Observe("completed",start,30000);
Check(verified.Accept(complete, now) == Result.Waiting, "one sample is insufficient");
Check(verified.Accept(complete, now.AddMilliseconds(250)) == Result.Waiting, "must be separated");
Check(verified.Accept(default,now.AddSeconds(3)) == Result.Waiting, "lost evidence resets sampling");
Check(verified.Accept(complete,now.AddSeconds(6)) == Result.Waiting, "recheck after loss");
Check(verified.Accept(complete,now.AddSeconds(9)) == Result.Completed, "matching terminal evidence");
Check(new Verification(pair,now).Accept(Observe("completed",start,20,Guid.NewGuid()),now) == Result.Changed,
    "different turn never confirmed");
Check(new Verification(pair,now).Accept(default,now.AddMinutes(5)) == Result.Unconfirmed,"timeout");
var stale = new Verification(pair,now);
var before = Observe("completed",start-3,27000);
stale.Accept(before,now);
Check(stale.Accept(before,now.AddSeconds(3)) == Result.Waiting,"old end time");
Check(!gate.Request("one",null,policy,now), "no data");
Check(Enumerable.Range(0,64).AsParallel().Count(i=>gate.Request("one",sample,policy,now)) == 1, "concurrent deduplication");
Check(gate.Request("two",sample,policy,now), "independent turn");

var app = Path.GetFullPath("CodexReserve.exe");
var source = Path.GetFullPath("hooks.json");
Review Inspect(string status, bool enabled=true, bool wrong=false, int count=1) =>
    Codex.Inspect(JsonSerializer.SerializeToElement(new {data=new[]{new {errors=Array.Empty<string>(),
        hooks=Enumerable.Repeat(new {eventName="postToolUse",source="user",sourcePath=source,
            command=Hook.Command(app)+(wrong?" invalid":""),enabled,trustStatus=status, @async=false},count)}}}),app,source);
Check(Inspect("trusted")==Review.Ready,"trusted command");
Check(Inspect("untrusted")==Review.Pending,"review needed");
Check(Inspect("modified")==Review.Modified,"changed definition");
Check(Inspect("trusted",false)==Review.Disabled,"disabled despite trust");
Check(Inspect("trusted",wrong:true)==Review.Conflict,"different command");
Check(Inspect("trusted",count:2)==Review.Conflict,"duplicate");
Check(Inspect("unknown")==Review.Unavailable,"unknown status");
Check(Inspect("trusted",count:0)==Review.Missing,"not configured");
var tip=QuotaTip.Format("仅监控",expiring,now);
Check(tip.Contains("重置卡") && tip.Contains("到期") && tip.Length<=127,"tray card and time");
Check(!QuotaTip.Format("仅监控",expiring,now.AddMinutes(2)).Contains("重置"),"no stale tray readings");
Check(!QuotaTip.Format("仅监控",both,now).Contains("卡"),"tray hides absent card");
Check(QuotaTip.Format("仅监控",both,now).Contains("5 小时 15%"),"tray shows quota without opening the window");
ResumeTests.Run(Check);
DesktopTests.Run(Check);
await CoordinatorTests.Run(Check);
if (args is ["policy"]) { Console.WriteLine($"{passed} passed"); return; }
string name = "reserve-test-" + Guid.NewGuid().ToString("N");
using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
var ack = new List<TurnRef>();
var server = Hook.Serve(name, (s,key)=>gate.Request(key,sample,selected,now,s),cts.Token,ack.Add);
var otherTurn = Guid.NewGuid();
string Event(string id) => JsonSerializer.Serialize(new { hook_event_name="PostToolUse", session_id=pair.Thread,
    turn_id=id == "a" ? pair.Turn.ToString() : id == "b" ? otherTurn.ToString() : id, tool_response="PRIVATE" });
async Task<string> Client(string json)
{
    var output = new StringWriter();
    await Hook.Run(name,new MemoryStream(Encoding.UTF8.GetBytes(json)),output,
        e => { if (e is not JsonException and not TimeoutException) Console.Error.WriteLine(e.GetType().Name); });
    return output.ToString().Trim();
}
Check(await Client("bad") == "", "malformed hook ignored");
Check(await Client(Event("")) == "", "missing turn ignored");
if(server.IsFaulted) await server;
var answer = await Client(Event("a"));
Check(answer == Hook.Response && !answer.Contains("PRIVATE"), "pipe round trip, no echo");
Check(await Client(Event("a")) == "", "no duplicate output");
Check(await Client(Event("b")) == Hook.Response, "new turn");
Check(ack.Count==2 && ack[0]==pair && ack[1].Turn==otherTurn, "output receipts correlate to turns");
await cts.CancelAsync();
try { await server; } catch(OperationCanceledException) { }
Check(await Client(Event(Guid.NewGuid().ToString())) == "", "no monitor");

using(var burstStop=new CancellationTokenSource(15000))
{
    // Hold every server instance open. Once a slot is released the listener
    // must accept the next real event without a watchdog restart.
    var burstName=name+"-burst";
    var stream=Hook.Serve(burstName,(_,_)=>true,burstStop.Token);
    var clients=new List<System.IO.Pipes.NamedPipeClientStream>();
    try
    {
        for(int i=0;i<32;i++)
        {
            var held=new System.IO.Pipes.NamedPipeClientStream(".",burstName,System.IO.Pipes.PipeDirection.InOut,
                System.IO.Pipes.PipeOptions.Asynchronous);
            clients.Add(held);
            await held.ConnectAsync(2000,burstStop.Token);
        }
        await Task.Delay(60);
        Check(!stream.IsCompleted,"full pipe capacity keeps listener alive");
        clients[0].Dispose();
        using var answerAfterBurst=new StringWriter();
        await Hook.Run(burstName,new MemoryStream(Encoding.UTF8.GetBytes(Event("a"))),answerAfterBurst);
        Check(answerAfterBurst.ToString().Trim()==Hook.Response,"released slot immediately serves a new task");
    }
    finally
    {
        foreach(var held in clients)held.Dispose();
        burstStop.Cancel();
        try{await stream;}catch(OperationCanceledException){}
    }
}
using(var familyStop=new CancellationTokenSource(10000))
{
    var childId=Guid.NewGuid();
    var childRef=new TurnRef(childId,pair.Turn);
    var accepted=new List<TurnRef>();
    int regular=0;
    var once=new Gate();
    var family=Hook.Serve(name,(_,_)=>false,familyStop.Token,accepted.Add,
        trial:(_,_,_)=>false,reminder:(_,_)=>true,capture:()=>{
            string? scope=null;
            return new HookSnapshot((session,key)=>once.Request(key,sample,selected,now,scope??session),
                (_,_)=>true,_=>regular++,ChildScope:value=>scope=value);
        });
    string Child(string agent)=>JsonSerializer.Serialize(new{hook_event_name="PostToolUse",
        session_id=pair.Thread,turn_id=pair.Turn,agent_id=agent,agent_type="worker"});
    Check(await Client(Child("bad"))==""&&await Client(Child(pair.Thread.ToString()))=="","ambiguous agent never takes parent receipt");
    Check(await Client(Child(childId.ToString()))==Hook.Response && await Client(Child(childId.ToString()))=="",
        "child gets one ordinary reminder and no compact or resume marker");
    var main=await Client(Event("a"));
    Check(main!=Hook.Response&&main.Length>0&&regular==1&&accepted.SequenceEqual(new[]{childRef,pair}),
        "same turn id on two threads preserves parent grant and child receipt");
    familyStop.Cancel();
    try{await family;}catch(OperationCanceledException){}
}
using(var priorityCancel=new CancellationTokenSource(10000))
{
    int receipts=0,grants=0;
    var priority=Hook.Serve(name,(_,_)=>false,priorityCancel.Token,written:_=>receipts++,
        capture:()=>new HookSnapshot((_,_)=>true,(_,_)=>true,_=>grants++,Early:()=>true));
    var reply=JsonDocument.Parse(await Client(Event("a"))).RootElement.GetProperty("hookSpecificOutput").GetProperty("additionalContext").GetString()!;
    Check(reply.Contains("提前停工线")&&!reply.Contains(AutoContinue.Marker)&&receipts==1&&grants==0,
        "priority sends one separate checkpoint without continuation");
    priorityCancel.Cancel();
    try{await priority;}catch(OperationCanceledException){}
}
using(var urgentCancel=new CancellationTokenSource(10000))
{
    int receipts=0,follows=0;
    var urgent=Hook.Serve(name,(_,_)=>false,urgentCancel.Token,
        reminder:(_,_)=>true,reminded:_=>follows++,
        capture:()=>new HookSnapshot((_,_)=>receipts==0,(_,_)=>true,_=>receipts++,()=>true));
    string TextOf(string json)=>JsonDocument.Parse(json).RootElement.GetProperty("hookSpecificOutput").GetProperty("additionalContext").GetString()!;
    var first=TextOf(await Client(Event("a")));
    var follow=TextOf(await Client(Event("a")));
    Check(first.Contains("第二档")&&first.Contains(AutoContinue.Marker)&&follow.Contains(AutoContinue.Marker)&&receipts==1&&follows==1,"second and compact preserve marker without double receipt");
    urgentCancel.Cancel();
    try{await urgent;}catch(OperationCanceledException){}
}
using(var localizedStop=new CancellationTokenSource(10000))
{
    var localeFolder=Directory.CreateTempSubdirectory("smq-lang-");
    try
    {
        Ui.Initialize(localeFolder.FullName,new System.Globalization.CultureInfo("en-US"));
        int completed=0;
        var service=Hook.Serve(name,(_,_)=>false,localizedStop.Token,
            capture:()=>new HookSnapshot((_,_)=>true,(_,_)=>true,_=>completed++,()=>true));
        var reply=JsonDocument.Parse(await Client(Event("a"))).RootElement.GetProperty("hookSpecificOutput").GetProperty("additionalContext").GetString()!;
        Check(reply.Contains("Second quota reminder")&&reply.Contains(AutoContinue.EnglishMarker)&&
            !reply.Contains(AutoContinue.Marker)&&completed==1,"English reminder and exact checkpoint");
        localizedStop.Cancel();
        try{await service;}catch(OperationCanceledException){}
        Ui.Initialize(localeFolder.FullName,new System.Globalization.CultureInfo("zh-CN"));
    }
    finally{localeFolder.Delete();}
}
if (args is ["live", var exe])
{
    using var cli = new Codex(exe,Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
    using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(45));
    var live = await cli.Read(deadline.Token);
    Check(live.Windows.Count > 0 && live.Fresh(DateTimeOffset.UtcNow), "real read");
    Console.WriteLine(live.CardLabel(DateTimeOffset.UtcNow));
    foreach (var w in live.Windows) Console.WriteLine($"minutes={w.Minutes}, remaining={w.Remaining}%, reset present");
}
Console.WriteLine($"{passed} passed");

if (args is ["windows", var directory]) await WindowsSmoke.Run(directory);

