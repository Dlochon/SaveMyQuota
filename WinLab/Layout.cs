using Reserve;

// Offscreen layout checks for WinLab only. No real Codex account, tray registration or clipboard.
sealed partial class MonitorForm
{
    protected override void OnShown(EventArgs e) {}
    protected override void OnActivated(EventArgs e) {}
    internal bool FamilyConfirmed(TurnRef[] expected,bool stages)
    {
        if(activity.Count!=3||requests!=expected.Length*(stages?2:1))return false;
        if(!expected.All(id=>activity.TryGetValue(id.Key,out var row)&&row.Session==TurnRef.Fingerprint(id.Thread)
            && row.Level==(stages?StopLevel.Again:StopLevel.First) && row.Status=="目标轮次已完成"))return false;
        return activity[expected[^1].Key].Parent==TurnRef.Fingerprint(expected[0].Thread)&&
            activity.Values.Count(row=>row.Parent!=null)==1 &&
            activity.Values.Count(row=>row.Status=="不在保护范围")==3-expected.Length;
    }
    internal static void Lifecycle(string folder)
    {
        if(Companion.Matches(@"C:\Tools\codex.exe") ||
           !Companion.Matches(@"C:\Program Files\WindowsApps\OpenAI.Codex_1_x64__a\app\ChatGPT.exe")) throw new Exception();
        var dir=Path.Combine(folder,Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var exe=Path.Combine(dir,"CodexReserve.exe");
        var old=Path.Combine(dir,"old","CodexReserve.exe");
        var file=Path.Combine(dir,"hooks.json");
        File.Copy(Path.Combine("dist",Environment.GetEnvironmentVariable("SMQ_BUILD")??"WindowPreview","CodexReserve.exe"),exe);
        File.Copy(Path.Combine("dist",Environment.GetEnvironmentVariable("SMQ_BUILD")??"WindowPreview","CodexReserve.dll"),Path.ChangeExtension(exe,"dll"));
        var startupValue="\""+exe+"\" --follow";
        string Source()=>Hook.Destination(old,dir,dir);
        string origin=Hook.PipeName(old,dir);
        File.WriteAllText(file,Hook.Configuration(exe));
        if(Source()!=origin)throw new Exception("implicit redirection");
        Hook.RememberMove(dir,dir,old,exe);
        if(Source()!=Hook.PipeName(exe,dir))throw new Exception("previous path not routed");
        string foreign=Path.Combine(dir,"elsewhere");
        if(Hook.Destination(old,foreign,dir)!=Hook.PipeName(old,foreign))throw new Exception("foreign profile");
        File.WriteAllText(file,Hook.Configuration(exe)+" ");
        if(Source()!=origin)throw new Exception("custom command routed");
        File.WriteAllText(file,Hook.Configuration(Path.Combine(dir,"another","CodexReserve.exe")));
        if(Source()!=origin)throw new Exception("wrong target routed");
        File.WriteAllText(file,Hook.WithCompact(exe));
        if(Source()!=Hook.PipeName(exe,dir))throw new Exception("compact profile");
        File.Delete(Path.Combine(dir,origin+".moved"));
        Console.WriteLine("previous installation, custom command and profile isolation OK");
        foreach(var config in new[]{Hook.Configuration(exe),Hook.WithCompact(exe)})
        {
            File.WriteAllText(file,config);
            var prior=Disconnect(dir,exe);
            if(File.Exists(file)||File.ReadAllText(prior)!=config)throw new Exception("disconnect lost backup");
            File.Move(prior,file);
        }
        File.WriteAllText(file,Hook.Configuration(old));
        try{Disconnect(dir,exe);throw new Exception("other installation disconnected");}
        catch(InvalidDataException){}
        if(Previous(dir,exe)!=old)throw new Exception("path detection");
        ReplaceConnection(dir,exe,old);
        if(File.ReadAllText(file)!=Hook.Configuration(exe))throw new Exception("migration");
        File.AppendAllText(file," ");
        if(Previous(dir,old)!=null)throw new Exception("custom config");
        try{Disconnect(dir,exe);throw new Exception("custom connection removed");}
        catch(InvalidDataException){}
        if(Cleanup.Detach(File.ReadAllText(file),exe)!=null)throw new Exception("formatted hook");
        var mixed=System.Text.Json.Nodes.JsonNode.Parse(Hook.WithCompact(exe))!;
        mixed["hooks"]!["PostToolUse"]![0]!["hooks"]!.AsArray().Add(new {type="command",command="keep"});
        var kept=Cleanup.Detach(mixed.ToJsonString(),exe)!;
        if(!kept.Contains("keep")||kept.Contains("PostCompact")||kept.Contains("CodexReserve.exe"))throw new Exception("mixed hooks");
        var scope=Hook.PipeName(exe);
        using(var ready=new ManualResetEventSlim())
        using(var guard=new Mutex())
        using(var quit=new EventWaitHandle(false,EventResetMode.AutoReset,Hook.RemovalSignal(exe)))
        {
            var owner=new Thread(()=>{
                guard.WaitOne();
                ready.Set();
                if(!quit.WaitOne(5000))throw new Exception("no shutdown");
                guard.ReleaseMutex();
            });
            owner.Start();ready.Wait();
            if(Cleanup.Acquire(guard,old)||!Cleanup.Acquire(guard,exe))throw new Exception("scoped shutdown");
            guard.ReleaseMutex();owner.Join();
        }
        using(var form=new MonitorForm(dir,scope,()=>throw new Exception("must stay offline")))
        {
            var ticket=Path.Combine(dir,scope+".resume");
            File.WriteAllText(ticket,"test");
            form.Opacity=0;form.ShowInTaskbar=false;form.Show();form.Hide();
            form.QuitForRemoval();
            if(!form.IsDisposed||File.Exists(ticket))throw new Exception("tray shutdown");
        }
        Console.WriteLine("PASS scoped quit, tray exit, ticket removal, mixed hooks");
        foreach(var encoded in new[]{exe.Replace('\\','/'),exe.Replace(@"\",@"\u005C")})
        {
            var custom="{\"hooks\":[{\"command\":\""+encoded+" --hook\"}]}";
            File.WriteAllText(file,custom);
            try {Cleanup.Remove(dir,dir,()=>startupValue,()=>startupValue=null);throw new Exception("custom path missed");}
            catch(InvalidDataException){}
            if(File.ReadAllText(file)!=custom)throw new Exception("modified custom hook");
        }
        if(startupValue==null||!File.Exists(exe))throw new Exception("unexpected uninstall");
        File.WriteAllText(file,Hook.Configuration(exe));
        Cleanup.Remove(dir,dir,()=>startupValue,()=>startupValue=null);
        if(startupValue!=null||File.Exists(exe)||File.Exists(file)||Directory.GetFiles(dir,"*.bak").Length!=2)
            throw new Exception("uninstall");
        File.Copy(Path.Combine("dist",Environment.GetEnvironmentVariable("SMQ_BUILD")??"WindowPreview","CodexReserve.exe"),exe);
        File.Copy(Path.Combine("dist",Environment.GetEnvironmentVariable("SMQ_BUILD")??"WindowPreview","CodexReserve.dll"),Path.ChangeExtension(exe,"dll"));
        File.WriteAllText(file,Hook.Configuration(old));
        Cleanup.Remove(dir,dir,()=>old,()=>throw new Exception("removed another startup command"));
        if(File.ReadAllText(file)!=Hook.Configuration(old))throw new Exception("changed other config");
        File.Delete(file);
        foreach(var backup in Directory.GetFiles(dir,"*.bak"))File.Delete(backup);
        Directory.Delete(dir);
        Console.WriteLine("switch + cleanup OK");
    }
    string? hiddenOutput;
    partial void CheckHiddenDialog(Form dialog,ref bool captured)
    {
        if(hiddenOutput==null)return;
        captured=true;
        bool engine=dialog.Text==Ui.T("Codex 连接");
        if(engine)dialog.Controls.OfType<TextBox>().Single().Text=@"C:\Example\Codex\bin\codex.exe";
        bool resumeOptions=dialog.Text==Ui.T("自动复工设置");
        if(resumeOptions)
        {
            var options=dialog.Controls.OfType<CheckBox>().ToArray();
            if(options.Length!=2||options.Any(x=>x.Checked))throw new Exception("persistence must be opt-in");
            var modes=dialog.Controls.OfType<Panel>().SelectMany(p=>p.Controls.OfType<RadioButton>()).ToArray();
            var keep=options.Single(x=>x.Text.Contains(Ui.IsEnglish?"shutdown":"关机"));
            var choose=dialog.Controls.OfType<Button>().Single(x=>x.Text==Ui.T("选择会话…"));
            if(!modes[0].Checked||choose.Enabled||keep.Enabled)throw new Exception("automatic default");
            modes[1].Checked=true;
            if(!choose.Enabled||!keep.Enabled)throw new Exception("specified task");
            keep.Checked=true;
            modes[0].Checked=true;
            if(keep.Checked||keep.Enabled||choose.Enabled)throw new Exception("stale options");
        }
        bool stages=dialog.Text==Ui.T("分级与临时保护");
        if(!stages && !engine && !resumeOptions && (dialog.Controls.OfType<ComboBox>().Single().SelectedIndex!=0 ||
            dialog.Controls.OfType<NumericUpDown>().Single().Value!=30))throw new Exception("priority defaults");
        _=dialog.Handle;
        dialog.PerformAutoScale();
        dialog.PerformLayout();
        bool Skip(Control c)=>resumeOptions&&(c is RadioButton||c is CheckBox&&c.Text.Contains(Ui.IsEnglish?"shutdown":"关机")||c.Text==Ui.T("选择会话…"));
        foreach(Control child in dialog.Controls)
        {
            if(Skip(child))continue;
            if(!dialog.ClientRectangle.Contains(child.Bounds))throw new Exception($"bounds: {child.GetType().Name} {child.Bounds} client {dialog.ClientSize} dpi {dialog.DeviceDpi}");
            foreach(Control other in dialog.Controls)
                if(!Skip(other)&&other!=child && other.Bounds.IntersectsWith(child.Bounds))throw new Exception("overlap: "+child.GetType().Name+" / "+other.GetType().Name);
        }
        using var shot=new Bitmap(dialog.Width,dialog.Height);
        dialog.DrawToBitmap(shot,new Rectangle(Point.Empty,shot.Size));
        using(var canvas=Graphics.FromImage(shot))
        {
            var origin=dialog.PointToScreen(Point.Empty);
            foreach(Control child in dialog.Controls)
            {
                if(Skip(child))continue;
                _=child.Handle;
                using var tile=new Bitmap(child.Width,child.Height);
                child.DrawToBitmap(tile,new Rectangle(Point.Empty,tile.Size));
                canvas.DrawImageUnscaled(tile,origin.X-dialog.Left+child.Left,origin.Y-dialog.Top+child.Top);
                foreach(var button in child.Controls.OfType<RadioButton>())
                {
                    _=button.Handle;
                    if(!child.ClientRectangle.Contains(button.Bounds))throw new Exception("scope outside panel");
                    using var image=new Bitmap(button.Width,button.Height);
                    button.DrawToBitmap(image,new Rectangle(Point.Empty,image.Size));
                    canvas.DrawImageUnscaled(image,origin.X-dialog.Left+child.Left+button.Left,origin.Y-dialog.Top+child.Top+button.Top);
                }
            }
        }
        shot.Save(Path.Combine(hiddenOutput,stages?"stages.png":engine?"engine.png":resumeOptions?"restart.png":"early.png"));
    }
    internal void HiddenDialogs(string dir)
    {
        hiddenOutput=dir;
        foreach(int tab in new[]{0,1,0})
        {
            Width=202;
            Page(tab);
            if(ClientSize.Width!=Px(this,480)||sections[tab].Any(c=>c.Right>ClientSize.Width))
                throw new Exception("narrow restore bounds");
        }
        Width=202;
        feedback.Text=Ui.T("已保存");
        if(ClientSize.Width!=Px(this,480))throw new Exception("narrow status refresh");
        feedback.Text="";
        Console.WriteLine("202px recovery on both tabs and status refresh passed");
        Display(Review.Ready);
        if(Dirty||save.Enabled||save.Text!=Ui.T("已保存"))throw new Exception("clean form");
        feedback.Text=Ui.T("已开启额度保护 · 所有接入的会话");
        limits[0].Text="17";
        if(limits.Any(n=>n.HasChildren)||limits[0].ForeColor!=PendingInk||limits[1].ForeColor!=Ink||
            limitLines[0].BackColor!=PendingInk||save.BackColor==Paper)
            throw new Exception("immediate edit contrast");
        foreach(string bad in new[]{"","101","1555","1.2","-5","1x"})
        {
            limits[0].Text=bad;
            if(!InvalidLimit||save.Enabled||Save())throw new Exception("invalid percentage accepted");
        }
        limits[0].Value=17;
        if(!Dirty||!save.Enabled||feedback.Text!=""||policy.Five==17)throw new Exception("unsaved");
        limits[0].Value=policy.Five;
        if(save.Enabled||Dirty||save.BackColor!=Paper||limits[0].ForeColor!=Ink)throw new Exception("revert");
        using(var dialog=ProtectionDialog(new Settings(true,5,5),out var five,out var week))
        {
            bool captured=false;
            CheckHiddenDialog(dialog,ref captured);
            if(!captured||!five.Enabled||!week.Enabled||five.Text!="0"||week.Text!="0"||
                five.BorderStyle==BorderStyle.None||week.BorderStyle==BorderStyle.None)
                throw new Exception("second stage controls");
            five.Text="3";week.Text="2";
            if(!ReadStage(five,out int f)||f!=3||!ReadStage(week,out int w)||w!=2)
                throw new Exception("second stage edit");
            var submit=dialog.Controls.OfType<Button>().Single(b=>b.Text==Ui.T("保存第二档"));
            five.Text="6";
            submit.GetType().GetMethod("OnClick",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance)!.Invoke(submit,[EventArgs.Empty]);
            if(dialog.DialogResult!=DialogResult.None||week.Text!="2"||
                !dialog.Controls.OfType<Label>().Any(l=>l.Text.Contains(Ui.IsEnglish?"0 to 4":"0 到 4")))throw new Exception("validation lost edits");
            five.Text="3";
            submit.GetType().GetMethod("OnClick",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance)!.Invoke(submit,[EventArgs.Empty]);
            if(dialog.DialogResult!=DialogResult.OK)throw new Exception("correction not accepted");
            foreach(string invalid in new[]{"","-1","100","1.5","2%"})
            {
                five.Text=invalid;
                if(ReadStage(five,out _))throw new Exception("invalid second stage");
            }
        }
        ConnectionOptions();
        Options();
        Page(1);
        if(sections[1].OfType<LinkLabel>().Count()!=2||sections[1].OfType<LinkLabel>().Any(link=>
            link.Bottom>ClientSize.Height||sections[1].Any(c=>c!=link&&c.Bounds.IntersectsWith(link.Bounds))))
            throw new Exception("contact links");
        if(updateButton.Text!=Ui.T("检查更新")||updateButton.Bottom>ClientSize.Height||
            sections[1].Any(c=>c!=updateButton&&c.Bounds.IntersectsWith(updateButton.Bounds)))
            throw new Exception("update button layout");
        Page(0);
        var now=DateTimeOffset.UtcNow;
        policy=new Settings(true,15,5);
        reading=new Reading(now,[new(300,63,now.AddHours(2)),new(10080,82,now.AddDays(5))]){AccountStamp=new string('A',64)};
        EditEarly(this,new string('C',64),new(new string('B',64),now,StopLevel.None,"",false,null));
        _=Handle;
        enabled.Checked=true;
        limits[1].Value=5;
        limits[0].Text="20";
        if(!state.Text.StartsWith(Ui.IsEnglish?"Unsaved":"未保存")||state.ForeColor!=PendingInk||!save.Enabled||
            limits[1].ForeColor!=Ink||limitLines[0].Height<=limitLines[1].Height)
            throw new Exception("pending cue");
        foreach(var input in limits)
        {
            _=input.Handle;
            using var shot=new Bitmap(input.Width,input.Height);
            input.DrawToBitmap(shot,new Rectangle(Point.Empty,shot.Size));
            if(shot.GetPixel(input.Width-5,input.Height/2).GetBrightness()<.9f)
                throw new Exception("unexpected right edge");
        }
        limits[0].Text="15";
        if(state.Text.StartsWith(Ui.IsEnglish?"Unsaved":"未保存")||Dirty||save.Enabled)throw new Exception("stale pending cue");
        foreach(var field in limits)
        {
            int commits=0;
            field.Commit+=()=>commits++;
            bool Enter(int flags=0)
            {
                var key=Message.Create(field.Handle,0x100,(IntPtr)Keys.Enter,(IntPtr)flags);
                return field.PreProcessMessage(ref key);
            }
            field.Text="12";
            if(!Enter()||!Enter(1<<30)||commits!=1)
                throw new Exception("Enter must submit once");
            field.Text="110";
            if(save.Enabled||field.ForeColor!=InvalidInk||state.ForeColor!=InvalidInk)
                throw new Exception("invalid value warning");
            field.Value=field==limits[0]?15:5;
        }
        Console.WriteLine("Enter and held-key suppression, pending indicator, revert and percentage edge passed");
        reading=reading with{OrdinaryAllowed=true};
        group=new ResumeGroup(policy,reading,false,DateTimeOffset.UtcNow);
        var batch=group;
        UpdateReading(reading with{Windows=[new(300,15,now.AddHours(2)),new(10080,82,now.AddDays(5))]});
        for(int i=0;i<3;i++)
        {
            var id=new TurnRef(Guid.NewGuid(),Guid.NewGuid());
            var snap=CaptureHook();
            if(i==2)snap.ChildScope!(new string('C',64));
            string session=TurnRef.Fingerprint(id.Thread);
            if(!snap.Check(session,id.Key)||snap.Auto(session,id.Key)!=(i<2))
                throw new Exception("group hook scope");
            if(i<2)snap.Receipt(id);
        }
        if(batch.Count!=2||!BusyForUpdate())throw new Exception("missing batch receipt");
        CancelAuto();
        if(HasResume||!batch.Finished)throw new Exception("group cancellation");
        Console.WriteLine("two root hook receipts, child excluded, cancellation and update guard passed");
        Console.WriteLine("no-show connection, dirty state, validation, resume and priority dialog bounds passed");
    }
    internal void LanguageShots(string dir)
    {
        foreach(var tab in new[]{0,1})
        {
            Page(tab);
            using var image=new Bitmap(ClientSize.Width,ClientSize.Height);
            using var g=Graphics.FromImage(image);
            g.Clear(BackColor);
            foreach(Control c in Controls)
            {
                if(sections[1-tab].Contains(c)||c==target||c==targetLine||c==selectRecent||c==feedback)continue;
                if(Ui.IsEnglish&&c.Text.Any(ch=>ch>='一'&&ch<='龥'))throw new Exception("untranslated "+c.Text);
                _=c.Handle;
                using var tile=new Bitmap(c.Width,c.Height);
                c.DrawToBitmap(tile,new Rectangle(Point.Empty,c.Size));
                g.DrawImageUnscaled(tile,c.Left,c.Top);
            }
            image.Save(Path.Combine(dir,tab==0?"overview.png":"settings.png"));
        }
    }
    string? screenshots;
    partial void PreviewDialog(Form dialog)
    {
        if(screenshots is not {} dir)return;
        dialog.StartPosition=FormStartPosition.Manual;
        dialog.Location=new Point(-20000,-20000);
        dialog.Opacity=0;
        dialog.Shown+=(_,_)=>dialog.BeginInvoke(new Action(()=>{
            var list=dialog.Controls.OfType<ListView>().SingleOrDefault();
            if(list!=null && list.Items.Count>0)list.Items[0].Selected=true;
            void Shot(string name)
            {
                using var bmp=new Bitmap(dialog.Width,dialog.Height);
                dialog.DrawToBitmap(bmp,new Rectangle(Point.Empty,bmp.Size));
                bmp.Save(Path.Combine(dir,name+".png"));
            }
            if(dialog.Text=="近期任务")
            {
                if(list!.Items.Count!=3||list.AccessibleName!="近期任务列表")throw new Exception("activity list");
                if(activityWindow!=dialog)throw new Exception("missing dialog guard");
                ShowActivity();
                if(activityWindow!=dialog)throw new Exception("duplicated activity dialog");
                Shot("activity");dialog.DialogResult=DialogResult.Cancel;return;
            }
            if(dialog.Text=="分级与临时保护"||dialog.Controls.OfType<NumericUpDown>().Any())
            {Shot("advanced");dialog.DialogResult=DialogResult.Cancel;return;}
            Shot(list!=null?"sessions":"resume");
            if(list==null)
            {
                dialog.Controls.OfType<Panel>().SelectMany(p=>p.Controls.OfType<RadioButton>()).Last().Checked=true;
                if(!dialog.Controls.OfType<RadioButton>().First().Text.Contains("23%") ||
                    !dialog.Controls.OfType<Button>().Any(b=>b.Text=="选择会话…"))throw new Exception("settings first");
                dialog.Controls.OfType<CheckBox>().Single(c=>c.Text.Contains("连续复工")).Checked=true;
                Shot("continuous");
                dialog.Controls.OfType<RadioButton>().Last().Checked=true;
                Shot("empty");
            }
            dialog.DialogResult=list==null?DialogResult.Cancel:DialogResult.OK;
        }));
    }
    internal void ReconnectFixture()
    {
        using(var blocker=new System.IO.Pipes.NamedPipeServerStream(pipe,System.IO.Pipes.PipeDirection.InOut,1,
            System.IO.Pipes.PipeTransmissionMode.Byte,System.IO.Pipes.PipeOptions.Asynchronous|System.IO.Pipes.PipeOptions.CurrentUserOnly))
        {
            StartMonitoring();
            if(!SpinWait.SpinUntil(()=>pipeFailed,3000))throw new Exception("failure not detected");
        }
        if(!SpinWait.SpinUntil(()=>!pipeFailed,7000))throw new Exception("no recovery");
        using var client=new System.IO.Pipes.NamedPipeClientStream(".",pipe,System.IO.Pipes.PipeDirection.InOut);
        client.Connect(2000);
        client.Write(new byte[97]);
        if(client.ReadByte()!=0)throw new Exception("invalid response");
        Console.WriteLine("listener recovered after occupied pipe");
        policy=new Settings(true,15,5);
        var id=new TurnRef(Guid.NewGuid(),Guid.NewGuid());
        var now=DateTimeOffset.UtcNow;
        Reading Sample(int n)=>new Reading(now,[new(300,n,now.AddHours(2)),new(10080,50,now.AddDays(1))])
            {AccountStamp=new string('A',64),OrdinaryAllowed=true};
        var plan=new AutoContinue(id,policy,Sample(40),false,false,now);
        automatic=plan;
        UpdateReading(Sample(14));
        var decision=CaptureHook();
        if(!decision.Check(TurnRef.Fingerprint(id.Thread),id.Key))throw new Exception("not triggered");
        UpdateReading(Sample(100));
        decision.Receipt(id);
        if(!plan.Receipt)throw new Exception("lost receipt after refresh");
        Console.WriteLine("receipt survived quota refresh");
        var low=new TurnRef(Guid.NewGuid(),Guid.NewGuid());
        var parent=TurnRef.Fingerprint(low.Thread);
        earlyStops.Set(low.Key,policy,Sample(50),300,30,false,now);
        UpdateReading(Sample(26));
        var early=CaptureHook();
        if(!early.Check(parent,low.Key)||early.Early?.Invoke()!=true||early.Auto(parent,low.Key)||
            CaptureHook().Check(parent,low.Key))throw new Exception("early scope");
        UpdateReading(Sample(14));
        var normal=CaptureHook();
        if(!normal.Check(parent,low.Key)||normal.Early?.Invoke()!=false)throw new Exception("global threshold lost");
        Console.WriteLine("priority isolated and ordinary floor retained");
    }
    internal void RenderPreview(string folder)
    {
        StartPosition=FormStartPosition.Manual;
        Location=new Point(-20000,-20000);
        ShowInTaskbar=false;
        Opacity=0;
        Show();
        if(Math.Abs(save.Top-single.Bottom-Px(this,9))>2 || ClientSize.Height-save.Bottom>Px(this,18))
            throw new Exception("first-open layout");
        var stamp=DateTimeOffset.Now;
        var morning=stamp.AddHours(3).AddMinutes(18);
        var week=stamp.AddDays(2).AddHours(7);
        policy=new Settings(true,15,10);
        enabled.Checked=true;
        limits[1].Value=10;
        reading=new Reading(stamp,[new(300,68,morning),new(10080,42,week)],1,stamp.AddDays(1));
        Display(Review.Ready);
        lastHook=DateTime.Now;
        lastFingerprint=new string('A',64);
        selectedSeen=stamp;
        RefreshState();
        void Capture(int tab,string suffix)
        {
            Page(tab);
            Application.DoEvents();
            if(tab==0)
            {
                var animation=System.Diagnostics.Stopwatch.StartNew();
                while(animation.ElapsedMilliseconds<650){Application.DoEvents();Thread.Sleep(15);}
            }
            if(feedback.Visible!=(tab==0 && feedback.Text.Length!=0) || toolsFeedback.Visible!=(tab==1)) throw new Exception("bad page");
            using var image=new Bitmap(ClientSize.Width,ClientSize.Height);
            using var g=Graphics.FromImage(image);
            g.Clear(BackColor);
            foreach(Control c in Controls)
            {
                if(!c.Visible)continue;
                if(!ClientRectangle.Contains(c.Bounds))throw new Exception("out of bounds "+c.GetType().Name);
                using var shot=new Bitmap(c.Width,c.Height);
                c.DrawToBitmap(shot,new Rectangle(Point.Empty,c.Size));
                g.DrawImageUnscaled(shot,c.Left,c.Top);
            }
            image.Save(Path.Combine(folder,suffix+".png"));
        }
        screenshots=folder;
        Capture(0,"overview");
        ProtectionOptions();
        var original=ClientSize;
        limits[0].Value=23;
        Options();
        limits[0].Value=15;
        if(original!=ClientSize || !File.Exists(Path.Combine(folder,"empty.png")))throw new Exception("resume layout");
        feedback.Text="已开启额度保护 · 所有接入的会话";
        Capture(0,"saved");
        feedback.Text="";
        
        single.Checked=true;
        string fingerprint=new string('A',64);
        observed.Add(fingerprint);
        ShowSessions([new(fingerprint,"整理项目文档","12/27 02:10"),new(new string('B',64),"检查构建结果","12/26 23:12")]);
        if(picked!=fingerprint)throw new Exception("picker failed");
        Capture(0,"target");
        if(!target.Visible || !selectRecent.Enabled) throw new Exception("missing target field");
        single.Checked=false;
        history.Items.Clear();
        history.Items.Add("12:08:24   A24BC81360 / F72D04   目标轮次已完成");
        history.Items.Add("12:08:20   A24BC81360 / F72D04   请求已写出");
        MeasureHistory();
        recent.Text="最近工具  12:08:20     A24BC81360     触发 1 次";
        Capture(1,"tools");
        var a=new string('A',64);var b=new string('B',64);
        var x=new string('1',64);var y=new string('2',64);var z=new string('3',64);
        Track(a,x,stamp.AddSeconds(-90),"已收到工具调用",StopLevel.First);
        Track(a,x,stamp.AddSeconds(-85),"请求已写出 · 待核对",null);
        Track(a,x,stamp.AddSeconds(-75),"目标轮次已完成",null);
        Track(a,y,stamp.AddSeconds(-30),"已收到工具调用",StopLevel.None);
        Track(b,z,stamp.AddSeconds(-15),"第二档 · 输出未确认",StopLevel.Again,a);
        Track(b,z,stamp.AddSeconds(-12),"请求已写出 · 待核对",null);
        Track(b,z,stamp.AddSeconds(-10),"已收到工具调用",StopLevel.None);
        if(activity[z].Parent!=a||activity[x].Status!="目标轮次已完成"||activity[z].Level!=StopLevel.Again||
            activity[z].Status!="请求已写出 · 待核对")throw new Exception("lost per-turn result");
        ShowActivity();
        if(activityWindow!=null)throw new Exception("activity window leaked");
        for(int n=0;n<120;n++)Track(b,n.ToString("X64"),stamp.AddSeconds(n),"仅监控",StopLevel.None);
        if(activity.Count!=100||activity.ContainsKey(x))throw new Exception("activity retention");
        reading=reading with {Windows=[new(300,13,morning),new(10080,100,week)]};
        RefreshState();
        Capture(0,"low");
        feedback.Text="";
        var dual=reading;
        reading=dual with{Windows=[new(10080,42,week)]};
        RefreshState();Capture(0,"weekly");
        if(gauges[0].Visible||!gauges[1].Visible||limits[0].Visible||limits[1].Top>=single.Top)throw new Exception("weekly layout");
        reading=dual;RefreshState();
        policy=new Settings();
        enabled.Checked=false;
        reading=reading with {ResetCards=null,CardExpiry=null};
        limits[1].Value=0;
        Display(Review.Missing);
        Capture(0,"first");
        Capture(0,"connect");
        Display(Review.Conflict);Capture(0,"conflict");
        if(cards.Text!="" || !enabled.Enabled || !hook.Enabled)throw new Exception("unconnected state");
        reading=null;RefreshState();
        Capture(0,"offline");
        Lifecycle(folder);
        Console.WriteLine("layout OK; matching desktop detected="+Companion.DesktopOpen());
        Hide();
        Shutdown();
    }
}
