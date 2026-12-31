using Reserve;


sealed partial class MonitorForm
{
    readonly Label connection = new StatusLine() { Padding = Padding.Empty };
    readonly Button hook = new();
    Review review = Review.Checking;
    bool checking;
    DateTime nextCheck;
    bool reviewing;



    internal static string Disconnect(string home,string exe)
    {
        string file=Path.Combine(home,"hooks.json");
        if(!Path.IsPathFullyQualified(home)||new[]{home,file}.Any(p=>File.GetAttributes(p).HasFlag(FileAttributes.ReparsePoint)))
            throw new IOException();
        string raw=File.ReadAllText(file);
        if(raw!=Hook.Configuration(exe)&&raw!=Hook.WithCompact(exe))throw new InvalidDataException();
        string backup=file+"."+Guid.NewGuid().ToString("N")+".bak";
        File.Move(file,backup);
        if(File.ReadAllText(backup)!=raw)
        {
            File.Move(backup,file);
            throw new IOException();
        }
        return backup;
    }

    partial void CheckHiddenDialog(Form dialog,ref bool captured);
    bool HiddenPreview(Form dialog)
    {
        bool captured=false;
        CheckHiddenDialog(dialog,ref captured);
        return captured;
    }
    void ConnectionOptions()
    {
        if(reviewing||arranging)return;
        using var dialog=new Form{Text=Ui.T("Codex 连接"),Font=Font,ClientSize=new Size(480,220),
            ShowInTaskbar=false,StartPosition=FormStartPosition.CenterParent,FormBorderStyle=FormBorderStyle.FixedDialog,
            MaximizeBox=false,MinimizeBox=false};
        var title=new Label{Left=16,Top=15,Width=450,Height=24,Text=Ui.T("当前使用的 Codex 引擎")};
        var path=new TextBox{Left=16,Top=43,Width=448,Height=52,ReadOnly=true,Multiline=true,
            BorderStyle=BorderStyle.None,ScrollBars=ScrollBars.Vertical,
            Text=Program.Cli.Length==0?Ui.T("未找到可验证的官方 codex.exe"):Program.Cli};
        var pick=new Button{Text=Ui.T("选择 codex.exe…"),Left=16,Top=107,Width=174,Height=35,DialogResult=DialogResult.OK};
        var reset=new Button{Text=Ui.T("恢复自动查找"),Left=203,Top=107,Width=140,Height=35,DialogResult=DialogResult.Retry};
        var detach=new Button{Text=Ui.T("断开停工连接"),Left=16,Top=168,Width=174,Height=35,DialogResult=DialogResult.Yes};
        var close=new Button{Text=Ui.T("关闭"),Left=360,Top=168,Width=104,Height=35,DialogResult=DialogResult.Cancel};
        dialog.Controls.AddRange([title,path,pick,reset,detach,close]);
        DialogStyle(dialog,pick);
        foreach(var b in new[]{reset,detach,close}){StyleButton(b,true);b.FlatAppearance.BorderColor=RuleStrong;}
        dialog.CancelButton=close;
        dialog.AutoScaleDimensions=new SizeF(96,96);dialog.AutoScaleMode=AutoScaleMode.Dpi;
        if(HiddenPreview(dialog))return;
        var result=dialog.ShowDialog(this);
        if(result==DialogResult.Cancel)return;
        if(HasResume||arranging||reviewing){toolsFeedback.Text=Ui.T("请先结束复工安排或连接操作。");return;}
        try
        {
            if(result==DialogResult.Yes)
            {
                if(policy.Enabled||check!=null){toolsFeedback.Text=Ui.T("请先在首页关闭保护并保存，结束停工测试。");return;}
                if(MessageBox.Show(this,Ui.T("备份并移除本程序单独创建的停工连接？仍可查看额度。已发出的请求不会撤回。"),
                    Ui.T("断开停工连接"),MessageBoxButtons.OKCancel,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.OK)return;
                Disconnect(Program.Home,Environment.ProcessPath!);
                compactReminder=null;
                compactMenu.Checked=false;
                Display(Review.Missing);
                toolsFeedback.Text=Ui.T("已断开停工连接，原配置已备份。");
                if(File.Exists(CompactFlag))File.Delete(CompactFlag);
                return;
            }
            string? next=null;
            if(result==DialogResult.OK)
            {
                using var picker=new OpenFileDialog{Title=Ui.T("选择官方 Codex 命令行程序"),Filter="Codex CLI|codex.exe",RestoreDirectory=true};
                if(picker.ShowDialog(this)!=DialogResult.OK)return;
                next=picker.FileName;
            }
            else if(result!=DialogResult.Retry)return;
            Installation.Select(Program.Local,next);
            toolsFeedback.Text=Ui.T("已保存。退出并重开 Save My Quota 后生效。");
        }
        catch(InvalidDataException){toolsFeedback.Text=result==DialogResult.Yes?Ui.T("自定义连接已保留，请手动检查 hooks.json。"):Ui.T("请选择本机磁盘上有 OpenAI 有效签名的 codex.exe。");}
        catch{toolsFeedback.Text=Ui.T("操作未完成，请检查路径、权限和配置。");}
    }

    void Recheck()
    {
        if (reviewing || checking || stop.IsCancellationRequested) return;
        checking=true;
        _=Task.Run(async () =>
        {
            Review found;
            try
            {
                using var limit=CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
                limit.CancelAfter(8000);
                using var client=open();
                found=await client.ReviewHook(Environment.ProcessPath!,Program.Home,limit.Token);
            }
            catch { found=Review.Unavailable; }
            Post(() => {
                checking=false;
                nextCheck=DateTime.UtcNow.AddSeconds(10);
                if(!reviewing)Display(found);
            });
        });
    }

    static string? Previous(string home,string exe)
    {
        try
        {
            string file=Path.Combine(home,"hooks.json");
            if(!Path.IsPathFullyQualified(home) || new[]{home,file,exe}.Any(p=>File.GetAttributes(p).HasFlag(FileAttributes.ReparsePoint)))return null;
            string raw=File.ReadAllText(file);
            using var json=System.Text.Json.JsonDocument.Parse(raw);
            string cmd=json.RootElement.GetProperty("hooks").GetProperty("PostToolUse")[0].GetProperty("hooks")[0].GetProperty("command").GetString()!;
            var path=cmd[..^5].Trim('"');
            if(!string.Equals(Path.GetFileName(path),"CodexReserve.exe",StringComparison.OrdinalIgnoreCase)
                || string.Equals(path,exe,StringComparison.OrdinalIgnoreCase) || raw!=Hook.Configuration(path))return null;
            return path;
        }
        catch{return null;}
    }

    static void ReplaceConnection(string home,string exe,string previous)
    {
        var file=Path.Combine(home,"hooks.json");
        var tmp=file+"."+Guid.NewGuid().ToString("N");
        var backup=tmp+".bak";
        try
        {
            using(var output=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                output.Write(System.Text.Encoding.UTF8.GetBytes(Hook.Configuration(exe)));
            if(Previous(home,exe)!=previous)throw new IOException();
            File.Replace(tmp,file,backup);
            if(File.ReadAllText(backup)!=Hook.Configuration(previous))throw new IOException();
        }
        finally {if(File.Exists(tmp))File.Delete(tmp);}
    }
    bool OfferSwitch()
    {
        string current=Environment.ProcessPath!;
        var previous=Previous(Program.Home,current);
        if(previous==null)
        {
            MessageBox.Show(this,Ui.T("检测到重复或自定义的连接，无法自动切换。请在 Codex 中核对 Save My Quota 的 PostToolUse 命令。\n\n本版本需要的命令\n")+Hook.Command(current),Ui.T("检查 Codex 连接"));
            return false;
        }
        if(MessageBox.Show(this,Ui.T("原来的 Save My Quota\n")+previous+Ui.T("\n\n改为\n")+current+Ui.T("\n\n将备份 hooks.json，改为调用上面的 Save My Quota。不会更改 Codex 或删除对话。旧会话可能继续调用原程序。兼容版本会将这些调用交到新位置，未接入时请重开 Codex。"),Ui.T("更新 Save My Quota 的位置"),MessageBoxButtons.OKCancel,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.OK)return false;
        ReplaceConnection(Program.Home,current,previous);
        try{Hook.RememberMove(folder,Program.Home,previous,current);}
        catch{MessageBox.Show(this,Ui.T("新连接已配置，请重开 Codex 让旧会话使用新位置。"));}
        return true;
    }
    void Display(Review result)
    {
        review=result;
        bool ready=result==Review.Ready;
        var (caption,button) = result switch
        {
            Review.Missing => (Ui.T("首次使用，请连接 Codex"),Ui.T("连接 Codex")),
            Review.Pending => (Ui.T("等待你授权 Codex 调用本程序"),Ui.T("确认授权")),
            Review.Modified => (Ui.T("连接已变更，需重新授权"),Ui.T("重新授权")),
            Review.Disabled => (Ui.T("连接已在 Codex 中停用"),Ui.T("重新检查")),
            Review.Ready => (Ui.T("Codex 已授权"),Ui.T("重新检查连接")),
            Review.Conflict when Previous(Program.Home,Environment.ProcessPath!)!=null => (Ui.T("Save My Quota 的位置已更改"),Ui.T("更新连接")),
            Review.Conflict => (Ui.T("Codex 连接有冲突"),Ui.T("检查连接")),
            Review.Unavailable => (Ui.T("无法连接，请检查 Codex 登录"),Ui.T("重试连接")),
            _ => (Ui.T("正在检查 Codex 连接…"),Ui.T("检查中"))
        };
        connection.Text=caption;
        connection.ForeColor=ready?Teal:Ink;
        hook.Text=button;
        hook.Enabled=result!=Review.Checking;
        challengeButton.Enabled=ready;
        SaveCaption();
        RefreshState();
    }

    async Task<bool> Connect(bool apply=false)
    {
        if (reviewing) return false;
        feedback.Text=Ui.T("正在检查连接…");
        reviewing=true;
        var pending=(enabled.Checked,limits[0].Value,limits[1].Value,single.Checked,target.Text,picked);
        bool Finish()
        {
            if(!apply || review!=Review.Ready)return false;
            if(pending!=(enabled.Checked,limits[0].Value,limits[1].Value,single.Checked,target.Text,picked))
            {feedback.Text=Ui.T("连接期间设置有变化，请核对后再次保存。");return false;}
            return Save();
        }
        save.Enabled=false;
        hook.Enabled=false;
        try
        {
            if(review==Review.Conflict && !OfferSwitch()){feedback.Text=Ui.T("未更新连接，设置未更改。");return false;}
            if (review==Review.Missing)
            {
                Configure();
                if (!File.Exists(Path.Combine(Program.Home,"hooks.json"))){if(feedback.Text==Ui.T("正在检查连接…"))feedback.Text=Ui.T("已取消连接。");return false;}
            }
            using var deadline=CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
            deadline.CancelAfter(12000);
            string exe=Environment.ProcessPath!;
            var snapshot=await Task.Run(async () =>
            {
                using var client=open();
                var state=await client.ReviewHook(exe,Program.Home,deadline.Token);
                var request=state is Review.Pending or Review.Modified ?
                    await client.Prepare(exe,Program.Home,deadline.Token) : null;
                return (state,request);
            });
            if(stop.IsCancellationRequested) return false;
            Display(snapshot.state);
            if(snapshot.request is not { } request)
            {
                feedback.Text=snapshot.state==Review.Ready?Ui.T("连接正常。"):Ui.T("未能连接，设置未更改。");
                return Finish();
            }
            var answer=MessageBox.Show(this,
                Ui.T("允许 Codex 在本地工具执行后调用额度监控器吗？\n\n")+
                Ui.T("此授权持续用于当前用户的本地会话。程序会接触工具输入和输出，用于检查额度和测试标记，不保存正文。\n\n")+
                Ui.T("仅信任这条命令（PostToolUse，超时 5 秒）\n")+request.Command+
                Ui.T("\n\n选择「是」会通过 Codex 保存这条授权。选择「否」保留仅监控模式。可删除本程序的连接配置停止调用。"),
                Ui.T("确认连接 · 只授权这一项"),MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2);
            if(answer!=DialogResult.Yes) {feedback.Text=Ui.T("未授权。仍可查看额度。");return false;}

            using var writeLimit=CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
            writeLimit.CancelAfter(15000);
            var result=await Task.Run(async ()=>{
                using var client=open();
                return await client.Confirm(request,exe,Program.Home,writeLimit.Token);
            });
            if(stop.IsCancellationRequested)return false;
            Display(result);
            feedback.Text=result==Review.Ready ? Ui.T("已连接。可在原会话运行一次工具，确认是否接入。") : Ui.T("未确认连接，请重新检查。");
            return Finish();
        }
        catch
        {
            if (!stop.IsCancellationRequested)
            {
                feedback.Text=Ui.T("本次连接未确认。请检查程序路径或配置是否变化，再试一次。");
                Recheck();
            }
            return false;
        }
        finally {reviewing=false;if(!stop.IsCancellationRequested){hook.Enabled=true;SaveCaption();}}
    }
}

sealed partial class MonitorForm
{
    readonly Dictionary<string,string> titles=new();
    readonly HashSet<string> observed=new();
    string SessionLabel(string key)=>titles.TryGetValue(key,out var name)?name:key[..10];

    async void ChooseSession()
    {
        selectRecent.Enabled=false;
        selectRecent.Text=Ui.T("读取中…");
        try
        {
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
            timeout.CancelAfter(10000);
            var list=await Task.Run(async ()=>{using var client=open();return await client.Recent(timeout.Token);});
            if(IsDisposed||!Visible||!single.Checked||page!=0)return;
            if(list.Count==0){feedback.Text=Ui.T("未找到近期会话。也可以直接粘贴会话 ID。");return;}
            ShowSessions(list);
        }
        catch{if(!IsDisposed)feedback.Text=Ui.T("无法读取近期会话。请重试，或粘贴会话 ID。");}
        finally{if(!IsDisposed){selectRecent.Enabled=true;selectRecent.Text=Ui.T("选择会话…");}}
    }

    partial void PreviewDialog(Form dialog);
    SessionChoice? ShowSessions(List<SessionChoice> list,bool forAuto=false,Form? owner=null)
    {
        int height=Math.Clamp(62+list.Count*24,140,298);
        using var dialog=new Form{Text=forAuto?Ui.T("选择自动复工的会话"):Ui.T("选择要保护的会话"),Font=Font,ClientSize=new Size(534,height+78),
            StartPosition=FormStartPosition.CenterParent,ShowInTaskbar=false,FormBorderStyle=FormBorderStyle.FixedDialog,MaximizeBox=false,MinimizeBox=false};
        var rows=new ListView{Left=16,Top=12,Width=502,Height=height,View=View.Details,MultiSelect=false,
            FullRowSelect=true,HideSelection=false,HeaderStyle=ColumnHeaderStyle.Nonclickable,BorderStyle=BorderStyle.None};
        rows.Columns.Add(Ui.T("最近更新"),112);
        rows.Columns.Add(Ui.T("会话标题"),252);
        rows.Columns.Add(Ui.T("本次启动后"),110);
        var use=new Button{Text=Ui.T("选中此会话"),Left=362,Top=height+27,Width=156,Height=36,Enabled=false,DialogResult=DialogResult.OK};
        var cancel=new Button{Text=Ui.T("取消"),Left=16,Top=height+27,Width=80,Height=36,DialogResult=DialogResult.Cancel};
        foreach(var item in list)
        {
            titles[item.Fingerprint]=item.Name;
            var row=new ListViewItem(new[]{item.Updated,forAuto?item.Thread.ToString()[..8]+"  "+item.Name:item.Name,observed.Contains(item.Fingerprint)?Ui.T("已收到调用"):Ui.T("未确认")}){Tag=item};
            rows.Items.Add(row);
            if(item.Fingerprint==(picked??policy.Target))row.Selected=true;
        }
        use.Enabled=rows.SelectedItems.Count==1;
        rows.SelectedIndexChanged+=(_,_)=>use.Enabled=rows.SelectedItems.Count==1;
        void FitColumns()
        {
            rows.Columns[0].Width=Px(rows,117);
            rows.Columns[2].Width=Px(rows,112);
            rows.Columns[1].Width=Math.Max(Px(rows,100),rows.ClientSize.Width-Px(rows,235));
        }
        rows.SizeChanged+=(_,_)=>FitColumns();
        dialog.Shown+=(_,_)=>{FitColumns();use.Enabled=rows.SelectedItems.Count==1;};
        rows.DoubleClick+=(_,_)=>use.PerformClick();
        dialog.Controls.AddRange([rows,use,cancel]);
        DialogStyle(dialog,use);
        dialog.CancelButton=cancel;dialog.AcceptButton=use;
        dialog.AutoScaleDimensions=new SizeF(96,96);dialog.AutoScaleMode=AutoScaleMode.Dpi;
        PreviewDialog(dialog);
        if(dialog.ShowDialog(owner??this)==DialogResult.OK && rows.SelectedItems.Count==1 &&
           rows.SelectedItems[0].Tag is SessionChoice selected)
        {
            if(forAuto)return selected;
            target.Clear();picked=selected.Fingerprint;Hint();SaveCaption();
            feedback.Text=observed.Contains(picked)?Ui.T("已收到这个会话的工具调用，保存后生效。"):Ui.T("尚未收到该会话的工具调用。保存后请在原会话运行一次工具。");
        }
        return null;
    }

    void CancelResume()
    {
        try
        {
            bool cancelled=CancelAuto();
            int n=DesktopPass.CancelAll(folder);
            if(n==0){MessageBox.Show(cancelled?Ui.T("已取消后续自动复工。已提交的消息无法撤回。"):Ui.T("当前没有待复工授权。"),"Save My Quota");return;}
            MessageBox.Show(Ui.F("已关闭 {0} 份尚未领取的本机许可。已开始的工作不会被中断。要取消定时检查，请同时在 Codex 计划任务中删除相应检查。",n),"Save My Quota");
        }
        catch { MessageBox.Show(Ui.T("无法确认所有许可已撤销。请在 Codex 中取消对应计划检查。")); }
    }
}

sealed partial class MonitorForm
{
    readonly ToolStripMenuItem compactMenu=new(Ui.T("自动压缩后补提醒一次…"));
    volatile CompactReminder? compactReminder;
    string CompactFlag=>Path.Combine(folder,"compact.enabled");

    async void ToggleCompact()
    {
        if(reviewing) return;
        var exe=Environment.ProcessPath!;
        if(File.Exists(CompactFlag))
        {
            compactReminder=null;
            try
            {
                File.Delete(CompactFlag);
                compactMenu.Checked=false;
                CompactConfig.Set(Program.Home,exe,false);
                MessageBox.Show(Ui.T("已停用补提醒，保留普通收尾。已加载旧连接的会话可重新打开。原授权记录仍保留。"));
            }
            catch {MessageBox.Show(Ui.T("本次运行已停用补提醒。请核对本地开关文件与 PostCompact 配置，普通收尾保持原样。"));}
            return;
        }
        if(review!=Review.Ready) {Restore();Page(0);feedback.Text=Ui.T("请先连接 Codex。");return;}
        if(MessageBox.Show(Ui.T("仅在收尾指令写出后发生自动压缩、同一轮仍在使用工具且额度仍低时，补发一次。\n\n")+
            Ui.T("将备份本程序创建的 hooks.json 并添加 PostCompact（auto）连接。自定义配置不会被覆盖。")+
            Ui.T("新连接只发送本机会话与轮次摘要。\n\n")+Hook.CompactCommand(exe)+
            Ui.T("\n\n继续配置？可再点此项停用。"),Ui.T("压缩后补提醒"),MessageBoxButtons.YesNo,MessageBoxIcon.Question,
            MessageBoxDefaultButton.Button2)!=DialogResult.Yes) return;
        reviewing=true;
        compactMenu.Enabled=false;
        try
        {
            CompactConfig.Set(Program.Home,exe,true);
            using var client=open();
            using var deadline=CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
            deadline.CancelAfter(15000);
            var status=await client.ReviewHook(exe,Program.Home,deadline.Token,true);
            if(status is Review.Pending or Review.Modified)
            {
                var request=await client.Prepare(exe,Program.Home,deadline.Token,true);
                deadline.CancelAfter(Timeout.Infinite);
                deadline.Token.ThrowIfCancellationRequested();
                if(MessageBox.Show(Ui.T("允许 Codex 在本地自动压缩后执行这条命令吗？\n\n")+request.Command+
                    Ui.T("\n\n仅授权 PostCompact，匹配 auto，超时 5 秒。"),Ui.T("确认单独授权"),
                    MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)
                {
                    CompactConfig.Set(Program.Home,exe,false);
                    return;
                }
                deadline.CancelAfter(15000);
                status=await client.Confirm(request,exe,Program.Home,deadline.Token,true);
            }
            if(status!=Review.Ready || await client.ReviewHook(exe,Program.Home,deadline.Token)!=Review.Ready)
                throw new IOException();
            Directory.CreateDirectory(folder);
            using(var flag=new FileStream(CompactFlag,FileMode.CreateNew,FileAccess.Write)) flag.WriteByte(1);
            compactReminder=new();
            compactMenu.Checked=true;
            MessageBox.Show(Ui.T("已启用。请在新开的本地会话中使用。此选项不会单独安排复工。"));
        }
        catch
        {
            if(!stop.IsCancellationRequested)
                MessageBox.Show(Ui.T("补提醒未启用。请核对 PostCompact 连接和信任状态。自定义配置请手动合并，程序不会覆盖。"));
        }
        finally {reviewing=false;if(!stop.IsCancellationRequested) compactMenu.Enabled=true;}
    }
}

sealed partial class MonitorForm
{
    // UI thread only. Use the full turn digest internally, even for identical titles.
    sealed record ActivityRow(string Session, DateTimeOffset Time, StopLevel Level, string Status, bool HasResult,string? Parent);
    readonly Dictionary<string,ActivityRow> activity=new();
    int activityVersion;
    void Track(string session,string key,DateTimeOffset time,string status,StopLevel? level,string? parent=null)
    {
        var old=activity.GetValueOrDefault(key);
        bool keep=old?.HasResult==true && level==StopLevel.None;
        activity[key]=new(session,old!=null&&old.Time>time?old.Time:time,
            level is StopLevel.First or StopLevel.Again?level.Value:old?.Level??StopLevel.None,
            keep?old!.Status:status,keep||level==null,parent??old?.Parent);
        if(activity.Count>100)
        {
            string oldest=activity.MinBy(p=>p.Value.Time).Key;
            activity.Remove(oldest);
            earlyStops.Remove(oldest);
        }
        activityVersion++;
    }

    void EditEarly(Form owner,string key,ActivityRow item)
    {
        var start=policy;
        var sample=reading;
        var now=DateTimeOffset.UtcNow;
        if(earlyStops.Label(key,now)!="")
        {
            if(MessageBox.Show(owner,Ui.T("取消这一轮的提前停工？常规保护保持不变。"),Ui.T("提前停工"),MessageBoxButtons.OKCancel)==DialogResult.OK)
            {earlyStops.Remove(key);activityVersion++;}
            return;
        }
        if(!start.Enabled||sample==null||!sample.Fresh(now)||sample.Incomplete||sample.AccountStamp==null||
            start.Target!=null&&start.Target!=(item.Parent??item.Session)||sample.Trigger(start,now)!=null||
            protectionBreak!=null||group!=null||automatic?.Current.Key==key||automatic?.Waiting==true)
        {MessageBox.Show(owner,Ui.T("请确认该任务在常规保护范围内，额度高于保护线，且没有暂停或复工冲突。"));return;}
        var options=sample.Windows.Where(w=>w.Reset>now&&start.Threshold(w.Minutes) is >0 and <100).ToArray();
        if(options.Length==0){MessageBox.Show(owner,Ui.T("请先设置低于 100% 的常规保护线。"));return;}
        using var dialog=new Form{Text=Ui.T("仅本轮提前停工"),Font=Font,ClientSize=new Size(440,222),
            StartPosition=FormStartPosition.CenterParent,FormBorderStyle=FormBorderStyle.FixedDialog,
            MaximizeBox=false,MinimizeBox=false,ShowInTaskbar=false};
        var title=new Label{Left=18,Top=15,Width=408,Height=25,AutoEllipsis=true,UseMnemonic=false,Text=Ui.F("本轮 {0}   {1}",key[..6],SessionLabel(item.Session))};
        var window=new ComboBox{Left=18,Top=54,Width=142,DropDownStyle=ComboBoxStyle.DropDownList};
        var line=new PaperNumber{Left=221,Top=54,Width=81,Maximum=100,TextAlign=HorizontalAlignment.Center};
        var unit=new Label{Left=310,Top=56,Width=114,Height=25,Text=Ui.T("% 时请求停工")};
        var remaining=new Label{Left=162,Top=56,Width=58,Height=25,Text=Ui.T("剩余")};
        var taper=new PaperCheck{Left=18,Top=96,Width=408,Height=29,Text=Ui.T("临近重置时，逐渐降到常规保护线")};
        var note=new Label{Left=18,Top=131,Width=412,Height=26,Text=Ui.T("仅当前轮次有效，不自动复工。重置或退出后失效。"),ForeColor=Muted};
        var ok=new Button{Left=272,Top=170,Width=148,Height=35,Text=Ui.T("确认提前停工"),DialogResult=DialogResult.OK};
        var cancel=new Button{Left=18,Top=170,Width=90,Height=35,Text=Ui.T("取消"),DialogResult=DialogResult.Cancel};
        foreach(var w in options)window.Items.Add(w.Minutes==300?Ui.T("5 小时"):Ui.T("每周"));
        window.SelectedIndexChanged+=(_,_)=>{
            line.Minimum=start.Threshold(options[window.SelectedIndex].Minutes)+1;
            line.Value=Math.Max(30,line.Minimum);
        };
        window.SelectedIndex=0;
        dialog.Controls.AddRange([title,window,line,unit,remaining,taper,note,ok,cancel]);
        DialogStyle(dialog,ok);dialog.CancelButton=cancel;
        dialog.AutoScaleDimensions=new SizeF(96,96);dialog.AutoScaleMode=AutoScaleMode.Dpi;
        if(HiddenPreview(dialog)||dialog.ShowDialog(owner)!=DialogResult.OK)return;
        try
        {
            if(policy!=start||reading?.AccountStamp!=sample.AccountStamp||!activity.ContainsKey(key)||
                protectionBreak!=null||group!=null||automatic?.Current.Key==key||automatic?.Waiting==true)throw new InvalidOperationException();
            earlyStops.Set(key,start,reading!,options[window.SelectedIndex].Minutes,(int)line.Value,taper.Checked,DateTimeOffset.UtcNow);
            activityVersion++;
        }
        catch{MessageBox.Show(owner,Ui.T("任务或额度已变化，未应用。"));}
    }

    Form? activityWindow;
    void ShowActivity()
    {
        if(activityWindow is {IsDisposed:false} existing){existing.Activate();return;}
        if(!Visible||WindowState==FormWindowState.Minimized)Restore();
        using var dialog=new Form{Text=Ui.T("近期任务"),Font=Font,ClientSize=new Size(630,350),ShowInTaskbar=false,
            StartPosition=FormStartPosition.CenterParent,FormBorderStyle=FormBorderStyle.FixedDialog,MaximizeBox=false,MinimizeBox=false};
        var rows=new ListView{AccessibleName=Ui.T("近期任务列表"),MultiSelect=false,Left=16,Top=16,Width=598,Height=237,View=View.Details,FullRowSelect=true,
            HeaderStyle=ColumnHeaderStyle.Nonclickable,BorderStyle=BorderStyle.None,ShowItemToolTips=true};
        foreach(var title in new[]{Ui.T("最近事件"),Ui.T("会话"),Ui.T("轮次"),Ui.T("提醒"),Ui.T("最近记录")})rows.Columns.Add(title);
        var note=new Label{Left=16,Top=262,Width=598,Height=27,ForeColor=Muted};
        var names=new Button{Left=16,Top=298,Width=160,Height=35,Text=Ui.T("读取会话标题")};
        var close=new Button{Left=508,Top=298,Width=106,Height=35,Text=Ui.T("关闭"),DialogResult=DialogResult.Cancel};
        var earlier=new Button{Left=195,Top=298,Width=190,Height=35,Text=Ui.T("本轮提前停工…"),Enabled=false};
        rows.SelectedIndexChanged+=(_,_)=>{
            earlier.Enabled=rows.SelectedItems.Count==1;
            if(earlier.Enabled&&rows.SelectedItems[0].Tag is string selected)
                earlier.Text=earlyStops.Label(selected,DateTimeOffset.UtcNow)==""?Ui.T("本轮提前停工…"):Ui.T("取消提前停工");
        };
        earlier.Click+=(_,_)=>{
            if(rows.SelectedItems.Count==1&&rows.SelectedItems[0].Tag is string selected&&activity.TryGetValue(selected,out var item))
            {
                EditEarly(dialog,selected,item);
            }
        };
        var labels=new Dictionary<string,string>();
        int version=-1;
        void RefreshList()
        {
            if(version==activityVersion)return;
            version=activityVersion;
            string? selected=rows.SelectedItems.Count==0?null:rows.SelectedItems[0].Tag as string;
            rows.BeginUpdate();
            rows.Items.Clear();
            foreach(var (key,item) in activity.OrderByDescending(p=>p.Value.Time))
            {
                string session=item.Session[..10];
                if(labels.TryGetValue(item.Session,out var label))session=label+" · "+session;
                if(item.Parent!=null)session=Ui.T("子 · ")+item.Session[..10];
                var rule=earlyStops.Label(key,DateTimeOffset.UtcNow);
                var row=new ListViewItem(new[]{item.Time.LocalDateTime.ToString("HH:mm:ss"),session,key[..6],
                    item.Level switch{StopLevel.First=>Ui.T("一档"),StopLevel.Again=>Ui.T("二档"),_=>"—"},rule==""?item.Status:Ui.T("提前停工 · ")+rule})
                    {Tag=key,ToolTipText=(item.Parent==null?session:Ui.T("父会话 ")+item.Parent[..10]+" · "+session)+"  "+item.Status};
                rows.Items.Add(row);row.Selected=key==selected;
            }
            rows.EndUpdate();
            note.Text=activity.Count==0?Ui.T("本次启动后还没有收到任务事件。"):Ui.T("最近 100 轮。标有「子」的是子任务，悬停可查看父会话。");
        }
        using var lifetime=CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
        dialog.FormClosing+=(_,_)=>lifetime.Cancel();
        names.Click+=async (_,_)=>{
            names.Enabled=false;names.Text=Ui.T("读取中…");
            try
            {
                using var timeout=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
                timeout.CancelAfter(12000);
                var list=await Task.Run(async ()=>{using var client=open();return await client.Recent(timeout.Token);});
                if(dialog.IsDisposed)return;
                foreach(var item in list)labels[item.Fingerprint]=titles[item.Fingerprint]=item.Name;
                version=-1;RefreshList();
                names.Text=Ui.T("刷新会话标题");
            }
            catch{if(!dialog.IsDisposed)names.Text=Ui.T("读取失败，重试");}
            finally{if(!dialog.IsDisposed)names.Enabled=true;}
        };
        dialog.Controls.AddRange([rows,note,names,earlier,close]);DialogStyle(dialog,close);
        StyleButton(names,true);names.FlatAppearance.BorderColor=RuleStrong;
        StyleButton(earlier,true);earlier.FlatAppearance.BorderColor=RuleStrong;
        dialog.CancelButton=close;
        dialog.AutoScaleDimensions=new SizeF(96,96);dialog.AutoScaleMode=AutoScaleMode.Dpi;
        dialog.Shown+=(_,_)=>{
            int i=0;
            foreach(int w in new[]{84,158,70,60,201})rows.Columns[i++].Width=Px(rows,w);
            RefreshList();
        };
        using var timer=new System.Windows.Forms.Timer{Interval=1000};
        DateTimeOffset? lastSample=null;
        timer.Tick+=(_,_)=>{
            if(lastSample!=reading?.Sampled){lastSample=reading?.Sampled;version=-1;}
            RefreshList();
        };
        timer.Start();
        PreviewDialog(dialog);
        activityWindow=dialog;
        try{dialog.ShowDialog(this);}
        finally{activityWindow=null;}
    }
}
