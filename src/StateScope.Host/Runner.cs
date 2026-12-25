using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using StateScope.Core;
using StateScope.Core.Definitions;
using StateScope.Core.Drafting;
using StateScope.Core.Exploring;
using StateScope.Core.Judging;
using StateScope.Core.Protocol;
using StateScope.Core.Records;
using StateScope.Core.Symbols;

namespace StateScope.Host;

public sealed record RunOptions
{
    public required DefinitionSet Defs { get; init; }

    /// <summary>実行の記録を置くフォルダ(この下に実行 ID のフォルダを作る)。</summary>
    public required string OutRoot { get; init; }

    /// <summary>選んだシナリオ ID(空なら skip でないもの全部)。</summary>
    public IReadOnlyList<string> Only { get; init; } = [];

    /// <summary>観測モード(K-4 ③): シナリオを流さず、指定の時間だけ記録する。</summary>
    public TimeSpan? Observe { get; init; }

    /// <summary>観測モードで起動する端末。</summary>
    public IReadOnlyList<string> ObserveLaunch { get; init; } = [];

    /// <summary>観測の前に行う初期化(commands の名前、1.4A)。</summary>
    public IReadOnlyList<string> ObserveReset { get; init; } = [];

    /// <summary>起動してから観測の開始の印を書くまでの待ち(1.4A)。</summary>
    public TimeSpan ObserveSettle { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>1.48A(G-1、spec 06 §6.8): 観測の間の人の操作を記録し、終わりにシナリオの下書きを書く。値はシナリオの ID(空なら draft-&lt;実行ID&gt;)。null = 記録しない。</summary>
    public string? Draft { get; init; }

    /// <summary>
    /// 起動せずに借りる端末(1.4A、run --attach): 開発者が IDE などで起動したアプリを使い、起動も終了もしない。
    /// 初期化のコマンドは、その端末用の代わり(commands.*.attached)があればそれを使う。
    /// </summary>
    public IReadOnlyList<string> Attach { get; init; } = [];

    /// <summary>途中の判定の間隔(1.7A、機能案 P-3)。null で途中の判定をしない。</summary>
    public TimeSpan? InterimEvery { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>
    /// 不合格が確定したら止めるか(1.35A、U-2(A))。null でシナリオの stopOnFailure(省略時 true)。コマンド行の
    /// --stop-on-failure / --no-stop-on-failure。観測には効かない。
    /// </summary>
    public bool? StopOnFailure { get; init; }

    /// <summary>観測の間、試験者の印を読む入力(1行 = 1つの印。1.7A、機能案 P-7)。CLI はコンソールの入力を渡す。</summary>
    public TextReader? MarkInput { get; init; }

    /// <summary>観測を始めたときにベルを鳴らす(コンソールのとき)。</summary>
    public bool Bell { get; init; }

    /// <summary>探索の乱数の種(1.8A)。シナリオの explore.seed より優先。null で、どちらも無ければ実行のたびに決める。</summary>
    public int? Seed { get; init; }

    /// <summary>探索のシナリオを、種を 1 ずつ変えて何回流すか(1.8A)。</summary>
    public int Episodes { get; init; } = 1;

    /// <summary>定義のシナリオの代わりに流すシナリオ(1.8A: 再現の手順を縮めるとき)。</summary>
    public IReadOnlyList<ScenarioDef>? Scenarios { get; init; }
    /// <summary>履歴と比べる過去の実行の数(1.47A、spec 06 §6.7、run --history)。0 で比べない。</summary>
    public int HistoryCount { get; init; } = 10;
}

/// <summary>探索のシナリオ1回分の結果(1.8A): 流した手順をそのまま書いた再現用のシナリオと、その判定。</summary>
/// <param name="PrefixCount">再現用のシナリオの手順のうち、シナリオに書いてあった手順(探索の前)の数。最後の1つは期限までの待ち。</param>
public sealed record ExploreOutcome(ScenarioDef Repro, string ReproFile, ScenarioVerdict? Verdict, int Seed, int PrefixCount);

/// <summary>
/// シナリオ実行(concept §5.2, §7.2)。端末を操作し、状態記号を受け取って記録し、到達を待つ。
/// 判定そのものは実行後に記録から行う(<see cref="Judge"/>)。実行中の判断(到達待ちの打ち切り、証拠の取得)には
/// 同じ <see cref="Evaluator"/> を使う。
/// </summary>
public sealed partial class Runner : IAsyncDisposable
{
    /// <summary>操作の前の待ちの上限の既定(1.36A、X-5、[仮案-59])。Web の端末の操作の上限と同じ。</summary>
    public static readonly TimeSpan DefaultActWait = TimeSpan.FromSeconds(3);

    /// <summary>既知の不具合と履歴の結果(1.47A)。実行の後に入る。観測では null。</summary>
    public NightlyOutcome? Nightly { get; private set; }

    private readonly RunOptions _o;
    private readonly DefinitionSet _defs;
    private readonly TextWriter _out;
    private readonly Dictionary<string, AgentClient> _agents = new(StringComparer.Ordinal);
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, double> _skewMs = new(StringComparer.Ordinal); // エージェントの時計のずれ(1.6A)
    private readonly Dictionary<string, TermState> _live = new(StringComparer.Ordinal);
    private readonly SequenceTracker _seq = new();
    private readonly object _lock = new();
    private readonly List<Task> _evidenceTasks = new();
    private readonly HashSet<string> _evidenceTaken = new();
    private TaskCompletionSource _changed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private RecordWriter? _rec;
    private string _token = "";
    private string? _scenario;
    private Dictionary<string, LaunchOverrideDef>? _launchWith; // 1.30A: 今のシナリオの起動の上書き(故障の注入の起動し直しにも使う)
    private int? _step;
    private int _evidenceCount;
    private readonly Dictionary<string, DateTimeOffset> _undefinedSince = new();
    private readonly Dictionary<string, string> _lastState = new(StringComparer.Ordinal); // 状態ごとの禁止の証拠(1.17A)
    private readonly HashSet<string> _configured = new(StringComparer.Ordinal);
    private readonly object _outLock = new();
    private bool _interimPrinted;
    private DateTimeOffset _lastSymbolAt = DateTimeOffset.MinValue;
    private readonly Dictionary<string, DateTimeOffset> _lastChangeAt = new(StringComparer.Ordinal); // 端末の状態が最後に変わった時点(1.35A、giveUpAfter)
    private DateTimeOffset? _faultAt; // 1.36A(Q-1): 最後の故障の注入。次の到達はこれより後の変化だけを数える(到達を待ったら消す)
    private CancellationTokenSource? _stopCts;  // 1.35A(U-2(A)): 不合格が確定したらシナリオの待ちを打ち切る
    // 1.45A(D-1): ダイアログの扱い。今のシナリオ・ステップ(有効な扱いを決める)、端末ごとのダイアログの区間(記号を受け取った時刻)、答えた回数
    private ScenarioDef? _scenarioDef;
    private StepDef? _stepDef;
    private bool _teardown;
    private readonly Dictionary<string, List<DialogEpisode>> _dialogEpisodes = new(StringComparer.Ordinal);
    private readonly Dictionary<(string Term, string Id), int> _dialogCount = new();
    private volatile bool _stopped;

    /// <summary>待ちに使う取り消し: 実行の取り消しか、不合格の確定で止めたとき(1.35A)。操作の要求には使わない(途中で切らない)。</summary>
    private CancellationToken Wct(CancellationToken ct) => _stopCts?.Token ?? ct;

    /// <summary>探索のシナリオの結果(流した順)。</summary>
    public List<ExploreOutcome> Explored { get; } = new();

    public string RunDir { get; private set; } = "";

    /// <summary>この実行の記録(書いた順)。</summary>
    public IReadOnlyList<RunEvent> Events => _rec?.Snapshot() ?? [];

    public Runner(RunOptions options, TextWriter output)
    {
        _o = options;
        _defs = options.Defs;
        _out = output;
    }

    [GeneratedRegex(@"\$\{([A-Za-z_][A-Za-z0-9_]*)\}")]
    private static partial Regex VarPattern();

    public async Task<RunJudgement> RunAsync(CancellationToken ct)
    {
        string runId = DateTime.Now.ToString("yyyyMMdd-HHmmss");
        RunDir = Path.Combine(Path.GetFullPath(_o.OutRoot), runId);
        Directory.CreateDirectory(RunDir);
        CopyDefinitions(Path.Combine(RunDir, "defs"));
        _rec = new RecordWriter(Path.Combine(RunDir, "events.jsonl"));

        var scenarios = _o.Observe is not null
            ? [new ScenarioDef { Schema = 1, Scenario = "observe", Title = "observation (no scenario)", Setup = new SetupDef { Reset = _o.ObserveReset.ToList(), Launch = _o.ObserveLaunch.ToList() } }]
            : _o.Scenarios is { } given ? given.ToList()
            : ExpandExplore(_defs.Scenarios.Where(s => _o.Only.Count == 0 ? !s.Skip : _o.Only.Contains(s.Scenario))).ToList();
        foreach (var missing in _o.Only.Where(id => _defs.Scenarios.All(s => s.Scenario != id)))
            throw new DefinitionException($"unknown scenario '{missing}'");
        foreach (var cmd in _o.ObserveReset.Where(c => !_defs.System.Commands.ContainsKey(c)))
            throw new DefinitionException($"--reset: '{cmd}' is not an allowed command in system.yaml");
        foreach (var term in _o.ObserveLaunch.Where(t => !_defs.System.Terminals.ContainsKey(t)))
            throw new DefinitionException($"--launch: unknown terminal '{term}'");
        foreach (var term in _o.Attach)
        {
            if (!_defs.System.Terminals.TryGetValue(term, out var td)) throw new DefinitionException($"--attach: unknown terminal '{term}'");
            if (td.Adapter == "web") throw new DefinitionException($"--attach: '{term}' is a web terminal (the browser is always started by the agent)");
            if (td.Log?.Stdout == true) throw new DefinitionException($"--attach: '{term}' reads the output of the process the agent starts (log.stdout); a borrowed process's output cannot be read");
        }
        // 1.30A: 借りた端末は起動しないので、シナリオの起動の上書きは効かない
        foreach (var term in scenarios.SelectMany(x => x.Setup.LaunchWith?.Keys ?? Enumerable.Empty<string>()).Where(_o.Attach.Contains).Distinct())
            lock (_outLock) _out.WriteLine($"warning: launchWith for {term} is ignored (attached)");
        foreach (var term in scenarios.SelectMany(x => x.Setup.LaunchWith?.Keys ?? Enumerable.Empty<string>()).Where(t => _defs.IgnoresLaunchWith(_defs.System.Terminals[t])).Distinct())
            lock (_outLock) _out.WriteLine($"warning: launchWith for {term} is ignored (a web terminal in {_defs.SystemFile}; start the server with the same settings yourself)");

        Write("run.start", data: new JsonObject
        {
            ["runId"] = runId,
            ["system"] = _defs.System.Name,
            ["version"] = AppInfo.Version,
            ["modelHash"] = _defs.ModelHash,
            ["defsRoot"] = _defs.Root,
            ["systemFile"] = _defs.SystemFile,
            ["labels"] = RecordJson.ToObject(_defs.System.Labels),
            ["scenarios"] = new JsonArray(scenarios.Select(s => (JsonNode)s.Scenario).ToArray()),
            ["attach"] = new JsonArray(_o.Attach.Select(t => (JsonNode)t).ToArray()),
        });
        _out.WriteLine($"run {runId}: {scenarios.Count} scenario(s) -> {RunDir}");

        if (_o.Observe is not null && _o.MarkInput is { } input)
        {
            // 試験者の印: 観測の間に1行打つと、その言葉を印として記録する(1.7A)。読む側は背景のスレッド(入力を待ったままでもよい)
            var reader = new Thread(() =>
            {
                try { while (input.ReadLine() is { } line) if (line.Trim().Length > 0) Mark(line.Trim()); }
                catch (Exception e) when (e is IOException or ObjectDisposedException) { }
            }) { IsBackground = true, Name = "marks" };
            reader.Start();
        }

        _token = File.ReadAllText(_defs.Resolve(_defs.System.TokenFile)).Trim();
        bool ready = await ConnectAllAsync(ct, first: true);
        if (!ready)
        {
            _out.WriteLine("preflight failed: not running any scenario (see events.jsonl)");
        }
        else
        {
            foreach (var s in scenarios)
            {
                if (ct.IsCancellationRequested) break;
                if (!await EnsureConnectedAsync(ct))
                {
                    _out.WriteLine($"  {s.Scenario}: skipped (agents not reachable)");
                    Write("scenario.start", data: new JsonObject { ["def"] = RecordJson.ToObject(s) }, scenario: s.Scenario);
                    Write("agent.lost", error: "agents not reachable before the scenario", scenario: s.Scenario);
                    Write("scenario.end", data: new JsonObject { ["aborted"] = true }, scenario: s.Scenario);
                    continue;
                }
                await RunScenarioAsync(s, ct);
            }
        }

        Write("run.end");
        foreach (var a in _agents.Values) await a.DisposeAsync();
        _agents.Clear();

        var judgement = Judge.Run(_rec.Snapshot(), _defs.Model, _defs.ModelHash);
        Artifacts.WriteJudgement(RunDir, judgement);
        // 1.47A(spec 06 §6.7): 既知の不具合と履歴。判定は変えず、known.json / history.json を書く(レポートが読む)
        Nightly = _o.Observe is null ? NightlyRun.Compute(RunDir, _defs, judgement, _o.HistoryCount, RunEnvironment.Of(_rec.Snapshot())) : null;
        Reporter.Write(RunDir, _rec.Snapshot(), judgement, _defs.System.Name, _defs.Model);
        if (_o.Observe is null)
        {
            // 網羅(1.8A、ロードマップ C-2): 通った状態・遷移、制約のきっかけ、探索の操作
            var cov = Coverage.Compute(_rec.Snapshot(), _defs.Model, judgement);
            File.WriteAllText(Path.Combine(RunDir, "coverage.json"), JsonSerializer.Serialize(cov, Artifacts.Pretty));
            var missing = cov.NotVisited.ToList();
            _out.WriteLine($"coverage: {cov.Summary()}{(missing.Count > 0 ? $"; not visited: {string.Join(", ", missing.Take(8))}{(missing.Count > 8 ? ", ..." : "")}" : "")}");
        }
        if (_o.Observe is not null && _o.Draft is not null) WriteDraft(runId);
        if (judgement.Note is not null) _out.WriteLine($"note: {judgement.Note}");
        if (Nightly is not null) NightlyRun.Print(Nightly, _out);
        _out.WriteLine($"result: {judgement.Verdict.ToString().ToLowerInvariant()}{(Nightly?.AllKnown == true ? " (all findings are known issues)" : "")}  (report: {Path.Combine(RunDir, "report.html")})");
        return judgement;
    }

    /// <summary>1.48A(G-1、spec 06 §6.8): 記録から下書きを作り、実行のフォルダの draft.yaml に書く。</summary>
    private void WriteDraft(string runId)
    {
        var r = Drafter.Draft(_rec!.Snapshot(), _defs, _o.Draft is { Length: > 0 } n ? n : null);
        var path = Path.Combine(RunDir, "draft.yaml");
        File.WriteAllText(path, r.Yaml, new System.Text.UTF8Encoding(false));
        foreach (var term in _o.ObserveLaunch.Concat(_o.Attach).Distinct().Where(t => _defs.System.Terminals.TryGetValue(t, out var td) && td.Adapter == "web"))
            _out.WriteLine($"draft: web terminal '{term}' is not recorded yet (only uia terminals)");
        foreach (var note in r.Notes) _out.WriteLine($"draft: {note}");
        _out.WriteLine($"draft: {r.Steps} step(s) from {r.Operations} operation event(s) -> {path} (review it before copying it to scenarios/)");
    }

    // ---------------------------------------------------------------- 接続

    private IEnumerable<string> UsedAgents() => _defs.System.Terminals.Values.Select(t => t.Agent).Distinct();

    /// <summary>1.51A: このエージェントの端末に、画面(ロックされていないデスクトップ)が要るものがあるか(uia・atspi・headless でない web)。</summary>
    /// <summary>1.58A: エージェントの版がこのホストの版と違うときの注意の文(同じなら null)。</summary>
    public static string? AgentVersionWarning(string agent, string? agentVersion) =>
        agentVersion == AppInfo.Version ? null
        : $"agent {agent}: warning: the agent runs {agentVersion ?? "an unknown version"}, this host is {AppInfo.Version} (results may not reflect this version; update the agent)";

    public static bool NeedsDesktop(SystemDef system, string agent) =>
        system.Terminals.Values.Any(t => t.Agent == agent &&
            (t.Adapter is "uia" or "atspi" || (t.Adapter == "web" && t.Launch?.Headless != true)));

    private async Task<bool> ConnectAllAsync(CancellationToken ct, bool first)
    {
        bool ok = true;
        foreach (var name in UsedAgents())
        {
            var def = _defs.System.Agents[name];
            if (!_agents.TryGetValue(name, out var client))
            {
                client = new AgentClient(name, def.Address);
                client.Pushed += OnPushed;
                client.Lost += (c, why) => { Write("agent.lost", error: $"{c.Name}: {why}"); Pulse(); };
                _agents[name] = client;
            }
            try
            {
                await client.ConnectAsync(_token, ct);
                var status = await client.RequestAsync(Ops.Status, ct: ct);
                // 1.51A(Linux 対応 L-1): 画面が要るのは、画面を読む端末(uia・atspi・headless でない web)がこのエージェントにあるときだけ。
                // ログ・データ源・headless の web だけなら、画面の無い PC(クラウド・サーバー)でも流せる
                bool needsDesktop = NeedsDesktop(_defs.System, name);
                bool interactive = status?["interactive"]?.GetValue<bool>() == true || !needsDesktop;
                Write("preflight", term: null, data: new JsonObject { ["agent"] = name, ["version"] = client.AgentVersion, ["status"] = status?.DeepClone(), ["needsDesktop"] = needsDesktop }, ok: interactive,
                    error: interactive ? null : "desktop is locked or not interactive (R-8)");
                if (!interactive) { ok = false; _out.WriteLine($"  agent {name}: desktop is not interactive (locked?)"); }
                // 1.58A: 別の PC のエージェントを新しい版に替え忘れると、結果がこの版のものでなくなる(流すのは止めない)
                if (first && AgentVersionWarning(name, client.AgentVersion) is { } versionWarning) _out.WriteLine($"  {versionWarning}");
                if (status?["screensaver"]?.GetValue<bool>() == true)
                    _out.WriteLine($"  agent {name}: warning: the screen saver is running; UI operations take about 2 s each, so timing-sensitive checks may miss bugs (an agent started with --keep-awake closes it)");
                await MeasureClockAsync(client, ct);
                await ConfigureAsync(client, ct);
            }
            catch (Exception e) when (e is AgentException or IOException or System.Net.WebSockets.WebSocketException or OperationCanceledException)
            {
                ok = false;
                Write("preflight", data: new JsonObject { ["agent"] = name }, ok: false, error: e.Message);
                _out.WriteLine($"  agent {name} ({def.Address}): {e.Message}");
            }
        }
        return ok;
    }

    /// <summary>落ちたエージェントにつなぎ直す(夜間の連続実行、2.10-4)。最大 30 秒試す。</summary>
    private async Task<bool> EnsureConnectedAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        while (true)
        {
            var lost = _agents.Values.Where(a => !a.Connected).ToList();
            if (lost.Count == 0) return true;
            if (sw.Elapsed > TimeSpan.FromSeconds(30) || ct.IsCancellationRequested) return false;
            foreach (var a in lost)
            {
                try
                {
                    await a.ConnectAsync(_token, ct);
                    await MeasureClockAsync(a, ct);
                    await ConfigureAsync(a, ct);
                    Write("agent.reconnected", data: new JsonObject { ["agent"] = a.Name });
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    await Task.Delay(2000, ct);
                }
            }
        }
    }

    /// <summary>往復時間と時計のずれを測って記録する。補正はしない(2.4-4)。</summary>
    private async Task MeasureClockAsync(AgentClient a, CancellationToken ct)
    {
        (double Rtt, double Skew) best = (double.MaxValue, 0);
        for (int i = 0; i < 5; i++)
        {
            var t0 = DateTimeOffset.Now;
            var r = await a.RequestAsync(Ops.Ping, ct: ct);
            var t1 = DateTimeOffset.Now;
            var agentTime = r?["time"]?.GetValue<DateTimeOffset>() ?? t1;
            double rtt = (t1 - t0).TotalMilliseconds;
            double skew = (agentTime - (t0 + (t1 - t0) / 2)).TotalMilliseconds;
            if (rtt < best.Rtt) best = (rtt, skew);
        }
        _skewMs[a.Name] = best.Skew;
        Write("clock", data: new JsonObject { ["agent"] = a.Name, ["rttMs"] = Math.Round(best.Rtt, 2), ["skewMs"] = Math.Round(best.Skew, 2) });
    }

    private async Task ConfigureAsync(AgentClient a, CancellationToken ct)
    {
        var configs = _defs.System.Terminals.Where(t => t.Value.Agent == a.Name).Select(t => TerminalConfigFor(t.Key, t.Value)).ToList();
        lock (_lock) foreach (var c in configs) _configured.Remove(c.Name);
        await a.RequestAsync(Ops.Configure, new JsonObject { ["terminals"] = JsonSerializer.SerializeToNode(configs, WireJson.Options) }, ct: ct);
        lock (_lock) foreach (var c in configs) { _live[c.Name] = new TermState(); _configured.Add(c.Name); }
    }

    // 1.48A(G-1): observe --draft のとき、uia の端末に人の操作を聞かせる
    public TerminalConfig TerminalConfigFor(string name, TerminalDef t) =>
        TerminalConfigs.For(_defs, name, t) with { RecordOperations = _o.Observe is not null && _o.Draft is not null && t.Adapter == "uia" };

    private AgentClient AgentOf(string terminal) =>
        _agents[_defs.System.Terminals.TryGetValue(terminal, out var t) ? t.Agent : throw new DefinitionException($"unknown terminal '{terminal}'")];
}

/// <summary>定義から、エージェントに送る論理端末の設定を作る(実行・観測・ライブ表示で共通)。</summary>
public static class TerminalConfigs
{
    public static TerminalConfig For(DefinitionSet defs, string name, TerminalDef t)
    {
        var _defs = defs;
        LaunchDef? launch = null;
        if (t.Launch is not null)
        {
            launch = new LaunchDef
            {
                Path = t.Launch.Path is null ? null : _defs.Resolve(t.Launch.Path),
                Args = t.Launch.Args,
                WorkDir = t.Launch.WorkDir is null ? null : _defs.Resolve(t.Launch.WorkDir),
                Env = t.Launch.Env,
                Url = t.Launch.Url,
                Browser = t.Launch.Browser,
                Headless = t.Launch.Headless,
                Ready = t.Launch.Ready,
                Locale = t.Launch.Locale,       // 1.23A: 写し忘れると黙って効かない(Uptime Kuma で確かめて気づいた)
                Timezone = t.Launch.Timezone,
            };
        }
        LogSourceDef? log = t.Log?.WithPath(t.Log.Stdout ? "" : _defs.Resolve(t.Log.Path));
        return new TerminalConfig
        {
            Name = name,
            Adapter = t.Adapter,
            Launch = launch,
            Log = log,
            Http = t.Http,
            Android = t.Android,   // 1.62A
            Screens = _defs.ScreensFor(name),
            Watch = _defs.WatchKeys(name).ToList(),
            Targets = _defs.ActionKeys(name).ToList(),
            ProbeEvents = _defs.ProbeEvents(name).ToList(),
            Faults = t.Faults.ToList(),
            Win32Dialogs = t.Win32Dialogs,
            PollMs = (int)Duration.Parse(t.Poll, TimeSpan.FromMilliseconds(100)).TotalMilliseconds,
        };
    }
}

public sealed partial class Runner
{
    // ---------------------------------------------------------------- 受信

