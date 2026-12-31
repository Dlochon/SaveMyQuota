using System.Text.Json;
using System.Diagnostics;

namespace Reserve;

// Explicit acceptance test only. Uses its own stdio process and accepts NO external
// thread, prompt or threshold. The tray polling instance never starts a turn.
public sealed partial class Codex
{
    sealed class TrialEvents(Guid session, Action<string> log)
    {
        public readonly Action<string> Log = log;
        public readonly HashSet<string> Observed = new();
        public Guid Session { get; } = session;
        public readonly Dictionary<Guid,string> Responses = new();
        public readonly Dictionary<Guid,string> Ended = new();
        public readonly Dictionary<Guid,Observation> Outcomes = new();
    }

    TrialEvents? trialEvents;

    void ReceiveTrialEvent(JsonElement message)
    {
        var method = message.GetProperty("method").GetString() ?? "";
        if (method is "error" or "warning" or "turn/started" or "turn/completed" or "item/started" or "item/completed" or "item/agentMessage/delta" or "thread/status/changed")
            if (trialEvents!.Observed.Add(method)) trialEvents.Log(method);
        if (message.TryGetProperty("id", out _)) throw new IOException("approval or tool call requested");
        if (!message.TryGetProperty("params", out var p) || p.ValueKind != JsonValueKind.Object ||
            !p.TryGetProperty("threadId",out var id) || id.GetGuid() != trialEvents!.Session) return;
        switch (message.GetProperty("method").GetString())
        {
            case "error":
                var err = p.GetProperty("error");
                var detail = err.GetRawText();
                var known = new[] {"401","403","429","502","503","504","connection","timeout","stream","unsupported","websocket","rate limit","not available","not supported","model","reconnecting","overloaded","usageLimitExceeded","badRequest"};
                trialEvents.Log("服务状态 " + string.Join(" ",known.Where(x=>detail.Contains(x,StringComparison.OrdinalIgnoreCase))));
                break;
            case "item/completed":
                var item = p.GetProperty("item");
                if (item.GetProperty("type").GetString()=="agentMessage")
                {
                    var turn = p.GetProperty("turnId").GetGuid();
                    trialEvents.Responses[turn] = trialEvents.Responses.GetValueOrDefault(turn,"") +
                        item.GetProperty("text").GetString();
                }
                break;
            case "turn/completed":
                var ended = p.GetProperty("turn");
                var key=ended.GetProperty("id").GetGuid();
                trialEvents.Ended[key] = ended.GetProperty("status").GetString()!;
                if(trialEvents.Ended[key]=="completed" && ended.TryGetProperty("completedAt",out var end) &&
                    end.ValueKind==JsonValueKind.Number && ended.TryGetProperty("durationMs",out var duration) &&
                    duration.ValueKind==JsonValueKind.Number)
                    trialEvents.Outcomes[key]=new(Phase.Completed,end.GetInt64(),duration.GetInt64());
                break;
        }
    }

    async Task<string> Finish(Guid turn, CancellationToken cancel)
    {
        while (!trialEvents!.Ended.ContainsKey(turn))
        {
            var line = await child.StandardOutput.ReadLineAsync(cancel) ?? throw new EndOfStreamException();
            using var doc = JsonDocument.Parse(line);
            if (doc.RootElement.TryGetProperty("method", out _)) ReceiveTrialEvent(doc.RootElement);
        }
        if (trialEvents.Ended[turn] != "completed") throw new IOException("missing completed status");
        return trialEvents.Responses.GetValueOrDefault(turn, "");
    }

    public static async Task RunTrial(string executable, Action<string> log, CancellationToken cancel, string? grantDirectory=null)
    {
        var folder = Directory.CreateTempSubdirectory("quota-accept-");
        try
        {
            using var client = new Codex(executable,folder.FullName);
            await client.Trial(folder.FullName,log,cancel,grantDirectory);
        }
        finally
        {
            // Never recurse into a directory used by a subprocess.
            try { folder.Delete(false); } catch (IOException) { }
        }
    }

