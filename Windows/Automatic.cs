using Reserve;

sealed partial class MonitorForm
{
    volatile AutoContinue? automatic;
    volatile ResumeGroup? group;
    bool HasResume=>automatic!=null||group!=null;
    bool arranging;
    bool keepStop;
    RestartStore restart=null!;
    void LoadStop()
    {
        try
        {
            automatic=restart.Load(policy,DateTimeOffset.UtcNow);
            if(automatic==null)return;
            keepStop=true;
            resume.Text=Ui.T("核对上次停工…");
            feedback.Text=Ui.T("已找到停工记录，核对后再复工。");
        }
        catch
        {
            feedback.Text=ClearStop()?Ui.T("停工记录无效或设置已变化，未恢复。"):Ui.T("停工记录无法清除，请先撤销复工。");
        }
    }
    bool ClearStop()
    {
        try{restart.Clear();return true;}
        catch{return false;}
    }
    readonly object dispatch=new();
    bool CancelAuto()
    {
        lock(dispatch)
        {
            if(!ClearStop())
            {
                automatic?.Close(Ui.T("无法清除许可，请重新撤销"));
                throw new IOException();
            }
            keepStop=false;
            if(group is {} batch)
            {
                bool queued=batch.Cancel(Ui.T("已撤销"));
                group=null;
                resume.Text=Ui.T("自动复工设置…");
                feedback.Text=queued?Ui.T("已取消后续复工，已提交的消息无法撤回。"):Ui.T("已取消自动复工。");
                return true;
            }
            if(automatic==null)return false;
            bool pending=automatic.Submitting||automatic.Sent!=null;
            automatic.Close(Ui.T("已撤销"));
            automatic=null;
            resume.Text=Ui.T("自动复工设置…");
            feedback.Text=pending?Ui.T("已取消后续复工，已提交的消息无法撤回。"):Ui.T("已取消后续自动复工。");
            return true;
        }
    }

    sealed record Selection(SessionChoice? Session,AutoAnchor Anchor,string Account,bool Empty,bool Repeat,bool Keep,int Five);