    private void OnPushed(AgentClient agent, WireMessage m)
    {
        switch (m.Type)
        {
            case "symbol" when m.Symbol is { } s:
                // 設定し直す前の端末(前の実行の残り)からの記号は捨てる
                lock (_lock) if (!_configured.Contains(s.Terminal)) return;
                var check = _seq.Accept(s.Terminal, s.Seq, s.Kind);
                if (check == SequenceCheck.Duplicate) return;
                if (check == SequenceCheck.NeedFull)
                {
                    Write("gap", term: s.Terminal, data: new JsonObject { ["seq"] = s.Seq });
                    _ = agent.RequestAsync(Ops.Full, new JsonObject { ["term"] = s.Terminal }).ContinueWith(_ => { });
                    return;
                }
                TermState snapshot;
                string? openedDialog = null;
                lock (_lock)
                {
                    if (!_live.TryGetValue(s.Terminal, out var st)) _live[s.Terminal] = st = new TermState();
                    var before = st.ToJson().ToJsonString();
                    var dialogBefore = st.Dialog;
                    st.Apply(s);
                    snapshot = st.Clone();
                    _lastSymbolAt = DateTimeOffset.Now;
                    if (st.ToJson().ToJsonString() != before) _lastChangeAt[s.Terminal] = _lastSymbolAt;
                    var rec = Write("symbol", symbol: s, term: s.Terminal);
                    if (st.Dialog != dialogBefore && _scenario is not null)
                    {
                        // 1.45A(D-1): ダイアログの区間(判定の DialogHandles.Episodes と同じ区切り)
                        if (!_dialogEpisodes.TryGetValue(s.Terminal, out var eps)) _dialogEpisodes[s.Terminal] = eps = new();
                        if (eps.Count > 0 && eps[^1].To is null) eps[^1] = eps[^1] with { To = rec.Rt };
                        if (st.Dialog is not null) { eps.Add(new DialogEpisode(st.Dialog, rec.Rt, null)); openedDialog = st.Dialog; }
                    }
                }
                if (openedDialog is not null) OnDialogOpened(s.Terminal, openedDialog);
                WatchForEvidence(s.Terminal, snapshot);
                Pulse();
                break;
            case "log" when m.Log is { } l:
                Write("log", term: l.Terminal, level: l.Level, message: l.Message, data: new JsonObject { ["t"] = l.Time, ["at"] = HostTime(agent, l.Time) });
                break;
            case "event" when m.Event is { } pe:
                lock (_lock) if (!_configured.Contains(pe.Terminal)) return;
                Write("probe.event", term: pe.Terminal, message: pe.Name, data: new JsonObject { ["t"] = pe.Time, ["at"] = HostTime(agent, pe.Time), ["data"] = pe.Data?.DeepClone() });
                break;
            case "operation" when m.Operation is { } op:
                // 1.48A(G-1): 人の操作のイベント(下書きの元。判定には使わない)
                lock (_lock) if (!_configured.Contains(op.Terminal)) return;
                Write("operation", term: op.Terminal, data: new JsonObject
                {
                    ["t"] = op.Time, ["at"] = HostTime(agent, op.Time), ["kind"] = op.Kind, ["el"] = op.Element, ["ctrl"] = op.Control,
                    ["name"] = op.Name, ["value"] = op.Value, ["owner"] = op.Owner,
                });
                break;
            case "cpu":
                Write("cpu", data: m.Data?.AsObject().DeepClone().AsObject());
                break;
            case "action" when m.Data is JsonObject ad:
                // 1.37A(X-8): pending で返した操作の呼び出しが後で戻った
                var adTerm = ad["term"]?.GetValue<string>();
                lock (_lock) if (adTerm is null || !_configured.Contains(adTerm)) return;
                var copy = ad.DeepClone().AsObject();
                copy.Remove("term");
                Write("action.done", term: adTerm, data: copy);
                Pulse();
                break;
        }
    }

