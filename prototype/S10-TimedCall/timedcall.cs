#:property PublishAot=false
#:property SelfContained=false
// S-10 spike: how close can two machines fire "at time T"? (throwaway; see prototype/review/spike-S-10-*.md)
// Question for N-3 (docs/proposals/nightly-trial-issues-2026-12-08.md): the host prepares an action on each agent,
// then sends "call at T" (T in the host clock, shifted by the clock skew measured when connecting). How late does each
// side fire, and how far apart do the two fire?
//
//   timedcall local [trials] [leadMs]            wait precision of this machine only (no network)
//   timedcall serve [port] [--allow <ip>] [--once]   the far side (VM): answers ping, fires at the time it is told
//                                                 (--once: exit after the first client leaves)
//   timedcall probe <host> [port] [trials] [leadMs]   this side (PC): measures skew, then fires together with the far side
//
// Wait methods compared:  delay  = Task.Delay(remaining)
//                         hybrid = Task.Delay(remaining - 20 ms), then spin on Stopwatch until the time
//                         spin   = spin for the whole remaining time (reference only; burns a core)
// Times are DateTime.UtcNow ticks (precise system time on Windows 10+). Nothing here touches other windows or apps.
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;

string cmd = args.Length > 0 ? args[0] : "local";
string[] modes = ["delay", "hybrid", "spin"];
const int HybridMarginMs = 20;

static long Now() => DateTime.UtcNow.Ticks;
static double Ms(long ticks) => ticks / 10_000.0;

// Wait until wall-clock tick `at` (this machine's clock) with the given method; return the tick when it woke.
static async Task<long> WaitUntil(long at, string mode)
{
    // convert once to a Stopwatch deadline so later corrections of the wall clock do not move it
    long remainingTicks = at - Now();
    var sw = Stopwatch.StartNew();
    double remainingMs = Ms(remainingTicks);
    if (remainingMs > 0)
    {
        if (mode == "delay")
            await Task.Delay(TimeSpan.FromMilliseconds(remainingMs));
        else
        {
            if (mode == "hybrid" && remainingMs > HybridMarginMs)
                await Task.Delay(TimeSpan.FromMilliseconds(remainingMs - HybridMarginMs));
            while (sw.Elapsed.TotalMilliseconds < remainingMs) Thread.SpinWait(20);
        }
    }
    return Now();
}

static string Stats(IEnumerable<double> xs)
{
    var a = xs.OrderBy(x => x).ToArray();
    if (a.Length == 0) return "n=0";
    double P(double q) => a[Math.Min(a.Length - 1, (int)Math.Round(q * (a.Length - 1)))];
    return $"n={a.Length} min={a[0]:F2} med={P(0.5):F2} p90={P(0.9):F2} max={a[^1]:F2}";
}

