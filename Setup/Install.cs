using System;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.Reflection;
using System.Windows.Forms;
using System.Threading;
using Microsoft.Win32;
using System.Linq;
using System.Collections.Generic;

internal static class Install
{
    internal static bool Runtime()
    {
        using(var k=Registry.LocalMachine.OpenSubKey(@"SOFTWARE\dotnet\Setup\InstalledVersions\x64"))
        {
            var basePath=(k==null?null:k.GetValue("InstallLocation") as string)
                ??Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"dotnet");
            var shared=Path.Combine(basePath,"shared");
            return new[]{"Microsoft.WindowsDesktop.App","Microsoft.NETCore.App"}.All(name=>{
                var parent=Path.Combine(shared,name);
                return Directory.Exists(parent)&&Directory.GetDirectories(parent,"8.0.*").Any(d=>{
                    Version v;
                    return Version.TryParse(Path.GetFileName(d),out v)&&File.Exists(Path.Combine(d,name+".deps.json"));
                });
            });
        }
    }

    static void Shortcut(string path,string root)
    {
        if(File.Exists(path))throw new IOException(path);
        dynamic shell=Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell",true));
        var tmp=Path.Combine(Path.GetDirectoryName(path),Guid.NewGuid().ToString("N")+".lnk");
        try
        {
            dynamic link=shell.CreateShortcut(tmp);
            link.TargetPath=Path.Combine(root,Registration.Entry);
            link.WorkingDirectory=root;
            link.Save();
            File.Move(tmp,path);
        }
        finally { if(File.Exists(tmp))File.Delete(tmp); }
    }

    internal static bool Leftovers(string root,string key)
    {
        using(var item=Registry.CurrentUser.OpenSubKey(key))
            if(item!=null)return false;
        var resources=Path.Combine(root,"Resources");
        return Directory.Exists(root)&&!File.GetAttributes(root).HasFlag(FileAttributes.ReparsePoint)
            &&Directory.Exists(resources)&&!File.GetAttributes(resources).HasFlag(FileAttributes.ReparsePoint)
            &&File.Exists(Path.Combine(resources,"Uninstall.exe"))&&File.Exists(Path.Combine(resources,"update.sig"))
            &&!File.Exists(Path.Combine(root,Registration.Entry))&&!File.Exists(Path.Combine(resources,"CodexReserve.exe"));
    }

    internal static string Destination(string folder)
    {
        var dir=new DirectoryInfo(folder);
        if(dir.FullName.StartsWith(@"\\")||new DriveInfo(dir.Root.FullName).DriveType!=DriveType.Fixed)
            throw new IOException(folder);
        var root=string.Equals(dir.Name,Registration.Product,StringComparison.OrdinalIgnoreCase)
            ?dir.FullName.TrimEnd('\\'):Path.Combine(dir.FullName,Registration.Product);
        if(root.Length>180||root.IndexOfAny(new[]{'%','!'})>=0)throw new IOException(root);
        for(var part=new DirectoryInfo(root);part!=null;part=part.Parent)
            if(part.Exists&&part.Attributes.HasFlag(FileAttributes.ReparsePoint))throw new IOException(part.FullName);
        return root;
    }

    internal static void Run(string root,string key,string programs,string desktop,bool addDesktop,bool preserve=false,Action<int> progress=null)
    {
        if(Destination(root)!=root)throw new IOException(root);
        if(progress==null)progress=delegate{};
        progress(5);
        if(!preserve){Fresh(root,key,programs,desktop,addDesktop,progress);return;}
        if(!Leftovers(root,key))throw new IOException(root);
        for(var dir=new DirectoryInfo(root);dir!=null;dir=dir.Parent)
            if(dir.Attributes.HasFlag(FileAttributes.ReparsePoint))throw new IOException(dir.FullName);
        var backup=root+".backup-"+DateTime.Now.ToString("yyyyMMdd-HHmmss");
        bool clean=Remnants.OriginalOnly(root);
        Directory.Move(root,backup);
        try { Fresh(root,key,programs,desktop,addDesktop,progress); }
        catch { if(!Directory.Exists(root))Directory.Move(backup,root);throw; }
        if(clean)Remnants.RemoveBackup(backup);
    }

    static void Fresh(string root,string key,string programs,string desktop,bool addDesktop,Action<int> progress)
    {
        var parent=Path.GetDirectoryName(root);
        Directory.CreateDirectory(parent);
        for(var dir=new DirectoryInfo(parent);dir!=null;dir=dir.Parent)
            if(dir.Attributes.HasFlag(FileAttributes.ReparsePoint))throw new IOException(dir.FullName);
        if(Directory.Exists(root)||File.Exists(root))throw new IOException(root);
        using(var existing=Registry.CurrentUser.OpenSubKey(key))
            if(existing!=null)throw new IOException("Existing installation");
        var tmp=Path.Combine(parent,".smq-"+Guid.NewGuid().ToString("N"));
        bool moved=false,registered=false;
        var own=new List<string>();
        var created=new List<string>();
        Directory.CreateDirectory(tmp);
        try
        {
            using(var stream=Assembly.GetExecutingAssembly().GetManifestResourceStream("portable.zip"))
            using(var sha=SHA256.Create())
            {
                if(Convert.ToBase64String(sha.ComputeHash(stream))!=Build.Hash)throw new InvalidDataException();
                stream.Position=0;
                using(var zip=new ZipArchive(stream,ZipArchiveMode.Read))
                {
                    int count=0;
                    foreach(var file in zip.Entries)
                    {
                        const string prefix=Registration.Product+"/";
                        if(!file.FullName.StartsWith(prefix,StringComparison.Ordinal))throw new InvalidDataException();
                        var name=file.FullName.Substring(prefix.Length);
                        if(name.Split('/').Any(s=>s==""||s=="."||s==".."||s.IndexOfAny(Path.GetInvalidFileNameChars())>=0))
                            throw new InvalidDataException();
                        var path=Path.Combine(tmp,name);
                        Directory.CreateDirectory(Path.GetDirectoryName(path));
                        using(var input=file.Open())
                        using(var output=new FileStream(path,FileMode.CreateNew,FileAccess.Write))
                        { created.Add(name);input.CopyTo(output); }
                        progress(10+68*(++count)/zip.Entries.Count);
                    }
                }
            }
            var uninstaller=@"Resources\Uninstall.exe";
            if(!File.Exists(Path.Combine(tmp,Registration.Entry))||!File.Exists(Path.Combine(tmp,uninstaller)))
                throw new InvalidDataException();
            Directory.Move(tmp,root);
            moved=true;
            progress(85);
            using(var item=Registry.CurrentUser.CreateSubKey(key))
            {
                registered=true;
                item.SetValue("InstallLocation",root);
                item.SetValue("DisplayName",Registration.Product);
                item.SetValue("DisplayIcon",Path.Combine(root,Registration.Entry));
                item.SetValue("Publisher","Dlochon");
                item.SetValue("URLInfoAbout","https://github.com/Dlochon/SaveMyQuota");
                item.SetValue("UninstallString","\""+Path.Combine(root,uninstaller)+"\"");
                item.SetValue("NoModify",1);
                item.SetValue("NoRepair",1);
                progress(92);
                foreach(var slot in addDesktop?new[]{"Menu","Desktop"}:new[]{"Menu"})
                {
                    var path=Registration.Link(slot=="Menu"?programs:desktop);
                    Shortcut(path,root);
                    own.Add(path);
                    item.SetValue(slot,Registration.Digest(path));
                }
            }
            progress(100);
        }
        catch
        {
            foreach(var file in own)File.Delete(file);
            if(registered)Registry.CurrentUser.DeleteSubKey(key,false);
            // Roll back only the files in this newly created, previously absent directory.
            var work=moved?root:tmp;
            if(Directory.Exists(work)&&!File.GetAttributes(work).HasFlag(FileAttributes.ReparsePoint))
            {
                foreach(var name in created)
                {
                    var path=Path.Combine(work,name);
                    var safe=true;
                    for(var dir=new DirectoryInfo(Path.GetDirectoryName(path));dir!=null;dir=dir.Parent)
                        if(!dir.Exists||dir.Attributes.HasFlag(FileAttributes.ReparsePoint)){safe=false;break;}
                    if(safe)File.Delete(path);
                }
                foreach(var name in new[]{@"Resources\Update",@"Resources\docs","Resources",""})
                {
                    var dir=Path.Combine(work,name);
                    if(Directory.Exists(dir)&&!File.GetAttributes(dir).HasFlag(FileAttributes.ReparsePoint)
                       &&!Directory.EnumerateFileSystemEntries(dir).Any())Directory.Delete(dir,false);
                }
            }
            throw;
        }
    }
}