    /// <summary>端末の時刻を、測ったずれでホストの時刻に直す(出来事が実際に起きた時刻の見込み。判定は届いた時刻との間に収めて使う、[仮案-36])。</summary>
    private DateTimeOffset HostTime(AgentClient agent, DateTimeOffset t) =>
        _skewMs.TryGetValue(agent.Name, out var skew) ? t.AddMilliseconds(-skew) : t;

    private void Pulse()
    {
        var old = Interlocked.Exchange(ref _changed, new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
        old.TrySetResult();
    }

    // ---------------------------------------------------------------- シナリオ

    private async Task RunScenarioAsync(ScenarioDef s, CancellationToken ct)
    {
        _scenario = s.Scenario;
        _launchWith = s.Setup.LaunchWith;
        _step = null;
        _evidenceCount = 0;
        _faultAt = null; // 1.36A: 故障の後の到達の規則はシナリオの中だけ(判定と同じ)
        lock (_lock) { _evidenceTaken.Clear(); _undefinedSince.Clear(); _lastState.Clear(); _dialogEpisodes.Clear(); _dialogCount.Clear(); _scenarioDef = s; _stepDef = null; _teardown = false; }
        var vars = new Dictionary<string, string>(StringComparer.Ordinal);
        var sw = Stopwatch.StartNew();
        Write("scenario.start", data: new JsonObject { ["def"] = RecordJson.ToObject(s) });
        lock (_outLock) { _out.Write($"  {s.Scenario} ..."); _interimPrinted = false; }
        bool aborted = false;
        var launched = new List<string>();
        var generated = new List<StepDef>();
        using var interimCts = new CancellationTokenSource();
        // 1.35A(U-2(A)、D-2-1): 不合格が確定したら止める(既定 true)。観測には効かせない(人が操作している最中に打ち切らない)
        bool stopOnFailure = _o.Observe is null && (_o.StopOnFailure ?? s.StopOnFailure ?? true);
        _stopped = false;
        using var stopCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        _stopCts = stopCts;
        // 途中の判定を出さない(--no-interim)ときも、止めるためだけに 1 秒ごとの途中の判定を回す(出力はしない)
        var interim = _o.InterimEvery is not null || stopOnFailure
            ? MonitorAsync(s.Scenario, _o.InterimEvery ?? TimeSpan.FromSeconds(1), print: _o.InterimEvery is not null, stop: stopOnFailure, interimCts.Token)
            : Task.CompletedTask;

        try
        {
            foreach (var cmd in s.Setup.Reset)
            {
                var (ok, err, output) = await RunCommandAsync(cmd, ct);
                output["name"] = cmd;
                Write("command", data: output, ok: ok, error: err);
                if (!ok) { aborted = true; break; }
            }
            if (!aborted)
            {
                foreach (var term in s.Setup.Launch)
                {
                    try
                    {
                        bool attach = _o.Attach.Contains(term);
                        var r = await AgentOf(term).RequestAsync(attach ? Ops.Attach : Ops.Launch, attach ? new JsonObject { ["term"] = term } : LaunchArgs(term), TimeSpan.FromSeconds(90), ct);
                        if (!attach) launched.Add(term); // 借りた端末は閉じない
                        var data = r?.AsObject().DeepClone().AsObject() ?? new JsonObject();
                        if (attach) data["attached"] = true;
                        else if (_launchWith?.GetValueOrDefault(term) is { } ov) data["launchWith"] = LaunchOverrides.ForRecord(ov);
                        Write("launch", term: term, ok: true, data: data);
                        await WaitForAsync(() => Live(term)?.Process == "running" || _defs.System.Terminals[term].Adapter == "log", TimeSpan.FromSeconds(5), ct);
                    }
                    catch (Exception e) when (e is AgentException or DefinitionException)
                    {
                        Write("launch", term: term, ok: false, error: e.Message);
                        aborted = true;
                        break;
                    }
                }
            }

            if (_o.Observe is { } observe && !aborted)
            {
                // 画面が落ち着くのを待ってから、観測の開始の印を書く。印より前に見つかったことは、判定で「開始の時点で既にあった」にする(P-2)
                try { await Task.Delay(_o.ObserveSettle, ct); } catch (OperationCanceledException) { }
                Write("observe.start", data: new JsonObject
                {
                    ["states"] = new JsonObject(_defs.Model.Terminals.Keys.Select(t => KeyValuePair.Create(t, (JsonNode?)(Live(t) is { } st ? Evaluator.MatchState(_defs.Model.Terminals[t], st) : null)))),
                });
                lock (_outLock) _out.Write($"{(_o.Bell ? "\a" : "")} observing for {observe.TotalSeconds:0}s from now (start testing; type a line + Enter to mark a test step; Ctrl+C to stop)...");
                try { await Task.Delay(observe, ct); } catch (OperationCanceledException) { }
            }

            for (int i = 0; i < s.Steps.Count && !aborted && !ct.IsCancellationRequested; i++)
            {
                _step = i + 1;
                var step = s.Steps[i];
                lock (_lock) _stepDef = step;
                Write("step.start", data: new JsonObject { ["def"] = RecordJson.ToObject(step) });
                string outcome = await RunStepAsync(step, vars, ct);
                Write("step.end", data: new JsonObject { ["outcome"] = outcome });
                if (outcome is "action-failed" or "agent-lost" or "stopped" || (outcome is "timeout" or "gave-up" or "check-failed" && !step.ContinueOnFailure) || _stopped) aborted = true;
            }
            if (s.Explore is not null && !aborted && !ct.IsCancellationRequested)
                aborted = await ExploreAsync(s, generated, vars, ct);
            _step = null;
            if (!aborted && !ct.IsCancellationRequested) await WaitForDeadlinesAsync(s.Scenario, ct);
            await Task.Delay(300, CancellationToken.None); // 最後の変化を受け取る
        }
        finally
        {
            _stopCts = null;
            lock (_lock) { _teardown = true; _stepDef = null; }
            Write("teardown.start", data: new JsonObject { ["close"] = new JsonArray(launched.Select(t => (JsonNode?)t).ToArray()) }); // 1.35A: ここから後は後片付け(U-4 の下準備)
            Task[] pending;
            lock (_lock) pending = _evidenceTasks.ToArray();
            await Task.WhenAll(pending);
            lock (_lock) _evidenceTasks.Clear();
            launched.Reverse();
            foreach (var term in launched)
            {
                try { await AgentOf(term).RequestAsync(Ops.Close, new JsonObject { ["term"] = term }, TimeSpan.FromSeconds(15)); Write("close", term: term, ok: true); }
                catch (Exception e) when (e is AgentException) { Write("close", term: term, ok: false, error: e.Message); }
            }
            await Task.Delay(200, CancellationToken.None);
            interimCts.Cancel();
            await interim;
            Write("scenario.end", data: new JsonObject { ["aborted"] = aborted || ct.IsCancellationRequested, ["seconds"] = Math.Round(sw.Elapsed.TotalSeconds, 2) });
            var j = Judge.Run(_rec!.Snapshot(), _defs.Model, _defs.ModelHash).Scenarios.LastOrDefault();
            string? reproNote = null;
            if (s.Explore is not null)
            {
                // 流した手順をそのまま普通のシナリオとして書く(再現用。種ではなく手順を残すので、画面の時間がずれても同じ操作を流せる)
                var repro = new ScenarioDef
                {
                    Schema = 1,
                    Scenario = s.Scenario + "-repro",
                    Title = $"replay of {s.Scenario} (seed {s.Explore.Seed})",
                    Setup = s.Setup,
                    Steps = s.Steps.Concat(generated).Append(new StepDef { Wait = SettleWait().TotalSeconds.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + "s", Note = "wait for the constraint deadlines" }).ToList(),
                };
                var dir = Path.Combine(RunDir, "repro");
                Directory.CreateDirectory(dir);
                var file = Path.Combine(dir, $"{s.Scenario}.yaml");
                File.WriteAllText(file, $"# {AppInfo.Version}: steps chosen by explore (seed {s.Explore.Seed}). Copy into scenarios/ to replay.\n" + Yaml.Serialize(repro));
                Explored.Add(new ExploreOutcome(repro, file, j, s.Explore.Seed ?? 0, s.Steps.Count));
                if (j?.Verdict is Verdict.Fail or Verdict.NeedsReview or Verdict.Aborted) reproNote = $"      replay: {file}";
            }
            lock (_outLock)
            {
                // 途中の指摘を出したときは、結果を新しい行に出す
                var tail = j?.StoppedBy is { } why ? $" [stopped: {why}]" : j?.Completed == false ? " [aborted]" : "";
                _out.WriteLine($"{(_interimPrinted ? $"\n  {s.Scenario}:" : "")} {j?.Verdict.ToString().ToLowerInvariant()} ({sw.Elapsed.TotalSeconds:0.0}s){tail}");
                foreach (var f in j?.Steps.SelectMany(x => x.Findings) ?? []) _out.WriteLine($"      - [{f.Kind}] +{f.Offset:0.0}s {f.Message}{MarkText(f)}");
                foreach (var t in j?.Steps.SelectMany(x => x.Tolerated ?? []) ?? []) _out.WriteLine($"      ~ tolerated [{t.Finding.Kind}] +{t.Finding.Offset:0.0}s {t.Finding.Message}  ({t.Reason})"); // 1.66A
                if (reproNote is not null) _out.WriteLine(reproNote);
                if (j?.StoppedBy is not null && j.Steps.Where(x => x.Verdict is null).Select(x => x.Index).ToList() is { Count: > 0 } notRun)
                    _out.WriteLine($"      steps {string.Join(", ", notRun)}: not executed (stopped)");
            }
            _scenario = null;
            _launchWith = null;
            lock (_lock) { _scenarioDef = null; _stepDef = null; }
        }
    }

    /// <summary>
    /// 探索のシナリオを、種を決めて回数分に広げる(1.8A)。種は --seed、explore.seed、どちらも無ければ実行のたびに決めて ID と記録に残す。
    /// 広げたシナリオの ID は「元の ID-s種」。
    /// </summary>
    private IEnumerable<ScenarioDef> ExpandExplore(IEnumerable<ScenarioDef> scenarios)
    {
        foreach (var s in scenarios)
        {
            if (s.Explore is null) { yield return s; continue; }
            int seed0 = _o.Seed ?? s.Explore.Seed ?? Random.Shared.Next(1, 100000);
            for (int i = 0; i < Math.Max(1, _o.Episodes); i++)
            {
                int seed = seed0 + i;
                var ex = RecordJson.FromNode<ExploreDef>(RecordJson.ToObject(s.Explore))!;
                ex.Seed = seed;
                yield return new ScenarioDef { Schema = s.Schema, Scenario = $"{s.Scenario}-s{seed}", Title = s.Title, Setup = s.Setup, Steps = s.Steps, Explore = ex };
            }
        }
    }

    /// <summary>制約・一致の規則の期限が来るまでの待ち(探索の終わりに。期限の前に終わると「期限の前に終わった」違反になるため)。</summary>
    private TimeSpan SettleWait()
    {
        var waits = _defs.Model.Constraints.Select(c => Duration.Parse(c.Then.Within, TimeSpan.Zero))
            .Concat(_defs.Model.Agreements.Select(a => Duration.Parse(a.Settle, TimeSpan.FromSeconds(2))))
            .DefaultIfEmpty(TimeSpan.Zero).Max();
        return waits + Duration.Parse(_defs.Model.Settings?.EventLag, Judge.DefaultEventLag);
    }

    /// <summary>
    /// 自動の探索(1.8A、ロードマップ C-1): 今の端末の状態から <see cref="Explorer"/> が選んだ操作を、普通のステップとして記録して流す。
    /// 行き止まり(選べる操作が無い)、操作の失敗、不合格の指摘の確定(stopOnFailure)で止める。戻り値: 中断したか。
    /// </summary>
    private async Task<bool> ExploreAsync(ScenarioDef s, List<StepDef> generated, Dictionary<string, string> vars, CancellationToken ct)
    {
        var ex = s.Explore!;
        var explorer = new Explorer(_defs.Model, ex, ex.Seed ?? 0);
        Write("explore.start", data: new JsonObject { ["seed"] = ex.Seed, ["steps"] = ex.Steps });
        string reason = "steps";
        bool aborted = false;
        for (int k = 0; k < ex.Steps && !ct.IsCancellationRequested; k++)
        {
            Dictionary<string, TermState> live;
            lock (_lock) live = _live.ToDictionary(p => p.Key, p => p.Value.Clone(), StringComparer.Ordinal);
            var choice = explorer.Next(live);
            if (choice is null) { reason = "stuck"; break; }
            _step = s.Steps.Count + k + 1;
            Write("explore.choice", data: new JsonObject { ["keys"] = new JsonArray(choice.Keys.Select(x => (JsonNode)x).ToArray()) });
            Write("step.start", data: new JsonObject { ["def"] = RecordJson.ToObject(choice.Step) });
            generated.Add(choice.Step);
            string outcome = await RunStepAsync(choice.Step, vars, ct);
            Write("step.end", data: new JsonObject { ["outcome"] = outcome });
            if (outcome is "action-failed" or "agent-lost") { reason = outcome; aborted = true; break; }
            if (_stopped) { reason = "failure"; break; }   // 1.35A: シナリオの stopOnFailure(途中の判定)で止めた
            if (ex.StopOnFailure && Judge.Interim(_rec!.Snapshot(), _defs.Model, _defs.ModelHash, DateTimeOffset.Now).Scenarios.LastOrDefault() is { Verdict: Verdict.Fail } sv && sv.Id == s.Scenario)
            { reason = "failure"; break; }
        }
        if (!aborted && !ct.IsCancellationRequested)
        {
            // 最後の操作のきっかけの期限まで待つ(再現用のシナリオの最後の wait と同じ)
            try { await Task.Delay(SettleWait(), ct); } catch (OperationCanceledException) { }
        }
        Write("explore.end", data: new JsonObject { ["reason"] = reason, ["steps"] = generated.Count });
        return aborted;
    }

    /// <summary>
    /// 期限の残る制約を待つ(1.11A、G-5、[仮案-48]): 最後のステップの後、きっかけが起きてまだ満たされていない制約の期限が来るまで、
    /// 上限 settings.deadlineWait(既定 30s)まで待つ。満たされたら早く終わる。遅い相手(15 秒ごとに更新する画面など)を待たずに
    /// シナリオが終わり、「期限の前に終わった」違反になるのを避ける。上限で打ち切った制約は判定で要確認(constraint-open)になる。
    /// 残りは <see cref="Judge.Interim"/> で調べる(判定と同じ処理。待つか決めるのに別の判定を作らない)。
    /// </summary>
    private async Task WaitForDeadlinesAsync(string scenario, CancellationToken ct)
    {
        var cap = Duration.Parse(_defs.Model.Settings?.DeadlineWait, Judge.DefaultDeadlineWait);
        if (cap <= TimeSpan.Zero || _defs.Model.Constraints.Count == 0) return;
        // 一覧の増減・値の変化のきっかけは transientSettle 続いてから数える。空になってもその間は見続け、落ち着き中のきっかけを取りこぼさない
        var quiet = Duration.Parse(_defs.Model.Settings?.TransientSettle, Judge.DefaultTransient) + TimeSpan.FromMilliseconds(100);
        var sw = Stopwatch.StartNew();
        List<OpenDeadline> open;
        int first = 0;
        TimeSpan? emptySince = null;
        while (true)
        {
            var now = DateTimeOffset.Now;
            open = Judge.Interim(_rec!.Snapshot(), _defs.Model, _defs.ModelHash, now).Scenarios.LastOrDefault() is { } sv && sv.Id == scenario ? sv.Open ?? [] : [];
            if (sw.Elapsed >= cap) break;
            if (open.Count == 0)
            {
                emptySince ??= sw.Elapsed;
                if (sw.Elapsed - emptySince >= quiet) break;
            }
            else emptySince = null;
            if (first == 0 && open.Count > 0)
            {
                first = open.Count;
                var longest = open.Max(o => o.Until) - now;
                lock (_outLock) _out.Write($" waiting for {open.Count} constraint deadline(s) ({Math.Min(longest.TotalSeconds, cap.TotalSeconds):0.0}s at most)...");
            }
            var left = cap - sw.Elapsed;
            var step = TimeSpan.FromMilliseconds(250);
            try { await Task.Delay(left < step ? left : step, ct); } catch (OperationCanceledException) { break; }
        }
        if (first > 0)
            Write("deadlines.wait", data: new JsonObject
            {
                ["seconds"] = Math.Round(sw.Elapsed.TotalSeconds, 2),
                ["waitedFor"] = first,
                ["capped"] = open.Count > 0,
                ["open"] = new JsonArray(open.Select(o => o.Constraint).Distinct().Select(n => (JsonNode?)n).ToArray()),
            });
    }

    /// <summary>
    /// 途中の判定(1.7A、機能案 P-3、方式 a): every ごとに、その時点までの記録を <see cref="Judge.Interim"/> で判定し、
    /// 新しく確定した指摘をすぐ出す。期限前の制約・到達は保留なので、出した指摘は終わってからの判定にも出る。
    /// 観測では開始の印の後から出す(印の前の指摘は「開始の時点で既にあった」になるため)。回数と最長の時間を記録に残す。
    /// </summary>
    private async Task MonitorAsync(string scenario, TimeSpan every, bool print, bool stop, CancellationToken ct)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        int checks = 0;
        double maxMs = 0;
        while (true)
        {
            try { await Task.Delay(every, ct); } catch (OperationCanceledException) { break; }
            var events = _rec!.Snapshot();
            if (_o.Observe is not null && !events.Any(e => e.Ev == "observe.start" && e.Scenario == scenario)) continue;
            var sw = Stopwatch.StartNew();
            var j = Judge.Interim(events, _defs.Model, _defs.ModelHash, DateTimeOffset.Now);
            sw.Stop();
            checks++;
            maxMs = Math.Max(maxMs, sw.Elapsed.TotalMilliseconds);
            if (j.Scenarios.LastOrDefault() is not { } sv || sv.Id != scenario) continue;
            foreach (var f in sv.Steps.SelectMany(x => x.Findings))
            {
                if (!seen.Add(Judge.FindingKey(f))) continue;
                if (stop && !_stopped && f.Kind is "forbidden" or "constraint" or "agreement" or "dialog") // 1.45A: dialog も(上限を過ぎてから出るので確定)
                {
                    // 1.35A(U-2(A)): 不合格が確定した。理由を記録に残してから、待ちを打ち切る(判定は記録から同じ結果になる)
                    _stopped = true;
                    Write("scenario.stop", message: f.Message, data: new JsonObject { ["kind"] = f.Kind, ["signature"] = Judge.FindingSignature(f), ["offset"] = f.Offset });
                    try { _stopCts?.Cancel(); } catch (ObjectDisposedException) { }
                }
                if (!print) continue;
                lock (_outLock)
                {
                    _out.WriteLine();
                    _out.Write($"    ! +{f.Offset:0.0}s [{f.Kind}] {f.Message}{MarkText(f)}");
                    _interimPrinted = true;
                }
                try { InterimFinding?.Invoke(scenario, f); } catch { } // 画面側の失敗で実行を止めない
            }
        }
        Write("interim", data: new JsonObject { ["checks"] = checks, ["maxMs"] = Math.Round(maxMs, 1), ["findings"] = seen.Count });
    }

