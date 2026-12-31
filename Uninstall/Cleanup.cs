using Reserve;
using System.Text.Json;

internal static class Cleanup
{
    // Read the decoded values, including escaped separators in hand-edited commands.
    static bool References(JsonElement node,string exe) => node.ValueKind switch
    {
        JsonValueKind.Array => node.EnumerateArray().Any(item=>References(item,exe)),
        JsonValueKind.Object => node.EnumerateObject().Any(pair=>References(pair.Value,exe)),
        JsonValueKind.String => node.GetString()!.Replace('/','\\').Contains(exe,StringComparison.OrdinalIgnoreCase),
        _ => false
    };

    public static void Remove(string dir,string home,Func<string?> read,Action clear)
    {
        var exe=Path.Combine(dir,"CodexReserve.exe");
        if(!Path.IsPathFullyQualified(dir)||!Path.IsPathFullyQualified(home))throw new IOException();
        for(DirectoryInfo? parent=new(dir);parent!=null;parent=parent.Parent)
            if(!parent.Exists||parent.Attributes.HasFlag(FileAttributes.ReparsePoint))throw new IOException();
        var files=new List<string>{"Core.dll"};
        foreach(var app in new[]{"CodexReserve","SaveMyQuota.Check"})
            foreach(var ext in new[]{".exe",".dll",".runtimeconfig.json",".deps.json"})
                files.Add(app+ext);
        var paths=files.Select(name=>Path.Combine(dir,name)).ToArray();
        if(paths.Any(p=>File.Exists(p)&&File.GetAttributes(p).HasFlag(FileAttributes.ReparsePoint)))throw new IOException();
        if(!File.Exists(exe) || !File.Exists(Path.Combine(dir,"CodexReserve.dll")))throw new IOException();
        foreach(var path in paths.Where(p=>p.EndsWith(".dll")&&File.Exists(p)))
            if(System.Reflection.AssemblyName.GetAssemblyName(path).Name!=Path.GetFileNameWithoutExtension(path))
                throw new IOException();
        var file=Path.Combine(home,"hooks.json");
        string? original=null;
        if(File.Exists(file))
        {
            if(new[]{file,home}.Any(p=>File.GetAttributes(p).HasFlag(FileAttributes.ReparsePoint)))throw new IOException();
            var raw=File.ReadAllText(file);
            if(raw==Hook.Configuration(exe)||raw==Hook.WithCompact(exe))original=raw;
            else
            {
                using var json=JsonDocument.Parse(raw);
                if(References(json.RootElement,exe.Replace('/','\\')))
                    throw new InvalidDataException();
            }
        }
        var command="\""+exe+"\" --follow";
        if(string.Equals(read(),command,StringComparison.OrdinalIgnoreCase))
        {
            clear();
            if(read()!=null)throw new IOException();
        }
        if(original!=null)
        {
            if(File.ReadAllText(file)!=original)throw new IOException();
            File.Move(file,file+"."+Guid.NewGuid().ToString("N")+".bak");
        }
        foreach(var path in paths)File.Delete(path);
        var helper=Path.Combine(dir,"Update");
        if(Directory.Exists(helper)&&!File.GetAttributes(helper).HasFlag(FileAttributes.ReparsePoint))
        {
            var dll=Path.Combine(helper,"UpdateSaveMyQuota.dll");
            if(File.Exists(dll)&&!File.GetAttributes(dll).HasFlag(FileAttributes.ReparsePoint)&&
               System.Reflection.AssemblyName.GetAssemblyName(dll).Name=="UpdateSaveMyQuota")
                foreach(string ext in new[]{".exe",".dll",".deps.json",".runtimeconfig.json"})
                    File.Delete(Path.Combine(helper,"UpdateSaveMyQuota"+ext));
        }
    }
}