    Selection? Options()
    {
        using var dialog=new Form{Text=Ui.T("自动复工设置"),Font=Font,ClientSize=new Size(474,449),
            ShowInTaskbar=false,StartPosition=FormStartPosition.CenterParent,
            FormBorderStyle=FormBorderStyle.FixedDialog,MaximizeBox=false,MinimizeBox=false};
        bool weekly=weeklyView;
        int threshold=(int)limits[weekly?1:0].Value;
        int week=(int)limits[1].Value;
        bool usable=threshold is >0 and <100 || week is >0 and <100;
        string line=string.Join(Ui.T("、"),new[]{!weekly&&threshold>0?Ui.F("5 小时 {0}%",threshold):null,week>0?Ui.F("每周 {0}%",week):null}.Where(x=>x!=null));
        var choose=new Button{Left=20,Top=16,Width=130,Height=34,Text=Ui.T("选择会话…")};
        var title=new Label{Left=162,Top=21,Width=294,Height=28,Text=Ui.T("尚未选择"),UseMnemonic=false,AutoEllipsis=true};
        var stateLabel=new Label{Left=20,Top=58,Width=434,Height=28,ForeColor=Muted,Text=Ui.T("可选正在工作的会话，也可提前安排下一条任务。")};
        var early=new RadioButton{Text=usable?Ui.F("按停工线暂停（{0}）",line):Ui.T("开启额度保护（请在首页设置 1% 到 99%）"),
            Left=20,Top=91,Width=434,Height=30,Checked=usable,Enabled=usable};
        var empty=new RadioButton{Text=Ui.T("用完额度再停（可能来不及保存）"),Left=20,Top=125,Width=434,Height=30,Checked=!usable};
        var separator=new Panel{Left=20,Top=160,Width=434,Height=1,BackColor=RuleStrong};
        var repeat=new PaperCheck{Left=20,Top=170,Width=434,Height=30,Text=Ui.T("连续复工，直到任务结束或撤销")};
        var keep=new PaperCheck{Left=20,Top=202,Width=434,Height=30,Text=Ui.T("关机或退出后保留已确认的停工安排")};
        var note=new Label{Left=20,Top=240,Width=434,Height=45,ForeColor=Ink};
        var detail=new Label{Left=20,Top=289,Width=434,Height=58,ForeColor=Muted,Font=new Font(Font.FontFamily,9),
            Text=Ui.T("向原会话发送“继续”会消耗额度，已排队消息无法撤回。程序在本机核对本轮消息和工具输出，不保存正文。授权后追加消息将取消后续复工。")};
        var cancel=new Button{Left=20,Top=352,Width=84,Height=38,Text=Ui.T("取消"),DialogResult=DialogResult.Cancel};
        var ok=new Button{Left=220,Top=352,Width=234,Height=38,DialogResult=DialogResult.OK,Enabled=false};
        var scope=new Panel{Left=20,Top=12,Width=434,Height=36,AccessibleName=Ui.T("复工范围")};
        var allTasks=new RadioButton{Text=Ui.T("自动跟进本次停工的会话"),Checked=true,Width=256,Height=34};
        var specified=new RadioButton{Text=Ui.T("指定一个会话"),Left=272,Width=162,Height=34};
        scope.Controls.AddRange([allTasks,specified]);
        bool All()=>allTasks.Checked;
        SessionChoice? selected=null;
        AutoAnchor anchor=default;
        string? account=null;
        using var lifetime=CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
        dialog.FormClosing+=(_,_)=>lifetime.Cancel();
        choose.Click+=async (_,_)=>{
            scope.Enabled=choose.Enabled=ok.Enabled=false;
            selected=null;
            title.Text=Ui.T("正在读取会话…");
            stateLabel.Text="";
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            try
            {
                timeout.CancelAfter(18000);
                using var client=open();
                var data=await client.Read(timeout.Token);
                account=data.AccountStamp;
                if(account==null){stateLabel.Text=Ui.T("无法确认账号，请检查 Codex 登录。");return;}
                var list=await client.Recent(timeout.Token);
                if(dialog.IsDisposed)return;
                list.RemoveAll(x=>policy.Target!=null&&x.Fingerprint!=policy.Target);
                if(list.Count==0){stateLabel.Text=Ui.T("没有找到符合首页保护范围的本地会话。");return;}
                timeout.CancelAfter(Timeout.Infinite);
                if(ShowSessions(list,true,dialog) is not {} item)return;
                timeout.CancelAfter(15000);
                title.Text=Ui.T("正在核对任务…");
                anchor=await client.Anchor(item.Thread,timeout.Token);
                if(dialog.IsDisposed)return;
                selected=item;
                title.Text=item.Thread.ToString()[..8]+"  "+item.Name;
                stateLabel.Text=anchor.Waiting?Ui.T("会话空闲 · 授权后等待你在这里发送下一条任务。"):Ui.T("将为当前这条任务安排自动复工。");
                UpdateChoice();
            }
            catch{if(!dialog.IsDisposed)stateLabel.Text=Ui.T("读取会话失败，请检查 Codex 连接后重试。");}
            finally{if(!dialog.IsDisposed){scope.Enabled=choose.Enabled=true;if(selected==null)title.Text=Ui.T("尚未选择");}}
        };
        void UpdateChoice()
        {
            if(All())
            {
                bool ready=policy.Enabled&&usable&&review==Review.Ready;
                title.Text=(policy.Target==null?Ui.T("所有受保护的主会话"):Ui.T("仅首页指定的会话"))+(usable?"   "+line:"");
                stateLabel.Text=Ui.T("仅继续收到停工请求、确认未完成且没有新消息的任务。");
                note.Text=!policy.Enabled||!usable?Ui.T("请先在首页启用保护，设置停工线并保存。"):
                    review!=Review.Ready?Ui.T("请先在首页连接 Codex。"):
                    repeat.Checked?Ui.T("只跟进这批任务，直到各自完成或撤销。退出程序后失效。"):
                    Ui.T("额度恢复后，每个符合条件的会话只继续一次。退出程序后失效。");
                ok.Text=repeat.Checked?Ui.T("授权这批任务连续复工"):Ui.T("授权这批任务复工一次");
                ok.Enabled=ready;
                return;
            }
            bool change=empty.Checked&&policy.Enabled;
            var summary=repeat.Checked?Ui.T("每次额度恢复后继续此任务。"):Ui.T("额度恢复后只继续一次。");
            note.Text=change?Ui.T("首页保护仍开启。要用尽额度，请先在首页明确关闭保护。"):
                summary+(keep.Checked?Ui.T("看到“已保存，可关机”后再退出。"):
                early.Checked?Ui.T("仅适用于所选会话。"):Ui.T("仅在 Codex 确认额度耗尽后继续。"));
            ok.Enabled=selected!=null&&!change;
            ok.Text=repeat.Checked?Ui.T("授权连续复工"):Ui.T("授权复工一次");
        }
        void ChangeScope()
        {
            bool all=All();
            choose.Enabled=empty.Enabled=keep.Enabled=!all;
            choose.Visible=empty.Visible=keep.Visible=early.Visible=!all;
            int ScaleY(int value)=>(int)Math.Round(value*scope.Width/434d);
            title.Left=ScaleY(all?20:162);
            title.Width=ScaleY(all?434:294);
            separator.Top=ScaleY(all?142:204);
            repeat.Top=ScaleY(all?152:214);
            note.Top=ScaleY(all?189:284);
            detail.Top=ScaleY(all?239:333);
            cancel.Top=ok.Top=ScaleY(all?303:396);
            dialog.ClientSize=new Size(ScaleY(474),ScaleY(all?357:449));
            keep.Checked=false;
            early.Checked=usable;
            empty.Checked=!usable&&!all;
            if(!all)
            {
                title.Text=selected==null?Ui.T("尚未选择"):selected.Thread.ToString()[..8]+"  "+selected.Name;
                stateLabel.Text=selected==null?Ui.T("可选正在工作的会话，也可提前安排下一条任务。"):
                    anchor.Waiting?Ui.T("等待选定会话的下一条任务。"):Ui.T("将为选中的任务安排自动复工。");
            }
            UpdateChoice();
        }
        allTasks.CheckedChanged+=(_,_)=>ChangeScope();
        empty.CheckedChanged+=(_,_)=>UpdateChoice();
        keep.CheckedChanged+=(_,_)=>UpdateChoice();
        repeat.CheckedChanged+=(_,_)=>UpdateChoice();
        dialog.Controls.AddRange([choose,title,stateLabel,early,empty,separator,repeat,keep,note,detail,cancel,ok]);
        foreach(Control control in dialog.Controls)control.Top+=44;
        dialog.Controls.Add(scope);
        scope.TabIndex=0;
        scope.BringToFront();
        ChangeScope();
        DialogStyle(dialog,ok);
        StyleButton(choose,true);
        ok.FlatAppearance.BorderColor=RuleStrong;
        ok.EnabledChanged+=(_,_)=>ok.FlatAppearance.BorderColor=ok.Enabled?Ink:RuleStrong;
        dialog.CancelButton=cancel;
        dialog.AutoScaleDimensions=new SizeF(96,96);dialog.AutoScaleMode=AutoScaleMode.Dpi;
        if(HiddenPreview(dialog))return null;
        PreviewDialog(dialog);
        if(dialog.ShowDialog(this)!=DialogResult.OK)return null;
        if(All())return new(null,default,reading?.AccountStamp??"",false,repeat.Checked,false,threshold);
        return selected!=null && account!=null
            ?new(selected,anchor,account,empty.Checked,repeat.Checked,keep.Checked,threshold):null;
    }