    private static string MarkText(Finding f) => f.Detail?["mark"]?.GetValue<string>() is { } m ? $"  (after mark \"{m}\")" : "";

    /// <summary>途中の判定で新しく確定した指摘(シナリオ ID と指摘。別のスレッドから呼ばれる)。</summary>
    public event Action<string, Finding>? InterimFinding;

    /// <summary>試験者の印を記録する(1.7A、機能案 P-7)。シナリオ(観測)の実行中だけ。</summary>
    public void Mark(string text)
    {
        if (_scenario is null || _rec is null) return;
        Write("mark", message: text);
        lock (_outLock)
        {
            _out.WriteLine();
            _out.Write($"    mark: {text}");
            _interimPrinted = true;
        }
    }

    private async Task<string> RunStepAsync(StepDef step, Dictionary<string, string> vars, CancellationToken ct)
    {
        try { return await RunStepCoreAsync(step, vars, ct); }
        catch (OperationCanceledException) when (_stopped && !ct.IsCancellationRequested) { return "stopped"; } // 1.35A: 待ちの途中で止めた
    }

    private async Task<string> RunStepCoreAsync(StepDef step, Dictionary<string, string> vars, CancellationToken ct)
    {
        if (_stopped) return "stopped";
        if (step.Wait is not null) await Task.Delay(Duration.Parse(step.Wait, TimeSpan.Zero), Wct(ct));

        if (step.OnlyIn is not null && step.On is not null)
        {
            // 1.8A: on の端末がこの状態でなければ飛ばす(縮めた再現の手順で、前提の崩れた操作を中断にしない)
            var now = Live(step.On) is { } ls && _defs.Model.Terminals.TryGetValue(step.On, out var otm) ? Evaluator.MatchState(otm, ls) : null;
            if (now != step.OnlyIn)
            {
                Write("skip", term: step.On, data: new JsonObject { ["onlyIn"] = step.OnlyIn, ["state"] = now });
                return "skipped";
            }
        }

        if (step.Do is { IsFault: true } fault)
        {
            var r = await InjectFaultAsync(fault, ct);
            if (r is not null) return r;
        }
        else if (step.Do is not null && step.On is not null)
        {
            // type / select は書いた順にすべての要素へ(1.2B: 以前は最初の1つだけで、残りを黙って捨てていた)。1.8A: type → select → click の順に、書いたものすべて
            // 1.39A(W-6): 開いてから中を操作する。1.23A(P-6) goto / 1.31A(T-2) probe は key が空で text が値
            foreach (var (action, rawKey, raw) in step.Do.Ordered())
            {
                var key = FillVars(rawKey, vars, pick: true); // 1.68A: 行の条件(row)の変数
                // 記録には ${secret:名前} のまま残し、対象に送るものだけ置き換える(1.16A、G-11)
                var text = raw is null ? null : FillVars(raw, vars, pick: action is "select" or "addSelect");
                string? sent;
                try { sent = text is null ? null : Secrets.Expand(text, name => Secrets.ReadFrom(_defs.Root, name)); }
                catch (DefinitionException e)
                {
                    Write("action", term: step.On, op: action, ok: false, error: e.Message, data: new JsonObject { ["key"] = key, ["text"] = text });
                    return "action-failed";
                }
                try
                {
                    // 1.36A(X-5): 要素が押せるようになるまで settings.actWait まで待たせる。待った時間は記録に残す
                    var actWait = Duration.Parse(_defs.Model.Settings?.ActWait, DefaultActWait);
                    var actSw = System.Diagnostics.Stopwatch.StartNew(); // 1.41A(N-1): 送ってから応答まで
                    var (dialogWaits, longest) = DialogWaits(step.On); // 1.45A(D-1): wait のダイアログが開いている間は待ちを延ばす
                    var r = await AgentOf(step.On).RequestAsync(Ops.Act,
                        new JsonObject { ["term"] = step.On, ["action"] = action, ["key"] = key, ["text"] = sent, ["waitMs"] = (int)actWait.TotalMilliseconds, ["dialogWaits"] = dialogWaits },
                        TimeSpan.FromSeconds(15) + actWait + longest, ct);
                    var data = new JsonObject { ["key"] = key, ["text"] = text };
                    if (r?["waitedMs"] is { } waited && waited.GetValue<int>() > 0) data["waitedMs"] = waited.GetValue<int>();
                    // 1.41A(N-1): 操作の時間の内訳(判定には使わない)。ms - (findMs + callMs) が通信とエージェントの中の待ち
                    data["ms"] = (int)actSw.ElapsedMilliseconds;
                    foreach (var part in (string[])["findMs", "callMs", "readMs"])
                        if (r?[part] is { } v) data[part] = v.GetValue<int>();
                    if (r?["reused"]?.GetValue<bool>() == true) data["reused"] = true; // 1.42A(N-2): 保持していた要素を使った
                    // 1.37A(X-8 / X-10): 呼び出しが戻らないまま進んだ(開いた窓の記述つき)、標準のダイアログのボタンを Win32 で押した
                    if (r?["pending"]?.GetValue<bool>() == true)
                    {
                        data["pending"] = true;
                        if (r["window"] is { } win) data["window"] = win.GetValue<string>();
                    }
                    if (r?["method"] is { } method) data["method"] = method.GetValue<string>(); if (r?["viaAncestor"] is { } via) data["viaAncestor"] = via.GetValue<int>();
                    Write("action", term: step.On, op: action, ok: true, data: data);
                }
                catch (AgentException e)
                {
                    Write("action", term: step.On, op: action, ok: false, error: e.Message, data: new JsonObject { ["key"] = key, ["text"] = text });
                    Evidence(step.On, "action-failed");
                    return AgentOf(step.On).Connected ? "action-failed" : "agent-lost";
                }
            }
        }

        if (step.Parallel is { } syncPar && step.Sync)
        {
            // 1.43A(N-3): 準備してから同じ時刻に呼ぶ
            var bad = await RunSyncAsync(syncPar, vars, ct);
            if (bad is not null) return bad;
        }
        else if (step.Parallel is { } par)
        {
            // 同時の操作(1.8A、ロードマップ C-4): 中のステップを待たずに一度に出し、すべて終わってから先へ
            var results = await Task.WhenAll(par.Select(sub => RunStepAsync(sub, vars, ct)));
            if (results.FirstOrDefault(x => x is "action-failed" or "agent-lost" or "stopped") is { } bad) return bad;
        }

        if (step.Quiet is not null)
        {
            // 落ち着く待ち(1.8A): 状態記号が quiet の間来なくなるまで(最大 5 秒)。到達の状態が決まっていない操作の後に使う
            var quiet = Duration.Parse(step.Quiet, TimeSpan.FromMilliseconds(500));
            var start = DateTimeOffset.Now;
            while (DateTimeOffset.Now - start < TimeSpan.FromSeconds(5))
            {
                var last = _lastSymbolAt > start ? _lastSymbolAt : start;
                var left = quiet - (DateTimeOffset.Now - last);
                if (left <= TimeSpan.Zero) break;
                await Task.Delay(left < TimeSpan.FromMilliseconds(100) ? left : TimeSpan.FromMilliseconds(100), Wct(ct));
            }
        }

        string outcome = "done";
        if (step.Reach is not null)
        {
            var term = step.Reach.Terminal ?? step.On!;
            var def = _defs.Model.Terminals[term].States[step.Reach.State];
            var within = Duration.Parse(step.Reach.Within, TimeSpan.FromSeconds(5));
            var changedAfter = step.Reach.AllowUnchanged ? null : _faultAt;
            _faultAt = null;
            outcome = await WaitReachAsync(term, step.Reach, def, within, ct, changedAfter);
            if (outcome is "timeout" or "gave-up") Evidence(term, $"unreached-{step.Reach.State}");
            if (outcome == "stopped") return outcome;
        }

        if (step.Capture is not null)
        {
            var term = step.Reach?.Terminal ?? step.On!;
            var captured = new JsonObject();
            foreach (var (name, key) in step.Capture)
            {
                var v = ExpectValue.Text(Live(term)?.Get(key)) ?? "";
                vars[name] = v;
                captured[name] = v;
            }
            Write("capture", term: term, data: captured);
        }

        // 1.61A: 確認。操作・到達・capture の後に(capture した値を環境変数に渡せる)。到達しなかったステップでは確かめない
        if (step.Check is { } chk && outcome is "done" or "reached") outcome = await RunCheckAsync(chk, vars, ct);

        // 1.20A(G-12): 保持。到達しなかったステップ(中断する)・確認が通らなかったステップでは待たない
        // 1.66A: 続けるステップ(continueOnFailure)では、到達しない・確認が不合格のときも待つ(遅れて届くログがこのステップの分になる)
        if (step.Hold is not null && (outcome is "done" or "reached" || step.ContinueOnFailure && outcome is "timeout" or "gave-up" or "check-failed"))
            await Task.Delay(Duration.Parse(step.Hold, TimeSpan.Zero), Wct(ct));
        return outcome;
    }

