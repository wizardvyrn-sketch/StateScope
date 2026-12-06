#:property JsonSerializerIsReflectionEnabledByDefault=true
// S-7 spike: the C# probe side of the two-pipe form (throwaway). dotnet run client_cs.cs -- <seconds>
// Command pipe opened PipeDirection.In; reports written on the report pipe (PipeDirection.Out) at the same time.
using System.IO.Pipes;
using System.Text;
using System.Text.Json;

int seconds = args.Length > 0 ? int.Parse(args[0]) : 5;
const string name = "statescope-s7-two";
static long Us() => (DateTime.UtcNow.Ticks - DateTime.UnixEpoch.Ticks) / 10;
using var rep = new NamedPipeClientStream(".", name, PipeDirection.Out, PipeOptions.Asynchronous);
using var cmd = new NamedPipeClientStream(".", name + ".cmd", PipeDirection.In, PipeOptions.Asynchronous);
await rep.ConnectAsync(5000);
await cmd.ConnectAsync(5000);
var delays = new List<double>();
var reader = Task.Run(async () =>
{
    using var r = new StreamReader(cmd, new UTF8Encoding(false));
    while (await r.ReadLineAsync() is { } line)
    {
        var sent = JsonDocument.Parse(line).RootElement.GetProperty("sentUs").GetInt64();
        lock (delays) delays.Add((Us() - sent) / 1000.0);
    }
});
var writes = new List<double>();
var end = DateTime.UtcNow.AddSeconds(seconds);
for (int n = 1; DateTime.UtcNow < end; n++)
{
    var sw = System.Diagnostics.Stopwatch.StartNew();
    var b = Encoding.UTF8.GetBytes($"{{\"screen\":\"PLAY\",\"values\":{{\"n\":{n}}}}}\n");
    await rep.WriteAsync(b);
    writes.Add(sw.Elapsed.TotalMilliseconds);
    await Task.Delay(50);
}
static object Stats(List<double> xs) { xs = xs.Order().ToList(); return xs.Count == 0 ? new { n = 0 } : new { n = xs.Count, median = Math.Round(xs[xs.Count / 2], 2), max = Math.Round(xs[^1], 2) }; }
lock (delays) Console.WriteLine(JsonSerializer.Serialize(new { client = "csharp", writeMs = Stats(writes), commandDelayMs = Stats(delays) }));
