using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Reserve;

public sealed record HookSnapshot(Func<string,string,bool> Check,Func<string,string,bool> Auto,Action<TurnRef> Receipt, Func<bool>? Urgent=null,Action<string>? ChildScope=null,Func<bool>? Early=null);

public static class Hook
{
    public static string RemovalSignal(string executable)=>@"Local\SMQ.Remove."+PipeName(executable);

    public static string PipeName(string executable)
    {
        string home=Environment.GetEnvironmentVariable("CODEX_HOME")
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),".codex");
        return PipeName(executable,home);
    }

    public static string PipeName(string executable,string home)
    {
        string scope=Path.GetFullPath(executable)+"|"+Path.TrimEndingDirectorySeparator(Path.GetFullPath(home));
        return "CodexReserve.v5."+Convert.ToHexString(SHA256.HashData(
            Encoding.UTF8.GetBytes(scope.ToUpperInvariant())))[..24];
    }

    // A previous v5 installation can still be invoked by an open Codex thread.
    // The marker only contains the exact approved destination digest, never a command.
    public static string Destination(string exe,string home,string folder)
    {
        var original=PipeName(exe,home);
        try
        {
            var marker=Path.Combine(folder,original+".moved");
            if(!File.Exists(marker))return original;
            var config=Path.Combine(home,"hooks.json");
            if(new[]{marker,config}.Any(f=>new FileInfo(f).Length>16384||
                File.GetAttributes(f).HasFlag(FileAttributes.ReparsePoint)))return original;
            var raw=File.ReadAllText(config);
            using var doc=JsonDocument.Parse(raw);
            var command=doc.RootElement.GetProperty("hooks").GetProperty("PostToolUse")[0]
                .GetProperty("hooks")[0].GetProperty("command").GetString()!;
            var target=command[..^5].Trim('"');
            if(!Path.IsPathFullyQualified(target)||!Path.GetFileName(target).Equals("CodexReserve.exe",StringComparison.OrdinalIgnoreCase)||
                (raw!=Configuration(target)&&raw!=WithCompact(target)))return original;
            string destination=PipeName(target,home);
            if(File.ReadAllText(marker)==destination)return destination;
        }
        catch(Exception e) when(e is not OutOfMemoryException){}
        return original;
    }

    public static void RememberMove(string folder,string home,string prior,string current)
    {
        Directory.CreateDirectory(folder);
        string path=Path.Combine(folder,PipeName(prior,home)+".moved");
        string temp=path+"."+Guid.NewGuid().ToString("N");
        try
        {
            using(var stream=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                stream.Write(Encoding.ASCII.GetBytes(PipeName(current,home)));
            File.Move(temp,path,true);
        }
        finally{File.Delete(temp);}
    }

    public const string Message = "Save My Quota: the configured remaining quota threshold has been reached. " +
        "Please wrap up this turn at the next safe checkpoint. Do not expand scope, start new phases or delegate more work. " +
        "Preserve existing work, avoid extra tests, commits, uploads or long reports. " +
        "Briefly state progress, unfinished items and next step in the user's language, then end this turn and await the user.";

    public static readonly string Response = Output(Message);
    static string Output(string text) => JsonSerializer.Serialize(new
    {
        hookSpecificOutput = new { hookEventName = "PostToolUse", additionalContext = text }
    });

    public static string Command(string path)
    {
        if (!Path.IsPathFullyQualified(path) || path.IndexOfAny("%!\"\r\n".ToCharArray()) >= 0)
            throw new ArgumentException(nameof(path));
        return path.All(c => char.IsAsciiLetterOrDigit(c) || ":\\._-".Contains(c))
            ? path + " hook" : $"\"{path}\" hook";
    }

    public static string Configuration(string path)
    {
        string command = Command(path);
        return JsonSerializer.Serialize(new
        {
            hooks = new { PostToolUse = new[] { new { hooks = new[] { new { type = "command", command, timeout = 5 } } } } }
        }, new JsonSerializerOptions { WriteIndented = true });
    }

    public static string CompactCommand(string path)=>Command(path)[..^4]+"compact";
    public static string WithCompact(string path)
    {
        var config=System.Text.Json.Nodes.JsonNode.Parse(Configuration(path))!;
        config["hooks"]!["PostCompact"]=JsonSerializer.SerializeToNode(new[]{
            new {matcher="auto",hooks=new[]{new {type="command",command=CompactCommand(path),timeout=5}}}});
        return config.ToJsonString(new JsonSerializerOptions {WriteIndented=true});
    }

    // Send only digests for ordinary calls. Return the ID pair for metadata checks
    // only after writing the fixed request to Codex's stdout.
    static TurnRef? Target(JsonElement input,bool compact)
    {
        if (input.GetProperty("hook_event_name").GetString() != (compact?"PostCompact":"PostToolUse") ||
            compact && input.GetProperty("trigger").GetString()!="auto") return null;
        var session = input.GetProperty("session_id").GetString();
        var turn = input.GetProperty("turn_id").GetString();
        if (!Guid.TryParseExact(session, "D", out var s) || !Guid.TryParseExact(turn, "D", out var t)
            || s == Guid.Empty || t == Guid.Empty) return null;
        return new TurnRef(s,t);
    }

    public static async Task Run(string name, Stream input, TextWriter output, Action<Exception>? onError = null,bool compact=false)
    {
        using var timeout = new CancellationTokenSource(2500);
        try
        {
            using var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly, System.Security.Principal.TokenImpersonationLevel.Identification);
            using var doc = await JsonDocument.ParseAsync(input, cancellationToken: timeout.Token);
            if (Target(doc.RootElement,compact) is not TurnRef target) return;
            // In child events session_id identifies the protection scope. Only
            // agent_id + turn_id addresses the actual turn on the app server.
            bool child=doc.RootElement.TryGetProperty("agent_id",out var agent)&&agent.ValueKind!=JsonValueKind.Null;
            byte[] challenge;
            if(child)
            {
                if(compact || agent.ValueKind!=JsonValueKind.String || !agent.TryGetGuid(out var thread) ||
                    thread==Guid.Empty || thread==target.Thread)return;
                challenge=SHA256.HashData(target.Thread.ToByteArray());
                target=new(thread,target.Turn);
            }
            else
            {
                if(doc.RootElement.TryGetProperty("agent_type",out var role)&&role.ValueKind!=JsonValueKind.Null)return;
                challenge=compact?new byte[32]:DesktopCheck.Find(doc.RootElement);
            }
            await pipe.ConnectAsync(250, timeout.Token);
            byte[] header = [..target.Header(),..challenge,child?(byte)2:compact?(byte)1:(byte)0];
            await pipe.WriteAsync(header, timeout.Token);
            var reply = new byte[1];
            await pipe.ReadExactlyAsync(reply, timeout.Token);
            if (compact || reply[0] is not (1 or 2 or 3 or 4 or 5 or 6 or 7)) return;
            string context;
            if(Ui.IsEnglish)
            {
                var request=reply[0] switch
                {
                    7=>"Save My Quota: This turn reached the user’s early stop limit. Save progress at the next safe point, list what remains and end this turn. Do not arrange a resume or change other tasks.",
                    5 or 6=>"Save My Quota: Second quota reminder. Stop adding work and tests. Save only what is necessary, summarize unfinished work and end the turn.",
                    _=>Message
                };
                if(reply[0] is 4 or 6)
                    request+=" Only if work remains that can continue automatically, without a user pause, pending approval or open question, end your reply with this exact separate line: "+AutoContinue.EnglishMarker;
                if(reply[0]==2)
                    request+=" Desktop test. End your short reply with code "+DesktopCheck.Code(Convert.ToHexString(challenge))+". Do not use more tools.";
                context=Output(request);
            }
            else
            {
            var message=reply[0]==7 ? "Save My Quota: 用户为本轮设置的提前停工线已到。请在下一个安全节点保存进度，简述剩余事项并结束本轮，不安排复工，也不要干预其他任务。":
                reply[0] is 5 or 6 ? "Save My Quota: 额度已降至第二档。请立即停止新增工作和测试，仅做安全保存所必需的操作，简述未完成事项并结束本轮。":Message;
            context = reply[0] is 4 or 6 ? Output(message+" 仅当仍有可自动继续的工作，且没有用户要求暂停、审批或待确认事项时，在回复最后单独写一句“"+AutoContinue.Marker+"” 否则不要写这句话。") : reply[0]==2 ? Output(Message + " 这是一次桌面验收。请在简短的收尾回复末尾写出验收码 " +
                DesktopCheck.Code(Convert.ToHexString(challenge)) + "，不要再调用工具。") : Output(message);
            }
            await output.WriteLineAsync(context);
            await output.FlushAsync();
            await pipe.WriteAsync(target.Bytes(), timeout.Token);
            await pipe.ReadExactlyAsync(reply, timeout.Token);
        }
        catch (Exception e) { onError?.Invoke(e); }
    }

    public static async Task Serve(string name, Func<string,string,bool> check, CancellationToken cancel,
        Action<TurnRef>? written = null, Func<string,string,string,bool>? trial = null, Action<TurnRef>? ordinaryReceipt = null,
        Action<string,string>? compacted=null, Func<string,string,bool>? reminder=null, Action<TurnRef>? reminded=null, Func<string,string,bool>? auto=null, Action? ready=null, Func<HookSnapshot>? capture=null)
    {
        const int capacity=32;
        var active=new List<Task>(capacity);
        while (!cancel.IsCancellationRequested)
        {
            // Creating instance 33 throws on Windows. Wait for a real slot
            // instead of dropping into the listener's three-second restart.
            active.RemoveAll(task=>task.IsCompleted);
            if(active.Count==capacity)
            {
                await Task.WhenAny(active).WaitAsync(cancel);
                continue;
            }
            var pipe = new NamedPipeServerStream(name, PipeDirection.InOut, capacity,
                PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            try { ready?.Invoke(); await pipe.WaitForConnectionAsync(cancel); }
            catch { pipe.Dispose(); throw; }
            active.Add(Answer(pipe, check, cancel, written, trial, ordinaryReceipt,compacted,reminder,reminded,auto,capture));
        }
    }

    static async Task Answer(NamedPipeServerStream pipe, Func<string,string,bool> check, CancellationToken cancel,
        Action<TurnRef>? written, Func<string,string,string,bool>? trial, Action<TurnRef>? ordinaryReceipt,
        Action<string,string>? compacted, Func<string,string,bool>? reminder, Action<TurnRef>? reminded, Func<string,string,bool>? auto, Func<HookSnapshot>? capture)
    {
        using (pipe)
        using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel))
        {
            timeout.CancelAfter(3000);
            try
            {
                var header = new byte[97];
                await pipe.ReadExactlyAsync(header, timeout.Token);
                string session = Convert.ToHexString(header,0,32);
                string key = Convert.ToHexString(header,32,32);
                bool child=header[96]==2;
                if(!child && header[96]!=0)
                {
                    if(header[96]==1) compacted?.Invoke(session,key);
                    await pipe.WriteAsync(new byte[]{0},timeout.Token);
                    return;
                }
                string extra=Convert.ToHexString(header,64,32);
                bool test = !child && trial?.Invoke(session,key,extra) == true;
                var snapshot=test?null:capture?.Invoke();
                if(child)snapshot?.ChildScope?.Invoke(extra);
                byte decision = test ? (byte)2 : (snapshot?.Check??check)(session,key) ? (byte)1 :
                    !child && reminder?.Invoke(session,key)==true ? (byte)3 : (byte)0;
                if(decision==1 && snapshot?.Early?.Invoke()==true)decision=7;
                bool follow=decision==3;
                if(!child && (decision==1 || follow) && (snapshot?.Auto??auto)?.Invoke(session,key)==true)decision=4;
                if(!follow && snapshot?.Urgent?.Invoke()==true && decision is 1 or 4)
                    decision=decision==4?(byte)6:(byte)5;
                await pipe.WriteAsync(new byte[] {decision}, timeout.Token);
                if (decision == 0) return;
                var pair = new byte[32];
                await pipe.ReadExactlyAsync(pair, timeout.Token);
                var target = TurnRef.Decode(pair);
                if (target.Thread == Guid.Empty || target.Turn == Guid.Empty ||
                    !header.AsSpan(0,64).SequenceEqual(target.Header())) return;
                if(follow) reminded?.Invoke(target);
                else
                {
                    if(!test && !child && decision!=7) (snapshot?.Receipt??ordinaryReceipt)?.Invoke(target);
                    written?.Invoke(target);
                }
                await pipe.WriteAsync(new byte[] { 1 }, timeout.Token);
            }
            catch (IOException) { }
            catch (OperationCanceledException) { }
        }
    }
}