    /// <summary>${変数} を埋める。pick: 項目・行の条件(1.68A)なら、正規表現の中では値を文字どおりに当てるように逃がす。</summary>
    private static string FillVars(string raw, Dictionary<string, string> vars, bool pick)
    {
        string Do(string text, bool escape) => VarPattern().Replace(text, m => vars.TryGetValue(m.Groups[1].Value, out var v) ? (escape ? Regex.Escape(v) : v) : m.Value);
        return pick ? ItemPick.Fill(raw, Do) : Do(raw, false);
    }

    /// <summary>
    /// 1.61A(04 §4.4): ステップの確認。system.yaml の commands の run をホストで実行し(定義フォルダが作業フォルダ、env は環境変数だけで渡す)、
    /// <see cref="CheckRule"/> で合否に分ける。合格するまで within の間 every ごとにやり直し、最後の回で決める。
    /// 記録の check に結果・理由・回数・標準出力の最後の行(200 字まで)を残す(標準出力の全文は残さない)。判定(Judge)はこの記録だけを見る。
    /// 戻り値: 合格 "done"、不合格 "check-failed"、決められない "action-failed"。止めた(stopOnFailure・Ctrl+C)ときは取り消しの例外。
    /// </summary>
    private async Task<string> RunCheckAsync(CheckDef chk, Dictionary<string, string> vars, CancellationToken ct)
    {
        if (chk.Http is { } http) return await RunHttpCheckAsync(http, chk, vars, ct);
        var cmd = _defs.System.Commands[chk.Command!];
        var timeout = Duration.Parse(cmd.Timeout, TimeSpan.FromSeconds(30));
        var within = Duration.Parse(chk.Within, TimeSpan.Zero);
        var every = Duration.Parse(chk.Every, TimeSpan.FromSeconds(1));
        var recordEnv = new JsonObject();
        var env = new Dictionary<string, string>(StringComparer.Ordinal);
        JsonObject Data(string result, string reason, int tries)
        {
            var d = new JsonObject { ["name"] = chk.Command, ["pass"] = chk.Pass ?? CheckRule.Exit0, ["result"] = result, ["reason"] = reason, ["tries"] = tries };
            if (recordEnv.Count > 0) d["env"] = recordEnv.DeepClone();
            return d;
        }
        foreach (var (name, raw) in chk.Env ?? new())
        {
            // 記録には ${secret:名前} のまま残し、コマンドに渡すものだけ置き換える(操作の入力と同じ、1.16A)
            var text = VarPattern().Replace(raw, m => vars.TryGetValue(m.Groups[1].Value, out var v) ? v : m.Value);
            recordEnv[name] = text;
            try { env[name] = Secrets.Expand(text, s => Secrets.ReadFrom(_defs.Root, s)); }
            catch (DefinitionException e)
            {
                Write("check", ok: false, error: e.Message, data: Data("error", e.Message, 0));
                return "action-failed";
            }
        }
        var sw = Stopwatch.StartNew();
        var attempts = new JsonArray();
        var captured = new JsonObject();
        CheckTry last;
        while (true)
        {
            var trySw = Stopwatch.StartNew();
            var (_, err, output) = await HostCommand.RunAsync(cmd.Run, null, timeout, _defs.Root, env, Wct(ct));
            Wct(ct).ThrowIfCancellationRequested(); // 止めた: 確認の結果にしない(RunStepAsync が stopped にする)
            int? code = output["exitCode"]?.GetValue<int>();
            if (code is null && trySw.Elapsed >= timeout) err = $"did not finish within {cmd.Timeout ?? "30s"}";
            last = CaptureFrom(chk, CheckRule.Classify(chk.Pass, code, (string?)output["stdout"], err), (string?)output["stdout"], null, vars, captured);
            attempts.Add(new JsonObject { ["result"] = last.Result, ["exitCode"] = code, ["ms"] = (int)trySw.ElapsedMilliseconds });
            if (last.Result == "pass" || sw.Elapsed + every > within) break;
            await Task.Delay(every, Wct(ct));
        }
        var data = Data(last.Result, last.Reason, attempts.Count);
        data["exitCode"] = last.ExitCode;
        data["last"] = last.Last;
        data["ms"] = (int)sw.ElapsedMilliseconds;
        data["attempts"] = attempts;
        if (captured.Count > 0) data["captured"] = captured;
        Write("check", ok: last.Result == "pass", error: last.Result == "pass" ? null : last.Reason, data: data);
        return last.Result switch { "pass" => "done", "fail" => "check-failed", _ => "action-failed" };
    }

