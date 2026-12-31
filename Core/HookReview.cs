using System.Text.Json;

namespace Reserve;

public enum Review { Checking, Missing, Pending, Modified, Disabled, Ready, Conflict, Unavailable }

public sealed partial class Codex
{
    public sealed record Consent(string Key,string Hash,string Version,string File,string Command);

    public async Task<Consent> Prepare(string exe,string home,CancellationToken token,bool compact=false)
    {
        await Initialize(token);
        var cfg=Path.Combine(home,"config.toml");
        var file=Path.Combine(home,"hooks.json");
        if (!Path.IsPathFullyQualified(home) || new[]{home,cfg,file,exe}.Any(p=>
            File.GetAttributes(p).HasFlag(FileAttributes.ReparsePoint))) throw new IOException();
        var layers=(await Call("config/read",new {includeLayers=true},token)).GetProperty("layers");
        var layer=layers.EnumerateArray().Single(x=>x.GetProperty("name").GetProperty("type").GetString()=="user"
            && string.Equals(x.GetProperty("name").GetProperty("file").GetString(),cfg,StringComparison.OrdinalIgnoreCase));
        var result=await Call("hooks/list",new {cwds=Array.Empty<string>()},token);
        if (Inspect(result,exe,file,compact) is not (Review.Pending or Review.Modified)) throw new IOException();
        string command=compact?Hook.CompactCommand(exe):Hook.Command(exe);
        var h=result.GetProperty("data")[0].GetProperty("hooks").EnumerateArray().Single(x=>
            x.TryGetProperty("command",out var cmd) && string.Equals(cmd.GetString(),command,StringComparison.OrdinalIgnoreCase));
        var key=h.GetProperty("key").GetString()!;
        var hash=h.GetProperty("currentHash").GetString()!;
        if (!key.StartsWith(file+(compact?":post_compact:":":post_tool_use:"),StringComparison.OrdinalIgnoreCase)
            || h.GetProperty("isManaged").GetBoolean() || h.GetProperty("handlerType").GetString()!="command"
            || h.GetProperty("timeoutSec").GetInt32()!=5 || !hash.StartsWith("sha256:") || hash.Length!=71)
            throw new IOException();
        var version=layer.GetProperty("version").GetString();
        if (string.IsNullOrEmpty(version)) throw new IOException();
        return new(key,hash,version,cfg,h.GetProperty("command").GetString()!);
    }

    // Called only from the explicit, per-definition consent button.
    public async Task<Review> Confirm(Consent approved,string exe,string home,CancellationToken token,bool compact=false)
    {
        var current=await Prepare(exe,home,token,compact);
        if (current!=approved) throw new IOException("Definition changed");
        var value=new Dictionary<string,object>{{current.Key,new {trusted_hash=current.Hash}}};
        var written=await Call("config/value/write",new {keyPath="hooks.state",mergeStrategy="upsert",
            value, expectedVersion=current.Version,filePath=current.File},token);
        if(written.GetProperty("status").GetString()!="ok") throw new IOException();
        return await ReviewHook(exe,home,token,compact);
    }
    public async Task<Review> ReviewHook(string exe,string home,CancellationToken token,bool compact=false)
    {
        await Initialize(token);
        var result = await Call("hooks/list",new { cwds = Array.Empty<string>() },token);
        return Inspect(result,exe,Path.Combine(home,"hooks.json"),compact);
    }

    public static Review Inspect(JsonElement result,string exe,string file,bool compact=false)
    {
        var rows=result.GetProperty("data");
        if (rows.GetArrayLength()!=1 || rows[0].GetProperty("errors").GetArrayLength()!=0)
            return Review.Unavailable;
        var matches=rows[0].GetProperty("hooks").EnumerateArray().Where(h=>
            h.TryGetProperty("eventName",out var ev) && ev.GetString()==(compact?"postCompact":"postToolUse") &&
            h.TryGetProperty("command",out var cmd) &&
            cmd.GetString()?.Contains("CodexReserve.exe",StringComparison.OrdinalIgnoreCase)==true).ToList();
        if (matches.Count==0) return Review.Missing;
        if (matches.Count!=1) return Review.Conflict;
        var h=matches[0];
        if (h.GetProperty("eventName").GetString()!=(compact?"postCompact":"postToolUse") ||
            h.GetProperty("source").GetString()!="user" ||
            !string.Equals(h.GetProperty("sourcePath").GetString(),file,StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(h.GetProperty("command").GetString(),compact?Hook.CompactCommand(exe):Hook.Command(exe),StringComparison.OrdinalIgnoreCase) ||
            h.GetProperty("async").GetBoolean() ||
            (compact ? !h.TryGetProperty("matcher",out var auto) || auto.GetString()!="auto" :
                h.TryGetProperty("matcher",out var m) && !string.IsNullOrEmpty(m.GetString())))
            return Review.Conflict;
        if (!h.GetProperty("enabled").GetBoolean()) return Review.Disabled;
        return h.GetProperty("trustStatus").GetString() switch
        {
            "trusted" or "managed" => Review.Ready,
            "untrusted" => Review.Pending,
            "modified" => Review.Modified,
            _ => Review.Unavailable
        };
    }
}
