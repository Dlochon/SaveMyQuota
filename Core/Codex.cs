using System.Diagnostics;
using System.Text.Json;

namespace Reserve;

// Private stdio child. Monitoring uses read-only requests. Opt-in continuation uses a separate queue process.
public sealed partial class Codex : IDisposable
{
    readonly Process child;
    readonly Task drain;
    int sequence;
    bool initialized;

    public Codex(string executable, string cwd)
    {
        if (!Path.IsPathFullyQualified(executable)) throw new ArgumentException(nameof(executable));
        child = Process.Start(new ProcessStartInfo(executable, "app-server --stdio")
        {
            WorkingDirectory = cwd, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardInputEncoding = new System.Text.UTF8Encoding(false),
            StandardOutputEncoding = System.Text.Encoding.UTF8
        }) ?? throw new IOException();
        drain = child.StandardError.BaseStream.CopyToAsync(Stream.Null);
    }

    async Task Initialize(CancellationToken cancel)
    {
        if (!initialized)
        {
            await Call("initialize", new { clientInfo = new { name = "codex_reserve", version = "0.12.0" } }, cancel);
            await Send(new { method = "initialized", @params = new { } }, cancel);
            initialized = true;
        }
    }

    public async Task<Observation> Observe(TurnRef target, CancellationToken cancel,bool original=false)
    {
        await Initialize(cancel);
        var data = await Call("thread/turns/list", new {
            threadId = target.Thread, limit = original?ConversationCheckpoint.Limit:1, sortDirection = "desc", itemsView = "notLoaded"
        }, cancel);
        if(original) return ConversationCheckpoint.FindCompletion(target,data,DateTimeOffset.UtcNow);
        return Observation.Parse(target, data, DateTimeOffset.UtcNow);
    }

    DateTimeOffset nextDetails;
    DateTimeOffset? knownExpiry;
    long? lastCount;
    public async Task<Reading> Read(CancellationToken cancel)
    {
        await Initialize(cancel);
        var sampled = DateTimeOffset.UtcNow;
        var details = sampled>=nextDetails || knownExpiry<=sampled;
        var result = await Call("account/rateLimits/read", new { excludeResetCreditDetails = !details }, cancel);
        var data=Reading.Parse(result, sampled);
        if(details || data.CardExpiry!=null)
        {
            knownExpiry=data.CardExpiry;
            nextDetails=sampled.AddMinutes(10);
        }
        else if(data.ResetCards!=lastCount)
        {
            knownExpiry=null;
            nextDetails=sampled;
        }
        lastCount=data.ResetCards;
        return data with {CardExpiry=knownExpiry};
    }

    async Task Send(object data, CancellationToken cancel) =>
        await child.StandardInput.WriteLineAsync(JsonSerializer.Serialize(data).AsMemory(), cancel);

    async Task<JsonElement> Call(string method, object args, CancellationToken cancel)
    {
        var id = ++sequence;
        await Send(new { method, id, @params = args }, cancel);
        while (await child.StandardOutput.ReadLineAsync(cancel) is string line)
        {
            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;
            if (root.TryGetProperty("method", out _))
            {
                if (trialEvents != null) ReceiveTrialEvent(root);
                continue;
            }
            if (!root.TryGetProperty("id", out var rid) || rid.GetInt32() != id) continue;
            if (!root.TryGetProperty("result", out var result)) throw new IOException($"Codex RPC failed: {method}");
            return result.Clone();
        }
        throw new EndOfStreamException();
    }

    public void Dispose()
    {
        try
        {
            child.StandardInput.Close();
            if (!child.WaitForExit(2000)) child.Kill();
        }
        catch (InvalidOperationException) { }
        catch (IOException) { }
        finally { child.Dispose(); }
    }
}