    async void ArrangeResume()
    {
        if(arranging || reviewing)return;
        if(!Visible || WindowState==FormWindowState.Minimized)Restore();
        if(page!=0)Page(0);
        if(group is {} batch)
        {
            if(MessageBox.Show(this,Ui.F("已跟进 {0} 个任务。撤销这批任务的自动复工？已提交的消息无法撤回。",batch.Count),
                Ui.T("自动复工"),MessageBoxButtons.OKCancel,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)==DialogResult.OK&&group==batch)
                try{CancelAuto();}catch{feedback.Text=Ui.T("撤销失败，请重试。");}
            return;
        }
        if(automatic is {} active)
        {
            if(MessageBox.Show(this,SessionLabel(TurnRef.Fingerprint(active.Current.Thread))+"\n"+Ui.T(active.Status)+
                (keepStop?(restart.Pending?Ui.T("\n已保存，可关机。"):Ui.T("\n停工确认后才会保存复工安排。")):"")+
                Ui.T("\n撤销后续复工？已排队的消息无法撤回。"),Ui.T("自动复工"),MessageBoxButtons.OKCancel,
                MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)==DialogResult.OK)
            {
                try{CancelAuto();}
                catch{MessageBox.Show(this,Ui.T("无法删除保存的停工许可，请检查本地设置目录后再撤销。"));}
            }
            return;
        }
        if(Dirty){feedback.Text=Ui.T("请先保存首页更改，再安排复工。");return;}
        arranging=true;resume.Enabled=false;
        try
        {
            if(protectionBreak!=null){feedback.Text=Ui.T("请先在分级与临时保护中恢复保护。");return;}
            var start=policy;
            if(Options() is not {} choice)return;
            if(start!=policy || limits[1].Value!=start.Week || limits[0].Value!=start.Five ||
                single.Checked!=(start.Target!=null)||picked!=null||target.TextLength!=0||enabled.Checked!=start.Enabled)
            {feedback.Text=Ui.T("请先保存首页改动，再安排复工。");return;}
            var session=choice.Session;
            var desired=session==null?start:start with{Enabled=!choice.Empty,Target=session.Fingerprint};
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
            timeout.CancelAfter(18000);
            using var client=open();
            feedback.Text=Ui.T("正在核对额度和会话…");
            var fresh=await client.Read(timeout.Token);
            if(fresh.AccountStamp!=choice.Account){feedback.Text=Ui.T("账号有变化，请重新选择会话。");return;}
            if(!fresh.OrdinaryAllowed){feedback.Text=Ui.T("当前账号没有可用额度，请在恢复后重试。");return;}
            if(fresh.Incomplete||fresh.WeeklyOnly!=weeklyView)
            {feedback.Text=Ui.T("额度窗口不完整或已变化，稍后重试。");return;}
            foreach(int minutes in durations.Where(m=>!fresh.WeeklyOnly||m==10080))
            {
                string label=minutes==300?Ui.T("5 小时"):Ui.T("每周");
                var window=fresh.Windows.SingleOrDefault(w=>w.Minutes==minutes);
                if(window==null || window.Reset<=DateTimeOffset.UtcNow){feedback.Text=label+Ui.T("额度暂时无法读取，请稍后重试。");return;}
                int line=desired.Enabled?desired.Threshold(minutes):0;
                if(window.Remaining<=line){feedback.Text=Ui.F("{0}剩余 {1}%，需高于 {2}% 才能安排复工。",label,window.Remaining,line);return;}
            }
            if(session==null)
            {
                if(Dirty||review!=Review.Ready||IsDisposed||policy!=start||protectionBreak!=null||
                    HasResume||stop.IsCancellationRequested||reading?.AccountStamp!=fresh.AccountStamp)
                {feedback.Text=Ui.T("连接或设置有变化，请重新安排。");return;}
                var batchPlan=new ResumeGroup(start,fresh,choice.Repeat,DateTimeOffset.UtcNow);
                lock(dispatch)
                {
                    if(!ClearStop()){feedback.Text=Ui.T("请先清除上次复工安排。");return;}
                    keepStop=false;
                    check=null;
                    group=batchPlan;
                }
                resume.Text=Ui.T("等待自动复工…");
                feedback.Text=choice.Repeat?Ui.T("已授权本批任务连续复工。"):Ui.T("已授权下次停工的任务各复工一次。");
                return;
            }
            var id=choice.Anchor.Id;
            if(choice.Anchor!=await client.Anchor(session.Thread,timeout.Token)||policy!=start||IsDisposed)
            {feedback.Text=Ui.T("任务或设置已经变化，请重新选择会话。");return;}
            if(!choice.Anchor.Waiting&&new DesktopPass(folder,id).Exists){feedback.Text=Ui.T("此任务已有旧版计划，请先撤销。");return;}
            string? inputs=choice.Anchor.Waiting?null:await client.CaptureInputs(id,timeout.Token);
            var plan=new AutoContinue(id,desired,fresh,choice.Empty,choice.Repeat,DateTimeOffset.UtcNow,choice.Anchor.Waiting,inputs);

            if(!choice.Empty && review!=Review.Ready)
            {feedback.Text=Ui.T("请先连接 Codex，再为此任务授权。");return;}
            if(IsDisposed)return;
            if(protectionBreak!=null||policy!=start||!fresh.Fresh(DateTimeOffset.UtcNow))
            {feedback.Text=Ui.T("未授权复工。设置已变化或读数已过期，请重新选择任务。");return;}
            check=null;
            earlyStops.Remove(id.Key);
            activityVersion++;
            lock(dispatch)
            {
                if(!ClearStop()){feedback.Text=Ui.T("旧许可无法清除，未授权复工。");return;}
                keepStop=choice.Keep;
                automatic=plan;
            }
            resume.Text=plan.Waiting?Ui.T("等待下一条任务…"):plan.Repeat?Ui.T("连续复工已开启…"):Ui.T("已授权一次复工…");
            feedback.Text=(plan.Waiting?Ui.T("已安排下一条任务 · "):Ui.T("等待额度停工 · "))+session.Name;
        }
        catch{if(!IsDisposed)feedback.Text=Ui.T("无法核对额度或会话，请检查连接后重试。");}
        finally{arranging=false;if(!IsDisposed)resume.Enabled=true;}
    }

