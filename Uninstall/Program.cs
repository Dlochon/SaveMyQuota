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
        var dir=Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
        var root=Directory.GetParent(dir)?.FullName;
        string? entry=null;
        if(root!=null&&Path.GetFileName(dir)=="Resources")
        {
            var publicExe=Path.Combine(root,Registration.Entry);
            var original=Path.Combine(dir,"Update","Entry.exe");
            if(File.Exists(publicExe)&&File.Exists(original))
            {
                if(new[]{root,dir,publicExe,Path.GetDirectoryName(original)!,original}.Any(f=>File.GetAttributes(f).HasFlag(FileAttributes.ReparsePoint))
                   ||Registration.Digest(publicExe)!=Registration.Digest(original))
                {MessageBox.Show(Ui.T("卸载未完成。请检查文件权限、程序目录和文件占用后重试。"),Caption);return;}
                entry=publicExe;
            }
        }
        var home=Environment.GetEnvironmentVariable("CODEX_HOME")??Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),".codex");
        if(MessageBox.Show(Ui.F("卸载 Save My Quota？\n\n{0}\n\n将自动退出本程序，移除对应的启动项和连接，取消后续自动复工。已发给 Codex 的消息无法撤回。",entry==null?dir:root!),Caption,MessageBoxButtons.OKCancel,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.OK)return;
        try
        {
            using var mutex=new Mutex(false,@"Local\CodexReserve."+WindowsIdentity.GetCurrent().User!.Value);
            if(!Cleanup.Acquire(mutex,Path.Combine(dir,"CodexReserve.exe")))
            {
                MessageBox.Show(Ui.T("未能退出此安装位置的程序。请检查是否有其他版本运行，再重试。"),Caption);return;
            }
            Dictionary<string,string>? verified=null;
            try{verified=Remnants.Verified(dir,entry!=null);}
            catch(Exception ex) when(ex is not OutOfMemoryException){ /* Never delete unverified extras. */ }
            using var key=Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run",true);
            var local=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"CodexReserve");
            if(Directory.Exists(local))
            {
                if(File.GetAttributes(local).HasFlag(FileAttributes.ReparsePoint))throw new IOException();
                var scope=Hook.PipeName(Path.Combine(dir,"CodexReserve.exe"));
                File.Delete(Path.Combine(local,scope+".resume"));
                File.Delete(Path.Combine(local,scope+".moved"));
                foreach(var marker in Directory.EnumerateFiles(local,"CodexReserve.v5.*.moved"))
                {
                    var info=new FileInfo(marker);
                    if(!info.Attributes.HasFlag(FileAttributes.ReparsePoint)&&info.Length==scope.Length&&
                       System.Text.RegularExpressions.Regex.IsMatch(info.Name,@"^CodexReserve\.v5\.[0-9A-F]{24}\.moved$")&&
                       File.ReadAllText(marker)==scope)File.Delete(marker);
                }
                if(!Directory.EnumerateFileSystemEntries(local).Any())Directory.Delete(local,false);
            }
            Cleanup.Remove(dir,home,()=>key?.GetValue("SaveMyQuota",null,RegistryValueOptions.DoNotExpandEnvironmentNames) as string,
                ()=>key!.DeleteValue("SaveMyQuota"),entry);
            if(entry!=null)
            {
                Registration.Remove(root!,Registration.Key,Environment.GetFolderPath(Environment.SpecialFolder.Programs),
                        Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory));
                File.Delete(entry);
                File.Delete(Path.Combine(dir,"Update","Entry.exe"));
            }
            if(verified==null)
                MessageBox.Show(Ui.T("已卸载主程序。无法验证的文件已保留。"),Caption);
            else
            {
                using var helper=Cleanup.Finish(dir,entry!=null,verified,Environment.ProcessId,
                    Ui.T("已卸载。"),Ui.T("已卸载主程序。已保留额外、被修改或占用的文件。"));
            }
        }
        catch(InvalidDataException){MessageBox.Show(Ui.T("卸载暂停。无法安全移除 hooks.json 中的自定义命令，已保留配置和程序文件。"),Caption);}
        catch{MessageBox.Show(Ui.T("卸载未完成。请检查文件权限、程序目录和文件占用后重试。"),Caption);}
    }
}
