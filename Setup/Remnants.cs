using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;

// Shared with the .NET Framework setup. Never use names supplied by a manifest as paths.
internal static class Remnants
{
    const string PublicKey="MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAETK/FPRE+4pOD6zJkb6bUHUt5t5P0iyj7gDNH7fIxmQNpUkgRe2PUzrMXmlW47BS4aXL6G5ELZsH8udDxRMTeXw==";
    static readonly string[] Names={"Uninstall.exe","Uninstall.dll","Uninstall.deps.json",
        "Uninstall.runtimeconfig.json","README.md","README.en.md","快速开始.txt","LICENSE",
        "PRIVACY.md","docs/复工一次.md","docs/验收步骤.md","docs/overview.png"};

    static void Check(string path)
    {
        if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)throw new IOException(path);
    }
    static byte[] Read(string file,int limit)
    {
        Check(file);
        if(new FileInfo(file).Length>limit)throw new IOException(file);
        return File.ReadAllBytes(file);
    }
    static string Hash(byte[] data)
    {
        using(var sha=SHA256.Create())return BitConverter.ToString(sha.ComputeHash(data)).Replace("-","");
    }
    internal static Dictionary<string,string> Verified(string dir,bool outer)
    {
        for(var parent=new DirectoryInfo(dir);parent!=null;parent=parent.Parent)Check(parent.FullName);
        var data=Read(Path.Combine(dir,"update.json"),65536);
        var sig=Read(Path.Combine(dir,"update.sig"),64);
        Dictionary<string,string> hashes;
#if NET8_0_OR_GREATER
        using(var key=ECDsa.Create())
        {
            key.ImportSubjectPublicKeyInfo(Convert.FromBase64String(PublicKey),out _);
            if(!key.VerifyData(data,sig,HashAlgorithmName.SHA256))throw new InvalidDataException();
        }
        using(var doc=System.Text.Json.JsonDocument.Parse(data))
            hashes=System.Text.Json.JsonSerializer.Deserialize<Dictionary<string,string>>(doc.RootElement.GetProperty("Files"))!;
#else
        // Framework CNG expects an ECCPUBLICBLOB header followed by X and Y.
        var spki=Convert.FromBase64String(PublicKey);
        var blob=new byte[]{69,67,83,49,32,0,0,0}.Concat(spki.Skip(spki.Length-64)).ToArray();
        using(var pub=CngKey.Import(blob,CngKeyBlobFormat.EccPublicBlob))
        using(var key=new ECDsaCng(pub))
        {
            key.HashAlgorithm=CngAlgorithm.Sha256;
            if(!key.VerifyData(data,sig))throw new InvalidDataException();
        }
        var json=new System.Web.Script.Serialization.JavaScriptSerializer();
        var doc=json.Deserialize<Dictionary<string,object>>(System.Text.Encoding.UTF8.GetString(data));
        hashes=json.ConvertToType<Dictionary<string,string>>(doc["Files"]);
#endif
        var keep=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        var docs=Path.Combine(dir,"docs");
        if(Directory.Exists(docs))Check(docs);
        foreach(string name in Names)
        {
            var path=Path.GetFullPath(Path.Combine(dir,name));
            if(hashes.ContainsKey(name)&&File.Exists(path)&&ReadMatch(path,hashes[name]))keep.Add(path,hashes[name]);
        }
        if(outer&&hashes.ContainsKey("快速开始.txt"))
        {
            var guide=Path.Combine(Path.GetFullPath(Path.Combine(dir,"..")),"快速开始.txt");
            if(File.Exists(guide)&&ReadMatch(guide,hashes["快速开始.txt"]))keep.Add(guide,hashes["快速开始.txt"]);
        }
        keep.Add(Path.Combine(dir,"update.json"),Hash(data));
        keep.Add(Path.Combine(dir,"update.sig"),Hash(sig));
        return keep;
    }
    static bool ReadMatch(string path,string hash)
    {
        Check(path);
        return new FileInfo(path).Length<=33554432&&Hash(Read(path,33554432))==hash;
    }
#if !NET8_0_OR_GREATER
    static bool Inspect(string root,Dictionary<string,string> files)
    {
        string dir=Path.Combine(root,"Resources");
        foreach(var path in new[]{root,dir,Path.Combine(dir,"docs"),Path.Combine(dir,"Update")})
        {
            if(!Directory.Exists(path))continue;
            Check(path);
            foreach(var entry in Directory.EnumerateFileSystemEntries(path))
            {
                Check(entry);
                if(Directory.Exists(entry))
                {
                    if(entry!=dir&&entry!=Path.Combine(dir,"docs")&&entry!=Path.Combine(dir,"Update"))return false;
                }
                else if(!files.ContainsKey(entry))return false;
            }
        }
        return files.ContainsKey(Path.Combine(dir,"Uninstall.exe"));
    }
    internal static bool OriginalOnly(string root)
    {
        try{return Inspect(root,Verified(Path.Combine(root,"Resources"),true));}
        catch{return false;}
    }
    internal static void RemoveBackup(string root)
    {
        try
        {
            var dir=Path.Combine(root,"Resources");
            var files=Verified(dir,true);
            if(!Inspect(root,files))return;
            foreach(var file in files)
            {
                Check(root);Check(dir);Check(Path.GetDirectoryName(file.Key));
                if(ReadMatch(file.Key,file.Value))File.Delete(file.Key);
            }
            foreach(var path in new[]{Path.Combine(dir,"docs"),Path.Combine(dir,"Update"),dir,root})
                if(Directory.Exists(path)){Check(path);Directory.Delete(path,false);}
        }
        catch { /* A locked or changed file stays in the backup. Installation already succeeded. */ }
    }
#endif
}
