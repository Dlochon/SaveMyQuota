namespace Reserve;

// Change only our exact standalone template, never merge over user edits.
public static class CompactConfig
{
    public static void Set(string home,string exe,bool enable)
    {
        var file=Path.Combine(home,"hooks.json");
        if(!Path.IsPathFullyQualified(home) || new[]{home,file,exe}.Any(path=>
            File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))) throw new IOException();
        string current=File.ReadAllText(file);
        var original=Hook.Configuration(exe);
        var extended=Hook.WithCompact(exe);
        if(current==(enable?extended:original)) return;
        if(current!=(enable?original:extended)) throw new InvalidDataException();
        var tmp=file+"."+Guid.NewGuid().ToString("N");
        var backup=tmp+".bak";
        try
        {
            using(var stream=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {
                stream.Write(System.Text.Encoding.UTF8.GetBytes(enable?extended:original));
                stream.Flush(true);
            }
            if(File.ReadAllText(file)!=current) throw new IOException();
            File.Replace(tmp,file,backup);
            if(File.ReadAllText(backup)!=current) throw new IOException();
        }
        finally {if(File.Exists(tmp)) File.Delete(tmp);}
    }
}
