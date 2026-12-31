using System.Drawing.Drawing2D;
using Reserve;

sealed class QuotaView : Control
{
    readonly ProgressBar bar=new(){Minimum=0,Maximum=100,TabStop=false};
    public Window? Window {get;private set;}
    int threshold;
    string countdown="";
    public QuotaView()
    {
        DoubleBuffered=true;
        AccessibleRole=AccessibleRole.Grouping;
        Controls.Add(bar);
        BackColor=MonitorForm.Paper;
    }
    protected override bool ScaleChildren=>false;
    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        float unit=DeviceDpi/96f;
        bar.SetBounds(0,(int)Math.Round(37*unit),(int)Math.Round(314*unit),(int)Math.Round(12*unit));
    }
    public void Update(Window? w,int limit,DateTimeOffset now)
    {
        var span=w?.Reset-now;
        string eta=span is not TimeSpan left?Ui.T("等待新读数"):
            left.TotalDays>=1?Ui.F("{0} 天 {1} 小时后重置",left.Days,left.Hours):
            left.TotalHours>=1?Ui.F("{0} 小时 {1} 分钟后重置",left.Hours,left.Minutes):
            Ui.F("{0} 分钟后重置",Math.Ceiling(left.TotalMinutes));
        if(Window==w && threshold==limit && countdown==eta)return;
        Window=w;threshold=limit;countdown=eta;
        AccessibleName=Ui.F("{0} 余量 {1}%  {2} {3:MM/dd HH:mm}",Text,w?.Remaining.ToString()??Ui.T("未知"),eta,w?.Reset.LocalDateTime);
        bar.AccessibleName=AccessibleName;
        int remaining=Math.Clamp(w?.Remaining??0,0,100);
        if(bar.Value!=remaining)bar.Value=remaining;
        Invalidate();
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g=e.Graphics;
        g.SmoothingMode=SmoothingMode.AntiAlias;
        float scale=DeviceDpi/96f;
        g.ScaleTransform(scale,scale);
        var ink=MonitorForm.Ink;
        var muted=MonitorForm.Muted;
        bool low=Window!=null && threshold>0 && Window.Remaining<=threshold;
        void Write(string text,float size,Color color,float x,float y,float width,float h,bool mono=false,bool right=false,bool bold=false)
        {
            using var font=new Font(mono?"Consolas":"Microsoft YaHei UI",size,bold?FontStyle.Bold:FontStyle.Regular,GraphicsUnit.Pixel);
            using var brush=new SolidBrush(color);
            using var fmt=new StringFormat{Alignment=right?StringAlignment.Far:StringAlignment.Near,
                LineAlignment=StringAlignment.Center,FormatFlags=StringFormatFlags.NoWrap,Trimming=StringTrimming.EllipsisCharacter};
            g.DrawString(text,font,brush,new RectangleF(x,y,width,h),fmt);
        }
        Write(Text,16,ink,0,1,72,30);
        Write(Window is {} value?$"{value.Remaining}%":"—",20,ink,72,0,77,31,true,false,low);
        if(Window is {} time)Write(Ui.F("重置  {0:MM/dd HH:mm}",time.Reset.LocalDateTime),13,ink,144,2,170,29,right:true);
        Write(countdown,12,muted,0,52,305,25);
    }
}

sealed partial class MonitorForm
{
    internal static readonly Color Paper=Color.White,Ink=Color.FromArgb(20,20,19),
        Faint=Color.FromArgb(138,135,127),RuleStrong=Color.FromArgb(200,196,184),Teal=Color.FromArgb(31,77,58),Muted=Color.FromArgb(92,90,84),Rule=Color.FromArgb(226,223,214);
    [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr hwnd,int attribute,ref int value,int size);

    static void PaperWindow(Form form)
    {
        form.BackColor=Paper;
        form.ForeColor=Ink;
        if(!OperatingSystem.IsWindowsVersionAtLeast(10,0,22000))return;
        void Apply(object? sender,EventArgs args)
        {
            void Set(int id,Color c)
            {
                int rgb=ColorTranslator.ToWin32(c);
                DwmSetWindowAttribute(form.Handle,id,ref rgb,sizeof(int));
            }
            int corners=1;DwmSetWindowAttribute(form.Handle,33,ref corners,sizeof(int)); // DWMWCP_DONOTROUND
            Set(34,Rule);Set(35,Paper);Set(36,Ink);
        }
        form.HandleCreated+=Apply;
        if(form.IsHandleCreated)Apply(null,EventArgs.Empty);
    }

