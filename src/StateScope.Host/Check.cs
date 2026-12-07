using System.Text.Json;
using System.Text.Json.Nodes;
using StateScope.Core.Definitions;
using StateScope.Core.Judging;
using StateScope.Core.Protocol;

namespace StateScope.Host;

/// <summary>
/// statescope check(1.4A、機能案 P-5): 要素の指定とモデルの状態を、今の画面で確かめる。記録も判定もしない。
/// 定義は今のファイルから読み、エージェントには探し方ごと渡す(エージェントを設定し直さずに、直した定義をすぐ確かめられる)。
/// </summary>
public static class Check
{
    public static int Run(Args a, TextWriter stdout, TextWriter stderr)
    {
        var d = DefinitionSet.Load(a.Positional(0, "defs"));
        var errors = d.Validate();
        foreach (var e in errors) stderr.WriteLine(e);
        if (errors.Count > 0) return Cli.ExitUsage;
        if (a.Flag("--launch") && a.Flag("--attach")) throw new UsageException("use either --launch or --attach");
        var terms = a.List("--terminal");
        if (terms.Count == 0) terms = d.System.Terminals.Where(t => t.Value.Adapter is "uia" or "web").Select(t => t.Key).ToList();
        foreach (var t in terms)
            if (!d.System.Terminals.ContainsKey(t)) throw new UsageException($"unknown terminal '{t}'");
        var mode = a.Flag("--launch") ? Start.Launch : a.Flag("--attach") ? Start.Attach : Start.None;
        var go = a.Option("--goto");
        if (go is not null && string.IsNullOrWhiteSpace(go)) throw new UsageException("--goto needs a URL or a path");
        if (go is not null && terms.All(t => d.System.Terminals[t].Adapter != "web")) throw new UsageException("--goto needs a web terminal among --terminal");
        var reports = RunAsync(d, terms, mode, CancellationToken.None, go).GetAwaiter().GetResult();
        foreach (var r in reports) stdout.Write(r.Text);
        int problems = reports.Sum(r => r.Report?.Problems ?? 1);
        stdout.WriteLine(problems == 0 ? "check: ok" : $"check: {problems} problem(s)");
        return problems == 0 ? Cli.ExitOk : Cli.ExitFailed;
    }

    public enum Start { None, Launch, Attach }

    public sealed record Result(string Terminal, CheckReport? Report, string Text);

