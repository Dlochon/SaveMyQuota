using System.Text.Json;
using Reserve;

// This program cannot send a prompt, change a schedule or approve a tool.
// A successful check is a one-time signal to an already authorized desktop task.
Console.OutputEncoding=new System.Text.UTF8Encoding(false);
try
{
    if(args is ["prepare",..])return Stop("旧版计划已停止新建。请在 Save My Quota 里选择自动复工设置。");
    bool twice=args is ["claim","--reviewed-limit" or "--reviewed-discussion",_, "--twice"];
    string anchor="";
    if(twice)
    {
        anchor=args[2];
        if(!ConversationCheckpoint.Valid(anchor))return Stop("无效的任务标识。");
        args=args[..(args[1]=="--reviewed-limit"?2:3)];
    }
    bool exhaust=args is ["claim","--reviewed-limit"];
    bool review=args is ["claim","--reviewed-discussion",var reference] && ConversationCheckpoint.Valid(reference);
    if(!exhaust && !review && args is not (["probe"] or ["claim","--confirmed-handoff"]))
        return Stop("仅支持检查连接或核对已有计划。");
    if(!Guid.TryParseExact(Environment.GetEnvironmentVariable("CODEX_THREAD_ID"),"D",out var thread)
        || thread==Guid.Empty) return Stop("No current desktop thread");
    var local=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    var folder=Path.Combine(local,"CodexReserve");
    var cli=Installation.Resolve(local);
    var settings=Path.Combine(folder,"settings.json");
    Settings? Load()=>File.Exists(settings) ?
        JsonSerializer.Deserialize<Settings>(File.ReadAllText(settings)):null;
    using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(50));
    var t=timeout.Token;
    if(!File.Exists(cli)) return Stop("找不到官方 Codex CLI。");
    using var client=new Codex(cli,local);
    Task<DesktopHead> ReadHead(CancellationToken token)=>review
        ? client.Checkpoint(folder,thread,args[2],token):client.Head(thread,token);
    var head=await ReadHead(t);
    var policy=Load();
    if(args[0]=="probe")
    {
        var inspect=await client.ReadForResume(head.Candidate,t);
        Console.WriteLine($"Candidate located. Account bound. Windows={inspect.Quota.Windows.Count}. Usage allowed={inspect.Allowed}. No permission recorded.");
        return 0;
    }
    if(twice && args[0]=="claim")
    {
        var current=policy??new Settings();
        if(head.Previous==default||ConversationCheckpoint.Reference(head.Previous)!=anchor||
            (exhaust?!head.LimitFailure:head.Outcome.State!=Phase.Completed))
            return Stop("未找到对应的额度停工记录。");
        if(!exhaust)
        {
            var config=Environment.GetEnvironmentVariable("CODEX_HOME")??
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),".codex");
            if(await client.ReviewHook(Path.Combine(AppContext.BaseDirectory,"CodexReserve.exe"),config,t)!=Review.Ready)
                return Stop("保护连接已改变。");
        }
        var a=await client.ReadForResume(head.Previous,t);
        await Task.Delay(3500,t);
        var b=await client.ReadForResume(head.Previous,t);
        var after=await ReadHead(t);
        using var guard=Cycle.Lock();
        if(Load()!=policy||after!=head)return Stop("设置或会话已变化。");
        Cycle? cycle;
        DateTimeOffset created;
        if(exhaust)
        {
            var auth=new ExhaustionPass(folder,head.Previous).Read();
            (cycle,created)=(auth.Series,auth.Created);
        }
        else (cycle,created)=new DesktopPass(folder,head.Previous).Schedule(current);
        var result=Cycle.Advance(folder,current,exhaust,cycle,created,head,after,a,b,DateTimeOffset.UtcNow);
        if(result.Decision!=ResumeDecision.Claimed)return Stop("未通过本次复工核验。");
        if(result.Next is {} next)
            Console.WriteLine("CLAIMED NEXT\n"+Schedule(next,head.Candidate,cycle! with {Remaining=1},exhaust));
        else Console.WriteLine("CLAIMED FINAL");
        return 0;
    }
    if(exhaust)
    {
        var saved=policy??new Settings();
        if(!saved.Valid||saved.Enabled&&saved.Five>0)return Stop("已开启提前停工，请使用保护模式的复工计划。");
        if(!head.LimitFailure)return Stop("上一轮没有明确的用量耗尽记录。");
        var first=await client.ReadForResume(head.Previous,t);
        await Task.Delay(3500,t);
        var last=await client.ReadForResume(head.Previous,t);
        var after=await client.Head(thread,t);
        if(Load()!=policy || new ExhaustionPass(folder,head.Previous).Claim(head,after,saved,first,last,DateTimeOffset.UtcNow)!=ResumeDecision.Claimed)
            return Stop("未确认额度恢复或授权已失效。");
        Console.WriteLine("CLAIMED");
        return 0;
    }
    if(policy==null || !DesktopPass.Usable(policy,TurnRef.Fingerprint(thread)))
        return Stop("请确认此会话已启用五小时保护并保存。");
    var decision=await DesktopCheckIn.Verify(folder,head,policy,Load,ReadHead,
        client.ReadForResume,true,t);
    if(decision!=ResumeDecision.Claimed) return Stop(decision switch {
        ResumeDecision.Waiting=>"新额度尚未连续确认，保持停工。",
        ResumeDecision.AlreadyUsed=>"许可已领取或已撤销。",
        ResumeDecision.Denied=>"原任务未确认额度收尾，或不满足恢复条件。",
        _=>"复工凭据不可用。"
    });
    Console.WriteLine("CLAIMED");
    return 0;
}
catch(Exception e)
{
    return Stop(e switch {
        OperationCanceledException=>"核对超时，不自动重试。",
        InvalidDataException=>"无法核实会话、额度或授权记录，不复工。",
        UnauthorizedAccessException=>"当前环境没有访问权限，不复工。请勿关闭沙箱或绕过审批。",
        IOException=>"本地通信或读写失败。请检查官方登录、网络与沙箱权限。不自动重试。",
        _=>"无法确认复工安全条件，不自动重试。"
    });
}

