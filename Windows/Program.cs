using Reserve;
using System.Text.Json;
using System.Security.Principal;
using System.Threading.Channels;

internal static class Program
{
    // Keep hook, pipe and resume identities stable even when starting via the public apphost.
    internal static string HookExe => string.Equals(Path.GetFileName(Environment.ProcessPath),"Save My Quota.exe",StringComparison.OrdinalIgnoreCase)
        ? Path.Combine(AppContext.BaseDirectory,"CodexReserve.exe") : Environment.ProcessPath!;
    internal static string Pipe => Hook.PipeName(Program.HookExe);
    internal static string Local => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    internal static string Home => Environment.GetEnvironmentVariable("CODEX_HOME")
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex");
    static readonly Lazy<string> engine=new(()=>Installation.Resolve(Local));
    internal static string Cli=>engine.Value;

    [STAThread]
    static void Main(string[] args)
    {
        if (args is ["hook"] or ["compact"])
        {
            Ui.Initialize();
            string destination=Hook.Destination(Program.HookExe,Home,Path.Combine(Local,"CodexReserve"));
            Hook.Run(destination, Console.OpenStandardInput(), Console.Out,compact:args[0]=="compact").GetAwaiter().GetResult();
            return;
        }
        if (args is ["sample"])
        {
            Console.WriteLine(Hook.Configuration(Program.HookExe));
            return;
        }
        bool waitForDesktop=args is ["--follow"];
        if(args.Length!=0 && !waitForDesktop && args is not ["--tray"])return;
        var name=@"Local\CodexReserve."+WindowsIdentity.GetCurrent().User!.Value;
        using var mutex=new Mutex(true,name,out bool first);
        using var activate=new EventWaitHandle(false,EventResetMode.AutoReset,name+".show");
        bool hidden=args.Length!=0;
        if(!first){if(!hidden)activate.Set();return;}
        using var remove=new EventWaitHandle(false,EventResetMode.AutoReset,Hook.RemovalSignal(HookExe));
        if(waitForDesktop)
        {
            while(!Companion.DesktopOpen())
            {
                int request=WaitHandle.WaitAny([remove,activate],6000);
                if(request==0)return;
                if(request==1){hidden=false;break;}
            }
        }
        Ui.Initialize();
        ApplicationConfiguration.Initialize();
        var form=new MonitorForm(Path.Combine(Local,"CodexReserve"),Pipe,()=>new Codex(Cli,Local));
        if(hidden){form.ShowInTaskbar=false;form.Opacity=0;}
        form.Shown+=(_,_)=>{
            if(hidden){form.Hide();form.ShowInTaskbar=true;form.Opacity=1;}
        };
        using var wake=new System.Windows.Forms.Timer {Interval=500};
        wake.Tick+=(_,_)=>{if(remove.WaitOne(0))form.QuitForRemoval();else if(activate.WaitOne(0))form.Restore();};
        wake.Start();
        Application.Run(form);
    }
}

sealed partial class MonitorForm : Form
{
    readonly string folder;
    readonly string pipe;
    readonly Func<Codex> open;
    string FileName => Path.Combine(folder, "settings.json");
    readonly CancellationTokenSource stop = new();
    readonly Gate gate = new();
    readonly EarlyStops earlyStops=new();
    readonly NotifyIcon tray = new() { Icon = SystemIcons.Shield, Text = "Save My Quota" };
    readonly Label cards = new() { ForeColor = Color.DimGray, TextAlign = ContentAlignment.TopRight };
    readonly System.Windows.Forms.Timer clock = new() { Interval = 1000 };
    readonly CheckBox enabled = new PaperCheck() { Text = Ui.T("额度降到以下比例时，请 Codex 保存进度并停工"), AutoSize = false };
    readonly Label state = new(), recent = new(), feedback = new();
    readonly CheckBox single = new PaperCheck() { Text = Ui.T("仅指定会话"), AutoSize = false };
    readonly TextBox target = new() { PlaceholderText = Ui.T("完整会话 UUID"), Enabled = false };
    readonly Button selectRecent = new();
    readonly Button challengeButton = new();
    volatile DesktopCheck? check;
    string? picked;
    DateTimeOffset? selectedSeen;
    readonly ListBox history = new() { IntegralHeight = false };
    readonly Channel<Verification> checks = Channel.CreateBounded<Verification>(64);
    Task? verifier;
    readonly PercentEdit[] limits = { new(), new() };
    readonly int[] durations = { 300, 10080 };
    volatile Reading? reading;
    volatile Settings policy = new(Week:5);
    volatile bool pipeFailed;
    volatile string status = Ui.T("连接中");
    DateTime? lastHook;
    int requests;
    bool quitting;
    Task? worker;

