using System.Diagnostics;
using Microsoft.Win32;

internal static class Companion
{
    const string Key=@"Software\Microsoft\Windows\CurrentVersion\Run";
    const string Name="SaveMyQuota";
    static string Command=>"\""+Environment.ProcessPath+"\" --follow";
    public static bool Enabled()
    {
        using var key=Registry.CurrentUser.OpenSubKey(Key);
        return key?.GetValue(Name) as string==Command;
    }
    public static void Set(bool enable)
    {
        if(Command.Length>260 || !Path.IsPathFullyQualified(Environment.ProcessPath!)) throw new IOException();
        using var key=Registry.CurrentUser.OpenSubKey(Key,true) ?? throw new IOException();
        var existing=key.GetValue(Name);
        if(existing!=null && !Equals(existing,Command)) throw new IOException("Different startup entry");
        if(enable) key.SetValue(Name,Command,RegistryValueKind.String);
        else key.DeleteValue(Name,false);
        if(Enabled()!=enable) throw new IOException();
    }
    internal static bool Matches(string? path)
    {
        if(string.IsNullOrEmpty(path) || !Path.IsPathFullyQualified(path)) return false;
        var file=new FileInfo(path);
        return (file.Name.Equals("ChatGPT.exe",StringComparison.OrdinalIgnoreCase) ||
                file.Name.Equals("Codex.exe",StringComparison.OrdinalIgnoreCase)) &&
            file.Directory?.Name.Equals("app",StringComparison.OrdinalIgnoreCase)==true &&
            file.Directory.Parent?.Name.StartsWith("OpenAI.Codex_",StringComparison.OrdinalIgnoreCase)==true &&
            file.Directory.Parent.Parent?.Name.Equals("WindowsApps",StringComparison.OrdinalIgnoreCase)==true;
    }
    public static bool DesktopOpen()
    {
        using var self=Process.GetCurrentProcess();
        foreach(string name in new[]{"ChatGPT","Codex"})
        {
            bool found=false;
            foreach(var p in Process.GetProcessesByName(name))
            using(p)
            {
                try {if(!found && p.SessionId==self.SessionId && Matches(p.MainModule?.FileName)) found=true;}
                catch(Exception ex) when(ex is System.ComponentModel.Win32Exception or InvalidOperationException or NotSupportedException){}
            }
            if(found) return true;
        }
        return false;
    }
}
