using Microsoft.Win32;
using System.Security.Principal;
using Reserve;

internal static class Program
{
    static string Caption=>Ui.T("卸载 Save My Quota");
    [STAThread]
    static void Main()
    {
        Ui.Initialize();
        ApplicationConfiguration.Initialize();
        using var mutex=new Mutex(true,@"Local\CodexReserve."+WindowsIdentity.GetCurrent().User!.Value,out bool first);
        if(!first){MessageBox.Show(Ui.T("请先从托盘退出 Save My Quota，再卸载。"),Caption);return;}
        var dir=AppContext.BaseDirectory;
        var home=Environment.GetEnvironmentVariable("CODEX_HOME")??Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),".codex");
        if(MessageBox.Show(Ui.F("移除以下目录的程序文件、对应的登录启动项和本程序生成的独立连接配置？\n\n{0}\n\n将撤销此连接保存的复工安排。保留个人设置和配置备份。已安排的检查请在 Codex 中取消。",dir),Caption,MessageBoxButtons.OKCancel,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.OK)return;
        try
        {
            using var key=Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run",true);
            var local=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"CodexReserve");
            if(Directory.Exists(local))
            {
                var scope=Hook.PipeName(Path.Combine(dir,"CodexReserve.exe"));
                File.Delete(Path.Combine(local,scope+".resume"));
                File.Delete(Path.Combine(local,scope+".moved"));
            }
            Cleanup.Remove(dir,home,()=>key?.GetValue("SaveMyQuota",null,RegistryValueOptions.DoNotExpandEnvironmentNames) as string,
                ()=>key!.DeleteValue("SaveMyQuota"));
            MessageBox.Show(Ui.T("已卸载。说明文档及卸载工具保留在原文件夹。"),Caption);
        }
        catch(InvalidDataException){MessageBox.Show(Ui.T("Codex 配置中有自定义连接。请先移除此版本的命令，再卸载。"),Caption);}
        catch{MessageBox.Show(Ui.T("卸载未完成。请检查文件权限、程序目录和文件占用后重试。"),Caption);}
    }
}
