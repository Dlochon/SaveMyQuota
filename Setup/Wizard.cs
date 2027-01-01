using System;
using System.IO;
using System.Drawing;
using System.Windows.Forms;
using System.Diagnostics;
using System.Threading;
using System.Globalization;
using System.Security.Principal;
using System.Runtime.InteropServices;

[assembly:System.Reflection.AssemblyProduct("Save My Quota")]
[assembly:System.Reflection.AssemblyTitle("Save My Quota Setup")]
internal sealed class Wizard : Form
{
    [DllImport("user32.dll")] static extern bool SetProcessDPIAware();
    readonly bool zh;
    readonly CheckBox desktop=new CheckBox{Checked=true};
    readonly Button action=new Button();
    readonly Button cancel=new Button();
    readonly Label state=new Label();
    bool ready,installed,busy;
    string root=Registration.Root;
    readonly Button change=new Button();
    readonly TextBox location=new TextBox();
    readonly Label heading=new Label();
    readonly ProgressBar progress=new ProgressBar();
    readonly System.Windows.Forms.Timer timer=new System.Windows.Forms.Timer{Interval=1000};
    int remaining;
    readonly float scale;
    int Px(int value){return (int)Math.Round(value*scale);}
    string T(string cn,string en){return zh?cn:en;}
    void Add(Control c,string text,int x,int y,int w,int h)
    {
        c.Text=text;c.SetBounds(Px(x),Px(y),Px(w),Px(h));Controls.Add(c);
    }
    internal Wizard(bool chinese)
    {
        zh=chinese;
        SuspendLayout();
        AutoScaleMode=AutoScaleMode.None;
        using(var graphics=Graphics.FromHwnd(IntPtr.Zero))scale=graphics.DpiX/96f;
        Text=T("安装 Save My Quota","Install Save My Quota");
        StartPosition=FormStartPosition.CenterScreen;
        MaximizeBox=false;MinimizeBox=false;FormBorderStyle=FormBorderStyle.FixedDialog;
        ClientSize=new Size(Px(504),Px(320));BackColor=Color.White;ForeColor=Color.FromArgb(20,20,19);
        Font=new Font(zh?"Microsoft YaHei UI":"Segoe UI",10);
        Icon=Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        Add(new PictureBox{Image=Icon.ToBitmap(),SizeMode=PictureBoxSizeMode.Zoom},"",22,20,32,32);
        Add(new Label{Font=new Font("Segoe UI",16)},"Save My Quota",64,19,222,36);
        Add(new Label{ForeColor=Color.DimGray,TextAlign=ContentAlignment.MiddleRight},Build.Version,286,21,194,30);
        Add(new Label{BackColor=Color.Gainsboro},"",24,68,456,1);
        Add(heading,T("安装位置（仅当前用户）","Install for this Windows user"),23,85,452,22);
        location.ReadOnly=true;location.TabStop=false;location.BackColor=Color.White;
        location.BorderStyle=BorderStyle.None;location.Multiline=true;
        location.AccessibleName=T("安装位置","Location");
        Add(location,root,24,113,344,46);
        Shown+=(s,e)=>FitPath();
        Add(change,T("更改…","Change…"),378,113,102,36);
        Add(progress,"",24,144,456,18);
        progress.Visible=false;
        change.Click+=Choose;
        Add(desktop,T("同时在桌面创建快捷方式","Also create a desktop shortcut"),24,162,456,26);
        Add(state,"",22,201,460,47);
        foreach(var b in new[]{change,cancel,action})
        {
            b.FlatStyle=FlatStyle.Flat;b.FlatAppearance.MouseOverBackColor=Color.WhiteSmoke;
            b.FlatAppearance.MouseDownBackColor=Color.Gainsboro;b.Cursor=Cursors.Hand;
        }
        cancel.FlatAppearance.BorderColor=Color.LightGray;
        Add(cancel,T("取消","Cancel"),202,260,110,38);
        Add(action,"",324,260,156,38);
        cancel.Click+=(s,e)=>Close();
        timer.Tick+=(s,e)=>{if(--remaining<=0)Close();else Countdown();};
        Disposed+=(s,e)=>timer.Dispose();
        FormClosing+=(s,e)=>{if(busy&&e.CloseReason==CloseReason.UserClosing)e.Cancel=true;};
        CancelButton=cancel;AcceptButton=action;
        action.Click+=ClickAction;
        ActiveControl=desktop;
        RefreshRuntime();
        Activated+=(s,e)=>{if(!installed&&!busy)RefreshRuntime();};
        ResumeLayout(true);
    }
    void RefreshRuntime()
    {
        try{ready=Install.Runtime();}catch{ready=false;}
        state.Text=ready?T("安装后可从开始菜单打开。","You can open the app from the Start menu.")
            :T("请先安装 .NET 8 桌面运行时 (x64)，然后回到这里。","Install .NET 8 Desktop Runtime (x64), then return here.");
        action.Text=ready?T("安装","Install"):T("获取运行时","Get .NET 8");
    }
    void FitPath()
    {
        location.ScrollBars=ScrollBars.None;
        if(location.GetLineFromCharIndex(location.TextLength-1)>1)location.ScrollBars=ScrollBars.Vertical;
    }
    void Choose(object sender,EventArgs args)
    {
        using(var picker=new FolderBrowserDialog{Description=T("选择安装位置，程序会放在 Save My Quota 文件夹中。","Choose a location for the Save My Quota folder."),SelectedPath=Path.GetDirectoryName(root)})
        {
            if(picker.ShowDialog(this)!=DialogResult.OK)return;
            try
            {
                root=Install.Destination(picker.SelectedPath);
                location.Text=root;FitPath();
            }
            catch{MessageBox.Show(this,T("请选择本地硬盘上的较短路径，避开链接、% 和 !。","Choose a short local path without links, % or !."),Text);}
        }
    }
    void Countdown()
    {
        state.Text=string.Format(T("可从开始菜单打开。窗口将在 {0} 秒后关闭。","Open from the Start menu. Closing in {0} seconds."),remaining);
    }
    void SetBar(int value)
    {
        // Win32 animates increases, but draws a backward step immediately.
        progress.Maximum=101;
        progress.Value=value+1;
        progress.Value=value;
        progress.Maximum=100;
        progress.Update();
    }
    internal void ShowProgress(int value)
    {
        if(IsDisposed||installed)return;
        busy=value<100;installed=!busy;
        desktop.Visible=location.Visible=change.Visible=false;
        cancel.Enabled=action.Enabled=installed;
        heading.Font=new Font(Font.FontFamily,14);
        heading.Height=Px(46);
        heading.Text=installed?T("✓  安装完成","✓  Installation complete"):T("正在安装…","Installing…");
        progress.Visible=true;SetBar(value);
        state.Text=value<80?T("正在解压程序文件","Extracting files"):T("正在设置快捷方式","Creating shortcuts");
        if(!installed)return;
        heading.ForeColor=Color.FromArgb(21,103,48);
        action.Text=T("打开","Open");cancel.Text=T("关闭","Close");
        remaining=5;Countdown();timer.Start();
    }
    async void ClickAction(object sender,EventArgs args)
    {
        try
        {
            if(installed)
            {
                timer.Stop();
                Process.Start(new ProcessStartInfo(Path.Combine(root,Registration.Entry)){WorkingDirectory=root,UseShellExecute=false});
                Close();return;
            }
            if(!ready){Process.Start("https://dotnet.microsoft.com/download/dotnet/8.0");return;}
            using(var current=Microsoft.Win32.Registry.CurrentUser.OpenSubKey(Registration.Key))
                if(current!=null){MessageBox.Show(this,T("已安装 Save My Quota。请在应用内更新，或先卸载再更换位置。","Already installed. Update in the app or uninstall before changing locations."),Text);return;}
            bool preserve=Install.Leftovers(root,Registration.Key);
            if(preserve&&!Remnants.OriginalOnly(root))
            {
                if(MessageBox.Show(this,T("发现额外文件或无法核实的旧文件。保留原目录为备份，再安装？","Some files are extra or unverified. Keep the folder as a backup and install?"),
                    Text,MessageBoxButtons.OKCancel,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.OK)return;
            }
            else if(Directory.Exists(root))
            {
                MessageBox.Show(this,T("文件夹已存在，请点“更改”选择其他位置。","Folder already exists. Select Change to choose another location."),Text);return;
            }
            bool first;
            using(var guard=new Mutex(true,@"Local\CodexReserve."+WindowsIdentity.GetCurrent().User.Value,out first))
            {
                if(!first){MessageBox.Show(this,T("请先从托盘退出正在运行的 Save My Quota。","Exit Save My Quota from the tray first."),Text);return;}
                bool shortcut=desktop.Checked;
                ShowProgress(0);
                IProgress<int> report=new Progress<int>(value=>{
                    if(!busy||IsDisposed||value>=100)return;
                    SetBar(value);
                    if(value>=85)state.Text=T("正在设置快捷方式","Creating shortcuts");
                });
                await System.Threading.Tasks.Task.Run(()=>Install.Run(root,Registration.Key,
                    Environment.GetFolderPath(Environment.SpecialFolder.Programs),
                    Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),shortcut,preserve,report.Report));
            }
            ShowProgress(100);
        }
        catch(Exception e)
        {
            if(!installed)
            {
                busy=false;progress.Visible=false;
                desktop.Visible=location.Visible=change.Visible=cancel.Enabled=action.Enabled=true;
                heading.Font=Font;heading.Height=Px(22);
                heading.Text=T("安装位置（仅当前用户）","Install for this Windows user");
                RefreshRuntime();
            }
            MessageBox.Show(this,T("操作未完成。请检查文件夹写入权限和快捷方式。","Check folder permissions and shortcut names.")+"\n"+e.Message,Text);
        }
    }
    internal static void EnableDpi(){SetProcessDPIAware();}
    [STAThread] static void Main()
    {
        EnableDpi();Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.Run(new Wizard(CultureInfo.CurrentUICulture.TwoLetterISOLanguageName=="zh"));
    }
}