    static int Px(Control c,float size)=>Math.Max(1,(int)Math.Round(size*c.DeviceDpi/96f));
    static void StyleButton(Button b,bool primary=false)
    {
        b.FlatStyle=FlatStyle.Flat;
        b.UseVisualStyleBackColor=false;
        b.Cursor=Cursors.Hand;
        b.BackColor=Paper;
        b.FlatAppearance.BorderColor=Ink;
        b.FlatAppearance.BorderSize=primary?Px(b,1):0;
        b.FlatAppearance.MouseOverBackColor=primary?Color.FromArgb(239,236,228):Paper;
        b.FlatAppearance.MouseDownBackColor=b.FlatAppearance.MouseOverBackColor;
        b.ForeColor=primary?Ink:Muted;
    }
    static void ButtonEvents(Button b)
    {
        b.MouseEnter+=(_,_)=>b.ForeColor=Ink;
        b.MouseLeave+=(_,_)=>b.ForeColor=b.FlatAppearance.BorderSize>0?Ink:Muted;
        b.DpiChangedAfterParent+=(_,_)=>{if(b.FlatAppearance.BorderSize>0)b.FlatAppearance.BorderSize=Px(b,1);};
    }
    static void DialogStyle(Form form,Button? primary=null)
    {
        PaperWindow(form);
        foreach(Control c in form.Controls)
        {
            if(c is Button b){StyleButton(b,b==primary);ButtonEvents(b);}
            if(c is TextBox t){t.BorderStyle=BorderStyle.None;t.BackColor=Paper;t.ForeColor=Ink;}
        }
    }

    sealed class PaperCheck:CheckBox
    {
        protected override void OnPaint(PaintEventArgs e)
        {
            var g=e.Graphics;
            g.Clear(Paper);
            int side=Px(this,13),top=(Height-side)/2;
            var box=new Rectangle(0,top,side,side);
            using var pen=new Pen(Focused?Teal:RuleStrong,Px(this,1)){Alignment=PenAlignment.Inset};
            if(Checked)
            {
                using var brush=new SolidBrush(Ink);
                g.FillRectangle(brush,box);
                g.SmoothingMode=SmoothingMode.AntiAlias;
                using var check=new Pen(Paper,Px(this,1.6f));
                g.DrawLines(check,new PointF[]{new(side*.2f,top+side*.5f),new(side*.42f,top+side*.73f),new(side*.82f,top+side*.26f)});
            }
            else g.DrawRectangle(pen,box);
            int x=Px(this,21);
            TextRenderer.DrawText(g,Text,Font,new Rectangle(x,0,Width-x,Height),Enabled?Ink:Muted,
                TextFormatFlags.VerticalCenter|TextFormatFlags.SingleLine|TextFormatFlags.NoPadding);
            if(Focused && ShowFocusCues)ControlPaint.DrawFocusRectangle(g,ClientRectangle,Teal,Paper);
        }
    }

    static readonly Color PendingInk=Color.FromArgb(0,89,190), InvalidInk=Color.FromArgb(184,23,37);
    readonly Panel[] limitLines={new(),new()};
    sealed class PercentEdit:TextBox
    {
        public event Action? Commit;
        protected override bool ProcessCmdKey(ref Message msg,Keys keyData)
        {
            if(keyData!=Keys.Enter)return base.ProcessCmdKey(ref msg,keyData);
            // Ignore auto-repeat while the user holds Enter.
            if((msg.LParam.ToInt64() & (1L<<30))==0)Commit?.Invoke();
            return true;
        }
        public int Value
        {
            get=>TextLength is >0 and <=3 && Text.All(char.IsAsciiDigit) &&
                int.TryParse(Text,out int v) && v<=100?v:-1;
            set=>Text=value.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            if(e.Modifiers==Keys.None && e.KeyCode is Keys.Up or Keys.Down)
            {
                if(Value>=0){Value=Math.Clamp(Value+(e.KeyCode==Keys.Up?1:-1),0,100);SelectAll();}
                e.SuppressKeyPress=true;
                return;
            }
            base.OnKeyDown(e);
        }
    }
    void PaintLimit(int index)
    {
        var input=limits[index];
        bool changed=input.Value!=(index==0?policy.Five:policy.Week);
        input.ForeColor=input.Value<0?InvalidInk:changed?PendingInk:Ink;
        var line=limitLines[index];
        line.BackColor=changed?input.ForeColor:input.Focused?Ink:RuleStrong;
        line.Height=Px(this,changed?2:1);
    }

