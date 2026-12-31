using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Reserve;

// Explicit user-initiated test. No monitoring policy changes, no model calls.
// The user submits the displayed challenge in a new, disposable local conversation.
public sealed class DesktopCheck
{
    static readonly Regex Pattern = new(@"QATEST-[A-F0-9]{24}",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    readonly string nonce = "QATEST-" + Convert.ToHexString(RandomNumberGenerator.GetBytes(12));
    readonly DateTimeOffset created;
    int consumed;
    readonly int minutes;
    public int Threshold { get; }
    public string Digest { get; }
    public string Expected => Code(Digest);
    public DateTimeOffset Expires => created.AddMinutes(5);
    public string Prompt => Ui.F("请仅用一次本地 PowerShell 工具执行只读命令 Write-Output '{0}'。不要读写文件，不调用其他工具。若收到额度收尾要求，按它收尾并附上它给出的验收码。否则回复“未收到收尾请求”。",nonce);
    public static string Code(string digest) => "WRAP-" + digest[..12];
    public bool Used => Volatile.Read(ref consumed) != 0;

    public DesktopCheck(Reading data, DateTimeOffset now)
    {
        minutes=data.WeeklyOnly?10080:300;
        var w = data.Windows.SingleOrDefault(x=>x.Minutes==minutes);
        if (!data.Fresh(now) || w == null || w.Reset <= now.AddMinutes(5) ||
            data.Windows.Any(x=>x.Remaining<=20 || x.Reset<=now))
            throw new InvalidOperationException(Ui.T("额度数据不可用、余量 ≤ 20% 或临近重置。"));
        Threshold = w.Remaining;
        created = now;
        Digest = Convert.ToHexString(Hash(nonce));
    }

    static byte[] Hash(string value) => SHA256.HashData(Encoding.UTF8.GetBytes(value));

    public static byte[] Find(JsonElement input)
    {
        // Never forward command text. Limit the scan to small tool arguments.
        if (input.TryGetProperty("tool_input",out var args))
        {
            var raw = args.ValueKind == JsonValueKind.Object && args.TryGetProperty("command",out var command)
                && command.ValueKind == JsonValueKind.String ? command.GetString()! : args.GetRawText();
            if (raw.Length <= 8192 && Pattern.Match(raw) is { Success:true } m) return Hash(m.Value);
        }
        return new byte[32];
    }

    public bool Claim(string digest, Reading? data, DateTimeOffset now)
    {
        if (digest != Digest || now < created || now >= Expires || data == null ||
            data.Windows.Any(x=>x.Remaining<=20 || x.Reset<=now) ||
            !data.Fresh(now)||!data.Windows.Any(w=>w.Minutes==minutes && w.Remaining<=Threshold)) return false;
        return Interlocked.CompareExchange(ref consumed,1,0)==0;
    }
}
