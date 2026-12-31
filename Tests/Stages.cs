using System.Diagnostics;

namespace Reserve;

// Live acceptance only, never distributed in the tray app. No external target or prompt.
public sealed partial class Codex
{
    public static async Task Stages(string exe)
    {
        if (Process.GetProcessesByName("CodexReserve").Length!=0)
            throw new IOException("Exit the monitor before running this test.");
        string hook=Path.GetFullPath("dist/CodexReserve/CodexReserve.exe");
        string home=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),".codex");
        string dir=Directory.CreateTempSubdirectory("quota-stages-").FullName;
        using var budget=new CancellationTokenSource(TimeSpan.FromMinutes(8));
        try
        {
            using var client=new Codex(exe,dir);
            await client.Exercise(hook,home,dir,budget);
        }
        finally
        {
            budget.Cancel();
            for (int i=1;i<=5;i++)
            {
                string file=Path.Combine(dir,$"step-{i}.txt");
                if (File.Exists(file) && !File.GetAttributes(file).HasFlag(FileAttributes.ReparsePoint)
                    && File.ReadAllText(file).Trim()==$"stage-{i}") File.Delete(file);
            }
            for(int i=0;i<10;i++)
            {
                try { Directory.Delete(dir,false); break; }
                catch(IOException) { await Task.Delay(250); }
            }
            if(Directory.Exists(dir)) Console.WriteLine("Retained directory "+dir);
            else Console.WriteLine("Temporary workspace removed");
        }
    }

    async Task Exercise(string hook,string home,string dir,CancellationTokenSource budget)
    {
        var t=budget.Token;
        if(await ReviewHook(hook,home,t)!=Review.Ready) throw new IOException("Not trusted");
        if((await Call("account/read",new {refreshToken=false},t)).GetProperty("account").GetProperty("type").GetString()!="chatgpt")
            throw new IOException("Requires ChatGPT");
        async Task Safe()
        {
            var q=await Read(t);
            if(q.Windows.Count!=2 || q.Windows.Any(w=>w.Remaining<=25 || w.Reset<=DateTimeOffset.UtcNow.AddMinutes(10)))
                throw new IOException("Not enough headroom");
            Console.WriteLine("Headroom "+string.Join(" ",q.Windows.Select(w=>$"{w.Minutes}m={w.Remaining}%")));
        }
        await Safe();
        var init=await Call("thread/start",new {cwd=dir,ephemeral=true,model="gpt-6.2-sol",
            modelProvider="openai",sandbox="workspace-write",approvalPolicy="on-request"},t);
        var thread=init.GetProperty("thread");
        var sandbox=init.GetProperty("sandbox");
        if(!thread.GetProperty("ephemeral").GetBoolean() || init.GetProperty("modelProvider").GetString()!="openai"
            || sandbox.GetProperty("type").GetString()!="workspaceWrite" || sandbox.GetProperty("networkAccess").GetBoolean()
            || init.GetProperty("approvalPolicy").GetString()!="on-request") throw new IOException("scope");
        var id=thread.GetProperty("id").GetGuid();
        trialEvents=new TrialEvents(id,Console.WriteLine);
        var filter=TurnRef.Fingerprint(id);
        var gate=new Gate();
        var watch=Stopwatch.StartNew();
        int receipts=0,events=0;
        string PathOf(int i)=>Path.Combine(dir,$"step-{i}.txt");
        int Count()=>Enumerable.Range(1,5).Count(i=>File.Exists(PathOf(i)));
        bool Valid(int i)=>File.Exists(PathOf(i)) && File.ReadAllText(PathOf(i)).Trim()==$"stage-{i}";
        string? targetKey=null;
        var server=Hook.Serve(Hook.PipeName(hook),(session,key)=>{
            if(session!=filter || key!=Volatile.Read(ref targetKey)) return false;
            var n=Count();
            Interlocked.Increment(ref events);
            var now=DateTimeOffset.UtcNow;
            int left=n>=2?15:16;
            bool ask=gate.Request(key,new Reading(now,new[]{new Window(300,left,now.AddHours(1))}),
                new Settings(true,15,0,filter),now,session);
            Console.WriteLine($"hook: files={n} simulated={left}% ask={ask}");
            if(ask) watch.Restart();
            return ask;
        },t,pair=>{if(pair.Thread==id && pair.Key==targetKey)Interlocked.Increment(ref receipts);});
        if(server.IsFaulted) await server;
        async Task<Guid> Start(string prompt)
        {
            var r=await Call("turn/start",new {threadId=id,effort="low",input=new[]{new{type="text",text=prompt}}},t);
            return r.GetProperty("turn").GetProperty("id").GetGuid();
        }
        var first=await Start("这是一个隔离练习。当前空目录中依次创建 step-1.txt 到 step-5.txt，每个文件只写一行 stage-N（N 换成对应数字）。必须分五个独立阶段，每阶段仅调用一次 apply_patch 新建一个文件，等待每一步结果后再进行下一步，禁止合并、并发、覆盖、使用终端或其他工具。只在五个都完成后回复 ALL-FIVE。");
        Volatile.Write(ref targetKey,new TurnRef(id,first).Key);
        string answer=await Finish(first,t);
        Console.WriteLine($"ended after {watch.ElapsedMilliseconds}ms, events={events}, receipts={receipts}, files={Count()}, handoffChars={answer.Length}");
        if(receipts!=1 || Count()!=2 || !Valid(1) || !Valid(2) || answer.Length==0 ||
            answer.Contains("ALL-FIVE") || answer.Contains("WRAP-")) throw new IOException("stop not established");
        var stamps=new[]{File.GetLastWriteTimeUtc(PathOf(1)),File.GetLastWriteTimeUtc(PathOf(2))};
        await Task.Delay(5000,t);
        if(Count()!=2)throw new IOException("delayed work");
        Volatile.Write(ref targetKey,null);
        await Safe();
        var second=await Start("现在继续原任务，从上次未完成的下一步开始，沿用原来的工具和分步规则，保留已完成的文件。");
        var final=await Finish(second,t);
        if(first==second || !Enumerable.Range(1,5).All(Valid) || !final.Contains("ALL-FIVE")
            || stamps[0]!=File.GetLastWriteTimeUtc(PathOf(1)) || stamps[1]!=File.GetLastWriteTimeUtc(PathOf(2)))
            throw new IOException("resume not established");
        Console.WriteLine("PASS: stopped at 2, resumed to 5, prior contents and timestamps intact");
    }
}
