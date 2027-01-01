using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

internal sealed record Bundle(string Version,Dictionary<string,string> Files)
{
    const string Key="MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAETK/FPRE+4pOD6zJkb6bUHUt5t5P0iyj7gDNH7fIxmQNpUkgRe2PUzrMXmlW47BS4aXL6G5ELZsH8udDxRMTeXw==";
    internal const int Limit=32*1024*1024;
    internal const string Entry="Save My Quota.exe";
    internal const string Host="Update/Entry.exe";
    internal const string Helper="Update/UpdateSaveMyQuota.exe";
    internal static string Current=>Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion.Split('+')[0];
    internal static Version Order(string version)
    {
        var m=Regex.Match(version,@"\A(0|[1-9][0-9]{0,4})\.(0|[1-9][0-9]{0,4})\.(0|[1-9][0-9]{0,4})(?:-preview\.([1-9][0-9]{0,7}))?\z",RegexOptions.CultureInvariant);
        if(!m.Success)throw new InvalidDataException();
        return new Version(int.Parse(m.Groups[1].Value),int.Parse(m.Groups[2].Value),int.Parse(m.Groups[3].Value),
            m.Groups[4].Success?int.Parse(m.Groups[4].Value):int.MaxValue);
    }
    static Bundle Verify(byte[] data,byte[] signature,string expected)
    {
        using var key=ECDsa.Create();
        key.ImportSubjectPublicKeyInfo(Convert.FromBase64String(Key),out _);
        if(!key.VerifyData(data,signature,HashAlgorithmName.SHA256))throw new CryptographicException();
        var bundle=JsonSerializer.Deserialize<Bundle>(data)??throw new InvalidDataException();
        if(bundle.Version!=expected||bundle.Files.Count is <1 or >100||
           !bundle.Files.ContainsKey(Helper)||!bundle.Files.ContainsKey("CodexReserve.exe")||
           !bundle.Files.ContainsKey("CodexReserve.dll"))throw new InvalidDataException();
        var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase){"update.json","update.sig"};
        foreach(string name in bundle.Files.Keys)
        {
            var parts=name.Split('/');
            if(!names.Add(name)||parts.Length>2||parts.Length==2&&parts[0] is not ("docs" or "Update")||
               parts.Any(p=>p.Length==0||p.EndsWith('.')||p.Trim()!=p||p.IndexOfAny(Path.GetInvalidFileNameChars())>=0))
                throw new InvalidDataException();
        }
        return bundle;
    }
    internal static Dictionary<string,byte[]> Read(Func<string,byte[]> read,string version)
    {
        var data=read("update.json");
        var sig=read("update.sig");
        var bundle=Verify(data,sig,version);
        var files=new Dictionary<string,byte[]>();
        foreach(var (name,hash) in bundle.Files)
        {
            var bytes=read(name);
            if(Convert.ToHexString(SHA256.HashData(bytes))!=hash)throw new CryptographicException();
            files.Add(name,bytes);
        }
        files.Add("update.json",data);
        files.Add("update.sig",sig);
        return files;
    }
    internal static Dictionary<string,byte[]> Unpack(byte[] zip,string version)
    {
        if(zip.Length>Limit)throw new InvalidDataException();
        using var archive=new ZipArchive(new MemoryStream(zip),ZipArchiveMode.Read);
        if(archive.Entries.Count>102)throw new InvalidDataException();
        int remaining=Limit*2;
        var result=Read(name=>{
            var entry=archive.GetEntry("CodexReserve/"+name)??throw new InvalidDataException();
            if(entry.Length>remaining)throw new InvalidDataException();
            remaining-=(int)entry.Length;
            using var input=entry.Open();
            byte[] bytes=new byte[entry.Length];
            input.ReadExactly(bytes);
            if(input.ReadByte()!=-1)throw new InvalidDataException();
            return bytes;
        },version);
        if(archive.Entries.Count!=result.Count)throw new InvalidDataException();
        return result;
    }
}