    /// <summary>
    /// 端末ごとに確かめる。エージェントに端末が1つも設定されていなければ、先に system.yaml の内容で設定する
    /// (何も動いていないので閉じるものが無い。「端末の今」と同じ決まり、[仮案-28])。--launch / --attach のときは、
    /// 端末が設定に無ければ設定し直す(利用者が起動を頼んだので、前に起動したものを閉じてよい、[仮案-31])。
    /// </summary>
    /// <param name="goTo">1.24A(P-6): 確かめる前に、Web の端末をこの URL(パス)へ動かす。行き先の決まりはシナリオの goto と同じ(エージェントが確かめる)。</param>
    public static async Task<List<Result>> RunAsync(DefinitionSet d, IReadOnlyList<string> terms, Start mode, CancellationToken ct, string? goTo = null)
    {
        var token = File.ReadAllText(d.Resolve(d.System.TokenFile)).Trim();
        var results = new List<Result>();
        var clients = new Dictionary<string, AgentClient>(StringComparer.Ordinal);
        var started = new List<string>();
        try
        {
            foreach (var agent in terms.Select(t => d.System.Terminals[t].Agent).Distinct())
            {
                var client = new AgentClient(agent, d.System.Agents[agent].Address);
                await client.ConnectAsync(token, ct);
                clients[agent] = client;
                var status = await client.RequestAsync(Ops.Status, ct: ct);
                var configured = status?["terminals"]?.AsArray().Select(x => x!.GetValue<string>()).ToHashSet(StringComparer.Ordinal) ?? [];
                bool missing = terms.Any(t => d.System.Terminals[t].Agent == agent && !configured.Contains(t));
                // 設定し直すと、エージェントが前に起動したアプリは閉じる。何も設定されていないときと、
                // 利用者が起動を頼んだ(--launch / --attach)のに端末が無いときだけ設定する
                if (configured.Count == 0 || (missing && mode != Start.None))
                {
                    var configs = d.System.Terminals.Where(t => t.Value.Agent == agent).Select(t => TerminalConfigs.For(d, t.Key, t.Value)).ToList();
                    await client.RequestAsync(Ops.Configure, new JsonObject { ["terminals"] = JsonSerializer.SerializeToNode(configs, WireJson.Options) }, ct: ct);
                }
                else
                    foreach (var t in terms.Where(t => d.System.Terminals[t].Agent == agent && !configured.Contains(t)))
                        results.Add(new Result(t, null, $"{t}: not configured on agent '{agent}' (configure the terminals from the desktop's live view, or restart the agent)\n"));
            }

            var targets = terms.Where(t => results.All(r => r.Terminal != t)).ToList();
            if (mode != Start.None)
            {
                foreach (var t in targets.ToList())
                {
                    var op = mode == Start.Launch ? Ops.Launch : Ops.Attach;
                    try
                    {
                        await clients[d.System.Terminals[t].Agent].RequestAsync(op, new JsonObject { ["term"] = t }, TimeSpan.FromSeconds(90), ct);
                        if (mode == Start.Launch) started.Add(t);
                    }
                    catch (AgentException e)
                    {
                        results.Add(new Result(t, null, $"{t}: {op} failed: {e.Message}\n"));
                        targets.Remove(t);
                    }
                }
                await Task.Delay(1000, ct); // 最初の画面の描画が落ち着くまで
            }

            if (goTo is not null)
            {
                // Web の端末だけを動かす(サーバーなどほかの端末は一緒に起動して、そのまま確かめる)
                foreach (var t in targets.Where(t => d.System.Terminals[t].Adapter == "web").ToList())
                {
                    string? error = null;
                    try { await clients[d.System.Terminals[t].Agent].RequestAsync(Ops.Act, new JsonObject { ["term"] = t, ["action"] = "goto", ["key"] = "", ["text"] = goTo }, TimeSpan.FromSeconds(20), ct); }
                    catch (AgentException e) { error = $"{t}: goto failed: {e.Message}"; }
                    if (error is null) continue;
                    results.Add(new Result(t, null, error + "\n"));
                    targets.Remove(t);
                }
                await Task.Delay(1000, ct); // 移った画面の描画が落ち着くまで
            }

            foreach (var t in targets)
            {
                try
                {
                    var req = LiveCheck.Request(d, t);
                    var data = await clients[d.System.Terminals[t].Agent].RequestAsync(Ops.Inspect, JsonSerializer.SerializeToNode(req, WireJson.Options)!.AsObject(), TimeSpan.FromSeconds(30), ct);
                    var res = data.Deserialize<InspectResult>(WireJson.Options) ?? new InspectResult();
                    var report = LiveCheck.Analyze(d, t, res);
                    var text = LiveCheck.Format(report);
                    // 1.34A(U-1): 借りたアプリのプローブは既定で無効(エージェントが起動したときだけ有効)なので、起動のし方を案内する
                    if (mode == Start.Attach && report.ProbeLikelyMissing) text += $"  hint: {ProbeHint.Message(t)}\n";
                    results.Add(new Result(t, report, text));
                }
                catch (AgentException e)
                {
                    results.Add(new Result(t, null, $"{t}: {e.Message}\n"));
                }
            }
        }
        finally
        {
            foreach (var t in started)
            {
                try { await clients[d.System.Terminals[t].Agent].RequestAsync(Ops.Close, new JsonObject { ["term"] = t }, TimeSpan.FromSeconds(15)); }
                catch (AgentException) { }
            }
            foreach (var c in clients.Values) await c.DisposeAsync();
        }
        return results.OrderBy(r => terms.ToList().IndexOf(r.Terminal)).ToList();
    }
}