    sealed class PaperNumber:NumericUpDown
    {
        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            foreach(Control c in Controls)
            {
                if(c is TextBox) {c.Left=0;c.Width=ClientSize.Width;}
                else c.Visible=false;
            }
        }
    }

    sealed class StatusLine:Label
    {
        protected override void OnPaint(PaintEventArgs e)
        {
            const TextFormatFlags flags=TextFormatFlags.NoPadding|TextFormatFlags.NoPrefix;
            var line=Text.Replace("\n","   ");
            bool fits=TextRenderer.MeasureText(e.Graphics,line,Font,Size.Empty,flags).Width<=Width;
            TextRenderer.DrawText(e.Graphics,fits?line:Text,Font,ClientRectangle,ForeColor,flags|TextFormatFlags.WordBreak);
        }
    }
    void MeasureHistory()
    {
        int width=0;
        foreach(string row in history.Items)
            if(row.Length>8 && row[2]==':')
                width=Math.Max(width,Px(history,72)+TextRenderer.MeasureText(row[8..].TrimStart(),history.Font).Width);
        history.HorizontalExtent=width;
    }
    void HistoryStyle()
    {
        history.DrawMode=DrawMode.OwnerDrawFixed;
        void ResizeRows()
        {
            history.ItemHeight=Px(history,24);
            MeasureHistory();
        }
        ResizeRows();
        history.DpiChangedAfterParent+=(_,_)=>ResizeRows();
        history.DrawItem+=(_,e)=>{
            if(e.Index<0 || e.Index>=history.Items.Count)return;
            var text=history.Items[e.Index]?.ToString()??"";
            var r=e.Bounds;
            bool selected=(e.State&DrawItemState.Selected)!=0;
            using var brush=new SolidBrush(selected?Rule:Paper);
            e.Graphics.FillRectangle(brush,r);
            const TextFormatFlags flags=TextFormatFlags.SingleLine|TextFormatFlags.VerticalCenter|TextFormatFlags.NoPadding|TextFormatFlags.NoPrefix;
            if(text.Length>8 && text[2]==':' && text[5]==':')
            {
                using var mono=new Font("Consolas",9);
                TextRenderer.DrawText(e.Graphics,text[..8],mono,r,selected?Muted:Faint,flags);
                r.X+=Px(history,72);
                text=text[8..].TrimStart();
            }
            TextRenderer.DrawText(e.Graphics,text,history.Font,r,Muted,flags);
            e.DrawFocusRectangle();
        };
    }

    readonly List<Control>[] sections={new(),new()};
    readonly Button[] navigation={new(),new()};
    readonly QuotaView[] gauges={new(),new()};
    readonly Button resume=new(),save=new();
    readonly PaperCheck startup=new(){AutoCheck=false};
    readonly Panel underline=new(), targetLine=new(){BackColor=RuleStrong};
    readonly Label toolsFeedback=new();
    bool weeklyView;
    readonly List<Control> fiveControls=new();
    readonly Dictionary<Control,int> lowerControls=new();
    int page;
    const int DashboardWidth=480;
    void SizePage()
    {
        // A minimized window can expose its icon width. Never persist that width as the restore bounds.
        if(WindowState!=FormWindowState.Normal)return;
        int height=page==1?Px(this,564):string.IsNullOrWhiteSpace(feedback.Text)
            ?save.Bottom+Px(this,15):feedback.Bottom+Px(this,9);
        var size=new Size(Px(this,DashboardWidth),height);
        if(ClientSize!=size)ClientSize=size;
    }
    void ScopeLayout()
    {
        foreach(var c in fiveControls)c.Visible=page==0&&!weeklyView;
        foreach(var (c,top) in lowerControls)c.Top=Px(this,top-(weeklyView?87:0));
        bool scoped=single.Checked;
        target.Visible=targetLine.Visible=selectRecent.Visible=page==0 && scoped;
        int y=scoped?targetLine.Bottom+Px(this,14):single.Bottom+Px(this,9);
        save.Top=resume.Top=y;
        feedback.Visible=page==0 && !string.IsNullOrWhiteSpace(feedback.Text);
        feedback.Top=save.Bottom+Px(this,9);
        feedback.Height=Px(this,feedback.Text.Length>32?46:24);
        SizePage();
    }
    internal void Page(int next)
    {
        SuspendLayout();
        page=next;
        underline.Left=navigation[page].Left;
        underline.Height=Px(this,1.5f);
        for(int i=0;i<2;i++)
        {
            navigation[i].ForeColor=i==page?Ink:Muted;
            foreach(var item in sections[i])item.Visible=i==page;
        }
        ScopeLayout();
        if(Visible && StartPosition!=FormStartPosition.Manual)
        {
            var area=Screen.FromControl(this).WorkingArea;
            if(Bottom>area.Bottom) Top=Math.Max(area.Top,area.Bottom-Height);
        }
        ResumeLayout();
    }
    void Dashboard()
    {
        DoubleBuffered=true;
        Text="Save My Quota";
        ClientSize=new Size(DashboardWidth,470);
        PaperWindow(this);
        Icon=Icon.ExtractAssociatedIcon(Environment.ProcessPath!)??SystemIcons.Shield;
        tray.Icon=Icon;
        void Put(Control c,int tab,int x,int y,int w,int h,string? text=null)
        {
            if(text!=null)c.Text=text;
            c.SetBounds(x,y,w,h);
            if(c is Button b)
            {
                StyleButton(b,b==save);
                ButtonEvents(b);
                if(tab>=0){b.FlatAppearance.BorderSize=1;b.FlatAppearance.BorderColor=b==save?Ink:RuleStrong;b.ForeColor=Ink;}
            }
            Controls.Add(c);
            if(tab>=0)sections[tab].Add(c);
        }
        void RuleAt(int tab,int y)=>Put(new Panel{BackColor=Rule},tab,20,y,440,1);
        void Caption(int tab,string s,int x,int y,int w)=>Put(new Label{ForeColor=Muted,TextAlign=ContentAlignment.MiddleLeft,
            Font=new Font(Font.FontFamily,9)},tab,x,y,w,24,s);
        Put(new Label{Font=new Font("Segoe UI",12),TextAlign=ContentAlignment.MiddleLeft},-1,18,6,183,39,"Save My Quota");
        RuleAt(-1,50);
        underline.BackColor=Ink;
        Put(underline,-1,268,49,96,2);
        underline.BringToFront();
        for(int i=0;i<2;i++)
        {
            int index=i;
            Put(navigation[i],-1,268+96*i,6,96,39,i==0?Ui.T("额度保护"):Ui.T("设置与记录"));
            navigation[i].MouseLeave+=(_,_)=>navigation[index].ForeColor=page==index?Ink:Muted;
            navigation[i].Click+=(_,_)=>Page(index);
        }
        connection.Font=new Font(Font.FontFamily,9);
        Put(connection,0,20,67,284,25,Ui.T("正在检查 Codex 连接…"));
        Put(hook,0,308,58,152,32,Ui.T("检查中"));
        enabled.Name="protect";
        Put(enabled,0,22,99,433,28);
        for(int i=0;i<2;i++)
        {
            int from=sections[0].Count;
            int y=132+i*87;
            string title=i==0?Ui.T("5 小时"):Ui.T("每周");
            Put(gauges[i],0,20,y,314,84,title);
            Caption(0,Ui.T("停工线"),354,y+3,90);
            var n=limits[i];
            n.BorderStyle=BorderStyle.None;n.BackColor=Paper;n.ForeColor=Ink;
            n.Font=new Font("Consolas",12);n.TextAlign=HorizontalAlignment.Center;
            Put(n,0,355,y+33,72,24);
            n.AccessibleName=title+Ui.T("剩余百分比，0 表示关闭");
            Caption(0,"%",435,y+30,25);
            int index=i;
            var line=limitLines[index];
            Put(line,0,355,y+56,72,1);
            if(i==0)fiveControls.AddRange(sections[0].Skip(from));
            n.Commit+=()=>{
                if(page==0&&Dirty&&!InvalidLimit&&save.Enabled)save.PerformClick();
            };
            n.Enter+=(_,_)=>PaintLimit(index);
            n.Leave+=(_,_)=>PaintLimit(index);
        }
        RuleAt(0,304);
        state.Font=new Font(Font.FontFamily,9);
        Put(state,0,20,314,306,25);
        Caption(0,Ui.T("0 表示关闭"),354,279,106);
        cards.Font=new Font(Font.FontFamily,8.5f);cards.ForeColor=Muted;
        Put(cards,0,316,310,144,41);
        Put(single,0,22,343,267,26,Ui.T("只保护指定会话"));
        target.BorderStyle=BorderStyle.None;target.BackColor=Paper;target.ForeColor=Ink;
        Put(target,0,22,380,308,24);
        Put(targetLine,0,22,403,308,1);
        target.Enter+=(_,_)=>targetLine.BackColor=Ink;
        target.Leave+=(_,_)=>targetLine.BackColor=RuleStrong;
        target.AccessibleName=Ui.T("目标会话 UUID");
        Put(selectRecent,0,338,372,122,32,Ui.T("选择会话…"));
        foreach(var c in sections[0].Where(c=>c.Top>=210&&!fiveControls.Contains(c)))lowerControls[c]=c.Top;
        Put(resume,0,20,378,222,35,Ui.T("自动复工设置…"));
        Put(save,0,308,378,152,35,Ui.T("保存设置"));
        feedback.TextChanged+=(_,_)=>{
            feedback.ForeColor=feedback.Text.StartsWith(Ui.T("已开启额度保护"))?Teal:Ink;
            ScopeLayout();
        };
        feedback.Font=new Font(Font.FontFamily,9);feedback.ForeColor=Muted;
        Put(feedback,0,20,422,440,45);

        Put(startup,1,22,65,258,32,Ui.T("随 Codex 启动"));
        var engine=new Button();
        Put(engine,1,303,64,157,34,Ui.T("Codex 连接…"));
        engine.Click+=(_,_)=>ConnectionOptions();
        StartupText();
        startup.Click+=(_,_)=>ToggleStartup();
        RuleAt(1,109);
        Caption(1,Ui.T("保护与复工"),20,117,220);
        Caption(1,Ui.T("停工记录"),20,246,150);
        var tasks=new Button();
        Put(tasks,1,321,240,139,33,Ui.T("近期任务…"));
        tasks.Click+=(_,_)=>BeginInvoke(new Action(ShowActivity));
        recent.Font=new Font(Font.FontFamily,9);recent.ForeColor=Muted;
        Put(recent,1,20,276,440,24);
        history.Font=new Font(Font.FontFamily,9);
        history.BackColor=Paper;history.ForeColor=Ink;history.HorizontalScrollbar=true;history.BorderStyle=BorderStyle.None;
        history.Items.Add(Ui.T("  还没有发送过停工请求"));
        HistoryStyle();
        RuleAt(1,230);
        Put(history,1,22,305,436,92);
        RuleAt(1,402);
        var cancel=new Button();
        Put(challengeButton,1,20,189,211,32,Ui.T("测试停工（可选）"));
        Put(cancel,1,249,189,211,32,Ui.T("取消自动复工"));
        cancel.Click+=(_,_)=>CancelResume();
        toolsFeedback.Font=new Font(Font.FontFamily,9);toolsFeedback.ForeColor=Muted;
        Put(toolsFeedback,1,20,409,440,52);
        var advanced=new Button();
        Put(advanced,1,20,146,211,34,Ui.T("分级与临时保护…"));
        var manage=new Button();
        Put(manage,1,249,146,211,34,Ui.T("自动复工设置…"));
        manage.Click+=(_,_)=>ArrangeResume();
        advanced.Click+=(_,_)=>ProtectionOptions();
        var exit=new Button();
        Put(exit,1,376,521,84,32,Ui.T("退出程序"));
        RuleAt(1,466);
        Caption(1,"Save My Quota  "+Bundle.Current,20,482,280);
        Put(updateButton,1,308,477,152,35,Ui.T("检查更新"));
        updateButton.Click+=(_,_)=>RunUpdate();
        void Contact(string text,string address,int x,int width)
        {
            var link=new LinkLabel{LinkColor=Muted,ActiveLinkColor=Ink,VisitedLinkColor=Muted,
                TextAlign=ContentAlignment.MiddleLeft,Font=new Font(Font.FontFamily,9),AccessibleName=text};
            Put(link,1,x,525,width,24,text);
            link.LinkClicked+=(_,_)=>{
                try{System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(address){UseShellExecute=true});}
                catch{toolsFeedback.Text=Ui.T("无法打开 ")+text;}
            };
        }
        Contact(Ui.T("GitHub 仓库"),"https://github.com/Dlochon/SaveMyQuota",20,80);
        Contact("my@dlochon.com","mailto:my@dlochon.com",104,145);
        var language=new Button{AccessibleName="Language / 语言"};
        Put(language,1,255,521,112,32,Ui.T("语言")+" ▾");
        var languages=new ContextMenuStrip();
        foreach(var (key,label) in new[]{("auto",Ui.T("跟随系统")),("zh","简体中文"),("en","English")})
        {
            var item=new ToolStripMenuItem(label){Checked=Ui.Preference==key,Tag=key};
            item.Click+=(_,_)=>{
                try
                {
                    Ui.Save(key,folder);
                    foreach(ToolStripMenuItem option in languages.Items)option.Checked=option==item;
                    toolsFeedback.Text=Ui.T("语言已保存。请从托盘退出并重新打开本程序。");
                }
                catch{toolsFeedback.Text=Ui.T("无法保存语言设置。");}
            };
            languages.Items.Add(item);
        }
        language.Click+=(_,_)=>languages.Show(language,0,language.Height);
        language.Disposed+=(_,_)=>languages.Dispose();
        single.CheckedChanged+=(_,_)=>{target.Enabled=single.Checked;ScopeLayout();if(!single.Checked){target.Clear();picked=null;}Hint();};
        target.TextChanged+=(_,_)=>{if(target.TextLength!=0){picked=null;Hint();}};
        enabled.CheckedChanged+=(_,_)=>SaveCaption();
        foreach(var n in limits)n.TextChanged+=(_,_)=>SaveCaption();
        single.CheckedChanged+=(_,_)=>SaveCaption();
        target.TextChanged+=(_,_)=>SaveCaption();
        selectRecent.Click+=(_,_)=>ChooseSession();
        challengeButton.Click+=(_,_)=>StartCheck();
        hook.Click+=async (_,_)=>await Connect();
        exit.Click+=(_,_)=>Quit();
        save.Click+=(_,_)=>Save();
        resume.Click+=(_,_)=>ArrangeResume();
        Page(0);
    }
    bool InvalidLimit=>limits.Any(n=>n.Value<0);
    bool Dirty=>policy.Enabled!=enabled.Checked||policy.Five!=limits[0].Value||policy.Week!=limits[1].Value||
        single.Checked!=(policy.Target!=null)||single.Checked&&(picked!=null||target.TextLength!=0);
    void SaveCaption()
    {
        bool connect=enabled.Checked&&review!=Review.Ready;
        PaintLimit(0);
        PaintLimit(1);
        save.FlatAppearance.BorderColor=InvalidLimit?RuleStrong:Dirty?PendingInk:Ink;
        save.BackColor=Dirty&&!InvalidLimit?Color.FromArgb(207,231,255):Paper;
        save.FlatAppearance.MouseOverBackColor=Dirty?Color.FromArgb(178,216,255):Color.FromArgb(239,236,228);
        save.FlatAppearance.MouseDownBackColor=save.FlatAppearance.MouseOverBackColor;
        save.Enabled=!reviewing&&!InvalidLimit&&(Dirty||connect);
        save.Text=connect?Ui.T("连接并启用保护"):!Dirty?Ui.T("已保存"):enabled.Checked?(policy.Enabled?Ui.T("保存更改"):Ui.T("保存并启用保护")):policy.Enabled?Ui.T("关闭保护并保存"):Ui.T("保存设置");
        if(Dirty&&(feedback.Text.StartsWith(Ui.T("已开启额度保护"))||feedback.Text.StartsWith(Ui.T("已保存"))||
            feedback.Text.StartsWith(Ui.T("第二档已保存"))))feedback.Text="";
        if(IsHandleCreated)RefreshState();
    }
    void StartupText()
    {
        try {startup.Checked=Companion.Enabled();}
        catch {startup.Text=Ui.T("无法读取登录启动设置");startup.Enabled=false;}
    }
    void ToggleStartup()
    {
        try
        {
            bool enable=!Companion.Enabled();
            if(enable && MessageBox.Show(this,Ui.T("将在你的 Windows 登录启动项中添加 Save My Quota。登录后在后台等待商店版 Codex 打开，再开始监控。"),Ui.T("随 Codex 启动"),MessageBoxButtons.OKCancel,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.OK)return;
            Companion.Set(enable);
            toolsFeedback.Text=enable?Ui.T("已开启，下次登录生效。"):Ui.T("已关闭随 Codex 启动。");
        }
        catch {toolsFeedback.Text=Ui.T("无法更改启动项。请检查权限或其他版本的同名设置。");}
        StartupText();
    }
}
