using System.Diagnostics;
using System.Text.Json.Nodes;
using StateScope.Core.Accessibility;
using StateScope.Core.Definitions;
using StateScope.Core.Judging;
using StateScope.Core.Protocol;

namespace StateScope.Core.Android;

/// <summary>adb の 1 端末(serial を決めたもの)。エージェントはプロセスとして adb を呼ぶ。テストは偽物。</summary>
public interface IAdb
{
    Task<AdbResult> RunAsync(IReadOnlyList<string> args, TimeSpan timeout);
}

public sealed record AdbResult(int ExitCode, string Stdout, string Stderr);

/// <summary>橋渡しへの接続(エージェントの BridgeClient。テストは偽物)。どの呼び出しも時限で TimeoutException。</summary>
public interface IBridge
{
    Task<BridgeSnapshot> WindowsAsync(TimeSpan timeout);
    Task<Dictionary<string, List<BridgeNode>>> FindAsync(IReadOnlyList<BridgeFindSpec> specs, TimeSpan timeout);
    Task<BridgeSnapshot> TreeAsync(TimeSpan timeout);
    Task<BridgeActResult> ActAsync(string nodeRef, string action, string? text, int maxUp, TimeSpan timeout);
    Task<bool> BackAsync(TimeSpan timeout);
}

public sealed record AndroidObservation(string? Screen, string? Dialog, Dictionary<string, JsonNode?> Values);

public sealed record AndroidActOutcome(int WaitedMs, int FindMs, int CallMs, int? ViaAncestor);

/// <summary>
/// 1.62A(adapter: android、spec 03 §3.1.6): android の端末 1 つの読み取り・操作の流れ。OS に依らず、adb と橋渡しは差し替えられる
/// (エージェントの AndroidAdapter が本物をつなぐ。単体テストは偽物)。判断は <see cref="AndroidAx"/> / <see cref="AndroidWindows"/> /
/// <see cref="AndroidDeath"/> / <see cref="AndroidReadPlan"/>。合成の入力(座標のタップ)は使わない。
/// </summary>
public sealed class AndroidSession
{
    public static readonly TimeSpan ReadTimeout = TimeSpan.FromSeconds(5);   // 検討 §9.1: ブロック中のアプリの最初の読みが 5 秒止まった(S-17)
    public const int MaxAncestors = 3;                                        // 検討 Q-8

    private readonly AndroidDef _def;
    private readonly ScreensDef _screens;
    private readonly IAdb _adb;
    private readonly Func<IBridge> _bridge;
    private readonly Func<TimeSpan> _now;
    private readonly Action<string> _log;
    private readonly Dictionary<string, List<string>> _attrsByElement = new(StringComparer.Ordinal);
    private readonly AndroidReadPlan _plan = new();
    private readonly Dictionary<string, JsonNode?> _elementValues = new(StringComparer.Ordinal);
    private string? _lastScreen;
    private TimeSpan? _lastPidCheck;
    private bool _closedByUs;

    public int? Pid { get; private set; }
    public string State { get; private set; } = "notStarted";

    public AndroidSession(AndroidDef def, ScreensDef screens, IEnumerable<string> watch, IAdb adb, Func<IBridge> bridge,
        Func<TimeSpan>? now = null, Action<string>? log = null)
    {
        _def = def; _screens = screens; _adb = adb; _bridge = bridge;
        var sw = Stopwatch.StartNew();
        _now = now ?? (() => sw.Elapsed);
        _log = log ?? (_ => { });
        foreach (var key in watch.Where(k => k.Contains('.')))
        {
            int i = key.LastIndexOf('.');
            string el = key[..i];
            if (el is "process" or "window" or "ui") continue;
            if (!_attrsByElement.TryGetValue(el, out var list)) _attrsByElement[el] = list = [];
            list.Add(key[(i + 1)..]);
        }
    }

    private Task<AdbResult> Shell(params string[] args) => _adb.RunAsync(["shell", .. args], TimeSpan.FromSeconds(30));

    // ---------------------------------------------------------------- 起動・終了

