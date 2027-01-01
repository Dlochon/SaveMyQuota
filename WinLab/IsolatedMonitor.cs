using Reserve;
using System.Text.Json;
using System.Diagnostics;

// Off-screen Windows integration runner, never included in the release folder.
// The Python harness provides a new home, a copied hook executable and synthetic turn IDs.
static class IsolatedMonitor
{
    static void TestRemoval(string archive)
    {
        foreach(bool extra in new[]{false,true})
        {
            var temp=Directory.CreateTempSubdirectory("SMQ 卸载 [test] ");
            try
            {
                System.IO.Compression.ZipFile.ExtractToDirectory(archive,temp.FullName);
                var root=Path.Combine(temp.FullName,"Save My Quota");
                var dir=Path.Combine(root,"Resources");
                var entry=Path.Combine(root,"Save My Quota.exe");
                var doc=Path.Combine(dir,"README.md");
                var personal=Path.Combine(root,"personal.txt");
                if(extra){File.WriteAllText(personal,"user");File.WriteAllText(doc,"changed");}
                var files=Remnants.Verified(dir,true);
                Cleanup.Remove(dir,temp.FullName,()=>null,()=>throw new Exception("startup"),entry);
                File.Delete(entry);
                File.Delete(Path.Combine(dir,"Update","Entry.exe"));
                using var child=Process.Start(new ProcessStartInfo(Environment.ProcessPath!,"finish-wait"){UseShellExecute=false,CreateNoWindow=true})!;
                using var helper=Cleanup.Finish(dir,true,files,child.Id,"","");
                if(!helper.WaitForExit(20000)||helper.ExitCode!=0)throw new Exception("cleanup helper");
                if(!extra&&Directory.Exists(root))throw new Exception("leftovers: "+string.Join(", ",Directory.GetFiles(root,"*",SearchOption.AllDirectories)));
                if(extra&&(File.ReadAllText(doc)!="changed"||File.ReadAllText(personal)!="user"||Directory.GetFiles(root,"*",SearchOption.AllDirectories).Length!=2))
                    throw new Exception("modified or unknown files");
            }
            finally{temp.Delete(true);}
        }
        Console.WriteLine("PASS uninstall removes installation directory, preserves modified and unrelated files");
    }
    [STAThread]
    static void Main(string[] args)
    {
        if(args is ["finish-wait"]){Thread.Sleep(900);return;}
        if(args is ["remove-package",var portable])
        {
            TestRemoval(portable);
            return;
        }
        if(args is ["update",var archive])
        {
            UpdateTests.Run(archive).GetAwaiter().GetResult();
            return;
        }
        if(args is ["restart"])
        {
            RestartTests.Run();
            return;
        }
        if(args is ["restart-child",var dirName])
        {
            RestartTests.Child(dirName);
            return;
        }
        if(args is ["languages"])
        {
            ApplicationConfiguration.Initialize();
            foreach(var culture in new[]{"zh-CN","zh-TW","en-US","fr-FR"})
            {
                string dir=Path.GetFullPath(".lab/lang-"+culture);
                Directory.CreateDirectory(dir);
                var system=new System.Globalization.CultureInfo(culture);
                Ui.Save("auto",dir);
                Ui.Initialize(dir,system);
                if(Ui.IsEnglish==culture.StartsWith("zh"))throw new Exception("OS locale");
                Ui.Save("zh",dir);
                Ui.Initialize(dir,system);
                if(Ui.IsEnglish)throw new Exception("Chinese override");
                Ui.Save("en",dir);
                Ui.Initialize(dir,system);
                if(!Ui.IsEnglish||Ui.T("额度保护")!="Protect")throw new Exception("English override");
                File.WriteAllText(Path.Combine(dir,"language.txt"),"invalid");
                Ui.Initialize(dir,system);
                if(Ui.Preference!="auto")throw new Exception("invalid fallback");
                if(culture!="en-US"&&culture!="zh-CN")continue;
                using var hidden=new MonitorForm(dir,"unused",()=>throw new InvalidOperationException());
                hidden.HiddenDialogs(dir);
                hidden.LanguageShots(dir);
            }
            Console.WriteLine("system locales, overrides, language fallback, both dashboards and dialogs passed");
            return;
        }
        if(args is ["hidden-dialogs"])
        {
            ApplicationConfiguration.Initialize();
            string dir=Path.GetFullPath(".lab/layout-06");
            Directory.CreateDirectory(dir);
            using var hidden=new MonitorForm(dir,"unused",()=>throw new InvalidOperationException());
            hidden.HiddenDialogs(dir);
            return;
        }
        if(args is ["quit-child",var ipcToken]&&Guid.TryParseExact(ipcToken,"N",out _))
        {
            ApplicationConfiguration.Initialize();
            var ipcRoot=Path.Combine(Path.GetTempPath(),"SMQ-"+ipcToken);
            var ipcExe=Path.Combine(ipcRoot,"CodexReserve.exe");
            using var ipcMutex=new Mutex(true,ipcToken,out var ipcFirst);
            if(!ipcFirst)throw new Exception("test collision");
            using var ipcSignal=new EventWaitHandle(false,EventResetMode.AutoReset,Hook.RemovalSignal(ipcExe));
            using var ipcReady=EventWaitHandle.OpenExisting(ipcToken+".ready");
            using var ipcForm=new MonitorForm(ipcRoot,Hook.PipeName(ipcExe),()=>throw new Exception("offline")){Opacity=0,ShowInTaskbar=false};
            using var ipcTimer=new System.Windows.Forms.Timer{Interval=100};
            var ipcDeadline=Stopwatch.StartNew();
            ipcTimer.Tick+=(_,_)=>{
                if(ipcDeadline.ElapsedMilliseconds>10000)throw new Exception("timeout");
                if(ipcSignal.WaitOne(0))ipcForm.QuitForRemoval();
            };
            ipcTimer.Start();ipcReady.Set();
            Application.Run(ipcForm);
            return;
        }
        if(args is ["lifecycle"])
        {
            var ipcId=Guid.NewGuid().ToString("N");
            using var ipcReady=new EventWaitHandle(false,EventResetMode.AutoReset,ipcId+".ready");
            using var ipcChild=Process.Start(new ProcessStartInfo(Environment.ProcessPath!,"quit-child "+ipcId){UseShellExecute=false,CreateNoWindow=true})!;
            if(!ipcReady.WaitOne(10000))throw new Exception("ipcChild startup");
            using var ipcGuard=Mutex.OpenExisting(ipcId);
            var pretend=Path.Combine(Path.GetTempPath(),"SMQ-"+ipcId,"CodexReserve.exe");
            if(!Cleanup.Acquire(ipcGuard,pretend)||!ipcChild.WaitForExit(5000)||ipcChild.ExitCode!=0)throw new Exception("quit IPC");
            ipcGuard.ReleaseMutex();
            Console.WriteLine("PASS cross-process removal while monitoring offline");
            var temp=Directory.CreateTempSubdirectory("smq-lifecycle-");
            try{MonitorForm.Lifecycle(temp.FullName);}
            finally{temp.Delete(true);}
            return;
        }
        if(args is ["reconnect"])
        {
            ApplicationConfiguration.Initialize();
            var pipe="smq-restart-"+Guid.NewGuid().ToString("N");
            var tempRoot=Directory.CreateTempSubdirectory("smq-reconnect-").FullName;
            using var probe=new MonitorForm(tempRoot,pipe,()=>throw new Exception("must stay offline"));
            try{probe.ReconnectFixture();}
            finally{probe.Shutdown();Directory.Delete(tempRoot,false);}
            return;
        }
        if(args is ["preview"])
        {
            ApplicationConfiguration.Initialize();
            string dir=Path.GetFullPath(".lab/layout-flow");
            Directory.CreateDirectory(dir);
            using var preview=new MonitorForm(dir,"unused",()=>throw new InvalidOperationException());
            preview.RenderPreview(dir);
            return;
        }
        string home = Environment.CurrentDirectory;
        if (Environment.GetEnvironmentVariable("CODEX_HOME") != home ||
            !Path.GetFileName(home).StartsWith("tmp-") ||
            !File.ReadAllText("config.toml").Contains("http://127.0.0.1:"))
            throw new InvalidOperationException("requires isolated home");
        string exe = Path.Combine(home,"copy","CodexReserve.exe");
        if(args is ["family",var engine])
        {
            Family(engine,home,exe);
            return;
        }
        var target = JsonSerializer.Deserialize<TurnRef>(Console.ReadLine()!);
        string session = TurnRef.Fingerprint(target.Thread);
        File.WriteAllText("settings.json",JsonSerializer.Serialize(new Settings(true,15)));
        var cut=DateTimeOffset.UtcNow.AddSeconds(10);
        var account=new string('D',64);
        var pass=new DesktopPass(home,target);
        var discussion=Environment.GetEnvironmentVariable("SMQ_DISCUSSION")=="1";
        Reading View(DateTimeOffset stamp,int left,DateTimeOffset reset)=>new(stamp,
            [new(300,left,reset),new(10080,51,cut.AddDays(1))]) {AccountStamp=account,OrdinaryAllowed=true};
        ResumeSample Sample(Reading q)=>new(account,target.Key,q,true,session);
        ApplicationConfiguration.Initialize();
        File.WriteAllBytes("compact.enabled",[1]);
        using var form = new MonitorForm(home, Hook.PipeName(exe), () => new Codex(args.Single(),home));
        _ = form.Handle;
        form.StartMonitoring();
        try
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(65));
            while (!deadline.IsCancellationRequested)
            {
                var input = Console.In.ReadLineAsync();
                while (!input.IsCompleted && !deadline.IsCancellationRequested) Pump();
                if (deadline.IsCancellationRequested || input.Result == null) break;
                if (input.Result == "arm")
                {
                    form.Controls.OfType<CheckBox>().Single(x=>x.Name=="protect").Checked=false;
                    form.Save();
                    var stamp=DateTimeOffset.UtcNow;
                    form.UpdateReading(new Reading(stamp,new[] {new Window(300,65,stamp.AddHours(1))}));
                    var check=form.Arm();
                    Console.WriteLine(JsonSerializer.Serialize(new {check.Prompt,check.Expected}));
                    continue;
                }
                if (input.Result == "pick")
                {
                    form.PickRecent();
                    Console.WriteLine("picked");
                    continue;
                }
                if (input.Result == "save")
                {
                    form.Save();
                    var saved = JsonSerializer.Deserialize<Settings>(File.ReadAllText("settings.json"));
                    if (saved != new Settings(true,15,0,session)) throw new Exception("target changed");
                    var at=DateTimeOffset.UtcNow.AddMinutes(-3);
                    pass.Prepare(saved!,Sample(View(at,16,cut)),at,discussion);
                    Console.WriteLine("saved");
                    continue;
                }
                if (input.Result is "waiting" or "completed")
                {
                    var label = input.Result=="waiting" ? "待核对" : "目标轮次已完成";
                    var sw = Stopwatch.StartNew();
                    while (!form.Latest.EndsWith(label) && sw.ElapsedMilliseconds < 8000) Pump();
                    if (!form.Latest.Contains(session[..10] + " / " + target.Key[..6]) ||
                        !form.Latest.EndsWith(label)) throw new Exception("unexpected tray status: " + form.Latest);
                    if (input.Result=="completed" && Environment.GetEnvironmentVariable("QUOTA_LAB_PREVIEW")=="1")
                    {
                        foreach (Control control in form.Controls) _ = control.Handle;
                        using var image = new Bitmap(form.Width,form.Height);
                        form.DrawToBitmap(image,form.Bounds with { X=0, Y=0 });
                        using var canvas = Graphics.FromImage(image);
                        var origin = form.PointToScreen(Point.Empty);
                        foreach (Control control in form.Controls)
                        {
                            using var snapshot = new Bitmap(control.Width,control.Height);
                            control.DrawToBitmap(snapshot,new Rectangle(Point.Empty,control.Size));
                            canvas.DrawImageUnscaled(snapshot,origin.X-form.Left+control.Left,origin.Y-form.Top+control.Top);
                        }
                        image.Save(Path.Combine(Directory.GetParent(home)!.FullName,".lab","preview.png"));
                    }
                    if(input.Result=="completed" && pass.Exists)
                    {
                        if(DateTimeOffset.UtcNow>=cut) throw new Exception("simulated window too short");
                        while(DateTimeOffset.UtcNow<cut.AddSeconds(1)) Pump();
                    }
                    Console.WriteLine("verified");
                    continue;
                }
                if(input.Result=="claim")
                {
                    var result=Task.Run(async () =>
                    {
                        using var observer=new Codex(args.Single(),home);
                        var policy=new Settings(true,15,0,session);
                        Task<DesktopHead> Lookup(CancellationToken token)=>discussion?
                            observer.Checkpoint(home,target.Thread,ConversationCheckpoint.Reference(target),token):
                            observer.Head(target.Thread,token);
                        var current=await Lookup(deadline.Token);
                        if(current.Intervening!=(discussion?2:0)) throw new Exception("unexpected discussion count");
                        if(current.Previous!=target) throw new Exception("unexpected predecessor");
                        Task<ResumeSample> Read(TurnRef pair,CancellationToken t)
                        {
                            if(pair!=target) throw new Exception("wrong sample target");
                            return Task.FromResult(Sample(View(DateTimeOffset.UtcNow,95,cut.AddHours(5))));
                        }
                        Settings? Reload()=>JsonSerializer.Deserialize<Settings>(File.ReadAllText("settings.json"));
                        var decision=await DesktopCheckIn.Verify(home,current,policy,Reload,
                            Lookup,Read,true,deadline.Token);
                        if(decision!=ResumeDecision.Claimed || !new ResumeStore(Path.Combine(home,"once",target.Key)).Closed)
                            throw new Exception("failed to authorize "+decision);
                    });
                    while(!result.IsCompleted) Pump();
                    result.GetAwaiter().GetResult();
                    Console.WriteLine("claimed");
                    continue;
                }
                using var doc = JsonDocument.Parse(input.Result);
                var data = doc.RootElement;
                var now = DateTimeOffset.UtcNow;
                form.UpdateReading(View(now,data.GetProperty("remaining").GetInt32(),cut));
                bool compact=data.GetProperty("event").GetProperty("hook_event_name").GetString()=="PostCompact";
                using var process = Process.Start(new ProcessStartInfo(exe,compact?"compact":"hook")
                {
                    WorkingDirectory = home, UseShellExecute = false, CreateNoWindow = true,
                    RedirectStandardInput = true, RedirectStandardOutput = true
                })!;
                process.StandardInput.WriteLine(data.GetProperty("event").GetRawText());
                process.StandardInput.Close();
                var reply = process.StandardOutput.ReadToEndAsync();
                while (!process.HasExited && !deadline.IsCancellationRequested) Pump();
                if (!process.HasExited || process.ExitCode != 0) throw new Exception("hook failed");
                Pump();
                Console.WriteLine(reply.Result.Trim());
            }
        }
        finally { form.Shutdown(); }
    }

    // Run production routing and verification without showing a window or tray.
    static void Family(string engine,string home,string exe)
    {
        if(!File.Exists("fixture-only")||File.Exists("auth.json")||File.Exists("hooks.json"))
            throw new InvalidOperationException();
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(55));
        var token=deadline.Token;
        File.WriteAllText("hooks.json",Hook.Configuration(exe));
        using(var client=new Codex(engine,home))
        {
            var consent=client.Prepare(exe,home,token).GetAwaiter().GetResult();
            if(client.Confirm(consent,exe,home,token).GetAwaiter().GetResult()!=Review.Ready)throw new IOException();
        }
        Console.WriteLine("fixture ready");
        string? choice=Console.ReadLine();
        string? selected=choice=="all"?null:TurnRef.Fingerprint(Guid.Parse(choice!));
        bool stages=Environment.GetEnvironmentVariable("SMQ_WEEKLY_STAGES")=="1";
        File.WriteAllText("settings.json",JsonSerializer.Serialize(new Settings(true,15,5,selected){WeekAgain=stages?2:0}));
        ApplicationConfiguration.Initialize();
        using var form=new MonitorForm(home,Hook.PipeName(exe),()=>new Codex(engine,home));
        _=form.Handle;
        try
        {
            var now=DateTimeOffset.UtcNow;
            form.UpdateReading(new Reading(now,stages?[new Window(10080,5,now.AddDays(4))]:
                [new Window(300,15,now.AddHours(3)),new Window(10080,78,now.AddDays(4))]));
            form.StartMonitoring();
            Console.WriteLine("armed");
            if(stages)
            {
                var next=Console.In.ReadLineAsync(token);
                while(!next.IsCompleted&&!token.IsCancellationRequested)Pump();
                if(next.Result!="second")throw new IOException();
                form.UpdateReading(new Reading(DateTimeOffset.UtcNow,[new Window(10080,1,now.AddDays(4))]));
                Console.WriteLine("second ready");
            }
            var finish=Console.In.ReadLineAsync(token);
            while(!finish.IsCompleted&&!token.IsCancellationRequested)Pump();
            if(finish.Result!="finish")throw new IOException();
            var expected=JsonSerializer.Deserialize<TurnRef[]>(Console.ReadLine()!)!;
            while(!form.FamilyConfirmed(expected,stages)&&!token.IsCancellationRequested)Pump();
            token.ThrowIfCancellationRequested();
            Console.WriteLine("receipts "+expected.Length);
        }
        finally{form.Shutdown();}
    }

    static void Pump()
    {
        Application.DoEvents();
        Thread.Sleep(12);
    }
}