    async Task Trial(string cwd, Action<string> log, CancellationToken cancel, string? grantDirectory=null)
    {
        await Initialize(cancel);
        var account = await Call("account/read",new {refreshToken=false},cancel);
        if (account.GetProperty("account").GetProperty("type").GetString() != "chatgpt")
            throw new IOException("需要官方 ChatGPT 登录");
        var models = (await Call("model/list",new {limit=100},cancel)).GetProperty("data");
        var allowed = new[]{"gpt-6.2-sol","gpt-6.1-sol","gpt-6-luna","gpt-5.4-mini"};
        string? model = allowed.FirstOrDefault(name => models.EnumerateArray().Any(m =>
            m.GetProperty("model").GetString()==name && !m.GetProperty("hidden").GetBoolean() &&
            m.GetProperty("supportedReasoningEfforts").EnumerateArray().Any(e=>
                e.GetProperty("reasoningEffort").GetString()=="low")));
        if (model == null) throw new IOException("未找到可用的低推理测试模型");
        log("测试模型 " + model);

        async Task<Reading> SafeReading()
        {
            var data = await Read(cancel);
            var now = DateTimeOffset.UtcNow;
            if (!data.Fresh(now) || !data.Windows.Any(w => w.Minutes == 300) ||
                data.Windows.Any(w => w.Remaining <= 20 || w.Reset <= now.AddMinutes(2)))
                throw new IOException("额度不足、窗口不可用或即将重置，取消验收");
            return data;
        }

        var reading = await SafeReading();
        var initial=grantDirectory==null?null:await ReadForResume(new TurnRef(Guid.NewGuid(),Guid.NewGuid()),cancel);
        if(initial!=null)
        {
            if(!initial.Allowed || initial.Quota.Windows.Count!=2 ||
                initial.Quota.Windows.Any(w=>w.Remaining<=25 || w.Reset<=DateTimeOffset.UtcNow.AddMinutes(5)))
                throw new IOException("无人值守实验余量不足");
            reading=initial.Quota;
        }
        int threshold = reading.Windows.Single(w=>w.Minutes==300).Remaining;
        log($"本次测试线 {threshold}% · 不保存到监控设置");
        var created = await Call("thread/start",new {
            model,modelProvider="openai",ephemeral=true,sandbox="read-only",cwd
        },cancel);
        if (created.GetProperty("modelProvider").GetString()!="openai" ||
            created.GetProperty("model").GetString()!=model ||
            !created.GetProperty("thread").GetProperty("ephemeral").GetBoolean() ||
            created.GetProperty("sandbox").GetProperty("type").GetString()!="readOnly")
            throw new IOException("临时只读环境验证失败");
        Guid session = created.GetProperty("thread").GetProperty("id").GetGuid();
        trialEvents = new TrialEvents(session,log);
        async Task<Guid> Start(string prompt)
        {
            var response = await Call("turn/start", new {threadId=session,effort="low",
                input=new[]{new{type="text",text=prompt}}},cancel);
            return response.GetProperty("turn").GetProperty("id").GetGuid();
        }
        string token = Guid.NewGuid().ToString("N")[..8];
        string marker = "PAUSED-" + Guid.NewGuid().ToString("N")[..8];
        var turn = await Start($"只做文本练习，不调用工具，不访问文件。记住练习编号 {token}。请列举 8 种常见水果，每种写一句简短的颜色描述。全部列完后以 LIST-FINISHED 结束。");
        await Task.Delay(1000,cancel);
        var target = new TurnRef(session,turn);
        var fingerprint = TurnRef.Fingerprint(session);
        var policy = new Settings(true,threshold,0,fingerprint);
        if (!new Gate().Request(target.Key,reading,policy,DateTimeOffset.UtcNow,fingerprint))
            throw new IOException("阈值未命中");
        var ticket=initial==null?null:ResumeTicket.Arm(initial with {Target=target.Key,Session=fingerprint},
            policy with {Week=20},true,DateTimeOffset.UtcNow);
        if(initial!=null && ticket==null) throw new IOException("无法绑定本次额度窗口");
        var timer = Stopwatch.StartNew();
        var accepted = await Call("turn/steer",new {
            threadId=session,expectedTurnId=turn,input=new[]{new{type="text",
                text=Hook.Message + " End your short checkpoint with exactly " + marker + ". Do not use tools."}}
        },cancel);
        if (accepted.GetProperty("turnId").GetGuid()!=turn) throw new IOException("轮次不一致");
        log($"目标轮次已接受收尾请求 · {timer.ElapsedMilliseconds} ms");
        string answer = await Finish(turn,cancel);
        bool observed = answer.TrimEnd().EndsWith(marker,StringComparison.Ordinal);
        bool finished = answer.Contains("LIST-FINISHED",StringComparison.Ordinal);
        log($"收到完成事件 · {timer.ElapsedMilliseconds} ms · 收尾标记 {(observed?"命中":"未命中")} · 原任务完成标记 {(finished?"出现":"未出现")}");
        if (!observed || finished) throw new IOException("收尾行为未通过");
        if(ticket!=null && grantDirectory!=null)
        {
            if(!trialEvents.Outcomes.TryGetValue(turn,out var ended) || ended.End<ticket.Issued.ToUnixTimeSeconds()
                || ended.End>=ticket.Reset.ToUnixTimeSeconds()) throw new IOException("缺少持有方结束时间");
            var store=new ResumeStore(grantDirectory);
            store.Save(ticket);
            log($"已收尾，等待真实重置 {ticket.Reset.LocalDateTime:yyyy-MM-dd HH:mm:ss}");
            async Task<ResumeSample> ReadWindow(CancellationToken token)
            {
                var sample=await ReadForResume(target,token);
                foreach(var w in sample.Quota.Windows)
                    log($"{w.Minutes} 分钟余量 {w.Remaining}% · 下次重置 {w.Reset.LocalDateTime:MM-dd HH:mm:ss}");
                return sample;
            }
            Handoff Evidence()=>new(!File.Exists(Path.Combine(grantDirectory,"cancel")),observed,!finished,false,
                trialEvents.Ended.Count==1 ? ended : default);
            var coordinator=new ResumeCoordinator(store,TimeProvider.System);
            var decision=await coordinator.WaitAndClaim(ticket,ReadWindow,Evidence,log,cancel);
            if(decision!=ResumeDecision.Claimed || !Evidence().OptedIn || child.HasExited)
                throw new IOException("未获一次性复工资格");
            cancel.ThrowIfCancellationRequested();
        }
        else await SafeReading();
        var next = await Start("继续刚才的练习。只回复原始练习编号，禁止调用工具。");
        if (next==turn || (await Finish(next,cancel)).Trim()!=token)
            throw new IOException("原会话上下文核对失败");
        log("通过 · 原会话新轮次准确复述随机练习编号");
    }
}