switch (cmd)
{
    case "local":
    {
        int trials = args.Length > 1 ? int.Parse(args[1]) : 50;
        int lead = args.Length > 2 ? int.Parse(args[2]) : 300;
        Console.WriteLine($"local: {trials} trials per method, lead {lead} ms, machine {Environment.ProcessorCount} cpus, Stopwatch hi-res {Stopwatch.IsHighResolution}");
        foreach (var m in modes)
        {
            var late = new List<double>();
            for (int i = 0; i < trials; i++)
            {
                long at = Now() + lead * 10_000L;
                long fired = await WaitUntil(at, m);
                late.Add(Ms(fired - at));
                await Task.Delay(Random.Shared.Next(5, 40)); // do not phase-lock to the timer tick
            }
            Console.WriteLine($"  {m,-6} late ms: {Stats(late)}");
        }
        break;
    }
    case "serve":
    {
        int port = args.Length > 1 && int.TryParse(args[1], out var p) ? p : 7710;
        string? allow = null;
        for (int i = 1; i < args.Length - 1; i++) if (args[i] == "--allow") allow = args[i + 1];
        bool once = args.Contains("--once");
        var listener = new TcpListener(IPAddress.Any, port);
        listener.Start();
        Console.WriteLine($"serve: listening on {port}" + (allow != null ? $", only {allow}" : "") + " (Ctrl+C to stop)");
        while (true)
        {
            using var client = await listener.AcceptTcpClientAsync();
            client.NoDelay = true;
            var remote = ((IPEndPoint)client.Client.RemoteEndPoint!).Address;
            if (allow != null && remote.MapToIPv4().ToString() != allow) { Console.WriteLine($"refused {remote}"); continue; }
            Console.WriteLine($"connected {remote}");
            var stream = client.GetStream();
            var reader = new StreamReader(stream, Encoding.ASCII);
            var writeLock = new SemaphoreSlim(1, 1);
            async Task Send(string line)
            {
                await writeLock.WaitAsync();
                try { var b = Encoding.ASCII.GetBytes(line + "\n"); await stream.WriteAsync(b); await stream.FlushAsync(); }
                finally { writeLock.Release(); }
            }
            int fired = 0;
            try
            {
                string? line;
                while ((line = await reader.ReadLineAsync()) != null)
                {
                    var f = line.Split(' ');
                    if (f[0] == "ping") await Send($"pong {Now()}");
                    else if (f[0] == "arm")
                    {
                        // arm <id> <atTicks> <mode>: answer at once, fire later on its own task
                        string id = f[1]; long at = long.Parse(f[2]); string mode = f[3];
                        _ = Task.Run(async () =>
                        {
                            long t = await WaitUntil(at, mode);
                            await Send($"fired {id} {t} {at}");
                            Interlocked.Increment(ref fired);
                        });
                    }
                    else if (f[0] == "bye") break;
                }
            }
            catch (IOException) { }
            Console.WriteLine($"disconnected after {fired} fires");
            if (once) return;
        }
    }
    case "probe":
    {
        string host = args.Length > 1 ? args[1] : "127.0.0.1";
        int port = args.Length > 2 ? int.Parse(args[2]) : 7710;
        int trials = args.Length > 3 ? int.Parse(args[3]) : 30;
        int lead = args.Length > 4 ? int.Parse(args[4]) : 300;
        using var client = new TcpClient { NoDelay = true };
        await client.ConnectAsync(host, port);
        var stream = client.GetStream();
        var reader = new StreamReader(stream, Encoding.ASCII);
        async Task Send(string line) { var b = Encoding.ASCII.GetBytes(line + "\n"); await stream.WriteAsync(b); await stream.FlushAsync(); }

        // skew = far clock - near clock, from the ping with the smallest round trip (the same rule as Runner.MeasureClockAsync)
        async Task<(double rtt, double skew)> MeasureSkew(int n)
        {
            (double rtt, double skew) best = (double.MaxValue, 0);
            for (int i = 0; i < n; i++)
            {
                long t0 = Now();
                await Send("ping");
                var r = (await reader.ReadLineAsync())!.Split(' ');
                long t1 = Now();
                long far = long.Parse(r[1]);
                double rtt = Ms(t1 - t0), skew = Ms(far - (t0 + (t1 - t0) / 2));
                if (rtt < best.rtt) best = (rtt, skew);
                await Task.Delay(20);
            }
            return best;
        }
        var (rtt0, skew0) = await MeasureSkew(5);   // like the runner (5 pings)
        var (rtt1, skew1) = await MeasureSkew(30);
        Console.WriteLine($"probe {host}:{port}: skew {skew0:F3} ms (rtt {rtt0:F3}, 5 pings) / {skew1:F3} ms (rtt {rtt1:F3}, 30 pings)");
        long skewTicks = (long)(skew0 * 10_000); // use the 5-ping value: that is what the product has

        foreach (var m in modes)
        {
            var nearLate = new List<double>(); var farLate = new List<double>();
            var apart = new List<double>(); var apartByArrival = new List<double>();
            for (int i = 0; i < trials; i++)
            {
                long at = Now() + lead * 10_000L;
                await Send($"arm {i} {at + skewTicks} {m}");
                long near = await WaitUntil(at, m);
                var r = (await reader.ReadLineAsync())!.Split(' ');
                long arrival = Now();
                long farFired = long.Parse(r[2]), farAt = long.Parse(r[3]);
                nearLate.Add(Ms(near - at));
                farLate.Add(Ms(farFired - farAt));
                apart.Add(Ms(farFired - skewTicks - near));                              // trusts the skew
                apartByArrival.Add(Ms(arrival - near) - rtt0 / 2);                        // trusts only the one-way time
                await Task.Delay(Random.Shared.Next(30, 80));
            }
            Console.WriteLine($"  {m,-6} near late ms: {Stats(nearLate)}");
            Console.WriteLine($"  {m,-6} far  late ms: {Stats(farLate)}");
            Console.WriteLine($"  {m,-6} far-near ms (skew)    : {Stats(apart)}");
            Console.WriteLine($"  {m,-6} far-near ms (arrival) : {Stats(apartByArrival)}  (includes the reply's send time on the far side)");
        }
        var (rtt2, skew2) = await MeasureSkew(5);
        Console.WriteLine($"skew after: {skew2:F3} ms (rtt {rtt2:F3}); drift {skew2 - skew0:F3} ms");
        await Send("bye");
        break;
    }
    default:
        Console.WriteLine("usage: timedcall local [trials] [leadMs] | serve [port] [--allow ip] | probe <host> [port] [trials] [leadMs]");
        break;
}