    /// <summary>起動する Activity(書いていなければパッケージの既定の起動 Activity を adb で問う)。</summary>
    public async Task<string> ComponentAsync()
    {
        if (_def.Activity is { } a) return a.Contains('/') ? a : $"{_def.Package}/{a}";
        var r = await Shell("cmd", "package", "resolve-activity", "--brief", _def.Package);
        var last = r.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault();
        if (r.ExitCode != 0 || last is null || !last.Contains('/'))
            throw new InvalidOperationException($"target app is not installed or has no launcher activity: {_def.Package}");
        return last;
    }

    public async Task<JsonObject> LaunchAsync()
    {
        try { return await StartAsync(); }
        catch (Exception)
        {
            // 起動に失敗したら状態を戻し、途中まで起きたアプリを残さない(次の起動・判定が古い窓を見ないように)
            if (State == "starting") { State = "notStarted"; Pid = null; try { await Shell("am", "force-stop", _def.Package); } catch (Exception) { } }
            throw;
        }
    }

    private async Task<JsonObject> StartAsync()
    {
        var t0 = _now();
        string component = await ComponentAsync();
        await Shell("am", "force-stop", _def.Package);   // 前の起動を止めてから(uia と同じ)
        _closedByUs = false; Pid = null; State = "starting"; _plan.Reset(); _elementValues.Clear(); _lastScreen = null; _launchedActivity = null; _activityFallbackLogged = false;
        _pairActivity = null; _pairWindow = null; _transitionSince = null;
        // 橋渡しを先につなぐ(1.63B): 起動の窓の出来事を橋渡しが聞き逃すと、前面の Activity が空のまま残る(1.63A の手元確認)
        try { await _bridge().WindowsAsync(ReadTimeout); }
        catch (TimeoutException) { _log($"android: {_def.Package}: the bridge did not answer before launch (the wait below retries)"); }
        var start = await Shell("am", "start", "-W", "-n", component);
        if (start.ExitCode != 0 || start.Stdout.Contains("Error", StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"am start failed for {component}: {FirstLine(start.Stdout + start.Stderr)}");
        }
        _launchedActivity = AndroidAx.LaunchedActivity(start.Stdout);
        var limit = Duration.Parse(_def.Ready, TimeSpan.FromSeconds(30));
        string? title = null;
        while (_now() - t0 < limit)
        {
            Pid ??= await PidAsync();
            if (Pid is not null)
            {
                try
                {
                    var view = AndroidWindows.Classify(await _bridge().WindowsAsync(ReadTimeout), _def.Package, _screens.Main, _screens.Dialogs);
                    if (view.Main is { } m) { title = m.Title; break; }
                }
                catch (TimeoutException) { }
            }
            await Task.Delay(100);
        }
        if (Pid is null || title is null && !await HasMainAsync())
        {
            throw new TimeoutException($"no window of {_def.Package} within {limit.TotalSeconds}s" + (Pid is null ? " (the process did not start)" : ""));
        }
        State = "running";
        return new JsonObject { ["pid"] = Pid, ["startupMs"] = (long)(_now() - t0).TotalMilliseconds, ["title"] = title, ["component"] = component, ["device"] = await DeviceAsync() };
    }

    /// <summary>1.69A: 端末の OS の版(実行の環境としてレポートに出し、前の実行と比べる)。読めなくても起動は失敗にしない(null)。</summary>
    private async Task<string?> DeviceAsync()
    {
        try
        {
            var r = await Shell("getprop", "ro.build.version.release");
            var sdk = await Shell("getprop", "ro.build.version.sdk");
            return r.ExitCode == 0 && r.Stdout.Trim() is { Length: > 0 } v ? $"Android {v} (API {sdk.Stdout.Trim()})" : null;
        }
        catch (Exception e) when (e is TimeoutException or InvalidOperationException) { return null; }
    }

    private async Task<bool> HasMainAsync()
    {
        try { return AndroidWindows.Classify(await _bridge().WindowsAsync(ReadTimeout), _def.Package, _screens.Main, _screens.Dialogs).Main is not null; }
        catch (TimeoutException) { return false; }
    }

