using Reserve;
using System.Text.Json;

// Explicitly read only. No prompts, subscriptions, queue or hook installation.
bool json=args.LastOrDefault()=="--json";
if(json)args=args[..^1];
if(args is ["--help"] or ["-h"])
{
    Console.WriteLine("SaveMyQuota.Status [--codex <absolute-path>] [--json]");
    Console.WriteLine("Windows can detect the signed CLI. On Unix specify a trusted executable.");
    return 0;
}
if(args is not ([] or ["--codex",_]))return Error(2,"invalid_arguments");
try
{
    string home=Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    string exe="";
    if(args is ["--codex",var path])
    {
        if(!Path.IsPathFullyQualified(path))return Error(2,"absolute_path_required");
        if(OperatingSystem.IsWindows())exe=Installation.VerifiedPath(path);
        else
        {
            var file=new FileInfo(path);
            if(!file.Exists || file.Name!="codex")return Error(2,"expected_codex_executable");
            exe=(file.ResolveLinkTarget(true)??file).FullName;
            var mode=File.GetUnixFileMode(exe);
            if((mode&(UnixFileMode.OtherWrite|UnixFileMode.GroupWrite))!=0 ||
               (mode&(UnixFileMode.UserExecute|UnixFileMode.GroupExecute|UnixFileMode.OtherExecute))==0)
                return Error(2,"check_file_permissions");
        }
    }
    else if(OperatingSystem.IsWindows())
        exe=Installation.Resolve(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
    if(string.IsNullOrEmpty(exe)||!File.Exists(exe))return Error(2,"trusted_codex_required");

    using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(20));
    using var client=new Codex(exe,home);
    var data=await client.Read(timeout.Token);
    var now=DateTimeOffset.UtcNow;
    if(!data.Fresh(now)||data.Windows.Any(w=>w.Reset<=now))return Error(3,"stale_sample");
    var windows=data.Windows.OrderBy(w=>w.Minutes).Select(w=>new{
        minutes=w.Minutes,remainingPercent=w.Remaining,resetUtc=w.Reset.UtcDateTime
    }).ToArray();
    if(json)
        Console.WriteLine(JsonSerializer.Serialize(new{sampledUtc=data.Sampled.UtcDateTime,
            incomplete=data.Incomplete,windows,resetCards=data.ResetCards,firstExpiryUtc=data.CardExpiry?.UtcDateTime}));
    else
    {
        foreach(var w in windows)
            Console.WriteLine($"{(w.minutes==300?"5h":"7d")}  {w.remainingPercent,3}%   reset {w.resetUtc.ToLocalTime():yyyy-MM-dd HH:mm zzz}");
        if(data.ResetCards>0)Console.WriteLine(data.CardLabel(now));
        if(data.Incomplete)Console.WriteLine("Incomplete sample. Missing windows are unknown.");
    }
    return data.Incomplete?4:0;
}
catch(OperationCanceledException){return Error(3,"timeout");}
catch{return Error(3,"quota_unavailable");}

int Error(int code,string message)
{
    Console.Error.WriteLine(json?JsonSerializer.Serialize(new{error=message}):message);
    return code;
}