    /// <summary>1.69A: 合格した確認の値を変数に取り、記録に残す。取れなければ決められない(記録の結果も error)。</summary>
    private static CheckTry CaptureFrom(CheckDef chk, CheckTry last, string? stdout, string? body, Dictionary<string, string> vars, JsonObject captured)
    {
        if (chk.Capture is not { Count: > 0 } || last.Result != "pass") return last;
        var (values, error) = CheckRule.Capture(chk, stdout, body);
        if (error is not null) return last with { Result = "error", Reason = error };
        foreach (var (name, v) in values) { vars[name] = v; captured[name] = v; }
        return last;
    }

    /// <summary>
    /// 1.64A(04 §4.4、[仮案-97]): ネットワーク応答の確認。要求を送り、<see cref="HttpCheckRule"/> で合否に分ける。やり直しと戻り値はコマンドの確認と同じ。
    /// 転送(3xx)は追わない(許した先の外へ行かない)。記録には、方法と URL・状態コード・条件に書いた値だけを残す(本文の全体・ヘッダーの値・送った本文は残さない)。
    /// </summary>
    private async Task<string> RunHttpCheckAsync(HttpCheckDef h, CheckDef chk, Dictionary<string, string> vars, CancellationToken ct)
    {
        var within = Duration.Parse(chk.Within, TimeSpan.Zero);
        var every = Duration.Parse(chk.Every, TimeSpan.FromSeconds(1));
        string Fill(string text, Func<string, string> esc) => VarPattern().Replace(text, m => vars.TryGetValue(m.Groups[1].Value, out var v) ? esc(v) : m.Value);
        var url = Fill(h.Url, Uri.EscapeDataString);
        var contentType = h.Headers?.FirstOrDefault(p => p.Key.Equals("Content-Type", StringComparison.OrdinalIgnoreCase)).Value;
        var headers = new List<(string Name, string Value)>();
        string? body;
        try
        {
            string? Read(string s) => Secrets.ReadFrom(_defs.Root, s);
            foreach (var (name, raw) in h.Headers ?? new()) headers.Add((name, Secrets.Expand(Fill(raw, v => v), Read)));
            body = h.Body is null ? null : Secrets.Expand(Fill(h.Body, v => HttpCheckRule.EscapeForBody(v, contentType)), s => Read(s) is { } v ? HttpCheckRule.EscapeForBody(v, contentType) : null);
        }
        catch (DefinitionException e)
        {
            Write("check", ok: false, error: e.Message, data: new JsonObject { ["name"] = HttpCheckRule.NameOf(h, url), ["result"] = "error", ["reason"] = e.Message, ["tries"] = 0 });
            return "action-failed";
        }
        using var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = Timeout.InfiniteTimeSpan };
        var timeout = Duration.Parse(h.Timeout, TimeSpan.FromSeconds(10));
        var sw = Stopwatch.StartNew();
        var attempts = new JsonArray();
        var captured = new JsonObject();
        CheckTry last;
        int? status;
        while (true)
        {
            var trySw = Stopwatch.StartNew();
            (status, var text, var err) = await SendAsync(client, h, url, headers, body, contentType, timeout, Wct(ct));
            Wct(ct).ThrowIfCancellationRequested();
            last = CaptureFrom(chk, HttpCheckRule.Classify(h, status, text, err), null, text, vars, captured);
            attempts.Add(new JsonObject { ["result"] = last.Result, ["status"] = status, ["ms"] = (int)trySw.ElapsedMilliseconds });
            if (last.Result == "pass" || sw.Elapsed + every > within) break;
            await Task.Delay(every, Wct(ct));
        }
        var data = new JsonObject
        {
            ["name"] = HttpCheckRule.NameOf(h, url), ["result"] = last.Result, ["reason"] = last.Reason, ["tries"] = attempts.Count, ["status"] = status, ["last"] = last.Last,
            ["ms"] = (int)sw.ElapsedMilliseconds, ["attempts"] = attempts,
        };
        if (headers.Count > 0) data["headers"] = new JsonArray(headers.Select(x => (JsonNode?)x.Name).ToArray());
        if (captured.Count > 0) data["captured"] = captured;
        Write("check", ok: last.Result == "pass", error: last.Result == "pass" ? null : last.Reason, data: data);
        return last.Result switch { "pass" => "done", "fail" => "check-failed", _ => "action-failed" };
    }