    public async Task CloseAsync()
    {
        if (Pid is null && State != "running") return;
        _closedByUs = true;
        await Shell("am", "force-stop", _def.Package);
        Pid = null; State = "closed";
    }

    /// <summary>故障の注入(kill): 強制停止して crashed にする(閉じた印を付けない)。</summary>
    public async Task KillAsync()
    {
        await Shell("am", "force-stop", _def.Package);
        Pid = null; State = "crashed";
        _log($"android: {_def.Package} killed (fault injection)");
    }

    private async Task<int?> PidAsync()
    {
        var r = await Shell("pidof", _def.Package);
        var first = r.Stdout.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault();
        return int.TryParse(first, out var p) ? p : null;
    }

    /// <summary>1 秒ごとにプロセスが生きているか確かめ、消えていればイベントのログで死に方を決める(検討 §9.4)。</summary>
    public async Task CheckProcessAsync()
    {
        if (State != "running" || Pid is not int pid) return;
        var now = _now();
        if (_lastPidCheck is { } last && now - last < TimeSpan.FromSeconds(1)) return;
        _lastPidCheck = now;
        if (await PidAsync() == pid) return;
        var log = await _adb.RunAsync(["logcat", "-b", "events", "-d", "-t", "500"], TimeSpan.FromSeconds(10));
        var (state, reason) = AndroidDeath.Classify(log.Stdout.Split('\n'), pid, _closedByUs);
        State = state ?? "exited";
        _log($"android: process {pid} ended: {State} ({reason ?? "no event record"})");
        Pid = null;
    }

    // ---------------------------------------------------------------- 読み取り

    public AndroidObservation Observe()
    {
        CheckProcessAsync().GetAwaiter().GetResult();
        var values = new Dictionary<string, JsonNode?>(StringComparer.Ordinal) { ["process.state"] = State };
        if (State != "running") return new AndroidObservation(null, null, values);
        BridgeSnapshot snap;
        try { snap = _bridge().WindowsAsync(ReadTimeout).GetAwaiter().GetResult(); }
        catch (Exception e) when (e is TimeoutException or IOException or InvalidOperationException)
        {
            return Blocked(values, e is TimeoutException ? "read timed out" : e.Message);
        }
        var view = AndroidWindows.Classify(snap, _def.Package, _screens.Main, _screens.Dialogs);
        string? dialog = view.Dialogs.Count > 0 ? view.Dialogs[0].Id : null;
        // 主スレッドが止まったアプリ(ANR の前の約 5 秒、A-1 の測定): 要素は読まず、最後の値のまま ui.blocked
        if (view.Main is { Blocked: true }) return Blocked(values, "the app does not answer", dialog);
        var now = _now();
        // 画面の移り変わりの途中(主ウィンドウは替わったが、前面の Activity はまだ前のまま): 最後の画面と値を保つ(1.63E)
        if (InTransition(view, ActivityOf(snap), now))
        {
            foreach (var (k, v) in _elementValues) values[k] = v?.DeepClone();
            values["ui.blocked"] = null;
            return new AndroidObservation(_lastScreen, dialog, values);
        }
        if (_attrsByElement.Count > 0 && _plan.ShouldRead(snap, now))
        {
            try
            {
                var specs = _attrsByElement.Select(p => AndroidAx.Spec(p.Key, _screens.Elements.GetValueOrDefault(p.Key), p.Value)).ToList();
                var hits = _bridge().FindAsync(specs, ReadTimeout).GetAwaiter().GetResult();
                ReadElements(view, hits);
                _plan.Read(snap, now, ok: true);
                LogFollowUp(hits, specs.Count, now);
            }
            catch (Exception e) when (e is TimeoutException or IOException or InvalidOperationException)
            {
                _plan.Read(snap, now, ok: false);
                return Blocked(values, e is TimeoutException ? "read timed out" : e.Message, dialog);
            }
        }
        foreach (var (k, v) in _elementValues) values[k] = v?.DeepClone();
        // 下の画面がダイアログに隠れている間(主ウィンドウが一覧から消える、S-17)は、画面を最後の値のまま保つ
        string? screen = view.Main is null && view.Dialogs.Count > 0 ? _lastScreen
            : ScreenResolver.Resolve(_screens.Screens, view.Main?.Title, null,
                k => values.TryGetValue(k + ".exists", out var e) && e?.GetValue<bool>() == true, ActivityOf(snap));
        _lastScreen = screen;
        values["ui.blocked"] = null;
        return new AndroidObservation(screen, dialog, values);
    }

