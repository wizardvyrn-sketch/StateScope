#:property JsonSerializerIsReflectionEnabledByDefault=true
// S-7 spike: the agent side of a probe command pipe (throwaway; see prototype/review/spike-S-7-*.md).
// dotnet run server.cs -- one <seconds> <everyMs>   one InOut pipe: read reports, write commands on the same pipe
// dotnet run server.cs -- two <seconds> <everyMs>   report pipe (In) + command pipe "<name>.cmd" (Out)
// Prints one JSON line per received report and per sent command, then a summary.
using System.IO.Pipes;
using System.Text;
using System.Text.Json;

string mode = args.Length > 0 ? args[0] : "two";
int seconds = args.Length > 1 ? int.Parse(args[1]) : 6;
int everyMs = args.Length > 2 ? int.Parse(args[2]) : 300;
string name = "statescope-s7-" + mode;
static long Us() => (DateTime.UtcNow.Ticks - DateTime.UnixEpoch.Ticks) / 10;
var stop = new CancellationTokenSource(TimeSpan.FromSeconds(seconds + 5));
int reports = 0, sent = 0;
var lock_ = new object();
void Log(object o) { lock (lock_) Console.WriteLine(JsonSerializer.Serialize(o)); }

async Task ReadReports(Stream s)
{
    using var r = new StreamReader(s, new UTF8Encoding(false));
    while (!stop.IsCancellationRequested)
    {
        string? line;
        try { line = await r.ReadLineAsync(stop.Token); } catch { break; }
        if (line is null) break;
        reports++;
        Log(new { ev = "report", at = Us(), line });
    }
}

async Task SendCommands(Stream s, CancellationToken until)
{
    int id = 0;
    while (!until.IsCancellationRequested)
    {
        try { await Task.Delay(everyMs, until); } catch { break; }
        id++;
        var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { cmd = "key return", id, sentUs = Us() }) + "\n");
        try { await s.WriteAsync(bytes, until); await s.FlushAsync(until); } catch (Exception e) { Log(new { ev = "write-failed", id, error = e.Message }); break; }
        sent++;
        Log(new { ev = "command", id, at = Us() });
    }
}

Console.Error.WriteLine($"S-7 server: mode {mode}, pipe {name}, {seconds}s, a command every {everyMs}ms");
var run = new CancellationTokenSource();
if (mode == "one")
{
    using var p = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
    await p.WaitForConnectionAsync(stop.Token);
    Log(new { ev = "connected", pipe = name, at = Us() });
    run.CancelAfter(TimeSpan.FromSeconds(seconds));
    var w = SendCommands(p, run.Token);
    var r = ReadReports(p);
    await w;
    await Task.WhenAny(r, Task.Delay(1500));
}
else
{
    using var rep = new NamedPipeServerStream(name, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
    using var cmd = new NamedPipeServerStream(name + ".cmd", PipeDirection.Out, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
    await Task.WhenAll(rep.WaitForConnectionAsync(stop.Token), cmd.WaitForConnectionAsync(stop.Token));
    Log(new { ev = "connected", pipe = name, at = Us() });
    run.CancelAfter(TimeSpan.FromSeconds(seconds));
    var w = SendCommands(cmd, run.Token);
    var r = ReadReports(rep);
    await w;
    await Task.WhenAny(r, Task.Delay(1500));
}
Log(new { ev = "summary", mode, reports, sent });