    async Task PollAuto(Reading sample)
    {
        if(group is {} batch)
        {
            var plans=batch.Observe(sample,DateTimeOffset.UtcNow);
            UpdateBatch(batch);
            if(plans.Length!=0 && Interlocked.Exchange(ref processingGroup,1)==0)
                _=RunGroup(batch,plans,sample);
            return;
        }
        if(automatic is {} plan)await PollMember(plan,sample,null);
    }
    int processingGroup;
    readonly SemaphoreSlim submissions=new(1,1);
    void UpdateBatch(ResumeGroup batch)
    {
        Post(()=>{
            if(group!=batch)return;
            if(batch.Finished)
            {
                group=null;
                resume.Text=Ui.T("自动复工设置…");
                feedback.Text=Ui.T(batch.EndReason);
            }
            else resume.Text=batch.Count==0?Ui.T("等待自动复工…"):Ui.F("自动复工 · {0} 个任务…",batch.Count);
        });
    }
    async Task RunGroup(ResumeGroup batch,AutoContinue[] plans,Reading sample)
    {
        try
        {
            await Parallel.ForEachAsync(plans,new ParallelOptions{MaxDegreeOfParallelism=3,CancellationToken=stop.Token},
                async (plan,token)=>{
                    if(group==batch&&!plan.Closed)await PollMember(plan,sample,batch);
                });
        }
        catch(OperationCanceledException) when(stop.IsCancellationRequested){}
        catch{batch.Cancel(Ui.T("核对异常，已停止后续复工"));}
        finally
        {
            Interlocked.Exchange(ref processingGroup,0);
            if(!stop.IsCancellationRequested)UpdateBatch(batch);
        }
    }