    /// <summary>要求を 1 回送る。応答があれば状態コード(本文が大きすぎる・途中で切れたら error も)、無ければ error だけ。</summary>
    private static async Task<(int? Status, string? Body, string? Error)> SendAsync(HttpClient client, HttpCheckDef h, string url, List<(string Name, string Value)> headers, string? body, string? contentType, TimeSpan timeout, CancellationToken ct)
    {
        int? status = null;
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        try
        {
            using var req = new HttpRequestMessage(new HttpMethod(HttpCheckRule.MethodOf(h)), url);
            if (body is not null)
            {
                req.Content = new ByteArrayContent(Encoding.UTF8.GetBytes(body));
                req.Content.Headers.TryAddWithoutValidation("Content-Type", contentType ?? "application/json; charset=utf-8");
            }
            foreach (var (name, value) in headers)
                if (!name.Equals("Content-Type", StringComparison.OrdinalIgnoreCase)) req.Headers.Add(name, value); // 改行などの値は FormatException
            using var res = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token);
            status = (int)res.StatusCode;
            await using var stream = await res.Content.ReadAsStreamAsync(cts.Token);
            using var ms = new MemoryStream();
            var buf = new byte[81920];
            for (int n; (n = await stream.ReadAsync(buf, cts.Token)) > 0;)
            {
                ms.Write(buf, 0, n);
                if (ms.Length > HttpCheckRule.MaxBody) return (status, null, $"the response is larger than {HttpCheckRule.MaxBody / 1024 / 1024} MB");
            }
            var enc = StateScope.Core.Logs.LogEncodings.Find(res.Content.Headers.ContentType?.CharSet?.Trim('"')) ?? Encoding.UTF8; // 1.67A: Shift_JIS なども
            ms.Position = 0;
            using var reader = new StreamReader(ms, enc); // BOM があればそれに従う
            return (status, reader.ReadToEnd(), null);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return (status, null, $"no {(status is null ? "response" : "complete response")} within {timeout.TotalSeconds:0.###}s"); }
        catch (OperationCanceledException) { return (null, null, "stopped"); }
        catch (Exception e) when (e is HttpRequestException or IOException or FormatException or InvalidOperationException) { return (status, null, e is FormatException ? "a header value is not valid" : e.Message); }
    }

    /// <summary>1.43A(N-3): 準備がそろってから呼ぶ時刻までの間(エージェントへ fire が届き、待ちに入るまでの余裕)。</summary>
    private static readonly TimeSpan SyncLead = TimeSpan.FromMilliseconds(100);

    /// <summary>
    /// 1.43A(N-3、04 §4.4): sync の parallel。各端末に prepare(要素を探し押せると確かめて保持)を同時に送り、
    /// すべてそろったら、ホストの時刻 T = 今 + <see cref="SyncLead"/> を各エージェントの時計に直して(接続のときに測ったずれ)fire を送る。
    /// 記録の action は fire の応答の後に端末ごとに書く(data.sync、data.lateMs = エージェントが呼び始めた時刻 − T)。失敗したら結果、成功なら null。
    /// </summary>
    private async Task<string?> RunSyncAsync(List<StepDef> par, Dictionary<string, string> vars, CancellationToken ct)
    {
        if (_stopped) return "stopped";
        var actWait = Duration.Parse(_defs.Model.Settings?.ActWait, DefaultActWait);
        var items = new List<(string Term, string Action, string Key, string? Text, JsonObject Args)>();
        foreach (var sub in par)
        {
            var (action, rawKey, raw) = sub.Do!.Ordered()[0]; // 検証で 1 つだけ
            var key = FillVars(rawKey, vars, pick: true);
            var text = raw is null ? null : FillVars(raw, vars, pick: action is "select" or "addSelect");
            string? sent;
            try { sent = text is null ? null : Secrets.Expand(text, name => Secrets.ReadFrom(_defs.Root, name)); }
            catch (DefinitionException e)
            {
                Write("action", term: sub.On, op: action, ok: false, error: e.Message, data: new JsonObject { ["key"] = key, ["text"] = text });
                return "action-failed";
            }
            items.Add((sub.On!, action, key, text, new JsonObject { ["term"] = sub.On, ["action"] = action, ["key"] = key, ["text"] = sent, ["waitMs"] = (int)actWait.TotalMilliseconds, ["dialogWaits"] = DialogWaits(sub.On!).Map }));
        }
        var sw = Stopwatch.StartNew();
        var prep = await Task.WhenAll(items.Select(async it =>
        {
            try { return (Res: await AgentOf(it.Term).RequestAsync(Ops.Prepare, it.Args, TimeSpan.FromSeconds(15) + actWait + DialogWaits(it.Term).Longest, ct), Err: (string?)null); }
            catch (AgentException e) { return (Res: (JsonNode?)null, Err: SyncError(e.Message)); }
        }));
        string? Fail(int i, string error)
        {
            var it = items[i];
            Write("action", term: it.Term, op: it.Action, ok: false, error: error, data: new JsonObject { ["key"] = it.Key, ["text"] = it.Text, ["sync"] = true });
            Evidence(it.Term, "action-failed");
            return AgentOf(it.Term).Connected ? "action-failed" : "agent-lost";
        }
        string? result = null;
        for (int i = 0; i < items.Count; i++)
            if (prep[i].Err is { } err) result ??= Fail(i, err);
        if (result is not null) return result;

        var at = DateTimeOffset.Now + SyncLead;
        var fired = await Task.WhenAll(items.Select(async it =>
        {
            try { return (Res: await AgentOf(it.Term).RequestAsync(Ops.Fire, new JsonObject { ["term"] = it.Term, ["at"] = AgentTime(it.Term, at) }, TimeSpan.FromSeconds(15), ct), Err: (string?)null); }
            catch (AgentException e) { return (Res: (JsonNode?)null, Err: SyncError(e.Message)); }
        }));
        int ms = (int)sw.ElapsedMilliseconds;
        for (int i = 0; i < items.Count; i++)
        {
            var it = items[i];
            if (fired[i].Err is { } err) { result ??= Fail(i, err); continue; }
            var r = fired[i].Res;
            var data = new JsonObject { ["key"] = it.Key, ["text"] = it.Text, ["sync"] = true, ["ms"] = ms };
            if (prep[i].Res?["waitedMs"] is { } waited && waited.GetValue<int>() > 0) data["waitedMs"] = waited.GetValue<int>();
            if (prep[i].Res?["findMs"] is { } f) data["findMs"] = f.GetValue<int>();
            if (prep[i].Res?["reused"]?.GetValue<bool>() == true) data["reused"] = true;
            foreach (var part in (string[])["callMs", "readMs", "lateMs"])
                if (r?[part] is { } v) data[part] = v.GetValue<int>();
            if (r?["pending"]?.GetValue<bool>() == true)
            {
                data["pending"] = true;
                if (r["window"] is { } win) data["window"] = win.GetValue<string>();
            }
            if (r?["method"] is { } method) data["method"] = method.GetValue<string>(); if (r?["viaAncestor"] is { } via) data["viaAncestor"] = via.GetValue<int>();
            Write("action", term: it.Term, op: it.Action, ok: true, data: data);
        }
        return result;
    }

    /// <summary>1.43A: prepare / fire を知らない古いエージェントには、その旨を足す。</summary>
    private static string SyncError(string message) =>
        message.Contains("unknown op", StringComparison.Ordinal) ? message + " (sync needs an agent of 1.43A or later)" : message;

    /// <summary>ホストの時刻を、その端末のエージェントの時計に直す(接続のときに測ったずれ。skew = エージェント − ホスト)。</summary>
    private DateTimeOffset AgentTime(string term, DateTimeOffset hostTime) =>
        _skewMs.TryGetValue(AgentOf(term).Name, out var skew) ? hostTime.AddMilliseconds(skew) : hostTime;

    /// <summary>
    /// 故障の注入(1.8A、ロードマップ C-3): restart は閉じてから、kill は強制終了してから起動し直す。system.yaml の faults で
    /// 許可した端末だけ(定義の検査で確かめ、kill はエージェントも確かめる)。借りた端末には行わない。失敗したら結果("action-failed" など)、成功なら null。
    /// </summary>
    private async Task<string?> InjectFaultAsync(ActionDef f, CancellationToken ct)
    {
        var (kind, term) = f.Restart is not null ? ("restart", f.Restart) : ("kill", f.Kill!);
        if (_o.Attach.Contains(term))
        {
            Write("fault", term: term, op: kind, ok: false, error: "faults are not injected into attached terminals");
            return "action-failed";
        }
        try
        {
            _faultAt = DateTimeOffset.Now;
            Write("fault", term: term, op: kind, ok: true);
            await AgentOf(term).RequestAsync(kind == "kill" ? Ops.Kill : Ops.Close, new JsonObject { ["term"] = term }, TimeSpan.FromSeconds(15), ct);
            var r = await AgentOf(term).RequestAsync(Ops.Launch, LaunchArgs(term), TimeSpan.FromSeconds(90), ct);
            var data = r?.AsObject().DeepClone().AsObject() ?? new JsonObject();
            if (_launchWith?.GetValueOrDefault(term) is { } ov) data["launchWith"] = LaunchOverrides.ForRecord(ov);
            Write("launch", term: term, ok: true, data: data);
            await WaitForAsync(() => Live(term)?.Process == "running" || _defs.System.Terminals[term].Adapter is "log" or "http", TimeSpan.FromSeconds(5), ct);
            return null;
        }
        catch (AgentException e)
        {
            Write("fault", term: term, op: kind, ok: false, error: e.Message);
            return AgentOf(term).Connected ? "action-failed" : "agent-lost";
        }
    }

    /// <summary>1.45A(D-1): 今のシナリオ・ステップで有効なダイアログの扱い。</summary>
    private Dictionary<string, DialogHandleDef> HandlesNow(string term)
    {
        lock (_lock) return DialogHandles.Effective(_defs.Model, _scenarioDef, _stepDef, term);
    }

    /// <summary>1.45A(D-1): 操作の要求に付ける wait の扱い(ダイアログの ID → ミリ秒)と、その最大(ホストの要求の待ちに足す)。</summary>
    private (JsonObject Map, TimeSpan Longest) DialogWaits(string term)
    {
        var map = new JsonObject();
        var longest = TimeSpan.Zero;
        foreach (var (id, h) in HandlesNow(term).Where(p => p.Value.KindOf() == "wait"))
        {
            var w = DialogHandles.WaitOf(h);
            map[id] = (int)w.TotalMilliseconds;
            if (w > longest) longest = w;
        }
        return (map, longest);
    }

    /// <summary>1.45A(D-1): その端末で wait の扱いのダイアログが開いていた区間(今のシナリオ)。</summary>
    private List<(DateTimeOffset From, DateTimeOffset? To)> WaitIntervals(string term)
    {
        var handles = HandlesNow(term);
        lock (_lock)
            return _dialogEpisodes.TryGetValue(term, out var eps)
                ? eps.Where(ep => handles.GetValueOrDefault(ep.Id)?.KindOf() == "wait").Select(ep => (ep.From, ep.To)).ToList()
                : [];
    }

    /// <summary>
    /// 1.45A(D-1): ダイアログが開いた。有効な扱いが do なら、max 回まで答える(記録の action に data.handler)。観測・後片付けの間は答えない。
    /// </summary>
    private void OnDialogOpened(string term, string id)
    {
        if (_o.Observe is not null) return; // 観測は操作しない(do は allow と同じ扱いで判定だけ)
        DialogHandleDef? h;
        int n;
        lock (_lock)
        {
            if (_scenario is null || _teardown) return;
            h = DialogHandles.Effective(_defs.Model, _scenarioDef, _stepDef, term).GetValueOrDefault(id);
            if (h?.Do is null) return;
            n = _dialogCount[(term, id)] = _dialogCount.GetValueOrDefault((term, id)) + 1;
        }
        if (n > DialogHandles.MaxOf(h)) return; // 判定が「回数を超えた」と指摘する
        var task = Task.Run(() => AnswerAsync(term, id, h.Do));
        lock (_lock) _evidenceTasks.Add(task); // 後片付けの前に終わるのを待つ
    }

    private async Task AnswerAsync(string term, string id, ActionDef answer)
    {
        var actWait = Duration.Parse(_defs.Model.Settings?.ActWait, DefaultActWait);
        foreach (var (action, key, raw) in answer.Ordered())
        {
            if (Live(term)?.Dialog != id) return; // もう閉じた(自分で閉じた、人が閉じた)
            var data = new JsonObject { ["key"] = key, ["text"] = raw, ["handler"] = id };
            try
            {
                var sent = raw is null ? null : Secrets.Expand(raw, name => Secrets.ReadFrom(_defs.Root, name));
                var sw = Stopwatch.StartNew();
                var r = await AgentOf(term).RequestAsync(Ops.Act,
                    new JsonObject { ["term"] = term, ["action"] = action, ["key"] = key, ["text"] = sent, ["waitMs"] = (int)actWait.TotalMilliseconds },
                    TimeSpan.FromSeconds(15) + actWait, CancellationToken.None);
                data["ms"] = (int)sw.ElapsedMilliseconds;
                if (r?["pending"]?.GetValue<bool>() == true) data["pending"] = true;
                if (r?["method"] is { } method) data["method"] = method.GetValue<string>(); if (r?["viaAncestor"] is { } via) data["viaAncestor"] = via.GetValue<int>();
                Write("action", term: term, op: action, ok: true, data: data);
            }
            catch (Exception e) when (e is AgentException or DefinitionException)
            {
                Write("action", term: term, op: action, ok: false, error: e.Message, data: data);
                return;
            }
        }
    }

    private TermState? Live(string term)
    {
        lock (_lock) return _live.TryGetValue(term, out var s) ? s.Clone() : null;
    }

    /// <summary>
    /// 到達を待つ(1.35A): 満たした → "reached"、期限 → "timeout"、早めにあきらめた(<see cref="ReachWatch"/>、giveUpAfter)→ "gave-up"、
    /// 不合格の確定で止めた → "stopped"。あきらめたときは、時点と外れた条件を記録(reach.giveup)に残す。判定はその時点までで到達を判定する。
    /// </summary>
    private async Task<string> WaitReachAsync(string term, ReachDef reach, StateDef def, TimeSpan within, CancellationToken ct, DateTimeOffset? changedAfter = null)
    {
        var (giveUp, giveUpText) = ReachWatch.GiveUpAfter(reach, _defs.Model.Settings);
        var from = DateTimeOffset.Now;
        var sw = Stopwatch.StartNew();
        var wct = Wct(ct);
        while (true)
        {
            var changed = _changed.Task;
            TermState? cur;
            DateTimeOffset lastChange;
            lock (_lock)
            {
                cur = _live.TryGetValue(term, out var st) ? st.Clone() : null;
                lastChange = _lastChangeAt.GetValueOrDefault(term, DateTimeOffset.MinValue);
            }
            // 1.45A(D-1): 扱いのあるダイアログは当てはめで見えないもの(判定と同じ DialogHandles.MatchView)
            if (cur is not null) cur = DialogHandles.MatchView(_defs.Model.Terminals.GetValueOrDefault(term), HandlesNow(term), cur);
            var now = DateTimeOffset.Now;
            var quietSince = lastChange > from ? lastChange : from;
            var status = ReachWatch.Evaluate(def, reach.Expect, cur, quietSince, now, giveUp, out var mismatches);
            // 1.36A(Q-1): 故障の注入の後は、注入より後に状態が変わってから満たしたものだけ(判定の Judge と同じ規則)
            if (status == ReachStatus.Reached && (changedAfter is null || lastChange > changedAfter)) return "reached";
            if (status == ReachStatus.GaveUp)
            {
                Write("reach.giveup", term: term, data: new JsonObject
                {
                    ["state"] = reach.State,
                    ["after"] = giveUpText,
                    ["quietMs"] = Math.Round((now - quietSince).TotalMilliseconds),
                    ["mismatches"] = new JsonArray(mismatches.Select(m => (JsonNode?)m.ToJson()).ToArray()),
                });
                return "gave-up";
            }
            if (_stopped) return "stopped";
            if (ct.IsCancellationRequested) return "timeout"; // 実行の取り消し(Ctrl+C): 今までどおり到達しなかった扱いで中断へ
            // 1.45A(D-1): wait の扱いのダイアログが開いていた時間だけ期限を延ばす(判定と同じ規則)
            var left = DialogHandles.ExtendedDeadline(from, within, WaitIntervals(term), now) - now;
            if (left <= TimeSpan.Zero) return "timeout";
            var tick = TimeSpan.FromMilliseconds(100);
            await Task.WhenAny(changed, Task.Delay(left < tick ? left : tick, wct));
        }
    }

    private async Task<bool> WaitForAsync(Func<bool> condition, TimeSpan limit, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        while (true)
        {
            var changed = _changed.Task;
            if (condition()) return true;
            var left = limit - sw.Elapsed;
            if (left <= TimeSpan.Zero) return false;
            await Task.WhenAny(changed, Task.Delay(left < TimeSpan.FromMilliseconds(100) ? left : TimeSpan.FromMilliseconds(100), ct));
        }
    }

    /// <summary>
    /// 起動の要求の引数(1.30A): シナリオの launchWith があれば、system.yaml と重ねて置き換えた args / env を付ける(この起動だけ)。
    /// </summary>
    private JsonObject LaunchArgs(string term)
    {
        var o = new JsonObject { ["term"] = term };
        if (_launchWith?.GetValueOrDefault(term) is { } ov && !_defs.IgnoresLaunchWith(_defs.System.Terminals[term]) && _defs.System.Terminals[term].Launch is { } baseLaunch)
        {
            var (args, env) = LaunchOverrides.Apply(baseLaunch, ov, _defs.ExpandPlaceholders);
            o["args"] = args;
            o["env"] = new JsonObject(env.Select(p => KeyValuePair.Create(p.Key, (JsonNode?)p.Value)));
        }
        return o;
    }

    /// <summary>出力の最後の部分(1.30A: 記録に残す長さの上限)。</summary>
    private static string Tail(string text, int max = 2000) => HostCommand.Tail(text, max);

    /// <summary>
    /// 許可した初期化コマンド(system.yaml の commands)だけを実行する(2.7-5)。
    /// 1.30A(T-3): 終了コード(HTTP なら status)・標準出力・標準エラー(最後の 2,000 文字)を記録の data に返す(黙って失敗したことに気付くため)。
    /// </summary>
    private Task<(bool Ok, string? Error, JsonObject Output)> RunCommandAsync(string name, CancellationToken ct)
    {
        var c = _defs.System.Commands[name];
        string? run = c.Run, httpLine = c.Http;
        if (c.Attached is { } alt && _o.Attach.Contains(alt.Terminal)) (run, httpLine) = (alt.Run, alt.Http); // 借りた端末が動いたままでもできる初期化
        return HostCommand.RunAsync(run, httpLine, Duration.Parse(c.Timeout, TimeSpan.FromSeconds(30)), _defs.Root, null, ct);
    }

    // ---------------------------------------------------------------- 証拠

    /// <summary>禁止状態と、落ち着いた未定義の状態の証拠を取る(2.3-3)。端末と理由ごとに1回、シナリオごとに最大 6 件。</summary>
    private void WatchForEvidence(string term, TermState s)
    {
        if (_scenario is null || !_defs.Model.Terminals.TryGetValue(term, out var tm)) return;
        var nowState = Evaluator.MatchState(tm, s);
        lock (_lock) { if (nowState is not null) _lastState[term] = nowState; else nowState = _lastState.GetValueOrDefault(term); }
        foreach (var hit in Evaluator.Forbidden(tm, s, nowState)) Evidence(term, $"forbidden-{hit}");
        bool undefined = tm.States.Count > 0 && Evaluator.MatchState(tm, s) is null && !Evaluator.IsInactive(s) && s.Values.Count > 0;
        var settle = Duration.Parse(_defs.Model.Settings?.UndefinedSettle, Judge.DefaultSettle);
        lock (_lock)
        {
            if (!undefined) { _undefinedSince.Remove(term); return; }
            if (!_undefinedSince.TryGetValue(term, out var since)) { _undefinedSince[term] = DateTimeOffset.Now; since = DateTimeOffset.Now; }
            var key = $"undefined-{s.Screen}-{s.Dialog}";
            var delay = settle - (DateTimeOffset.Now - since);
            var t = Task.Run(async () =>
            {
                if (delay > TimeSpan.Zero) await Task.Delay(delay);
                bool still;
                lock (_lock) still = _undefinedSince.TryGetValue(term, out var since2) && since2 == since;
                if (still) Evidence(term, key);
            });
            _evidenceTasks.Add(t);
        }
    }

    private void Evidence(string term, string reason)
    {
        if (_scenario is null) return;
        var adapter = _defs.System.Terminals.GetValueOrDefault(term)?.Adapter;
        if (adapter is not ("uia" or "web" or "atspi" or "android")) return;   // 1.56A: atspi(Linux、X11)も画像と要素ツリー、1.62A: android も
        string scenario = _scenario;
        int? step = _step;
        lock (_lock)
        {
            if (!_evidenceTaken.Add($"{term}|{reason}") || _evidenceCount >= 6) return;
            _evidenceCount++;
            var n = _evidenceCount;
            _evidenceTasks.Add(Task.Run(async () =>
            {
                var dir = Path.Combine(RunDir, "evidence");
                Directory.CreateDirectory(dir);
                string stem = $"{scenario}-{n:D2}-{term}-{Safe(reason)}";
                var files = new JsonArray();
                try
                {
                    var shot = await AgentOf(term).RequestAsync(Ops.Screenshot, new JsonObject { ["term"] = term }, TimeSpan.FromSeconds(10));
                    int i = 0;
                    foreach (var img in shot?["images"]?.AsArray() ?? [])
                    {
                        var file = $"{stem}-{i++}.png";
                        await File.WriteAllBytesAsync(Path.Combine(dir, file), Convert.FromBase64String(img!["png"]!.GetValue<string>()));
                        files.Add("evidence/" + file);
                    }
                    var sw = Stopwatch.StartNew();
                    var tree = await AgentOf(term).RequestAsync(Ops.Tree, new JsonObject { ["term"] = term }, TimeSpan.FromSeconds(20));
                    var treeFile = $"{stem}-tree.json";
                    await File.WriteAllTextAsync(Path.Combine(dir, treeFile), tree?.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }) ?? "{}");
                    files.Add("evidence/" + treeFile);
                    Write("evidence", term: term, scenario: scenario, step: step, data: new JsonObject { ["reason"] = reason, ["files"] = files, ["treeMs"] = sw.ElapsedMilliseconds });
                }
                catch (Exception e) when (e is AgentException or IOException or FormatException)
                {
                    Write("evidence", term: term, scenario: scenario, step: step, ok: false, error: e.Message, data: new JsonObject { ["reason"] = reason });
                }
            }));
        }
    }

    private static string Safe(string s) => Regex.Replace(s, @"[^A-Za-z0-9_.-]+", "_").Trim('_');

    // ---------------------------------------------------------------- 記録

    private RunEvent Write(string ev, string? term = null, StateSymbol? symbol = null, string? op = null, bool? ok = null, string? error = null,
        string? level = null, string? message = null, JsonObject? data = null, string? scenario = null, int? step = null)
    {
        var e = new RunEvent
        {
            Ev = ev,
            Rt = DateTimeOffset.Now,
            Scenario = scenario ?? _scenario,
            Step = step ?? (ev is "scenario.start" or "scenario.end" ? null : _step),
            Terminal = term,
            Symbol = symbol,
            Op = op,
            Ok = ok,
            Error = error,
            Level = level,
            Message = message,
            Data = data,
        };
        _rec?.Write(e);
        try { EventWritten?.Invoke(e); } catch { } // 画面側の失敗で実行を止めない
        return e;
    }

    /// <summary>記録に書いた出来事(進捗の表示用。受け取る側は別のスレッドから呼ばれる前提で扱う)。</summary>
    public event Action<RunEvent>? EventWritten;

    private void CopyDefinitions(string to)
    {
        foreach (var sub in new[] { "", "screens", "model", "scenarios" })
        {
            var from = Path.Combine(_defs.Root, sub);
            if (!Directory.Exists(from)) continue;
            Directory.CreateDirectory(Path.Combine(to, sub));
            foreach (var f in Directory.EnumerateFiles(from, "*.y*ml"))
                File.Copy(f, Path.Combine(to, sub, Path.GetFileName(f)), overwrite: true);
        }
        // 1.69A: 写しは、流したときの形にする(--system のファイルを system.yaml に。写しだけで読み直せるように)
        if (_defs.SystemFile is { } sf) File.Copy(Path.Combine(_defs.Root, sf), Path.Combine(to, "system.yaml"), overwrite: true);
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var a in _agents.Values) await a.DisposeAsync();
        _rec?.Dispose();
    }
}

/// <summary>判定結果のファイル。</summary>
public static class Artifacts
{
    public static readonly JsonSerializerOptions Pretty = new(RecordJson.Options) { WriteIndented = true };

    public static void WriteJudgement(string runDir, RunJudgement j, string file = "verdicts.json") =>
        File.WriteAllText(Path.Combine(runDir, file), JsonSerializer.Serialize(j, Pretty));

    public static RunJudgement? ReadJudgement(string runDir, string file = "verdicts.json")
    {
        var path = Path.Combine(runDir, file);
        return File.Exists(path) ? JsonSerializer.Deserialize<RunJudgement>(File.ReadAllText(path), Pretty) : null;
    }
}
