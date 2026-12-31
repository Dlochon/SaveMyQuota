using System.Diagnostics;
using System.Text.Json;
using Reserve;

static class WindowsSmoke
{
    // Use a separate copy so this test cannot answer production hook invocations.
    public static async Task Run(string directory)
    {
        var copy = Path.Combine(Path.GetTempPath(), "Reserve 测试 " + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(copy);
        var files = new List<string>();
        try
        {
            foreach (var file in Directory.EnumerateFiles(directory))
            {
                if (!(Path.GetExtension(file) is ".dll" or ".exe" or ".json")) continue;
                var path = Path.Combine(copy,Path.GetFileName(file));
                File.Copy(file,path);
                files.Add(path);
            }
            string exe = Path.Combine(copy,"CodexReserve.exe");
            using var json = JsonDocument.Parse(Hook.Configuration(exe));
            string command = json.RootElement.GetProperty("hooks").GetProperty("PostToolUse")[0]
                .GetProperty("hooks")[0].GetProperty("command").GetString()!;
            using var timeout = new CancellationTokenSource(20000);
            var gate = new Gate();
            var now = DateTimeOffset.UtcNow;
            int remaining = 16;
            var thread = Guid.NewGuid();
            var one = Guid.NewGuid();
            var two = Guid.NewGuid();
            var three = Guid.NewGuid();
            int threshold=15;
            var ack = new List<TurnRef>();
            var server = Hook.Serve(Hook.PipeName(exe), (session,key) =>
                gate.Request(key, new Reading(now, new[] { new Window(300, remaining, now.AddHours(1)) }),
                    new Settings(true, threshold, 0, TurnRef.Fingerprint(thread)), DateTimeOffset.UtcNow, session), timeout.Token,ack.Add);
            async Task Send(string turn, bool expect, bool decoy=false)
            {
                var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"cmd.exe"), "/D /C \"" + command + "\"")
                {
                    CreateNoWindow = true, UseShellExecute = false, RedirectStandardInput = true,
                    RedirectStandardOutput = true, WorkingDirectory = copy
                };
                if(turn=="foreign")start.Environment["CODEX_HOME"]=copy;
                using var process = Process.Start(start)!;
                await process.StandardInput.WriteLineAsync(JsonSerializer.Serialize(new
                    { session_id = decoy ? Guid.NewGuid() : thread, turn_id = turn=="one" ? one : turn=="three" ? three : two,
                      hook_event_name = "PostToolUse", tool_response = "do not copy" }));
                process.StandardInput.Close();
                string output = (await process.StandardOutput.ReadToEndAsync(timeout.Token)).Trim();
                await process.WaitForExitAsync(timeout.Token);
                if (process.ExitCode != 0 || output != (expect ? Hook.Response : ""))
                    throw new Exception("Windows hook output mismatch");
                Console.WriteLine($"PASS Windows process {turn} {remaining}% threshold={threshold} request={expect}");
            }
            await Send("one",false);
            remaining = 15;
            await Send("other",false,true);
            await Send("one",true);
            await Send("one",false);
            remaining = 12;
            await Send("foreign",false);
            await Send("two",true);
            await Send("two",false);
            threshold=5;
            await Send("three",false);
            remaining=6;
            await Send("three",false);
            remaining=5;
            await Send("three",true);
            remaining=4;
            await Send("three",false);
            if (!ack.SequenceEqual(new[] {new TurnRef(thread,one),new TurnRef(thread,two),new TurnRef(thread,three)}))
                throw new Exception("unmatched receipts");
            Console.WriteLine("PASS one receipt per turn across a manual restart and threshold change");
            await timeout.CancelAsync();
            try { await server; } catch (OperationCanceledException) { }
        }
        finally
        {
            foreach (var file in files) File.Delete(file);
            Directory.Delete(copy, false);
        }
    }
}
