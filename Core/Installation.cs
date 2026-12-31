using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;

namespace Reserve;

// Resolve once per monitor lifetime. Changing binaries mid-grant could route
// checks through a different client. Never search the working directory or PATH.
public static class Installation
{
    public static string Preference(string local)=>Path.Combine(local,"CodexReserve","cli.path");
    public static string Resolve(string local)
    {
        try
        {
            var file=Preference(local);
            if(File.Exists(file))
            {
                if(!Regular(file)||new FileInfo(file).Length>8192)return "";
                var chosen=File.ReadAllText(file).Trim();
                return VerifiedPath(chosen);
            }
            var standard=Path.Combine(local,"Programs","OpenAI","Codex","bin","codex.exe");
            if(VerifiedPath(standard) is {Length:>0} verified)return verified;
            var root=Path.Combine(local,"OpenAI","Codex","bin");
            if(!Directory.Exists(root)||!Regular(root))return "";
            var matches=Directory.EnumerateDirectories(root)
                .Where(d=>Path.GetFileName(d) is {Length:16} id && id.All(char.IsAsciiHexDigit))
                .Select(d=>Path.Combine(d,"codex.exe")).Select(VerifiedPath).Where(p=>p.Length>0).Distinct(StringComparer.OrdinalIgnoreCase).Take(2).ToArray();
            return matches.Length==1?matches[0]:"";
        }
        catch{return "";}
    }

    public static void Select(string local,string? chosen)
    {
        if(chosen!=null&&!Trusted(chosen))throw new InvalidDataException();
        var file=Preference(local);
        var folder=Path.GetDirectoryName(file)!;
        Directory.CreateDirectory(folder);
        if(!Regular(folder)||File.Exists(file)&&!Regular(file))throw new IOException();
        if(chosen==null){File.Delete(file);return;}
        string tmp=file+"."+Guid.NewGuid().ToString("N");
        try
        {
            using(var writer=new StreamWriter(new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None)))
                writer.Write(chosen);
            File.Move(tmp,file,true);
        }
        finally{if(File.Exists(tmp))File.Delete(tmp);}
    }

    static bool Regular(string path)
    {
        for(string? p=path;p!=null;p=Path.GetDirectoryName(p))
            if(File.GetAttributes(p).HasFlag(FileAttributes.ReparsePoint))return false;
        return true;
    }

    public static bool Trusted(string path)=>VerifiedPath(path).Length>0;
    public static string VerifiedPath(string path)
    {
        try
        {
            if(!OperatingSystem.IsWindows()||!Path.IsPathFullyQualified(path)||path.StartsWith(Path.DirectorySeparatorChar)||
                !Path.GetFileName(path).Equals("codex.exe",StringComparison.OrdinalIgnoreCase)||
                new DriveInfo(path[..3]).DriveType!=DriveType.Fixed||
                !File.Exists(path))return "";
            using var file=File.OpenRead(path);
            var buffer=new System.Text.StringBuilder(32768);
            uint n=GetFinalPathNameByHandleW(file.SafeFileHandle,buffer,(uint)buffer.Capacity,0);
            if(n==0||n>=buffer.Capacity)return "";
            var final=buffer.ToString();
            if(!final.StartsWith(@"\\?\",StringComparison.Ordinal))return "";
            path=final[4..];
            if(!Path.IsPathFullyQualified(path)||path[1]!=':'||new DriveInfo(path[..3]).DriveType!=DriveType.Fixed||
                !Path.GetFileName(path).Equals("codex.exe",StringComparison.OrdinalIgnoreCase)||!Regular(path))return "";
            var info=new FileInfoNative{Size=Marshal.SizeOf<FileInfoNative>(),Path=path};
            var pointer=Marshal.AllocHGlobal(info.Size);
            try
            {
                Marshal.StructureToPtr(info,pointer,false);
                var data=new TrustData{Size=Marshal.SizeOf<TrustData>(),UI=2,Choice=1,File=pointer,Flags=0x1000};
                var action=new Guid("00AAC56B-CD44-11D0-8CC2-00C04FC295EE");
                if(WinVerifyTrust(new IntPtr(-1),ref action,ref data)!=0)return "";
            }
            finally{Marshal.DestroyStructure<FileInfoNative>(pointer);Marshal.FreeHGlobal(pointer);}
            using var cert=X509Certificate.CreateFromSignedFile(path);
            using var signer=new X509Certificate2(cert);
            return signer.GetNameInfo(X509NameType.SimpleName,false)=="OpenAI OpCo, LLC"?path:"";
        }
        catch{return "";}
    }

    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
    struct FileInfoNative {public int Size; public string Path; public IntPtr Handle,Subject;}
    [StructLayout(LayoutKind.Sequential)]
    struct TrustData
    {
        public int Size;
        public IntPtr Callback,Client;
        public int UI,Revocation,Choice;
        public IntPtr File;
        public int Action;
        public IntPtr State,Url;
        public int Flags,Context;
        public IntPtr Signature;
    }
    [DllImport("kernel32.dll",ExactSpelling=true,CharSet=CharSet.Unicode)]
    static extern uint GetFinalPathNameByHandleW(Microsoft.Win32.SafeHandles.SafeFileHandle file,
        System.Text.StringBuilder path,uint length,uint flags);
    [DllImport("wintrust.dll",ExactSpelling=true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern int WinVerifyTrust(IntPtr window,ref Guid action,ref TrustData data);
}