    private string? _pairActivity;
    private int? _pairWindow;
    private TimeSpan? _transitionSince;

    /// <summary>
    /// 主ウィンドウが替わったのに、前面の Activity がまだ前のままか [仮案-96](1.63E)。
    /// 1.63D の再確認: 2 つ目の画面へ移るとき、前の画面の窓が一覧から消えてから(押して約 140〜257 ms)、新しい Activity の窓の
    /// 出来事が届くまで(約 550〜900 ms)、画面は前の Activity のまま要素が無い = 未定義が 0.5〜0.6 秒出た(80 回中 4 回)。
    /// その間は最後の画面と値を保つ。Activity が替われば終わり、<see cref="AndroidReadPlan.FollowUp"/>(1 秒)を過ぎたら
    /// 今の窓を受け入れる(同じ Activity が窓を作り直した場合)。始めと受け入れはエージェントのログに 1 行ずつ。
    /// </summary>
    private bool InTransition(AndroidView view, string? activity, TimeSpan now)
    {
        if (view.Main is not { } main || activity is null) { _transitionSince = null; return false; }
        if (_pairActivity != activity || _pairWindow is null)
        {
            _pairActivity = activity; _pairWindow = main.Id; _transitionSince = null;
            return false;
        }
        if (_pairWindow == main.Id) { _transitionSince = null; return false; }
        if (_transitionSince is null)
        {
            _transitionSince = now;
            _log($"android: {_def.Package}: the main window changed before the activity ({activity}); holding the last screen up to {(int)AndroidReadPlan.FollowUp.TotalMilliseconds}ms");
        }
        if (now - _transitionSince < AndroidReadPlan.FollowUp) return true;
        _log($"android: {_def.Package}: the activity kept its new main window for {(int)AndroidReadPlan.FollowUp.TotalMilliseconds}ms; reading it as the same screen");
        _pairWindow = main.Id; _transitionSince = null;
        return false;
    }

    private int _lastFollowUpFound = -1;

    /// <summary>
    /// 画面が移った直後の読み(<see cref="AndroidReadPlan.FollowUp"/> の間)で、見つかった要素の数が変わったら 1 行(数だけ。1.63C:
    /// 移り変わりの途中で要素が読めない時間を、手元の再確認で測るため)。
    /// </summary>
    private void LogFollowUp(Dictionary<string, List<BridgeNode>> hits, int total, TimeSpan now)
    {
        if (!_plan.InFollowUp(now) || _plan.ChangedAt is not { } at) { _lastFollowUpFound = -1; return; }
        int found = hits.Count(p => p.Value.Count > 0);
        if (found == _lastFollowUpFound) return;
        _lastFollowUpFound = found;
        _log($"android: {_def.Package}: after a window change +{(long)(now - at).TotalMilliseconds}ms: {found}/{total} elements found");
    }

    private string? _launchedActivity;
    private bool _activityFallbackLogged;

    /// <summary>
    /// 前面の Activity。橋渡しがまだ知らない(起動直後で窓の出来事が無い)間は、am start -W の答えの Activity を使い、1 行記録する(黙って替えない)。
    /// </summary>
    private string? ActivityOf(BridgeSnapshot snap)
    {
        if (snap.Activity is not null || _launchedActivity is null) return snap.Activity;
        if (!_activityFallbackLogged) { _log($"android: {_def.Package}: activity not reported by the bridge yet; using the launched one ({_launchedActivity})"); _activityFallbackLogged = true; }
        return _launchedActivity;
    }