    async Task PollMember(AutoContinue plan,Reading sample,ResumeGroup? batch)
    {
        bool Active()=>batch==null?automatic==plan:group==batch;
        if(sample.AccountStamp==null || !sample.Fresh(DateTimeOffset.UtcNow))return;
        var previous=plan.Status;
        try
        {
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
            timeout.CancelAfter(18000);
            using var client=open();
            var token=timeout.Token;
            if(!plan.SameAccount(sample))
            {plan.Close(Ui.T("账号已变化，已取消"));throw new InvalidOperationException();}
            var head=await client.Inspect(plan.Current,plan.Sent,plan.Receipt,token,plan.Waiting,plan.VerifiedTerminal,plan.AuthorizedInputs);
            string? message;
            lock(dispatch)
            {
                if(!Active()||stop.IsCancellationRequested)return;
                message=plan.Step(head,sample,DateTimeOffset.UtcNow);
                if(batch==null&&keepStop&&!restart.Pending && plan.Checkpoint() is {} saved)
                {
                    try{restart.Save(saved,policy);}
                    catch{plan.Close(Ui.T("无法保存停工许可，已取消复工"));throw;}
                }
            }
            if(message!=null)
            {
                Reading live;
                if(batch!=null)await submissions.WaitAsync(token);
                try
                {
                if(!Active()||plan.Closed)return;
                if(!plan.Exhaust && await client.ReviewHook(Environment.ProcessPath!,Program.Home,token)!=Review.Ready ||
                    !(await client.Recent(token)).Any(x=>x.Thread==head.Id.Thread))throw new InvalidOperationException();
                live=await client.Read(token);
                if(!plan.Eligible(live,DateTimeOffset.UtcNow) ||
                    await client.Inspect(head.Id,null,plan.Receipt,token,authorizedInputs:plan.AuthorizedInputs)!=head ||
                    new DesktopPass(folder,head.Id).Exists)
                {plan.Close(Ui.T("任务或额度已变化，未提交"));throw new InvalidOperationException();}
                Task send;
                lock(dispatch)
                {
                    if(!Active()||stop.IsCancellationRequested)return;
                    if(!plan.BeginSubmit(message,live,DateTimeOffset.UtcNow))throw new InvalidOperationException();
                    if(batch==null&&keepStop)restart.Consume();
                    send=Codex.Enqueue(Program.Cli,head.Id.Thread,message,token);
                }
                await send;
                plan.Queued();
                if(batch!=null)await Task.Delay(1000,token);
                }
                finally{if(batch!=null)submissions.Release();}
                Post(()=>{
                    if(!Active())return;
                    Record(TurnRef.Fingerprint(head.Id.Thread),head.Id.Key,Ui.T("已排队 · 等待确认"));
                    if(batch==null)resume.Text=Ui.T("已排队 · 等待确认…");
                });
                // Acknowledge the child turn as soon as it appears, independently
                // of quota polling. Never resubmit after a timeout.
                timeout.CancelAfter(25000);
                for(int n=0;n<16 && Active();n++)
                {
                    await Task.Delay(1000,token);
                    var next=await client.Inspect(head.Id,message,false,token);
                    if(next.Id==head.Id && next.State!=Phase.Changed)continue;
                    plan.Step(next,live,DateTimeOffset.UtcNow);
                    break;
                }
            }
        }
        catch
        {
            if(!plan.Closed)
            {
                if(plan.Submitting||plan.Sent!=null)plan.Close(Ui.T("未确认复工，可能已排队，不再重发"));
                else plan.PreflightFailed();
            }
        }
        string statusText;
        lock(dispatch)
        {
            if(!Active()||stop.IsCancellationRequested)return;
            if(previous==plan.Status&&!plan.Closed)return;
            statusText=Ui.T(plan.Status);
            if(batch==null && plan.Closed && !ClearStop())statusText=Ui.T("停工许可未清除，请撤销后再退出");
            if(!plan.Closed&&restart.Pending&&plan.Status=="已停工 · 等待额度恢复")
                statusText=Ui.T("已保存，可关机");
        }
        var id=plan.Current;
        Post(()=>{
            if(!Active())return;
            if(plan.Sent==null||plan.Closed||statusText!=Ui.T("已排队 · 等待确认"))Record(TurnRef.Fingerprint(id.Thread),id.Key,statusText);
            if(batch!=null)return;
            feedback.Text=statusText;
            if(plan.Closed){automatic=null;resume.Text=Ui.T("自动复工设置…");}
            else resume.Text=statusText+"…";
        });
    }
}
sealed partial class MonitorForm
{
    volatile ProtectionBreak? protectionBreak;