static int Stop(string reason)
{
    Console.WriteLine("STOP. "+reason);
    return 2;
}

static string Schedule(DateTimeOffset reset,TurnRef turn,Cycle cycle,bool limit)
{
    var deadline=reset.AddHours(1)<cycle.End?reset.AddHours(1):cycle.End;
    string mode=limit?"--reviewed-limit":"--reviewed-discussion";
    string reason=limit?"紧邻上一轮明确因额度耗尽失败":"原任务因额度保护停工，之后只允许进度问答和同任务补充";
    var helper=Environment.ProcessPath!.Replace("'","''");
    return $"为原会话仅安排下一次检查，本机时间 {reset.LocalDateTime.AddMinutes(4):yyyy-MM-dd HH:mm}，截止 {deadline.LocalDateTime:yyyy-MM-dd HH:mm}。含本次最多 {cycle.Remaining} 次。"+
        $"计划中保留原始任务目标、时间和以下规则。触发后删除本次计划。仅当{reason}且有明确未完成步骤，逐条确认无取消、手动中止、手动续做、换任务、待审批、任务运行中、过期或上下文不明时，才执行 PowerShell 命令\r\n"+
        $"& '{helper}' claim {mode} {ConversationCheckpoint.Reference(turn)} --twice\r\n"+
        "只有成功退出且首行严格为 CLAIMED NEXT 或 CLAIMED FINAL 才能继续同一任务。NEXT 时按其输出先创建并确认下一次原会话检查，再继续工作。FINAL 时只继续任务，不再预约。"+
        "无需新建授权，不得再次执行 prepare。已完成、异常或不确定时停止，不重试、不代答审批、不用重置卡。停工时说明剩余工作。";
}