    private AndroidObservation Blocked(Dictionary<string, JsonNode?> values, string why, string? dialog = null)
    {
        _log($"android: {_def.Package}: not readable ({why})");
        foreach (var (k, v) in _elementValues) values[k] = v?.DeepClone();
        values["ui.blocked"] = true;
        return new AndroidObservation(_lastScreen, dialog, values);
    }

    /// <summary>候補を窓で分けて、in のダイアログ → 主ウィンドウ → 開いているダイアログ・ポップアップ の順に当てる。</summary>
    private List<AxNode> Pick(string key, ElementDef? def, AndroidView view, List<BridgeNode> cands, out bool inDialog)
    {
        inDialog = false;
        if (def?.In is { } dlgId)
        {
            inDialog = true;
            var w = view.Dialogs.FirstOrDefault(d => d.Id == dlgId).Window;
            return w is null ? [] : AndroidAx.Match(cands.Where(c => c.Window == w.Id), key, def);
        }
        if (view.Main is { } m)
        {
            var hit = AndroidAx.Match(cands.Where(c => c.Window == m.Id), key, def);
            if (hit.Count > 0) return hit;
        }
        var others = view.Dialogs.Select(d => d.Window.Id).Concat(view.Popups.Select(p => p.Id)).ToHashSet();
        var inOthers = AndroidAx.Match(cands.Where(c => others.Contains(c.Window)), key, def);
        inDialog = inOthers.Count > 0;
        return inOthers;
    }

    private void ReadElements(AndroidView view, Dictionary<string, List<BridgeNode>> hits)
    {
        foreach (var (name, attrs) in _attrsByElement)
        {
            var def = _screens.Elements.GetValueOrDefault(name);
            var found = Pick(name, def, view, hits.GetValueOrDefault(name) ?? [], out _);
            // 主ウィンドウが隠れている間に見つからない要素は、無くなったのではなく読めないだけ: 最後の値のまま
            if (found.Count == 0 && view.Main is null && view.Dialogs.Count > 0 && def?.In is null) continue;
            // 一覧の count は collectionInfo の行数(木に出るのは見えている行だけ、A-1 の測定)。items は見えている行だけ
            int? rows = found.FirstOrDefault() is { } first ? (hits.GetValueOrDefault(name) ?? []).FirstOrDefault(c => c.Ref == first.Ref)?.Rows : null;
            foreach (var attr in attrs)
            {
                _elementValues[$"{name}.{attr}"] = def?.All == true && attr is "items" or "count" or "exists"
                    ? attr switch { "count" => found.Count, "exists" => found.Count > 0, _ => new JsonArray(found.Select(h => (JsonNode?)h.Name).ToArray()) }
                    : attr == "count" && rows is { } r ? r : Ax.Read(found.FirstOrDefault(), attr);
            }
        }
    }

    // ---------------------------------------------------------------- 操作

    public async Task<AndroidActOutcome> ActAsync(string action, string key, string? text, TimeSpan wait, IReadOnlyDictionary<string, TimeSpan>? dialogWaits = null)
    {
        var sw = Stopwatch.StartNew();
        switch (action)
        {
            case "back":
            {
                bool ok = await _bridge().BackAsync(ReadTimeout);
                if (!ok) throw new InvalidOperationException("back: the global action was refused");
                return new AndroidActOutcome(0, 0, (int)sw.ElapsedMilliseconds, null);
            }
            case "goto":
            {
                if (string.IsNullOrEmpty(text)) throw new InvalidOperationException("goto: write an activity (.Name) or a URI");
                var r = text.Contains("://", StringComparison.Ordinal)
                    ? await Shell("am", "start", "-W", "-a", "android.intent.action.VIEW", "-d", text, _def.Package)
                    : await Shell("am", "start", "-W", "-n", text.Contains('/') ? text : $"{_def.Package}/{text}");
                if (r.ExitCode != 0 || r.Stdout.Contains("Error", StringComparison.Ordinal))
                    throw new InvalidOperationException($"goto {text}: {FirstLine(r.Stdout + r.Stderr)}");
                return new AndroidActOutcome(0, 0, (int)sw.ElapsedMilliseconds, null);
            }
            case "click" or "type" or "select":
                break;
            default:
                throw new InvalidOperationException($"action '{action}' is not supported on android terminals (click, type, select, back, goto)");
        }
        var def = _screens.Elements.GetValueOrDefault(key);
        var (target, findMs) = await WaitForAsync(action, key, def, sw, wait, dialogWaits);
        var call = Stopwatch.StartNew();
        int? via = null;
        switch (action)
        {
            case "click":
                via = Check(await _bridge().ActAsync(target.Ref, "click", null, def?.Exact == true ? 0 : MaxAncestors, ReadTimeout), action, key);
                break;
            case "type":
                Check(await _bridge().ActAsync(target.Ref, "set_text", text ?? "", 0, ReadTimeout), action, key);
                break;
            case "select":
                via = await SelectAsync(target, key, text ?? "", sw, wait);
                break;
        }
        return new AndroidActOutcome(findMs, findMs, (int)call.ElapsedMilliseconds, via);
    }

