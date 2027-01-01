using System;
using System.IO;
using System.Security.Cryptography;
using Microsoft.Win32;

// Shared between the standalone .NET Framework setup and the .NET 8 uninstaller.
internal static class Registration
{
    internal const string Product="Save My Quota";
    internal const string Entry=Product+".exe";
    internal const string Key=@"Software\Microsoft\Windows\CurrentVersion\Uninstall\Dlochon.SaveMyQuota";
    internal static string Root { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Programs",Product); } }
    internal static string Link(string folder)
    {
        if(string.IsNullOrEmpty(folder)||!Path.IsPathRooted(folder))throw new IOException();
        return Path.Combine(folder,Product+".lnk");
    }
    internal static string Digest(string path)
    {
        using(var stream=File.OpenRead(path))
        using(var sha=SHA256.Create())return Convert.ToBase64String(sha.ComputeHash(stream));
    }
    internal static void Remove(string root,string key,string programs,string desktop)
    {
        using(var item=Registry.CurrentUser.OpenSubKey(key))
        {
            if(item==null||!string.Equals(item.GetValue("InstallLocation") as string,root,StringComparison.OrdinalIgnoreCase))return;
            foreach(string slot in new[]{"Menu","Desktop"})
            {
                var original=item.GetValue(slot) as string;
                if(string.IsNullOrEmpty(original))continue;
                var path=Link(slot=="Menu"?programs:desktop);
                if(File.Exists(path)&&!File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)&&Digest(path)==original)
                    File.Delete(path);
            }
        }
        Registry.CurrentUser.DeleteSubKey(key,false);
    }
}
