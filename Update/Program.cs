using Reserve;
using System.Diagnostics;
using System.Reflection;
using System.Security.Principal;

static class Program
{
    static string Title=>Ui.T("更新 Save My Quota");
    const string MainFile="CodexReserve.exe";
    static readonly string[] Files=Manifest();
    static string[] Manifest()
    {
        using var reader=new StreamReader(Assembly.GetExecutingAssembly().GetManifestResourceStream("runtime.txt")!);
        var names=reader.ReadToEnd().Split(['\r','\n'],StringSplitOptions.RemoveEmptyEntries);
        if(!names.Contains(MainFile)||names.Any(n=>Path.GetFileName(n)!=n||n is "." or ".."))throw new InvalidDataException();
        return names;
    }

    static void Check(string path)
    {
        for(DirectoryInfo? dir=new(path);dir!=null;dir=dir.Parent)
            if(!dir.Exists||dir.Attributes.HasFlag(FileAttributes.ReparsePoint))throw new IOException();
        foreach(var name in Files)
        {
            var file=Path.Combine(path,name);
            if(!File.Exists(file)||File.GetAttributes(file).HasFlag(FileAttributes.ReparsePoint))throw new IOException();
        }
    }

    static Dictionary<string,byte[]> Payload()
    {
        var source=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,".."));
        return Bundle.Read(name=>File.ReadAllBytes(Path.Combine(source,name)),Bundle.Current);
    }
    static string Apply(string path,Dictionary<string,byte[]> payload,int failAfter=-1,bool modern=false)
    {
        Check(path);
        foreach(var name in Files)
            if(!payload.ContainsKey(name))throw new InvalidDataException();
        string Destination(string name)=>name==Bundle.Entry
            ? Path.Combine(Directory.GetParent(path)!.FullName,name) : Path.Combine(path,name);
        if(payload.ContainsKey(Bundle.Entry))throw new InvalidDataException();
        if(modern)
        {
            if(!Path.GetFileName(path).Equals("Resources", StringComparison.OrdinalIgnoreCase)
               || !File.Exists(Destination(Bundle.Entry)))throw new InvalidDataException();
            payload=new(payload) { [Bundle.Entry]=payload[Bundle.Host] };
        }
        foreach(var name in payload.Keys)
        {
            var file=Destination(name);
            var parent=Path.GetDirectoryName(file)!;
            if(Directory.Exists(parent)&&File.GetAttributes(parent).HasFlag(FileAttributes.ReparsePoint)||
                File.Exists(file)&&File.GetAttributes(file).HasFlag(FileAttributes.ReparsePoint))throw new IOException();
        }
        var backup=Path.Combine(path,"backup-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(backup);
        var changed=new Stack<(string Name,bool Replaced)>();
        try
        {
            foreach(var (name,data) in payload)
            {
                string file=Destination(name),prior=Path.Combine(backup,name),tmp=prior+".new";
                Directory.CreateDirectory(Path.GetDirectoryName(prior)!);
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                using(var dest=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                {dest.Write(data);dest.Flush(true);}
                bool replaces=File.Exists(file);
                if(replaces)File.Replace(tmp,file,prior);
                else File.Move(tmp,file);
                changed.Push((name,replaces));
                if(changed.Count==failAfter)throw new InvalidOperationException();
            }
            return backup;
        }
        catch
        {
            var errors=new List<Exception>();
            while(changed.TryPop(out var change))
            {
                try
                {
                    string file=Destination(change.Name);
                    if(change.Replaced)File.Replace(Path.Combine(backup,change.Name),file,null);
                    else File.Delete(file);
                }
                catch(Exception error){errors.Add(error);}
            }
            if(errors.Count!=0)throw new AggregateException(errors);
            throw;
        }
    }

    static int Test(string[] args)
    {
        var dir=Directory.CreateTempSubdirectory("smq-update-test-");
        try
        {
            var payload=Payload();
            var root=dir.FullName;
            if(args.Length>=2)
            {
                using var zip=System.IO.Compression.ZipFile.OpenRead(args[1]);
                foreach(string name in payload.Keys)
                {
                    var entry=zip.GetEntry("CodexReserve/"+name);
                    if(entry==null)continue;
                    string dest=Path.Combine(root,name);
                    Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                    using var input=entry.Open();
                    using var file=File.Create(dest);
                    input.CopyTo(file);
                }
                var target=Bundle.Unpack(File.ReadAllBytes(args[^1]),Bundle.Current);
                if(target.Count!=payload.Count||payload.Any(p=>!p.Value.SequenceEqual(target[p.Key])))return 4;
            }
            else foreach(string name in Files)File.WriteAllText(Path.Combine(root,name),"old");
            var old=payload.Keys.Where(n=>File.Exists(Path.Combine(root,n))).ToDictionary(n=>n,n=>File.ReadAllBytes(Path.Combine(root,n)));
            // Exercise rollback and replacement of the public apphost outside Resources.
            var modernRoot=Path.Combine(root,"modern");
            var resources=Path.Combine(modernRoot,"Resources");
            Directory.CreateDirectory(resources);
            foreach(var file in Files)File.WriteAllText(Path.Combine(resources,file),"old");
            var host=Path.Combine(modernRoot,Bundle.Entry);
            File.WriteAllText(host,"old");
            try{Apply(resources,payload,payload.Count+1,true);return 11;}catch(InvalidOperationException){}
            if(File.ReadAllText(host)!="old")return 12;
            var prior=Apply(resources,payload,modern:true);
            if(!File.ReadAllBytes(host).SequenceEqual(payload[Bundle.Host])||
                File.ReadAllText(Path.Combine(prior,Bundle.Entry))!="old")return 13;
            var marker=Path.Combine(root,"keep.txt");
            File.WriteAllText(marker,"unchanged");
            try{Apply(root,payload,payload.Count-1);return 5;}catch(InvalidOperationException){}
            foreach(string n in payload.Keys)
            {
                var dest=Path.Combine(root,n);
                if(old.TryGetValue(n,out var b)?!b.SequenceEqual(File.ReadAllBytes(dest)):File.Exists(dest))return 6;
            }
            var backup=Apply(root,payload);
            if(old.Any(p=>!p.Value.SequenceEqual(File.ReadAllBytes(Path.Combine(backup,p.Key)))))return 7;
            if(payload.Any(p=>!p.Value.SequenceEqual(File.ReadAllBytes(Path.Combine(root,p.Key)))))return 8;
            return File.ReadAllText(marker)=="unchanged"?0:9;
        }
        finally{dir.Delete(true);}
    }

    [STAThread]
    static int Main(string[] args)
    {
        Ui.Initialize();
        if(args is ["--self-test"] or ["--test-package",_] or ["--test-upgrade",_,_])
        {try{return Test(args);}catch{return 10;}}
        ApplicationConfiguration.Initialize();
        bool online=args is ["--install",_,_];
        if(!online&&args.Length!=0)return 1;
        string root,main;
        bool modern;
        Dictionary<string,byte[]> payload;
        try
        {
            payload=Payload();
            using var owner=online?Process.GetProcessById(int.Parse(args[1])):null;
            if(owner!=null)
            {
                if(owner.SessionId!=Process.GetCurrentProcess().SessionId||
                    !args[2].StartsWith(@"Local\SMQ.Update.",StringComparison.Ordinal))return 1;
                main=owner.MainModule!.FileName;
            }
            else
            {
                using var picker=new OpenFileDialog{Title=Ui.T("选择旧版 Save My Quota 主程序"),Filter="Save My Quota|Save My Quota.exe;CodexReserve.exe",RestoreDirectory=true};
                if(picker.ShowDialog()!=DialogResult.OK)return 0;
                main=picker.FileName;
            }
            modern=Path.GetFileName(main).Equals(Bundle.Entry,StringComparison.OrdinalIgnoreCase);
            if(!modern&&!Path.GetFileName(main).Equals(MainFile,StringComparison.OrdinalIgnoreCase))return 1;
            root=Path.GetDirectoryName(main)!;
            if(modern)
            {
                root=Path.Combine(root,"Resources");
                var previous=Path.Combine(root,"Update","Entry.exe");
                if(!File.Exists(previous)||new[]{main,previous,Path.GetDirectoryName(previous)!}.Any(p=>
                    File.GetAttributes(p).HasFlag(FileAttributes.ReparsePoint)||new FileInfo(p).Exists&&new FileInfo(p).Length>Bundle.Limit)
                   ||!File.ReadAllBytes(previous).SequenceEqual(File.ReadAllBytes(main)))throw new InvalidDataException();
            }
            else if(Path.GetFileName(root)=="Resources" && File.Exists(Path.Combine(Directory.GetParent(root)!.FullName,Bundle.Entry)))
                throw new InvalidDataException();
            Check(root);
            foreach(var name in Files.Where(n=>n.EndsWith(".dll")))
                if(AssemblyName.GetAssemblyName(Path.Combine(root,name)).Name!=Path.GetFileNameWithoutExtension(name))
                    throw new InvalidDataException();
            var current=FileVersionInfo.GetVersionInfo(Path.Combine(root,"CodexReserve.dll")).ProductVersion!.Split('+')[0];
            if(Bundle.Order(current)>=Bundle.Order(Bundle.Current))throw new InvalidDataException();
            if(owner!=null)
            {
                using var ready=EventWaitHandle.OpenExisting(args[2]);
                ready.Set();
                if(!owner.WaitForExit(25000))return 1;
            }
            else if(MessageBox.Show(Ui.F("将 {0} 更新至 {1} 并重启？\n请先退出旧版并撤销待复工安排。将备份程序文件，保留设置。",root,Bundle.Current),Title,
                MessageBoxButtons.OKCancel,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.OK)return 0;
        }
        catch{MessageBox.Show(Ui.T("更新包、版本或目标目录不匹配。请完整解压新版并选择旧版程序。"),Title);return 1;}
        using var mutex=new Mutex(false,@"Local\CodexReserve."+WindowsIdentity.GetCurrent().User!.Value);
        try
        {
            if(!mutex.WaitOne(3000)){MessageBox.Show(Ui.T("请先从托盘退出 Save My Quota。"),Title);return 1;}
            try{Apply(root,payload,modern:modern);}finally{mutex.ReleaseMutex();}
        }
        catch{MessageBox.Show(Ui.T("更新未完成，请核对文件占用和 backup 备份。"),Title);return 1;}
        try{Process.Start(new ProcessStartInfo(main){WorkingDirectory=root,UseShellExecute=false});}
        catch{MessageBox.Show(Ui.T("已更新，请手动启动 ")+main,Title);}
        return 0;
    }
}