    private static int? Check(BridgeActResult r, string action, string key)
    {
        if (r.Error is { } e) throw new InvalidOperationException($"{action} {key}: {e}");
        if (!r.Performed)
            throw new InvalidOperationException(action == "type" ? $"type {key}: the element does not accept text" : $"{action} {key}: element does not accept click");
        return r.ViaAncestor;
    }

    /// <summary>
    /// 要素が見つかり押せるまで待つ。主ウィンドウがダイアログに隠れている間は、主ウィンドウの要素は「ダイアログが開いている」で待つ
    /// (下の窓は一覧に無いので押しようがない。検討 §9.2)。dialogWaits のダイアログが開いている間は期限を延ばす(uia・atspi と同じ)。
    /// </summary>
    private async Task<(AxNode Target, int FindMs)> WaitForAsync(string action, string key, ElementDef? def, Stopwatch sw, TimeSpan wait,
        IReadOnlyDictionary<string, TimeSpan>? dialogWaits)
    {
        var deadline = wait;
        string why;
        var spec = AndroidAx.Spec(key, def, []);
        while (true)
        {
            try
            {
                var view = AndroidWindows.Classify(await _bridge().WindowsAsync(ReadTimeout), _def.Package, _screens.Main, _screens.Dialogs);
                if (dialogWaits is not null)
                    foreach (var (id, _) in view.Dialogs)
                        if (dialogWaits.TryGetValue(id, out var extra) && sw.Elapsed + extra > deadline) deadline = sw.Elapsed + extra;
                var hits = await _bridge().FindAsync([spec], ReadTimeout);
                var found = Pick(key, def, view, hits.GetValueOrDefault(key) ?? [], out _);
                var t = found.FirstOrDefault();
                if (t is null)
                    why = view.Main is null && view.Dialogs.Count > 0 ? $"dialog '{view.Dialogs[0].Id}' is open" : $"element {key} not found";
                else if (!t.Sensitive) why = $"element {key} is not enabled";
                else return (t, (int)sw.ElapsedMilliseconds);
            }
            catch (TimeoutException) { why = "the target did not answer (read timed out)"; }
            if (sw.Elapsed >= deadline) throw new InvalidOperationException($"{action} {key}: {why} (waited {sw.Elapsed.TotalSeconds:0.0}s)");
            await Task.Delay(100);
        }
    }

    /// <summary>Spinner: 押して一覧(ポップアップの窓)を開き、名前の項目を押す。一覧の中の要素は文字で探す。</summary>
    private async Task<int?> SelectAsync(AxNode spinner, string key, string item, Stopwatch sw, TimeSpan wait)
    {
        Check(await _bridge().ActAsync(spinner.Ref, "click", null, 0, ReadTimeout), "select", key);
        var itemSpec = new BridgeFindSpec("item", null, item, false);
        while (true)
        {
            var hits = await _bridge().FindAsync([itemSpec], ReadTimeout);
            var hit = AndroidAx.Match(hits.GetValueOrDefault("item") ?? [], "item", new ElementDef { Name = item }).FirstOrDefault();
            if (hit is not null) return Check(await _bridge().ActAsync(hit.Ref, "click", null, MaxAncestors, ReadTimeout), "select", key);
            if (sw.Elapsed >= wait) throw new InvalidOperationException($"select {key}: no item '{item}'");
            await Task.Delay(100);
        }
    }