    static bool ReadStage(TextBox field,out int value)=>
        int.TryParse(field.Text.Trim(),System.Globalization.NumberStyles.None,
            System.Globalization.CultureInfo.InvariantCulture,out value)&&value is >=0 and <100;

    Form ProtectionDialog(Settings start,out TextBox five,out TextBox week)
    {
        var form=new Form{Text=Ui.T("分级与临时保护"),Font=Font,ClientSize=new Size(438,316),
            ShowInTaskbar=false,StartPosition=FormStartPosition.CenterParent,FormBorderStyle=FormBorderStyle.FixedDialog,
            MaximizeBox=false,MinimizeBox=false};
        var saveStage=new Button{Text=Ui.T("保存第二档"),Left=292,Top=124,Width=126,Height=34,DialogResult=DialogResult.OK};
        var one=new Button{Text=Ui.T("仅暂停所选任务这一轮…"),Left=18,Top=215,Width=209,Height=36,DialogResult=DialogResult.Yes};
        var all=new Button{Text=Ui.T("全部暂停至下次重置"),Left=237,Top=215,Width=181,Height=36,DialogResult=DialogResult.Retry};
        var restore=new Button{Text=Ui.T("恢复保护"),Left=18,Top=264,Width=174,Height=34,Enabled=protectionBreak!=null,DialogResult=DialogResult.Ignore};
        var cancel=new Button{Text=Ui.T("关闭"),Left=318,Top=264,Width=100,Height=34,DialogResult=DialogResult.Cancel};
        void Note(string text,int x,int y,int width)=>form.Controls.Add(new Label{
            Left=x,Top=y,Width=width,Height=25,Text=text,TextAlign=ContentAlignment.MiddleLeft});
        Note(Ui.T("第二档再提醒一次，填 0 关闭。"),18,10,400);
        TextBox Row(string name,int first,int next,int y)
        {
            Note(name,18,y,64);
            Note(Ui.F("第一档 {0}%",first),86,y,100);
            Note(Ui.T("再次提醒"),201,y,80);
            var n=new TextBox{Left=292,Top=y,Width=94,Text=next.ToString(),Enabled=first>1||next>0,
                AccessibleName=name+Ui.T("第二档剩余百分比"),BorderStyle=BorderStyle.FixedSingle,
                TextAlign=HorizontalAlignment.Center,BackColor=Paper,ForeColor=Ink};
            n.Enter+=(_,_)=>n.Select(0,n.Text.Length);
            form.Controls.Add(n);
            Note("%",395,y,23);
            return n;
        }
        five=Row(Ui.T("5 小时"),start.Five,start.FiveAgain,46);
        week=Row(Ui.T("每周"),start.Week,start.WeekAgain,84);
        var warning=new Label{Left=18,Top=121,Width=266,Height=42,ForeColor=Ink,AccessibleName=Ui.T("第二档输入提示")};
        form.Controls.Add(warning);
        form.Controls.Add(new Panel{Left=18,Top=167,Height=1,Width=400,BackColor=RuleStrong});
        var fields=new[]{(five,start.Five,Ui.T("5 小时")),(week,start.Week,Ui.T("每周"))};
        saveStage.DialogResult=DialogResult.None;
        saveStage.Click+=(_,_)=>{
            foreach(var (field,first,name) in fields)
                if(!ReadStage(field,out int value)||value!=0&&value>=first)
                {
                    warning.Text=first>1?Ui.F("{0}请填 0 到 {1} 的整数。",name,first-1):Ui.F("{0}请填 0 关闭。",name);
                    field.Focus();field.SelectAll();return;
                }
            form.DialogResult=DialogResult.OK;
        };
        foreach(var (field,_,_) in fields)field.TextChanged+=(_,_)=>warning.Text="";
        Note(Ui.T("临时暂停保护，已发出的请求无法撤回。"),18,174,400);
        form.Controls.AddRange([saveStage,one,all,restore,cancel]);
        DialogStyle(form,saveStage);
        five.BorderStyle=week.BorderStyle=BorderStyle.FixedSingle;
        foreach(var b in new[]{one,all,restore,cancel}){StyleButton(b,true);b.FlatAppearance.BorderColor=RuleStrong;}
        form.CancelButton=cancel;
        form.AutoScaleDimensions=new SizeF(96,96);form.AutoScaleMode=AutoScaleMode.Dpi;
        return form;
    }

