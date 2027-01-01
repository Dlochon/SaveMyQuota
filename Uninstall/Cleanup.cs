using Reserve;
using System.Text.Json;
using System.Text.Json.Nodes;

internal static class Cleanup
{
    // Windows locks the running uninstaller. Finish from the system directory after
    // exit. Only fixed script text goes to the interpreter; paths are data, never code.
    internal static System.Diagnostics.Process Finish(string dir,bool outer,Dictionary<string,string> verified,
        int parent,string success,string remaining)
    {
        var system=Environment.SystemDirectory;
        var start=new System.Diagnostics.ProcessStartInfo(Path.Combine(system,@"WindowsPowerShell\v1.0\powershell.exe"))
        {
            WorkingDirectory=system,UseShellExecute=false,CreateNoWindow=true
        };
        start.Environment["SMQ_DIR"]=dir;
        start.Environment["SMQ_PARENT"]=parent.ToString();
        start.Environment["SMQ_FILES"]=string.Join("|",verified.SelectMany(p=>new[]{p.Key,p.Value}));
        start.Environment["SMQ_OUTER"]=outer?"1":"0";
        start.Environment["SMQ_OK"]=success;
        start.Environment["SMQ_LEFT"]=remaining;
        foreach(var arg in new[]{"-NoLogo","-NoProfile","-NonInteractive","-Command"})start.ArgumentList.Add(arg);
        start.ArgumentList.Add("""
            $ErrorActionPreference='Stop'
            $dir=$env:SMQ_DIR
            $root=if($env:SMQ_OUTER -eq '1'){[IO.Directory]::GetParent($dir).FullName}else{$dir}
            $message=$env:SMQ_LEFT
            function Assert-PlainDirectory([string]$path){
                for($part=[IO.DirectoryInfo]::new($path);$null -ne $part;$part=$part.Parent){
                    if(!$part.Exists -or ($part.Attributes -band [IO.FileAttributes]::ReparsePoint)){throw 'Unsafe directory'}
                }
            }
            try{
                $owner=Get-Process -Id ([int]$env:SMQ_PARENT) -ErrorAction SilentlyContinue
                if($owner -and !$owner.WaitForExit(15000)){throw 'Busy'}
                Assert-PlainDirectory $dir
                $files=$env:SMQ_FILES.Split('|')
                $sha=[Security.Cryptography.SHA256]::Create()
                for($i=0;$i -lt $files.Length;$i+=2){
                    $path=$files[$i]
                    if(![IO.File]::Exists($path)){continue}
                    Assert-PlainDirectory ([IO.Path]::GetDirectoryName($path))
                    if([IO.File]::GetAttributes($path) -band [IO.FileAttributes]::ReparsePoint){continue}
                    $stream=[IO.File]::OpenRead($path)
                    try{$hash=[BitConverter]::ToString($sha.ComputeHash($stream)).Replace('-','')}
                    finally{$stream.Dispose()}
                    if($hash -eq $files[$i+1]){[IO.File]::Delete($path)}
                }
                foreach($folder in @([IO.Path]::Combine($dir,'docs'),[IO.Path]::Combine($dir,'Update'),$dir,$root)){
                    if(![IO.Directory]::Exists($folder)){continue}
                    Assert-PlainDirectory $folder
                    if([IO.Directory]::GetFileSystemEntries($folder).Length -eq 0){[IO.Directory]::Delete($folder,$false)}
                }
                if(![IO.Directory]::Exists($root)){$message=$env:SMQ_OK}
            }catch{$message=$env:SMQ_LEFT}
            if($message){Add-Type -AssemblyName System.Windows.Forms;[void][Windows.Forms.MessageBox]::Show($message,'Save My Quota')}
            """);
        return System.Diagnostics.Process.Start(start)??throw new IOException();
    }

    internal static bool Acquire(Mutex guard,string exe)
    {
        try
        {
            if(guard.WaitOne(0))return true;
            if(!EventWaitHandle.TryOpenExisting(Hook.RemovalSignal(exe),out var quit))return false;
            using(quit)quit.Set();
            return guard.WaitOne(12000);
        }
        catch(AbandonedMutexException){return true;}
    }