    public MonitorForm(string settingsFolder, string pipeName, Func<Codex> openClient)
    {
        folder = settingsFolder;
        pipe = pipeName;
        restart=new RestartStore(folder,pipe);
        open = openClient;
        SuspendLayout();
        Font=new Font("Microsoft YaHei UI",10);
        FormBorderStyle=FormBorderStyle.FixedSingle;
        MaximizeBox=false;
        StartPosition=FormStartPosition.CenterScreen;
        Dashboard();
        bool loaded=true;
        try
        {
            if(File.Exists(FileName))
                policy=JsonSerializer.Deserialize<Settings>(File.ReadAllText(FileName)) is {Valid:true} s?s:throw new InvalidDataException();
        }
        catch { loaded=false;feedback.Text = Ui.T("无法加载设置，额度保护已关闭。"); }
        enabled.Checked = policy.Enabled;
        limits[0].Value = policy.Five;
        limits[1].Value = policy.Week;
        single.Checked = policy.Target != null;
        Hint();SaveCaption();
        var menu = new ContextMenuStrip();
        menu.Items.Add(Ui.T("查看额度和设置"), null, (_, _) => Restore());
        compactMenu.Checked=File.Exists(CompactFlag);
        if(compactMenu.Checked) compactReminder=new();
        compactMenu.Click+=(_,_)=>ToggleCompact();
        menu.Items.Add(compactMenu);
        menu.Items.Add(Ui.T("近期任务…"),null,(_,_)=>ShowActivity());
        menu.Items.Add(Ui.T("分级与临时保护…"),null,(_,_)=>ProtectionOptions());
        menu.Items.Add(Ui.T("自动复工设置…"), null, (_,_) => ArrangeResume());
        menu.Items.Add(Ui.T("取消自动复工"), null, (_,_) => CancelResume());
        menu.Items.Add(Ui.T("退出"), null, (_, _) => Quit());
        tray.ContextMenuStrip = menu;
        tray.MouseClick += (_, e) => { if(e.Button==MouseButtons.Left) Restore(); };
        clock.Tick += (_, _) => { RefreshState(); if (!reviewing && !checking && DateTime.UtcNow >= nextCheck && review==Review.Checking) Recheck(); };
        Activated += (_,_) => { if (Visible && DateTime.UtcNow >= nextCheck) Recheck(); };
        Shown += (_, _) =>
        {
            if(loaded)LoadStop();
            else if(!ClearStop())feedback.Text=Ui.T("设置读取失败，请撤销已保存的复工安排。");
            tray.Visible = true;
            Recheck();
            RefreshState();
            clock.Start();
            StartMonitoring();
            Microsoft.Win32.SystemEvents.PowerModeChanged+=Wake;
            System.Net.NetworkInformation.NetworkChange.NetworkAvailabilityChanged+=Network;
            worker = Task.Run(Poll);
        };
        AutoScaleDimensions = new SizeF(96,96);
        AutoScaleMode = AutoScaleMode.Dpi;
        ResumeLayout(true);
        Load+=(_,_)=>Page(page);
        bool queued=false;
        Resize+=(_,_)=>{
            if(queued||!IsHandleCreated||!Visible||WindowState!=FormWindowState.Normal)return;
            queued=true;
            BeginInvoke(new Action(()=>{
                queued=false;
                if(!IsDisposed&&Visible)SizePage();
            }));
        };
        DpiChanged+=(_,_)=>BeginInvoke(new Action(()=>Page(page)));
    }