    async void ProtectionOptions()
    {
        if(reviewing||arranging)return;
        if(!Visible||WindowState==FormWindowState.Minimized)Restore();
        if(policy.Five!=limits[0].Value||policy.Week!=limits[1].Value||policy.Enabled!=enabled.Checked||
            picked!=null||target.TextLength!=0||single.Checked!=(policy.Target!=null))
        {Page(0);feedback.Text=Ui.T("请先保存首页改动。");return;}
        var start=policy;
        using var form=ProtectionDialog(start,out var five,out var week);
        PreviewDialog(form);
        var action=form.ShowDialog(this);
        if(action==DialogResult.Cancel||policy!=start)return;
        if(action==DialogResult.Ignore){protectionBreak=null;Page(0);feedback.Text=Ui.T("已解除临时暂停。");return;}
        if(action==DialogResult.OK)
        {
            if(!ReadStage(five,out var fiveAgain)||!ReadStage(week,out var weekAgain))
            {MessageBox.Show(this,Ui.T("请输入 0 到 99 的整数，填 0 关闭第二档。"));return;}
            var updated=start with{FiveAgain=fiveAgain,WeekAgain=weekAgain};
            if(!updated.Valid){MessageBox.Show(this,Ui.T("第二档必须低于对应的第一档，填 0 可关闭。"));return;}
            if(updated!=start && HasResume&&MessageBox.Show(this,Ui.T("更改保护设置会取消后续复工，继续吗？"),Ui.T("保存第二档"),MessageBoxButtons.OKCancel)!=DialogResult.OK)return;
            Page(0);
            if(Save(updated.FiveAgain,updated.WeekAgain))
                feedback.Text=Ui.F("第二档已保存：5 小时 {0}%，每周 {1}%（0 关闭）",updated.FiveAgain,updated.WeekAgain);
            return;
        }
        Page(0);
        if(!start.Enabled||reading is not {AccountStamp:not null} sample||!sample.Fresh(DateTimeOffset.UtcNow))
        {feedback.Text=Ui.T("请先启用保护并等待有效额度。");return;}
        if(HasResume){feedback.Text=Ui.T("请先撤销自动复工，避免暂停期间意外继续。");return;}
        arranging=true;
        try
        {
            string? key=null;
            var until=sample.Windows.Min(w=>w.Reset);
            if(action==DialogResult.Yes)
            {
                using var client=open();
                using var timeout=CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
                timeout.CancelAfter(15000);
                var list=await client.Recent(timeout.Token);
                list.RemoveAll(x=>start.Target!=null&&x.Fingerprint!=start.Target);
                if(list.Count==0){feedback.Text=Ui.T("暂无可选会话。");return;}
                timeout.CancelAfter(Timeout.Infinite);
                if(ShowSessions(list,true) is not {} choice)return;
                timeout.CancelAfter(15000);
                var anchor=await client.Anchor(choice.Thread,timeout.Token);
                if(anchor.Waiting){feedback.Text=Ui.T("会话空闲，未暂停后续任务。");return;}
                key=anchor.Id.Key;
            }
            else if(sample.Incomplete){feedback.Text=Ui.T("额度窗口不完整，暂不能暂停全部保护。");return;}
            else if(action!=DialogResult.Retry||
                MessageBox.Show(this,Ui.F("所有已接入会话将暂停保护至 {0:MM/dd HH:mm}，期间可能用尽额度。",until.LocalDateTime),Ui.T("暂停保护"),MessageBoxButtons.OKCancel,
                MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.OK)return;
            if(policy!=start||HasResume||reading?.AccountStamp!=sample.AccountStamp||!sample.Fresh(DateTimeOffset.UtcNow)||until<=DateTimeOffset.UtcNow)
            {feedback.Text=Ui.T("额度或设置已变化，未暂停。");return;}
            protectionBreak=new(sample.AccountStamp,key,until,sample);
            feedback.Text=key==null?Ui.T("已暂停全部保护。"):Ui.T("已暂停所选轮次，最迟在下次重置时恢复。");
            RefreshState();
        }
        catch{if(!IsDisposed)feedback.Text=Ui.T("无法确认任务，未暂停。");}
        finally{arranging=false;}
    }
}