    // Only remove commands identical to our templates. Never discard adjacent hooks.
    internal static string? Detach(string raw,string exe)
    {
        using var json=JsonDocument.Parse(raw);
        if(!References(json.RootElement,exe))return raw;
        var root=JsonNode.Parse(raw)!.AsObject();
        var templates=JsonNode.Parse(Hook.WithCompact(exe))!["hooks"]!;
        if(root["hooks"] is JsonObject events)
        {
            foreach(var name in new[]{"PostToolUse","PostCompact"})
            {
                if(events[name] is not JsonArray groups)continue;
                var template=templates[name]![0]!["hooks"]![0];
                for(int i=groups.Count-1;i>=0;i--)
                {
                    if(groups[i] is not JsonObject group||group["hooks"] is not JsonArray commands)continue;
                    int before=commands.Count;
                    for(int j=before-1;j>=0;j--)
                        if(JsonNode.DeepEquals(commands[j],template))commands.RemoveAt(j);
                    if(before==commands.Count)continue;
                    if(commands.Count==0&&group.All(k=>k.Key is "hooks" or "matcher"))groups.RemoveAt(i);
                }
                if(groups.Count==0&&json.RootElement.GetProperty("hooks").GetProperty(name).GetArrayLength()>0)events.Remove(name);
            }
            if(events.Count==0&&root.Count==1)return null;
        }
        var next=root.ToJsonString(new JsonSerializerOptions{WriteIndented=true});
        using var result=JsonDocument.Parse(next);
        if(References(result.RootElement,exe))throw new InvalidDataException();
        return next;
    }

    // Read the decoded values, including escaped separators in hand-edited commands.
    static bool References(JsonElement node,string exe) => node.ValueKind switch
    {
        JsonValueKind.Array => node.EnumerateArray().Any(item=>References(item,exe)),
        JsonValueKind.Object => node.EnumerateObject().Any(pair=>References(pair.Value,exe)),
        JsonValueKind.String => node.GetString()!.Replace('/','\\').Contains(exe,StringComparison.OrdinalIgnoreCase),
        _ => false
    };

    public static void Remove(string dir,string home,Func<string?> read,Action clear,string? entry=null)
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
        string? original=null,replacement=null;
        if(File.Exists(file))
        {
            if(new[]{file,home}.Any(p=>File.GetAttributes(p).HasFlag(FileAttributes.ReparsePoint)))throw new IOException();
            var raw=File.ReadAllText(file);
            replacement=Detach(raw,exe);
            if(replacement!=raw)original=raw;
        }
        foreach(var path in paths.Append(entry).OfType<string>().Where(File.Exists))
        {
            for(int retry=0;;retry++)
            {
                try{using var handle=File.Open(path,FileMode.Open,FileAccess.Read,FileShare.None);break;}
                catch(IOException) when(retry<30){Thread.Sleep(100);}
            }
        }
        var command="\""+exe+"\" --follow";
        var current=read();
        if(string.Equals(current,command,StringComparison.OrdinalIgnoreCase)||
            entry!=null&&string.Equals(current,"\""+entry+"\" --follow",StringComparison.OrdinalIgnoreCase))
        {
            clear();
            if(read()!=null)throw new IOException();
        }
        if(original!=null)
        {
            if(File.ReadAllText(file)!=original)throw new IOException();
            var backup=file+"."+Guid.NewGuid().ToString("N")+".bak";
            if(replacement==null)File.Move(file,backup);
            else
            {
                string temp=backup+".tmp";
                using(var output=new StreamWriter(new FileStream(temp,FileMode.CreateNew,FileAccess.Write)))
                    output.Write(replacement);
                try
                {
                    if(File.ReadAllText(file)!=original)throw new IOException();
                    File.Replace(temp,file,backup);
                }
                finally{File.Delete(temp);}
            }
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