    internal void Restore() { Show(); WindowState = FormWindowState.Normal; SizePage(); Activate(); }
    internal void QuitForRemoval()
    {
        check=null;
        compactReminder=null;
        stop.Cancel();
        try{CancelAuto();}catch(IOException){ /* The uninstaller retries after exit. */ }
        Quit();
    }
    void Quit() { quitting = true; Close(); }
    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!quitting && e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Hide(); return; }
        Shutdown();
        base.OnFormClosing(e);
    }

    internal void StartMonitoring()
    {
        _ = Task.Run(Listen);
        verifier = Task.Run(Verify);
    }

    string? dualAccount;
    internal void UpdateReading(Reading? data)
    {
        if(data?.AccountStamp is {} account)
        {
            if(data.Windows.Any(w=>w.Minutes==300))dualAccount=account;
            if(data.WeeklyOnly&&account==dualAccount)data=data with{Incomplete=true};
        }
        earlyStops.Observe(data,DateTimeOffset.UtcNow);
        gate.Observe(data,DateTimeOffset.UtcNow);
        reading = data;
    }

    internal string Latest => history.Items.Count > 0 ? (string)history.Items[0]! : "";

    internal void Shutdown()
    {
        lock(dispatch)
        {
            group?.Cancel(Ui.T("程序退出"));
            group=null;
            automatic?.Close(Ui.T("程序退出"));
            automatic=null;
        }
        Microsoft.Win32.SystemEvents.PowerModeChanged-=Wake;
        System.Net.NetworkInformation.NetworkChange.NetworkAvailabilityChanged-=Network;
        stop.Cancel();
        clock.Dispose();
        tray.Dispose();
        try { Task.WhenAll(worker ?? Task.CompletedTask, verifier ?? Task.CompletedTask).Wait(4000); }
        catch (AggregateException) { }
    }

    void Hint()
    {
        target.PlaceholderText = picked != null ? SessionLabel(picked) :
            single.Checked && policy.Target is string saved ? SessionLabel(saved) : Ui.T("从右侧选择，或粘贴会话 ID");
    }

    internal void PickRecent()
    {
        if (lastFingerprint.Length != 64 || !selectRecent.Enabled || lastHook==null || DateTime.Now-lastHook>TimeSpan.FromMinutes(5)) return;
        single.Checked = true;
        target.Clear();
        picked = lastFingerprint;
        Hint();SaveCaption();
        feedback.Text = Ui.T("待选指纹 ") + picked[..10] + Ui.T("。请核实工具调用属于目标会话，再保存。");
    }

    internal bool Save(int? againFive=null,int? againWeek=null)
    {
        if(InvalidLimit)return false;
        if(enabled.Checked && (weeklyView||limits[0].Value==0) && limits[1].Value==0)
        {
            feedback.Text=Ui.T("请至少为一项额度填写大于 0 的比例。");
            return false;
        }
        string? selection = null;
        if (single.Checked)
        {
            if (Guid.TryParseExact(target.Text.Trim(), "D", out var id) && id != Guid.Empty)
                selection = TurnRef.Fingerprint(id);
            else if (target.Text.Length == 0 && (picked ?? policy.Target) is string stored) selection = stored;
            else { feedback.Text = Ui.T("请选择要保护的会话，或粘贴有效的会话 ID。"); return false; }
        }
        if (Visible && enabled.Checked && review!=Review.Ready) { _=Connect(true); return false; }
        var s = new Settings(enabled.Checked, (int)limits[0].Value, (int)limits[1].Value, selection)
            {FiveAgain=againFive??policy.FiveAgain,WeekAgain=againWeek??policy.WeekAgain};
        if(!s.Valid){feedback.Text=Ui.T("第二档需低于第一档。请在设置与记录中调整分级保护。");return false;}
        try
        {
            Directory.CreateDirectory(folder);
            var tmp = FileName + "." + Guid.NewGuid().ToString("N");
            File.WriteAllText(tmp, JsonSerializer.Serialize(s));
            int revoked=s!=policy?DesktopPass.CancelAll(folder):0;
            if(policy!=s)CancelAuto();
            File.Move(tmp, FileName, true);
            if (selection != policy.Target) selectedSeen = null;
            check = null;
            if(policy!=s && compactReminder!=null) compactReminder=new();
            if(policy!=s){protectionBreak=null;earlyStops.Clear();activityVersion++;}
            policy = s;
            picked = null;
            target.Clear();
            Hint();SaveCaption();
            feedback.Text = !s.Enabled?Ui.T("已保存，保护已关闭。"):selection == null ? Ui.T("已开启额度保护 · 所有接入的会话") : Ui.T("已开启额度保护 · ")+SessionLabel(selection);
            if(revoked>0) feedback.Text=Ui.F("已保存。设置改变，撤销了 {0} 份本机许可。请在 Codex 中取消对应的计划检查。",revoked);
        }
        catch { feedback.Text = Ui.T("保存失败，原设置仍然有效。请核对待复工许可。");return false; }
        RefreshState();
        return true;
    }

    internal DesktopCheck Arm()
    {
        if(HasResume)throw new InvalidOperationException(Ui.T("测试前请先取消自动复工。"));
        if (policy.Enabled || enabled.Checked)
            throw new InvalidOperationException(Ui.T("测试前请先关闭额度保护并保存。"));
        if (pipeFailed || reading == null)
            throw new InvalidOperationException(Ui.T("还未获得有效额度或本机通信失败。"));
        check = new DesktopCheck(reading, DateTimeOffset.UtcNow);
        return check;
    }

    void StartCheck()
    {
        if (review!=Review.Ready) { Page(0); _=Connect(); return; }
        if (check is { Used:false } running && running.Expires > DateTimeOffset.UtcNow)
        {
            check = null;
            toolsFeedback.Text = Ui.T("已取消测试。");
            return;
        }
        try
        {
            var test = Arm();
            using var dialog = new Form { Text = Ui.T("一次性桌面验收"), ClientSize = new Size(510,357),
                Font = Font, FormBorderStyle = FormBorderStyle.FixedDialog, StartPosition = FormStartPosition.CenterParent,
                MinimizeBox = false, MaximizeBox = false };
            var note = new Label { Left=20,Top=16,Width=470,Height=120,
                Text=Ui.F("仅匹配下方随机命令，测试线 {0}%，5 分钟内有效一次。\n请确认已审核并信任 Hook。将下方文字发到新的本地 Codex 会话，会消耗少量额度。程序不会代发或改变常规设置。\n\n通过条件为回复末尾有匹配的验收码，且托盘显示目标轮次已完成。",test.Threshold) };
            var prompt = new TextBox { Left=20, Top=141, Width=470, Height=128, Multiline=true, ReadOnly=true,
                ScrollBars=ScrollBars.Vertical, Text=test.Prompt };
            var copy = new Button { Text=Ui.T("复制提示并开始"),Left=302,Top=293,Width=188,Height=43 };
            var cancel = new Button { Text=Ui.T("取消"),Left=20,Top=293,Width=100,Height=43,DialogResult=DialogResult.Cancel };
            copy.Click += (_,_) =>
            {
                try { Clipboard.SetText(test.Prompt); dialog.DialogResult=DialogResult.OK; }
                catch { MessageBox.Show(dialog,Ui.T("剪贴板暂不可用。请重试。")); }
            };
            dialog.Controls.AddRange([note,prompt,copy,cancel]);
            DialogStyle(dialog,copy);
            dialog.AutoScaleDimensions = new SizeF(96,96);
            dialog.AutoScaleMode = AutoScaleMode.Dpi;
            dialog.PerformAutoScale();
            dialog.CancelButton = cancel;
            if (dialog.ShowDialog(this)!=DialogResult.OK) { check=null; return; }
            toolsFeedback.Text = Ui.F("请在 {0:HH:mm:ss} 前发送到新会话。收到验收请求后将显示预期验收码。",test.Expires.LocalDateTime);
        }
        catch (InvalidOperationException e) { toolsFeedback.Text = e.Message; }
    }

    void Configure()
    {
        try
        {
            string home = Program.Home;
            if (!Path.IsPathFullyQualified(home) || !Directory.Exists(home)
                || File.GetAttributes(home).HasFlag(FileAttributes.ReparsePoint)) throw new IOException();
            string path = Path.Combine(home, "hooks.json");
            string config = Hook.Configuration(Program.HookExe);
            if (File.Exists(path))
            {
                MessageBox.Show(this, File.ReadAllText(path) == config
                    ? Ui.T("已配置。请返回主窗口点击「确认连接」并核对授权。")
                    : Ui.T("已有 hooks.json，未改动。请按 README 合并 PostToolUse。"));
                return;
            }
            if (MessageBox.Show(this, Ui.F("将新建 {0}\n适用于此用户目录下所有加载 Hook 的本地会话。Hook 会短暂读取工具数据，向本机发送标识摘要。写出收尾请求后还会传递会话和轮次 ID，用于只读核对状态。退出监控后配置仍在。\n\n要添加的命令\n{1}\n\n下一步将在本窗口核对授权。",path,Hook.Command(Program.HookExe)), Ui.T("配置确认"), MessageBoxButtons.OKCancel) != DialogResult.OK) return;
            using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write))
                file.Write(System.Text.Encoding.UTF8.GetBytes(config));
            feedback.Text = Ui.T("已添加连接，正在检查 Codex 审核状态。");
        }
        catch { feedback.Text = Ui.T("无法安全写入配置。请检查 CODEX_HOME、路径及文件权限。"); }
    }

    readonly SemaphoreSlim refresh=new(0,1);
    void Wake(object? sender,Microsoft.Win32.PowerModeChangedEventArgs e)
    {
        if(e.Mode==Microsoft.Win32.PowerModes.Resume)RefreshSoon();
    }
    void Network(object? sender,System.Net.NetworkInformation.NetworkAvailabilityEventArgs e)
    {
        if(e.IsAvailable)RefreshSoon();
    }
    void RefreshSoon()
    {
        try{refresh.Release();}catch(SemaphoreFullException){}
    }

    async Task Poll()
    {
        Codex? client = null;
        int failures = 0;
        try
        {
            while (!stop.IsCancellationRequested)
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
                timeout.CancelAfter(20000);
                try
                {
                    client ??= open();
                    UpdateReading(await client.Read(timeout.Token));
                    try
                    {
                        var result = await client.ReviewHook(Program.HookExe,Program.Home,timeout.Token);
                        Post(()=> { if (!reviewing && !checking) Display(result); });
                    }
                    catch (Exception) { client.Dispose(); client=null; Post(()=> { if (!reviewing) Display(Review.Unavailable); }); }
                    if(reading is {} sample)await PollAuto(sample);
                    failures = 0;
                }
                catch
                {
                    status = File.Exists(Program.Cli) ? Ui.T("读取失败，请检查登录和网络") : Ui.T("请在设置中选择已签名的 Codex");
                    UpdateReading(null);
                    client?.Dispose();
                    client = null;
                    failures = Math.Min(failures + 1, 4);
                }
                await refresh.WaitAsync(TimeSpan.FromSeconds(failures==0?30:Math.Min(60,10*failures)),stop.Token);
            }
        }
        catch (OperationCanceledException) { }
        finally { client?.Dispose(); }
    }

    HookSnapshot CaptureHook()
    {
        var data=reading;
        var settings=policy;
        var plan=automatic;
        var batch=group;
        bool batchRequest=false;
        var compact=compactReminder;
        var at=DateTimeOffset.UtcNow;
        StopLevel level=StopLevel.None;
        string? parent=null;
        bool early=false;
        return new((session,key)=>
        {
                if(stop.IsCancellationRequested)return false;
                var scope=parent??session;
                var effective=parent==null && plan?.Matches(session,key)==true?plan.Policy:settings;
                bool paused=protectionBreak?.Suppress(key,data,at)==true;
                if(!paused)
                    level=gate.Decide(key,data,effective,at,scope);
                if(!paused && settings==policy)
                {
                    if(level!=StopLevel.None)earlyStops.Remove(key);
                    else if(plan==null||plan.Current.Key!=key&&(!plan.Waiting||TurnRef.Fingerprint(plan.Current.Thread)!=session))
                        early=earlyStops.Take(key,scope,settings,data,at);
                }
                bool ask=early||level!=StopLevel.None;
                Post(() =>
                    {
                        Track(session,key,at,paused?Ui.T("临时暂停"):
                            effective.Target!=null&&effective.Target!=scope?Ui.T("不在保护范围"):
                            !effective.Enabled?Ui.T("仅监控"):data?.Fresh(at)!=true?Ui.T("读数不可用"):
                            data.Incomplete?Ui.T("窗口不完整"):Ui.T("已收到工具调用"),level,parent);
                        lastHook = DateTime.Now;
                        lastFingerprint = scope;
                        observed.Add(scope);
                        if (policy.Target == null || scope == policy.Target) selectedSeen = DateTimeOffset.UtcNow;
                        if (ask)
                        {
                            requests++;
                            Record(session,key,early?Ui.T("提前停工 · 输出未确认"):level==StopLevel.Again?Ui.T("第二档 · 输出未确认"):Ui.T("已触发 · 输出未确认"));
                        }
                        RefreshState();
                    });
                return ask&&!stop.IsCancellationRequested;
        },(session,key)=>{
            batchRequest=!early&&parent==null&&level!=StopLevel.None&&batch!=null&&group==batch&&
                batch.Matches(session,key,data,at);
            return batchRequest||!early&&plan?.Matches(session,key)==true;
        },id=>
        {
            if(early||settings!=policy)return;
            try
            {
                if(batchRequest && batch!=null && data!=null && reading?.AccountStamp==data.AccountStamp)
                {
                    lock(dispatch)
                        if(group==batch && batch.Written(id,data,at))RefreshSoon();
                }
                if(plan!=null && plan==automatic && reading?.AccountStamp==data?.AccountStamp)
                {
                    plan.Written(id,data,at);
                    if(plan.Receipt)RefreshSoon();
                }
                if(compact==compactReminder)compact?.Written(id,plan?.Matches(TurnRef.Fingerprint(id.Thread),id.Key)==true?plan.Policy:settings,data,at);
                if(new DesktopPass(folder,id).Receipt(settings,data,at))
                    Post(()=>Record(TurnRef.Fingerprint(id.Thread),id.Key,Ui.T("已记录收尾，等候复工核验")));
            }
            catch { Post(()=>feedback.Text=Ui.T("复工凭据不可用，本轮仅请求收尾。")); }
        },()=>level==StopLevel.Again,scope=>parent=scope,()=>early);
    }

    async Task Listen()
    {
        while(!stop.IsCancellationRequested)
        try
        {
            await Hook.Serve(pipe, (_,_)=>false, stop.Token, id =>
            {
                bool queued = checks.Writer.TryWrite(new Verification(id, DateTimeOffset.UtcNow));
                Post(() =>
                {
                    Record(TurnRef.Fingerprint(id.Thread), id.Key, queued ? Ui.T("请求已写出 · 待核对") : Ui.T("核对队列已满 · 未确认"));
                    if (tray.Visible) tray.ShowBalloonTip(5000, "Save My Quota", Ui.T("收尾请求已写出，尚未确认轮次结束。"), ToolTipIcon.Info);
                });
            }, (session,key,digest) =>
            {
                var test = check;
                if (test == null || policy.Enabled || !test.Claim(digest,reading,DateTimeOffset.UtcNow)) return false;
                Post(() =>
                {
                    lastHook = DateTime.Now;
                    lastFingerprint = session;
                        observed.Add(session);
                    requests++;
                    Record(session,key,Ui.T("验收触发 · 输出未确认"));
                    RefreshState();
                    toolsFeedback.Text = Ui.F("预期验收码 {0}。请同时核对回复末尾和同轮完成记录。",test.Expected);
                });
                return true;
            }, null, (session,key)=>compactReminder?.Signal(session,key),
            (session,key)=>protectionBreak?.Suppress(key,reading,DateTimeOffset.UtcNow)!=true && compactReminder?.Follow(session,key,automatic is {} active&&active.Matches(session,key)?active.Policy:policy,reading,DateTimeOffset.UtcNow)==true,
            id=>Post(()=>Record(TurnRef.Fingerprint(id.Thread),id.Key,Ui.T("压缩后已补提醒一次"))),
            ready:()=>pipeFailed=false,capture:CaptureHook);
        }
        catch(OperationCanceledException) when(stop.IsCancellationRequested){return;}
        catch
        {
            pipeFailed=true;
            try{await Task.Delay(3000,stop.Token);}catch(OperationCanceledException){return;}
        }
    }

    string lastFingerprint = "";

    void Post(Action action)
    {
        if (stop.IsCancellationRequested || !IsHandleCreated) return;
        try { BeginInvoke(() => { if (!stop.IsCancellationRequested) action(); }); }
        catch (InvalidOperationException) { }
    }

    void Record(string session, string key, string text)
    {
        Track(session,key,DateTimeOffset.UtcNow,text,null);
        if(history.Items.Count==1 && history.Items[0]?.ToString()==Ui.T("  还没有发送过停工请求")) history.Items.Clear();
        history.Items.Insert(0, $"{DateTime.Now:HH:mm:ss}   {session[..10]} / {key[..6]}   {text}");
        if (history.Items.Count > 100) history.Items.RemoveAt(100);
        MeasureHistory();
    }

    async Task Verify()
    {
        var pending = new List<Verification>();
        var cancel = stop.Token;
        while (await checks.Reader.WaitToReadAsync(cancel))
        {
            Codex? observer = null;
            try
            {
                do
                {
                    while (pending.Count < 64 && checks.Reader.TryRead(out var item)) pending.Add(item);
                    foreach (var item in pending.ToArray())
                    {
                        cancel.ThrowIfCancellationRequested();
                        Observation observed = default;
                        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancel);
                        deadline.CancelAfter(5000);
                        try
                        {
                            observer ??= open();
                            observed = await observer.Observe(item.Target, deadline.Token,
                                new DesktopPass(folder,item.Target).TrackOriginal(policy));
                        }
                        catch
                        {
                            observer?.Dispose();
                            observer = null;
                        }
                        var result = item.Accept(observed, DateTimeOffset.UtcNow);
                        if (result == Result.Waiting) continue;
                        pending.Remove(item);
                        try { new DesktopPass(folder,item.Target).Record(result); }
                        catch { Post(()=>feedback.Text=Ui.T("无法记录复工核验结果，请手动继续。")); }
                        var label = result switch
                        {
                            Result.Completed => Ui.T("目标轮次已完成"),
                            Result.Interrupted => Ui.T("记录显示中断 · 原因未知"),
                            Result.Changed => Ui.T("已切换轮次 · 未确认"),
                            Result.Failed => Ui.T("目标轮次失败"),
                            _ => Ui.T("核对超时 · 未确认")
                        };
                        var fingerprint = TurnRef.Fingerprint(item.Target.Thread);
                        Post(() => Record(fingerprint, item.Target.Key, label));
                    }
                    if (pending.Count != 0) await Task.Delay(3000, cancel);
                } while (pending.Count != 0);
            }
            finally { observer?.Dispose(); }
        }
    }

    void RefreshState()
    {
        var now = DateTimeOffset.UtcNow;
        if (check is { Used:false } pending && pending.Expires <= now)
        {
            check = null;
            toolsFeedback.Text = Ui.T("验收超时，未收到有效匹配。检查 Hook 信任、工具支持和额度读数。");
        }
        challengeButton.Text = check is { Used:false } ? Ui.T("取消测试") : Ui.T("测试停工（可选）");
        var data = reading;
        bool fresh = data?.Fresh(now) == true;
        bool onlyWeek=fresh?data!.WeeklyOnly:weeklyView;
        if(weeklyView!=onlyWeek){weeklyView=onlyWeek;ScopeLayout();}
        bool missing = data?.Incomplete==true;
        for (int i = 0; i < durations.Length; i++)
        {
            var w = fresh ? data!.Windows.FirstOrDefault(v => v.Minutes == durations[i] && v.Reset > now) : null;
            if (w == null && !(onlyWeek&&i==0) && policy.Threshold(durations[i]) > 0) missing = true;
            gauges[i].Update(w,policy.Enabled?policy.Threshold(durations[i]):0,now);
        }
        bool matched = selectedSeen is { } seen && now >= seen && now - seen < TimeSpan.FromMinutes(5);
        string mode = pipeFailed ? Ui.T("通信失败") : data == null ? status : !fresh ? Ui.T("额度数据已过期") :
            review!=Review.Ready || !policy.Enabled || policy.Five + policy.Week == 0 ? Ui.T("保护未开启") :
            data.Trigger(policy, now) != null ? lastHook==null?Ui.T("已到停工线，未收到工具调用"):Ui.T("已到停工线，等待工具结束") :
            missing ? Ui.T("部分窗口不可用") : !matched ? Ui.T("已启用，等待工具调用") : Ui.T("保护已开启");
        if(policy.Enabled && review!=Review.Ready && mode==Ui.T("保护未开启"))mode=Ui.T("未连接，保护未生效");
        if(onlyWeek&&policy.Enabled&&policy.Week==0&&fresh&&!pipeFailed)mode=Ui.T("周保护未开启");
        if(automatic is {Exhaust:false,Closed:false} && !policy.Enabled&&fresh&&!pipeFailed&&review==Review.Ready)mode=Ui.T("仅保护已授权任务");
        if(protectionBreak is {} pause)
        {
            if(data!=null&&!pause.Active(data,now)||now>=pause.Until)protectionBreak=null;
            else if(fresh&&!pipeFailed)mode=pause.Key==null?Ui.T("保护暂停至 ")+pause.Until.LocalDateTime.ToString("MM/dd HH:mm"):Ui.T("一轮已豁免 · 其他照常");
        }
        state.ForeColor = InvalidLimit?InvalidInk:Dirty?PendingInk:mode==Ui.T("保护未开启") ? Muted : mode.StartsWith(Ui.T("保护已开")) || mode==Ui.T("已启用，等待工具调用") ? Teal : Ink;
        state.Text = InvalidLimit?Ui.T("未保存   请输入 0 到 100 的整数"):
            Dirty?Ui.T("未保存   ")+(mode==Ui.T("保护已开启")?Ui.T("仍按原停工线保护"):mode):
            mode+(data == null||mode.Length>(Ui.IsEnglish?21:13) ? "" : Ui.F("   更新于 {0:HH:mm:ss}",data.Sampled.LocalDateTime));
        cards.Text = data?.CardLabel(now) ?? "";
        var tip=QuotaTip.Format(mode,data,now);
        if(tray.Text!=tip) tray.Text=tip;

        recent.Text = lastHook==null?Ui.T("尚未收到工具调用。换过安装位置？请重开 Codex。"):
            Ui.F("最近调用  {0:HH:mm:ss}     触发 {1} 次",lastHook,requests);
    }
}