    // ---------------------------------------------------------------- 点検・証拠

    public async Task<InspectResult> InspectAsync(InspectRequest request)
    {
        if (State != "running") return new InspectResult { Process = State };
        var view = AndroidWindows.Classify(await _bridge().WindowsAsync(ReadTimeout), _def.Package, _screens.Main, _screens.Dialogs);
        var specs = request.Elements.Select(p => AndroidAx.Spec(p.Key, p.Value, ["items"])).ToList();
        var hits = await _bridge().FindAsync(specs, ReadTimeout);
        var matches = new Dictionary<string, ElementMatch>(StringComparer.Ordinal);
        var values = new Dictionary<string, JsonNode?>(StringComparer.Ordinal);
        foreach (var (name, def) in request.Elements)
            matches[name] = new ElementMatch { Count = Pick(name, def, view, hits.GetValueOrDefault(name) ?? [], out _).Count };
        foreach (var key in request.Keys.Where(k => k.Contains('.')))
        {
            int i = key.LastIndexOf('.');
            string el = key[..i];
            var def = request.Elements.GetValueOrDefault(el);
            values[key] = Ax.Read(Pick(el, def, view, hits.GetValueOrDefault(el) ?? [], out _).FirstOrDefault(), key[(i + 1)..]);
        }
        return new InspectResult { Process = State, Title = view.Main?.Title, Dialog = view.Dialogs.Count > 0 ? view.Dialogs[0].Id : null, Values = values, Matches = matches };
    }

    /// <summary>要素ツリーの証拠(窓ごと)。名前は呼び手がマスクする。パスワード欄の文字は入れない。</summary>
    public async Task<JsonNode> TreeAsync(Func<string, string?> mask)
    {
        var snap = await _bridge().TreeAsync(ReadTimeout);
        JsonObject Node(BridgeNode n) => new()
        {
            ["cls"] = n.Cls,
            ["id"] = n.ResId,
            ["name"] = n.Has(BridgeNode.Password) ? null : mask(n.Text ?? n.Desc ?? ""),
            ["visible"] = n.Has(BridgeNode.VisibleToUser),
            ["enabled"] = n.Has(BridgeNode.Enabled),
            ["children"] = new JsonArray(n.Children.Select(c => (JsonNode?)Node(c)).ToArray()),
        };
        return new JsonObject
        {
            ["windows"] = new JsonArray(snap.Windows.Select(w => (JsonNode?)new JsonObject
            {
                ["type"] = w.Type, ["package"] = w.Package, ["title"] = w.Title is null ? null : mask(w.Title),
                ["root"] = w.Root is null ? null : Node(w.Root),
            }).ToArray()),
        };
    }

    private static string FirstLine(string s) => s.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() ?? "";
}

/// <summary>
/// 橋渡しの導入の決め方(検討 §3.3)。installed = エミュレータに入っているか、protocol = つないで返った版(つなげなければ null)。
/// </summary>
public static class AndroidBridgeSetup
{
    public const int Protocol = 1;
    public const string Package = "dev.statescope.bridge";

    public enum Step { Ready, Install, Reinstall }

    public static Step Decide(string mode, bool installed, int? protocol, bool apkExists, string apkPath)
    {
        if (installed && protocol == Protocol) return Step.Ready;
        if (mode == "off")
            throw new InvalidOperationException(installed
                ? $"bridge version mismatch (protocol {protocol?.ToString() ?? "?"}, this agent needs {Protocol}; android.bridge: off)"
                : "bridge not installed (android.bridge: off; install tools/android/statescope-bridge.apk or set bridge: auto)");
        if (!apkExists) throw new InvalidOperationException($"bridge APK not found: {apkPath} (build it with android/bridge/build.py)");
        return installed ? Step.Reinstall : Step.Install;
    }
}
