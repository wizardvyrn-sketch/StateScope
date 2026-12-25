using System.Collections.Concurrent;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using Interop.UIAutomationClient;
using StateScope.Core.Definitions;
using StateScope.Core.Judging;
using StateScope.Core.Protocol;

namespace StateScope.Agent;

/// <summary>
/// Windows UI Automation のアダプタ(WPF / WinForms)。UIA3 の COM を直接呼ぶ([仮案-06])。
/// S-1 の結果に従い、参照要素は一度見つけて保持し、値は GetCurrentPropertyValue で読む([仮案-04])。
/// 探し直すのは、ウィンドウのタイトル(画面)が変わったときと、見つかっていない要素があるとき(0.3 秒に1回まで)だけ([仮案-05])。
/// 一瞬だけ出るダイアログは、ウィンドウが開いたイベントで捕まえる(S-2 の代わりに実装で確かめる、[仮案-07])。
/// </summary>
sealed class UiaAdapter : IAdapter
{
    private const int PidProp = 30002, NameProp = 30005, AutomationIdProp = 30011, ControlTypeProp = 30003, ClassNameProp = 30012,
        EnabledProp = 30010, OffscreenProp = 30022, PasswordProp = 30019, ValueProp = 30045, ValueAvailableProp = 30043,
        ToggleStateProp = 30086, SelectedProp = 30079, NativeWindowHandleProp = 30020,
        SelectionItemAvailableProp = 30036, SelectionAvailableProp = 30037, TextAvailableProp = 30040, ToggleAvailableProp = 30041,
        ExpandCollapseAvailableProp = 30028, RangeValueAvailableProp = 30033, RangeValueProp = 30047, ExpandCollapseStateProp = 30070,
        GridItemAvailableProp = 30029, GridItemColumnProp = 30065, InvokeAvailableProp = 30031;
    private const int InvokePattern = 10000, SelectionPattern = 10001, SelectionItemPattern = 10010, ValuePattern = 10002, TogglePattern = 10015,
        ExpandCollapsePattern = 10005, LegacyPattern = 10018, TextPattern = 10014, RangeValuePattern = 10003, ItemContainerPattern = 10019,
        VirtualizedItemPattern = 10020, GridPatternId = 10006, TablePatternId = 10012;
    private const int WindowOpenedEvent = 20016;

    private readonly TerminalConfig _config;
    private readonly CUIAutomation8 _uia = new();
    private readonly ProcessHost _host = new();
    private readonly IReadOnlyList<string> _masks;
    private readonly Dictionary<string, List<string>> _attrsByElement;
    private readonly Dictionary<string, IUIAutomationElement?> _elements = new(StringComparer.Ordinal); // 参照要素と、操作する要素(1.42A、N-2)
    private readonly List<string> _targets; // 1.42A(N-2): 操作する要素のうち使い回せるもの(参照要素でないもの)。参照要素と一緒に先に探す [仮案-74]
    private readonly ConcurrentQueue<string> _transient = new();
    private readonly object _lock = new();
    private IntPtr _main;
    private bool _mainHidden; // 1.44A(D-3): 主ウィンドウが隠れている(窓は残っている)。その間も主ウィンドウとして保つ
    private readonly bool _watchWindowState; // 1.44A(D-3): モデルが window.state を読む
    private string? _resolvedTitle;
    private string? _resolvedScreen;
    private DateTime _lastResolve;
    private TimeSpan _resolveBackoff = TimeSpan.FromMilliseconds(300);
    private int _targetRetries; // 1.42A(N-2): 画面が変わってから、操作する要素だけのために探し直した回数(3 回まで)
    private readonly HashSet<string> _probeElements = new(StringComparer.Ordinal);
    private WindowOpenedHandler? _handler;
    private readonly HashSet<IntPtr> _announced = new(); // 一瞬だけのダイアログとして知らせたウィンドウ(開いている間)
    private readonly HashSet<IntPtr> _popups = new();    // 開いているポップアップの窓(1.38A、W-8。ダイアログにはしない)
    private volatile bool _disposed;

    // 1.37A(X-8 / X-9、03 §3.1.4): ふさがり。操作の UIA の呼び出しが戻らない間(_inFlight)と、その間に開いた窓が開いている間(_blockingWindow)は
    // 対象の UIA を呼ばず、最後の観測(_held)の画面と値を保つ([仮案-65])
    private int _inFlight;      // 戻っていない操作の呼び出し(この間は UIA を呼ばない。短い普通の操作でも)
    private int _pendingCalls;  // そのうち pending で返したもの(記号に ui.blocked を付けるのはこれか _blockingWindow があるときだけ)
    private IntPtr _blockingWindow;
    private Observation? _held;
    /// <summary>操作の呼び出しを pending で返すまでの上限(1.37A、[仮案-64])。</summary>
    private static readonly TimeSpan PendingAfter = TimeSpan.FromSeconds(1);
    /// <summary>UIA の呼び出しの時間切れ(プロセス全体、[仮案-65])。止まった読み取りもこれで戻る(S-8 の追加の測定)。</summary>
    private const uint UiaTransactionTimeoutMs = 5000;

    public event Action? Changed;
    public event Action<JsonObject>? ActionDone;

    public int? ProcessId => _host.Id;

    public UiaAdapter(TerminalConfig config)
    {
        _config = config;
        _masks = config.Screens.Masks ?? Masks.Default;
        _targets = config.Targets.Distinct(StringComparer.Ordinal)
            .Where(k => !config.Watch.Any(w => w.StartsWith(k + ".", StringComparison.Ordinal)) && Reusable(config.Screens.Elements.GetValueOrDefault(k))).ToList();
        try { ((IUIAutomation2)_uia).TransactionTimeout = UiaTransactionTimeoutMs; }
        catch (Exception e) { AgentLog.Warn($"{config.Name}: cannot set the UIA transaction timeout: {e.Message}"); }
        _watchWindowState = config.Watch.Contains("window.state");
        _attrsByElement = config.Watch
            .Where(k => k.Contains('.') && !k.StartsWith("window.", StringComparison.Ordinal) && !k.StartsWith("ui.", StringComparison.Ordinal)) // 1.44A: エージェントが自分で付ける値は UIA で探さない
            .GroupBy(k => k[..k.LastIndexOf('.')], StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Select(k => k[(k.LastIndexOf('.') + 1)..]).ToList(), StringComparer.Ordinal);
        try
        {
            _handler = new WindowOpenedHandler(OnWindowOpened);
            // イベントの発生時に UIA にプロパティを取らせておく(キャッシュ要求)。一瞬で閉じるダイアログは、
            // 受け手から Current* で読みに行く頃には消えていて読めないことがある(評価で取りこぼした)
            var cr = _uia.CreateCacheRequest();
            cr.AddProperty(PidProp);
            cr.AddProperty(NativeWindowHandleProp);
            // 持ち主のあるウィンドウ(Owner を指定したダイアログ)は、UIA のツリーでは持ち主の子になるので Subtree で受ける
            _uia.AddAutomationEventHandler(WindowOpenedEvent, _uia.GetRootElement(), TreeScope.TreeScope_Subtree, cr, _handler);
        }
        catch (Exception e)
        {
            AgentLog.Warn($"{config.Name}: cannot subscribe to window-opened events: {e.Message}");
            _handler = null;
        }
        new Thread(WatchDialogs) { IsBackground = true, Name = $"dialogs-{config.Name}" }.Start();
    }

    /// <summary>
    /// 対象プロセスのトップレベルのウィンドウを 25ms ごとに数え、新しく開いたダイアログを知らせる。
    /// UIA を通さない(EnumWindows だけ。対象アプリに負荷をかけない)ので、参照要素の探し直しでポーリングが遅れている間も見逃さない。
    /// UIA のウィンドウが開いたイベントは、WPF では届かないことがあった(第一版の評価、[仮案-07])。
    /// </summary>
    private void WatchDialogs()
    {
        while (!_disposed)
        {
            Thread.Sleep(25);
            try
            {
                int? pid = _host.Id;
                if (pid is null) { lock (_lock) { _announced.Clear(); _popups.Clear(); } continue; }
                var withPopups = ProcessHost.Windows(pid.Value, includePopups: true);
                var wins = withPopups.Where(w => !w.Popup).ToList();
                IntPtr main;
                bool hiddenMain;
                bool popupOpened = false;
                lock (_lock)
                {
                    main = _main;
                    hiddenMain = _mainHidden;
                    _announced.RemoveWhere(h => !wins.Any(w => w.Handle == h));
                    // 1.38A(W-8): ポップアップ(コンボの一覧・子メニューなど)が開いたら、見つかっていない要素の探し直しの間隔を戻す
                    // (中の要素は持ち主の木に出る。戻さないと最大 2 秒見つからない、S-9)。ダイアログとしては知らせない
                    _popups.RemoveWhere(h => !withPopups.Any(w => w.Handle == h));
                    foreach (var w in withPopups.Where(w => w.Popup))
                        if (_popups.Add(w.Handle)) { popupOpened = true; _resolveBackoff = TimeSpan.FromMilliseconds(300); _lastResolve = DateTime.MinValue; }
                }
                if (popupOpened) Changed?.Invoke();
                // 主ウィンドウが決まっていない・入れ替わり中。1.44A(D-3): 隠れている主ウィンドウを保っている間は、表示中の窓をすべてダイアログとして知らせる
                if (main == IntPtr.Zero || (!hiddenMain && !wins.Any(w => w.Handle == main))) continue;
                foreach (var w in wins)
                    if (w.Handle != main) AnnounceDialog(w.Handle, w.Title);
            }
            catch (Exception e)
            {
                AgentLog.Warn($"{_config.Name}: dialog watch failed: {e.Message}");
            }
        }
    }

    private void AnnounceDialog(IntPtr hwnd, string title)
    {
        lock (_lock)
        {
            if (_main == IntPtr.Zero || hwnd == _main) return;
            if (!_announced.Add(hwnd)) return;
            _resolveBackoff = TimeSpan.FromMilliseconds(300);
        }
        var id = DialogIdOf(hwnd, title);
        if (!string.IsNullOrEmpty(id))
        {
            _transient.Enqueue(id);
            bool named = _config.Screens.Dialogs.Any(d => d.Id == id); // 名前づけに当てはまらないタイトルは画面の値かもしれないので書かない
            AgentLog.Info($"{_config.Name}: dialog opened: {(named ? id : "(unnamed)")}");
        }
        Changed?.Invoke();
    }

    /// <summary>
    /// 主ウィンドウを選ぶ(1.36A、X-2): screens の main の規則、無ければ持ち主の無い窓のうち題名のあるもの、無ければ題名の無いもの。
    /// 今の主ウィンドウ(current)は、規則に当てはまる・題名がある間は保つ(<see cref="ScreenResolver.MainWindow"/>)。選べなければ IntPtr.Zero。
    /// </summary>
    private IntPtr MainOf(List<ProcessHost.Win> wins, IntPtr current)
    {
        var infos = wins.Select(w => new WindowInfo(w.Title, w.ClassName, w.Owner != IntPtr.Zero)).ToList();
        int i = ScreenResolver.MainWindow(infos, _config.Screens.Main, wins.FindIndex(w => w.Handle == current));
        return i < 0 ? IntPtr.Zero : wins[i].Handle;
    }

    /// <summary>
    /// 主ウィンドウを選ぶ(1.44A、D-3、[仮案-76])。今の主ウィンドウが隠れても(表示中の窓に無い)、窓が残っていて、ほかに選べる窓が無いか
    /// 選べる窓がダイアログの規則に当たる間は保ち、Hidden = true を返す(<see cref="ScreenResolver.KeepHiddenMain"/>)。_lock の中で呼ぶ。
    /// </summary>
    private (IntPtr Main, bool Hidden) PickMain(List<ProcessHost.Win> wins, int pid)
    {
        var picked = MainOf(wins, _main);
        if (_main == IntPtr.Zero || picked == _main || wins.Any(w => w.Handle == _main)) return (picked, false);
        var candidate = picked == IntPtr.Zero ? null : wins.First(w => w.Handle == picked);
        bool named = candidate is not null && _config.Screens.Dialogs.Any(d => d.Id == DialogIdOf(candidate));
        return ScreenResolver.KeepHiddenMain(ProcessHost.Alive(_main, pid), candidate is not null, named) ? (_main, true) : (picked, false);
    }

    /// <summary>
    /// 開いているダイアログの ID(1.44A、D-2、誤りの文に付ける)。except を除く表示中の窓のうち、押せる(Win32 で有効な)窓を先に。無ければ null。
    /// </summary>
    private string? OpenDialog(List<ProcessHost.Win> wins, IntPtr except) =>
        DialogIdOf(wins.FirstOrDefault(w => w.Handle != except && ProcessHost.Enabled(w.Handle)) ?? wins.FirstOrDefault(w => w.Handle != except));

    /// <summary>
    /// 要素の入ったトップレベルの窓が Win32 で無効なら、その窓(1.44A、D-0、spec 03 §3.1.4)。WPF はモーダルの間、持ち主の窓を Win32 で
    /// 無効にするだけで UIA の IsEnabled は true のままなので、モーダルの下のボタンを押せてしまい、処理も動いた(S-11)。
    /// 表示中の窓がすべて有効なら UIA を呼ばずに Zero(いつもの操作では手間が増えない)。要素の窓は、要素から親へたどって最初に
    /// 窓のハンドルを持つものの GA_ROOT(持ち主のあるダイアログは UIA の木で持ち主の子になるので、探した根の窓とは限らない)。
    /// たどれなければ探した根の窓(fallback)。
    /// </summary>
    private IntPtr DisabledWindowOf(IUIAutomationElement e, List<ProcessHost.Win> wins, IntPtr fallback)
    {
        if (wins.All(w => ProcessHost.Enabled(w.Handle))) return IntPtr.Zero;
        IntPtr top = IntPtr.Zero;
        try
        {
            var walker = _uia.RawViewWalker;
            var cur = e;
            for (int i = 0; i < 64 && cur is not null; i++)
            {
                IntPtr h = cur.CurrentNativeWindowHandle;
                if (h != IntPtr.Zero) { top = ProcessHost.RootOf(h); break; }
                cur = walker.GetParentElement(cur);
            }
        }
        catch (COMException) { }
        if (top == IntPtr.Zero) top = fallback;
        return top != IntPtr.Zero && !ProcessHost.Enabled(top) ? top : IntPtr.Zero;
    }

    private static string Short(string title) => title.Length > 40 ? title[..40] + "…" : title;

    /// <summary>窓の一覧の短い説明(起動の時間切れの文に使う)。題名は先頭 40 文字。</summary>
    private static string Describe(List<ProcessHost.Win> wins) =>
        wins.Count == 0 ? "no window" : string.Join(", ", wins.Select(w => $"'{(w.Title.Length > 40 ? w.Title[..40] + "…" : w.Title)}' {w.ClassName}{(w.Owner != IntPtr.Zero ? " (owned)" : "")}"));

    /// <summary>ダイアログの ID(1.37A、X-3): 題名・クラス・本文(Win32 の Static、規則に text があるときだけ読む)で名前づけ。</summary>
    private string DialogIdOf(IntPtr hwnd, string title) =>
        ScreenResolver.DialogFor(_config.Screens.Dialogs, new DialogWindow(title, Win32Dialogs.ClassOf(hwnd), () => Win32Dialogs.BodyText(hwnd)));

    private string? DialogIdOf(ProcessHost.Win? w) => w is null ? null : DialogIdOf(w.Handle, w.Title);

    /// <summary>要素の in(1.37A、X-4 / X-10)に当たるダイアログの窓。主ウィンドウ以外で、その ID に名前づけされる最初の窓。</summary>
    private IntPtr DialogWindowFor(List<ProcessHost.Win> wins, IntPtr main, string dialogId) =>
        wins.FirstOrDefault(w => w.Handle != main && DialogIdOf(w) == dialogId)?.Handle ?? IntPtr.Zero;

    /// <summary>
    /// ふさがりか(1.37A、X-9)。操作の呼び出しが戻らない間と、その間に開いた窓が開いている間。窓が閉じ、呼び出しも戻っていれば解く。
    /// </summary>
    private bool Blocked(List<ProcessHost.Win> wins) => BlockState(wins).Skip;

    /// <summary>
    /// Skip = 対象の UIA を呼ばない(呼び出しが戻っていない、またはふさがりの窓が開いている)。
    /// Flag = 記号に ui.blocked を付ける(pending で返した呼び出しがある、またはふさがりの窓が開いている)。普通の操作の数 ms の間は付けない
    /// (付けると操作のたびに記号が増え、giveUpAfter の「変化が無い」も乱す)。
    /// </summary>
    private (bool Skip, bool Flag) BlockState(List<ProcessHost.Win> wins)
    {
        lock (_lock)
        {
            if (_blockingWindow != IntPtr.Zero && _inFlight == 0 && !wins.Any(w => w.Handle == _blockingWindow)) _blockingWindow = IntPtr.Zero;
            return (_inFlight > 0 || _blockingWindow != IntPtr.Zero, _pendingCalls > 0 || _blockingWindow != IntPtr.Zero);
        }
    }

    /// <summary>Win32 の button の要素(1.37A、X-10)の属性: exists(見えている)/ enabled / text。UIA を使わないのでふさがりの間も読める。</summary>
    private void ReadButtons(List<ProcessHost.Win> wins, IntPtr main, Dictionary<string, JsonNode?> values, IEnumerable<string> keys, Func<string, ElementDef?> defOf)
    {
        foreach (var g in keys.Where(k => k.Contains('.')).GroupBy(k => k[..k.LastIndexOf('.')], StringComparer.Ordinal))
        {
            var name = g.Key;
            if (defOf(name) is not { Button: int id, In: string dlgId }) continue;
            var dlg = DialogWindowFor(wins, main, dlgId);
            var b = dlg == IntPtr.Zero ? null : Win32Dialogs.Button(dlg, id);
            foreach (var attr in g.Select(k => k[(k.LastIndexOf('.') + 1)..]))
                values[$"{name}.{attr}"] = attr switch
                {
                    "exists" => b is { Visible: true },
                    "enabled" => b is null ? null : b.Enabled,
                    "text" => b is null ? null : Mask(b.Text, name),
                    _ => null,
                };
        }
    }

    private static bool IsButton(ElementDef? d) => d?.Button is not null;

    /// <summary>1.42A(N-2): 操作で保持した要素を使い回せる要素(in / all / cell / button はいつも探す)。</summary>
    private static bool Reusable(ElementDef? d) => d is null || (d.In is null && !d.All && d.Cell is null && d.Button is null);

    private readonly HashSet<int> _childPids = [];   // 1.49A: 操作してよいと確かめた子孫プロセス(対象のプロセスが替わると捨てる)
    private int _childPidsOf;

    /// <summary>
    /// 1.49A([仮案-85]、spec 03 §3.1.3・09 §9.2): 操作してよい要素のプロセスか。対象のプロセス自身か、その子孫
    /// (対象の窓に埋め込まれた WebView2・CEF・Electron などのブラウザーのプロセス)。要素はいつも対象の窓の UIA の木から探すので、
    /// 「対象の窓の中にある」と「対象が起動した子孫」の両方がそろったときだけ通る。子孫を初めて許したときはログに出す。
    /// 許した子孫だけ覚える(違うと分かったプロセスは覚えない: PID は使い回されうる)。
    /// </summary>
    private bool OwnedByTarget(int elementPid, int pid)
    {
        if (elementPid == pid) return true;
        if (elementPid <= 0 || pid <= 0) return false;
        lock (_lock)
        {
            if (_childPidsOf != pid) { _childPids.Clear(); _childPidsOf = pid; }
            if (_childPids.Contains(elementPid)) return true;
        }
        if (!ProcessHost.Ancestors(elementPid).Contains(pid)) return false;
        lock (_lock) if (_childPidsOf == pid) _childPids.Add(elementPid);
        AgentLog.Info($"{_config.Name}: operating elements of child process {ProcessName(elementPid)} pid={elementPid} (inside the target window)");
        return true;
    }

    private static string ProcessName(int pid)
    {
        try { using var p = System.Diagnostics.Process.GetProcessById(pid); return p.ProcessName; }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { return "?"; }
    }

    /// <summary>
    /// 1.42A(N-2、[仮案-74]): 保持している要素を操作に使えるか、1回の呼び出し(BuildUpdatedCache)で確かめる。
    /// 対象のプロセスの要素で画面外でなければ (要素, 押せるか) を返す。プロセスが違う・COM の誤り(消えた)なら捨てて null、画面外なら null(探し直す)。
    /// </summary>
    private (IUIAutomationElement Element, bool Enabled)? Held(string key, int pid)
    {
        IUIAutomationElement? e;
        lock (_lock) e = _elements.GetValueOrDefault(key);
        if (e is null) return null;
        try
        {
            var req = _uia.CreateCacheRequest();
            req.AddProperty(PidProp);
            req.AddProperty(EnabledProp);
            req.AddProperty(OffscreenProp);
            var u = e.BuildUpdatedCache(req);
            if (OwnedByTarget((int)u.GetCachedPropertyValue(PidProp), pid))
                return (bool)u.GetCachedPropertyValue(OffscreenProp) ? null : (e, (bool)u.GetCachedPropertyValue(EnabledProp));
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException or NullReferenceException) { }
        lock (_lock) if (ReferenceEquals(_elements.GetValueOrDefault(key), e)) _elements[key] = null;
        return null;
    }

    public async Task<JsonNode?> LaunchAsync(LaunchDef? overrideLaunch = null)
    {
        var launch = overrideLaunch ?? _config.Launch ?? throw new InvalidOperationException("no launch settings");
        lock (_lock) { _elements.Clear(); _resolvedTitle = null; _main = IntPtr.Zero; _mainHidden = false; }
        var p = _host.Start(launch, hidden: false);
        var limit = Duration.Parse(launch.Ready, TimeSpan.FromSeconds(30));
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var wins = new List<ProcessHost.Win>();
        while (sw.Elapsed < limit)
        {
            if (p.HasExited) throw new InvalidOperationException($"process exited during start (code {p.ExitCode})");
            wins = ProcessHost.Windows(p.Id);
            // 1.36A(X-2): 題名を問わない(以前は題名のある窓だけを待ち、題名の無い主ウィンドウの対象は起動できなかった、S-8)
            var main = MainOf(wins, IntPtr.Zero);
            if (main != IntPtr.Zero)
            {
                lock (_lock) _main = main;
                return new JsonObject { ["pid"] = p.Id, ["startupMs"] = sw.ElapsedMilliseconds, ["title"] = ProcessHost.Title(main) };
            }
            await Task.Delay(100);
        }
        _host.Kill();
        throw new TimeoutException($"main window did not appear within {limit.TotalSeconds}s (open: {Describe(wins)})");
    }

    public Task<JsonNode?> AttachAsync()
    {
        var launch = _config.Launch ?? throw new InvalidOperationException("no launch settings");
        lock (_lock) { _elements.Clear(); _resolvedTitle = null; _main = IntPtr.Zero; _mainHidden = false; }
        var p = _host.Adopt(launch);
        var main = MainOf(ProcessHost.Windows(p.Id), IntPtr.Zero);
        lock (_lock) _main = main;
        return Task.FromResult<JsonNode?>(new JsonObject { ["pid"] = p.Id, ["attached"] = true });
    }

    public Task CloseAsync() => _host.CloseAsync();

    public Task KillAsync() { _host.Crash(); return Task.CompletedTask; }

    /// <summary>
    /// 渡した定義で要素を探し、当たった数と値を返す(statescope check)。保持している参照要素は使わず、毎回ツリーから探す
    /// (1回きりの確認なので、対象アプリへの負荷は問題にならない)。
    /// </summary>
    public Task<InspectResult> InspectAsync(InspectRequest request, ProbeState probe) => Task.Run(() =>
    {
        var (probeScreen, probeValues) = probe.Snapshot();
        int? pid = _host.Id;
        if (pid is null) return new InspectResult { Process = _host.State };
        var wins = ProcessHost.Windows(pid.Value);
        IntPtr main;
        bool hidden;
        lock (_lock) (main, hidden) = PickMain(wins, pid.Value);
        if (main == IntPtr.Zero)
            return wins.Count > 0
                ? new InspectResult { Process = _host.State, Dialog = DialogIdOf(wins[0]), ProbeScreen = probeScreen } // 主ウィンドウの規則に当たらない窓だけ
                : new InspectResult { Process = "starting", ProbeScreen = probeScreen };
        var title = ProcessHost.Title(main);
        var dialog = DialogIdOf(wins.FirstOrDefault(w => w.Handle != main));
        // 1.37A: ふさがりの間は UIA を呼ばない(止まる)。分かるのは窓と Win32 のボタンだけ
        if (Blocked(wins))
        {
            AgentLog.Info($"{_config.Name}: inspect while the target UI is blocked by a modal dialog: elements not searched");
            return new InspectResult { Process = _host.State, Title = title, Dialog = dialog, ProbeScreen = probeScreen };
        }
        if (hidden) // 1.44A(D-3): 隠れた主ウィンドウの要素は UIA の木に出ない
        {
            AgentLog.Info($"{_config.Name}: inspect while the main window is hidden: elements not searched");
            return new InspectResult { Process = _host.State, Title = title, Dialog = dialog, ProbeScreen = probeScreen };
        }
        var root = _uia.ElementFromHandle(main);
        var matches = new Dictionary<string, ElementMatch>(StringComparer.Ordinal);
        var found = new Dictionary<string, IUIAutomationElement?>(StringComparer.Ordinal);
        var allFound = new Dictionary<string, List<Hit>>(StringComparer.Ordinal);
        var probeElements = ProbeState.Elements(probeValues);
        foreach (var (name, def) in request.Elements)
        {
            if (probeElements.Contains(name)) continue; // プローブが申告する要素は探さない(実行と同じ、1.32A)
            // 1.37A: Win32 のボタン(X-10)と、ダイアログの窓の下の要素(in、X-4)
            if (def.Button is int bid)
            {
                var bdlg = def.In is null ? IntPtr.Zero : DialogWindowFor(wins, main, def.In);
                matches[name] = new ElementMatch { Count = bdlg != IntPtr.Zero && Win32Dialogs.Button(bdlg, bid) is not null ? 1 : 0 };
                continue;
            }
            var eroot = root;
            if (def.In is { } inId)
            {
                var idlg = DialogWindowFor(wins, main, inId);
                if (idlg == IntPtr.Zero) { found[name] = null; matches[name] = new ElementMatch { Count = 0 }; continue; }
                try { eroot = _uia.ElementFromHandle(idlg); }
                catch (COMException e) { found[name] = null; matches[name] = new ElementMatch { Error = e.Message }; continue; }
            }
            try
            {
                if (def.All)
                {
                    var container = Container(eroot, def);
                    var hits = container is null ? [] : FindAllUnder(container, def, name);
                    allFound[name] = hits;
                    matches[name] = new ElementMatch { Count = hits.Count };
                    continue;
                }
                if (def.Path is { Count: > 0 } path)
                {
                    var e = ByPath(eroot, path, def.Id ?? name);
                    found[name] = e;
                    matches[name] = new ElementMatch { Count = e is null ? 0 : 1 };
                    continue;
                }
                var cond = def.Name is not null && def.Id is null
                    ? _uia.CreatePropertyCondition(NameProp, def.Name)
                    : _uia.CreatePropertyCondition(AutomationIdProp, def.Id ?? name);
                var arr = eroot.FindAll(TreeScope.TreeScope_Descendants, cond);
                found[name] = arr?.Length > 0 ? arr.GetElement(0) : null;
                matches[name] = new ElementMatch { Count = arr?.Length ?? 0 };
            }
            catch (COMException e)
            {
                found[name] = null;
                matches[name] = new ElementMatch { Error = e.Message };
            }
        }
        var values = new Dictionary<string, JsonNode?>(StringComparer.Ordinal);
        foreach (var key in request.Keys.Where(k => k.Contains('.')))
        {
            var name = key[..key.LastIndexOf('.')];
            var attr = key[(key.LastIndexOf('.') + 1)..];
            if (probeValues.TryGetValue(key, out var pv)) { values[key] = Mask(pv); continue; }
            if (IsButton(request.Elements.GetValueOrDefault(name))) continue; // 下の ReadButtons で読む
            try { values[key] = allFound.TryGetValue(name, out var hits) ? ReadAll(hits, attr, name) : Read(found.GetValueOrDefault(name), attr, name, request.Elements.GetValueOrDefault(name)); }
            catch (COMException) { values[key] = null; }
        }
        ReadButtons(wins, main, values, request.Keys, n => request.Elements.GetValueOrDefault(n));
        return new InspectResult { Process = _host.State, Title = title, Dialog = dialog, ProbeScreen = probeScreen, Values = values, Matches = matches, ProbeElements = [.. probeElements.Order(StringComparer.Ordinal)] };
    });

    public Observation Observe(ProbeState probe)
    {
        var values = new Dictionary<string, JsonNode?>(StringComparer.Ordinal) { ["process.state"] = _host.State };
        var (probeScreen, probeValues) = probe.Snapshot();
        lock (_lock)
            foreach (var k in probeValues.Keys)
                if (k.Contains('.')) _probeElements.Add(k[..k.LastIndexOf('.')]); // プローブが申告する「要素」は UIA で探さない

        int? pid = _host.Id;
        if (pid is null) return new Observation(null, null, values);

        var wins = ProcessHost.Windows(pid.Value);
        IntPtr main;
        bool hidden;
        lock (_lock)
        {
            (var picked, hidden) = PickMain(wins, pid.Value);
            if (picked != _main) { _elements.Clear(); _resolvedTitle = null; } // 1.36A: 題名の無い窓から題名のある窓へ乗り換えたときなど
            else if (_mainHidden && !hidden) { _elements.Clear(); _resolvedTitle = null; } // 1.44A: 隠れていた主ウィンドウが戻った。要素を探し直す
            if (hidden && !_mainHidden) AgentLog.Info($"{_config.Name}: main window hidden; kept as the main window (open: {Describe(wins)})");
            else if (!hidden && _mainHidden && picked == _main) AgentLog.Info($"{_config.Name}: main window shown again");
            _main = picked;
            _mainHidden = hidden;
            main = _main;
        }
        if (main == IntPtr.Zero)
        {
            if (wins.Count > 0)
            {
                // 1.36A(X-2): 主ウィンドウの規則(main)に当たらない窓だけがある(起動し直した後の確認窓など)。ダイアログとして記録し、何の窓か分かるようにする
                return new Observation(probeScreen, DialogIdOf(wins[0]), WithProbe(values, probeValues));
            }
            values["process.state"] = "starting"; // プロセスはあるがウィンドウがまだ無い
            return new Observation(probeScreen, null, WithProbe(values, probeValues));
        }

        var mainTitle = ProcessHost.Title(main);
        string? dialog = DialogIdOf(wins.FirstOrDefault(w => w.Handle != main));
        Func<string, ElementDef?> defOf = n => _config.Screens.Elements.GetValueOrDefault(n);

        // 1.37A(X-9、03 §3.1.4): ふさがりの間は対象の UIA を呼ばない。画面と参照要素の値は最後の観測のまま、ui.blocked を付ける。
        // ダイアログ(Win32 の窓)、Win32 のボタン、プローブの値は読み続ける
        // 1.44A(D-3): 主ウィンドウが隠れている間も同じ。隠れた窓の要素は UIA の木に出ないので、画面と参照要素の値は最後のまま保ち、
        // ダイアログは表示中の窓から決め、window.state は hidden(ui.blocked は付けない)
        var (skip, flag) = BlockState(wins);
        if (skip || hidden)
        {
            Observation? held;
            lock (_lock) held = _held;
            var hv = new Dictionary<string, JsonNode?>(held?.Values ?? values, StringComparer.Ordinal) { ["process.state"] = _host.State };
            WithProbe(hv, probeValues);
            ReadButtons(wins, main, hv, _config.Watch, defOf);
            if (flag) hv["ui.blocked"] = true;
            if (_watchWindowState) hv["window.state"] = ProcessHost.StateOf(main);
            return new Observation(probeScreen ?? held?.Screen, flag || hidden ? dialog : held?.Dialog ?? dialog, hv);
        }

        IUIAutomationElement root;
        try { root = _uia.ElementFromHandle(main); }
        catch (COMException) { return new Observation(probeScreen, dialog, WithProbe(values, probeValues)); }

        EnsureResolved(root, mainTitle, wins, main);
        foreach (var (name, attrs) in _attrsByElement)
        {
            lock (_lock) if (_probeElements.Contains(name)) continue;
            if (IsButton(defOf(name))) continue; // Win32 で読む(下の ReadButtons)
            IUIAutomationElement? e;
            lock (_lock) e = _elements.GetValueOrDefault(name);
            if (_config.Screens.Elements.GetValueOrDefault(name) is { All: true } allDef)
            {
                // 1.26A: 保持しているのは入れ物。行の数が変わるので、読むたびに入れ物の下を探し直す [仮案-52]
                List<Hit> hits;
                try { hits = e is null ? [] : FindAllUnder(e, allDef, name); }
                catch (COMException)
                {
                    lock (_lock) _elements[name] = null; // 入れ物が消えた。次の周期で探し直す
                    hits = [];
                }
                foreach (var attr in attrs)
                {
                    try { values[$"{name}.{attr}"] = ReadAll(hits, attr, name); }
                    catch (COMException) { values[$"{name}.{attr}"] = attr == "exists" ? false : null; }
                }
                continue;
            }
            foreach (var attr in attrs)
            {
                try
                {
                    values[$"{name}.{attr}"] = Read(e, attr, name);
                }
                catch (COMException)
                {
                    lock (_lock) _elements[name] = null; // 要素が消えた。次の周期で探し直す
                    values[$"{name}.{attr}"] = attr == "exists" ? false : null;
                }
                catch (Exception ex) when (ex is NullReferenceException or InvalidCastException)
                {
                    // 1.40A: 消えかけの要素で UIA が null や別の型を返した。この値だけ null にして、ほかの値は読み続ける
                    values[$"{name}.{attr}"] = attr == "exists" ? false : null;
                }
            }
        }

        WithProbe(values, probeValues);
        ReadButtons(wins, main, values, _config.Watch, defOf);
        if (_watchWindowState) values["window.state"] = ProcessHost.StateOf(main); // 1.44A(D-3)
        string? screen = probeScreen ?? ScreenResolver.Resolve(_config.Screens.Screens, mainTitle, null,
            k => values.TryGetValue(k + ".exists", out var v) && v?.GetValue<bool>() == true);
        lock (_lock)
        {
            // 1.12A: タイトルが同じまま画面(ページ)が変わったときも、次の周期で全部探し直す。タブやページを入れ替える画面では、
            // 前のページの要素(同じ ID のもの)を読み続けたり、新しいページの要素が 2 秒まで見つからなかったりした(自己試験で発見)
            if (screen != _resolvedScreen) { _resolvedScreen = screen; _resolvedTitle = null; }
        }
        var obs = new Observation(screen, dialog, values);
        lock (_lock) _held = obs; // ふさがりの間に保つ値(1.37A)
        return obs;
    }

    private Dictionary<string, JsonNode?> WithProbe(Dictionary<string, JsonNode?> values, Dictionary<string, JsonNode?> probeValues)
    {
        foreach (var (k, v) in probeValues) if (_config.Watch.Contains(k)) values[k] = Mask(v);
        return values;
    }

    /// <summary>
    /// 参照要素を探す。画面(タイトル)が変わったら全部探し直す。見つからない要素は、0.3 秒から倍々で最大 2 秒の間隔で探し直す
    /// (探索は対象アプリに負荷をかけるため、S-1)。ウィンドウが開いたイベントで間隔を戻す。
    /// </summary>
    private void EnsureResolved(IUIAutomationElement root, string title, List<ProcessHost.Win> wins, IntPtr main)
    {
        List<string> todo;
        lock (_lock)
        {
            bool screenChanged = title != _resolvedTitle;
            if (screenChanged) { _elements.Clear(); _resolvedTitle = title; _resolveBackoff = TimeSpan.FromMilliseconds(300); _targetRetries = 0; }
            todo = _attrsByElement.Keys.Where(k => !_probeElements.Contains(k) && !IsButton(_config.Screens.Elements.GetValueOrDefault(k))
                && _elements.GetValueOrDefault(k) is null).ToList();
            // 1.42A(N-2): 見つかっていない操作する要素は、探すときの条件に足す。これだけのためには、画面が変わったときと、その後 3 回
            // (0.3・0.6・1.2 秒の間隔。タイトルが先に変わり中の要素が後からできる画面のため)だけ探す。ほかの画面の要素で探し続けないように
            var targets = _targets.Where(k => !_probeElements.Contains(k) && _elements.GetValueOrDefault(k) is null).ToList();
            if (todo.Count == 0 && !(targets.Count > 0 && (screenChanged || _targetRetries < 3))) return;
            if (!screenChanged && DateTime.UtcNow - _lastResolve < _resolveBackoff) return;
            if (!screenChanged && todo.Count == 0) _targetRetries++;
            if (!screenChanged) _resolveBackoff = TimeSpan.FromMilliseconds(Math.Min(2000, _resolveBackoff.TotalMilliseconds * 2));
            _lastResolve = DateTime.UtcNow;
            todo.AddRange(targets);
        }
        // 1.37A(X-4): in の要素は、そのダイアログの窓の下を探す(ダイアログが無ければ見つからないまま)
        var found = Resolve(root, todo.Where(k => _config.Screens.Elements.GetValueOrDefault(k)?.In is null).ToList());
        foreach (var g in todo.Where(k => _config.Screens.Elements.GetValueOrDefault(k)?.In is not null).GroupBy(k => _config.Screens.Elements[k].In!))
        {
            var dlg = DialogWindowFor(wins, main, g.Key);
            if (dlg == IntPtr.Zero) continue;
            try { foreach (var (k, e) in Resolve(_uia.ElementFromHandle(dlg), g.ToList())) found[k] = e; }
            catch (COMException) { }
        }
        lock (_lock) foreach (var k in todo) _elements[k] = found.GetValueOrDefault(k);
    }

    /// <summary>要素を探す。経路があればそれをたどり、無いものは OR 条件1回で探す([仮案-05])。</summary>
    private Dictionary<string, IUIAutomationElement?> Resolve(IUIAutomationElement root, List<string> names)
    {
        var result = new Dictionary<string, IUIAutomationElement?>(StringComparer.Ordinal);
        var plain = new List<(string Key, int Prop, string Value)>();
        foreach (var n in names)
        {
            var def = _config.Screens.Elements.GetValueOrDefault(n);
            if (def is { All: true })
            {
                result[n] = Container(root, def); // all の要素は入れ物を保持する(当たる要素は読むたびに探す)
                continue;
            }
            if (def?.Path is { Count: > 0 } path)
            {
                result[n] = ByPath(root, path, def.Id ?? n);
                continue;
            }
            if (def?.Name is not null && def.Id is null) plain.Add((n, NameProp, def.Name));
            else plain.Add((n, AutomationIdProp, def?.Id ?? n));
        }
        if (plain.Count == 0) return result;
        try
        {
            var conds = plain.Select(p => _uia.CreatePropertyCondition(p.Prop, p.Value)).ToArray();
            var cond = conds.Length == 1 ? conds[0] : _uia.CreateOrConditionFromArray(conds);
            var cache = _uia.CreateCacheRequest();
            cache.AddProperty(AutomationIdProp);
            cache.AddProperty(NameProp);
            var arr = root.FindAllBuildCache(TreeScope.TreeScope_Descendants, cond, cache);
            for (int i = 0; i < arr.Length; i++)
            {
                var e = arr.GetElement(i);
                string? aid = e.GetCachedPropertyValue(AutomationIdProp) as string;
                string? name = e.GetCachedPropertyValue(NameProp) as string;
                foreach (var p in plain)
                {
                    if (result.ContainsKey(p.Key)) continue;
                    if ((p.Prop == AutomationIdProp && p.Value == aid) || (p.Prop == NameProp && p.Value == name)) result[p.Key] = e;
                }
            }
        }
        catch (COMException)
        {
        }
        return result;
    }

    private IUIAutomationElement? ByPath(IUIAutomationElement root, List<string> path, string id)
    {
        try
        {
            var cur = root;
            foreach (var step in path.Append(id))
            {
                cur = cur.FindFirst(TreeScope.TreeScope_Children, _uia.CreatePropertyCondition(AutomationIdProp, step));
                if (cur is null) return null;
            }
            return cur;
        }
        catch (COMException)
        {
            return null;
        }
    }

    /// <summary>当たった要素と、探したときに一緒に取った Name・画面外かどうか。</summary>
    private sealed record Hit(IUIAutomationElement Element, string Name, bool Offscreen);

    /// <summary>
    /// all の要素の入れ物(1.26A)。path があれば各段を子孫として順にたどる(WPF の一覧は AutomationId の無い ScrollViewer などの下にあるため)。
    /// 無ければウィンドウ全体。
    /// </summary>
    private IUIAutomationElement? Container(IUIAutomationElement root, ElementDef def)
    {
        if (def.Path is not { Count: > 0 } path) return root;
        try
        {
            var cur = root;
            foreach (var step in path)
            {
                cur = cur.FindFirst(TreeScope.TreeScope_Descendants, _uia.CreatePropertyCondition(AutomationIdProp, step));
                if (cur is null) return null;
            }
            return cur;
        }
        catch (COMException)
        {
            return null;
        }
    }

    /// <summary>入れ物の下の、id(AutomationId)か name に当たるすべての子孫(ツリーの順)。1回の探索で Name と画面外かどうかも取る [仮案-52]。</summary>
    private List<Hit> FindAllUnder(IUIAutomationElement container, ElementDef def, string key)
    {
        var cond = def.Name is not null && def.Id is null
            ? _uia.CreatePropertyCondition(NameProp, def.Name)
            : _uia.CreatePropertyCondition(AutomationIdProp, def.Id ?? key);
        var cache = _uia.CreateCacheRequest();
        cache.AddProperty(NameProp);
        cache.AddProperty(OffscreenProp);
        var arr = container.FindAllBuildCache(TreeScope.TreeScope_Descendants, cond, cache);
        var list = new List<Hit>(arr?.Length ?? 0);
        for (int i = 0; i < (arr?.Length ?? 0); i++)
        {
            var e = arr!.GetElement(i);
            list.Add(new Hit(e, e.GetCachedPropertyValue(NameProp) as string ?? "", e.GetCachedPropertyValue(OffscreenProp) is true));
        }
        return list;
    }

    /// <summary>all の要素の属性: items = 各要素の Name、count = 数、exists = どれかが画面外でない。ほかは最初の要素(03 §3.1.2)。</summary>
    private JsonNode? ReadAll(List<Hit> hits, string attr, string name) => attr switch
    {
        "items" => new JsonArray(hits.Select(h => (JsonNode?)Mask(h.Name, name)).ToArray()),
        "count" => hits.Count,
        "exists" => hits.Any(h => !h.Offscreen),
        _ => Read(hits.FirstOrDefault()?.Element, attr, name),
    };

    private JsonNode? Read(IUIAutomationElement? e, string attr, string name, ElementDef? def = null)
    {
        def ??= _config.Screens.Elements.GetValueOrDefault(name);
        // 1.40A(W-10、[仮案-73]): 保持しているのは表。読むたびにセルを探す(行の増減で位置が変わる)
        bool isCell = def?.Cell is not null;
        if (def?.Cell is { } cd && e is not null) e = CellOf(e, cd, def);
        if (attr == "exists") return e is not null && !(bool)e.GetCurrentPropertyValue(OffscreenProp);
        if (e is null) return null;
        switch (attr)
        {
            case "visible": return !(bool)e.GetCurrentPropertyValue(OffscreenProp);
            case "enabled": return (bool)e.GetCurrentPropertyValue(EnabledProp);
            case "text": return Mask(e.GetCurrentPropertyValue(NameProp) as string, name);
            case "value":
                if ((bool)e.GetCurrentPropertyValue(PasswordProp)) return PasswordFilled(e) ? "filled" : "empty"; // 機密値は送らない(2.3-6)
                if ((bool)e.GetCurrentPropertyValue(ValueAvailableProp)) return Mask(e.GetCurrentPropertyValue(ValueProp) as string, name);
                // 1.39A(W-4): ValuePattern の無い要素。RangeValue(Slider・ProgressBar)→ 選択(編集できないコンボ・一覧)→ Text パターン(RichTextBox)→ Name
                if (e.GetCurrentPropertyValue(RangeValueAvailableProp) is true && e.GetCurrentPropertyValue(RangeValueProp) is double rv) return rv;
                if (Selection(e) is { } chosen) return Mask(chosen.Count == 0 ? "" : ItemNameOf(chosen[0], def), name);
                if (e.GetCurrentPropertyValue(TextAvailableProp) is true && e.GetCurrentPattern(TextPattern) is IUIAutomationTextPattern txp)
                    return Mask(txp.DocumentRange.GetText(-1)?.TrimEnd('\r', '\n'), name);
                return Mask(e.GetCurrentPropertyValue(NameProp) as string, name);
            case "expanded":
                // 1.39A(W-5): 0 閉じている、1 開いている、2 一部、3 子の無いノード
                if (e.GetCurrentPropertyValue(ExpandCollapseAvailableProp) is not true) return null;
                return e.GetCurrentPropertyValue(ExpandCollapseStateProp) switch { 0 => false, 1 or 2 => true, _ => null };
            case "checked":
                // 1.38A(W-1、[仮案-69]): Toggle が無ければ SelectionItem の IsSelected(ラジオ・タブ・一覧の項目)。
                // Toggle の無い要素の ToggleState は 2(中間)が返る(S-9 のラジオ)ので、パターンの有無を先に見る
                if (e.GetCurrentPropertyValue(ToggleAvailableProp) is true)
                    return e.GetCurrentPropertyValue(ToggleStateProp) switch { 1 => true, 0 => false, 2 => "indeterminate", _ => null };
                if (e.GetCurrentPropertyValue(SelectionItemAvailableProp) is true) return e.GetCurrentPropertyValue(SelectedProp) is true;
                if (isCell && FirstToggle(e) is { } cellToggle) return cellToggle.CurrentToggleState switch { ToggleState.ToggleState_On => true, ToggleState.ToggleState_Off => false, _ => "indeterminate" };
                return null;
            case "count": return Children(e).Count;
            case "items": return new JsonArray(Children(e).Select(c => (JsonNode?)Mask(ItemNameOf(c, def), name)).ToArray());
            case "selected":
                // 1.38A(W-2): Selection パターンの選択(タブ・閉じたままのコンボ・カレンダーも読める)。無ければ子の選ばれているもの
                if (Selection(e) is { } selection) return selection.Count == 0 ? null : Mask(ItemNameOf(selection[0], def), name);
                var sel = Children(e).FirstOrDefault(c => c.GetCurrentPropertyValue(SelectedProp) is true);
                return sel is null ? null : Mask(ItemNameOf(sel, def), name);
            case "selectedItems":
                return Selection(e) is { } all ? new JsonArray(all.Select(c => (JsonNode?)Mask(ItemNameOf(c, def), name)).ToArray()) : null;
            default:
                return null;
        }
    }

    /// <summary>Selection パターンの選択の要素の並び(1.38A、W-2)。パターンが無ければ null。</summary>
    private static List<IUIAutomationElement>? Selection(IUIAutomationElement e)
    {
        if (e.GetCurrentPropertyValue(SelectionAvailableProp) is not true || e.GetCurrentPattern(SelectionPattern) is not IUIAutomationSelectionPattern sp) return null;
        var arr = sp.GetCurrentSelection();
        var list = new List<IUIAutomationElement>(arr?.Length ?? 0);
        for (int i = 0; i < (arr?.Length ?? 0); i++) list.Add(arr!.GetElement(i));
        return list;
    }

    /// <summary>
    /// 項目の名前(1.40A、W-9、[仮案-72])。要素の itemName: text なら項目の中の最初の文字の要素(Text)の Name(無ければ項目の Name)。
    /// オブジェクトにバインドした項目の Name は ToString() になるため(S-9)。
    /// </summary>
    /// <remarks>閉じたコンボの項目は中身(Text)が木に無いので Name(ToString)のまま。コンボ自身も選択の欄の文字を木に出さない(S-9)。</remarks>
    private string ItemNameOf(IUIAutomationElement item, ElementDef? def)
    {
        if (def?.ItemName == "text"
            && item.FindFirst(TreeScope.TreeScope_Descendants, _uia.CreatePropertyCondition(ControlTypeProp, 50020 /* Text */))?.GetCurrentPropertyValue(NameProp) is string tn
            && tn.Length > 0)
            return tn;
        return item.GetCurrentPropertyValue(NameProp) as string ?? "";
    }

    /// <summary>
    /// 表のセル(1.40A、W-10、spec 04 §4.2、[仮案-73])。列は番号か見出しの文字(Table パターンの列の見出し、無ければ Header の下の HeaderItem)。
    /// 行は番号なら Grid パターンの GetItem、名前なら行の項目(ItemNameOf)の中の、その列の GridItem。見つからなければ null。
    /// </summary>
    private IUIAutomationElement? CellOf(IUIAutomationElement grid, CellDef cd, ElementDef? def)
    {
        try
        {
            if (grid.GetCurrentPattern(GridPatternId) is not IUIAutomationGridPattern gp) return null;
            int col = ColumnIndex(grid, cd.Column);
            if (col < 0 || col >= gp.CurrentColumnCount) return null;
            if (int.TryParse(cd.Row, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int r))
                return r < gp.CurrentRowCount ? gp.GetItem(r, col) : null;
            var row = cd.Row.Length == 0 ? null : PickRow(grid, ItemPick.Of(cd.Row), def, "").Row;
            return row?.FindFirst(TreeScope.TreeScope_Descendants, _uia.CreateAndCondition(
                _uia.CreatePropertyCondition(GridItemAvailableProp, true), _uia.CreatePropertyCondition(GridItemColumnProp, col)));
        }
        catch (COMException) { return null; }
    }

    /// <summary>
    /// 1.68A([仮案-101]): 表・一覧の行を条件で 1 つ選ぶ。列があればその列のセルの文字(ValuePattern、無ければ Name)、無ければ項目の名前で見る。
    /// 見るのは UIA の木に出ている行だけ(仮想化で画面の外にある行は出ない)。
    /// </summary>
    private (IUIAutomationElement? Row, string? Error) PickRow(IUIAutomationElement grid, ItemPick pick, ElementDef? def, string where)
    {
        var rows = Children(grid);
        if (pick.Kind == "selected") return Selection(grid) is { Count: 1 } one ? (one[0], null) : (null, $"{Selection(grid)?.Count ?? 0} rows are selected in {where} (one is needed)");
        Func<IUIAutomationElement, string?> text = c => ItemNameOf(c, def);
        if (pick.Column is { } cn)
        {
            int col = ColumnIndex(grid, cn);
            if (col < 0) return (null, $"no column '{cn}' in {where}");
            var cond = _uia.CreateAndCondition(_uia.CreatePropertyCondition(GridItemAvailableProp, true), _uia.CreatePropertyCondition(GridItemColumnProp, col));
            rows = [.. rows.Where(c => c.FindFirst(TreeScope.TreeScope_Descendants, cond) is not null)]; // 見出しの行などを除く
            text = c => c.FindFirst(TreeScope.TreeScope_Descendants, cond) is { } cell
                ? (cell.GetCurrentPattern(ValuePattern) as IUIAutomationValuePattern)?.CurrentValue ?? cell.GetCurrentPropertyValue(NameProp) as string : null;
        }
        var texts = rows.Select(text).ToList();
        var (i, error) = pick.Pick(texts, where, strict: pick.Column is not null);
        return i < 0 ? (null, error is null ? null : Masks.Apply(error, _masks)) : (rows[i], null);
    }

    private int ColumnIndex(IUIAutomationElement grid, string column)
    {
        if (int.TryParse(column, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int c)) return c;
        var names = new List<string>();
        if (grid.GetCurrentPattern(TablePatternId) is IUIAutomationTablePattern tp && tp.GetCurrentColumnHeaders() is { Length: > 0 } hs)
            for (int i = 0; i < hs.Length; i++) names.Add(hs.GetElement(i).GetCurrentPropertyValue(NameProp) as string ?? "");
        else if (grid.FindFirst(TreeScope.TreeScope_Children, _uia.CreatePropertyCondition(ControlTypeProp, 50034 /* Header */)) is { } header)
        {
            var items = header.FindAll(TreeScope.TreeScope_Children, _uia.CreatePropertyCondition(ControlTypeProp, 50035 /* HeaderItem */));
            for (int i = 0; i < (items?.Length ?? 0); i++) names.Add(items.GetElement(i).GetCurrentPropertyValue(NameProp) as string ?? "");
        }
        return names.IndexOf(column);
    }

    /// <summary>要素自身か子孫の、最初の Toggle パターン(表のチェックボックスの列、1.40A)。</summary>
    private IUIAutomationTogglePattern? FirstToggle(IUIAutomationElement e)
    {
        if (e.GetCurrentPattern(TogglePattern) is IUIAutomationTogglePattern own) return own;
        return e.FindFirst(TreeScope.TreeScope_Descendants, _uia.CreatePropertyCondition(ToggleAvailableProp, true))?.GetCurrentPattern(TogglePattern) as IUIAutomationTogglePattern;
    }

    /// <summary>
    /// 表のセルを click するときの相手(1.69B)。チェックボックスがあればセルのまま(FirstToggle が切り替える)。無ければ中のボタン・リンク:
    /// 1 つならそれ、2 つ以上なら操作せず候補を出す、無ければセル自身。セル自身の Invoke は行の選択になり、中のボタンには届かない(S-9、WPF)。
    /// </summary>
    private IUIAutomationElement ButtonInCell(IUIAutomationElement cell, string key)
    {
        if (FirstToggle(cell) is not null) return cell;
        var kinds = _uia.CreateOrConditionFromArray(new[]
        {
            _uia.CreatePropertyCondition(ControlTypeProp, 50000), // Button
            _uia.CreatePropertyCondition(ControlTypeProp, 50005), // Hyperlink
            _uia.CreatePropertyCondition(ControlTypeProp, 50031), // SplitButton
        });
        var hits = cell.FindAll(TreeScope.TreeScope_Descendants, _uia.CreateAndCondition(kinds, _uia.CreatePropertyCondition(InvokeAvailableProp, true)));
        int n = hits?.Length ?? 0;
        if (n == 0) return cell;
        if (n == 1) return hits!.GetElement(0);
        var names = Enumerable.Range(0, Math.Min(n, 5)).Select(i => $"'{Mask(hits!.GetElement(i).GetCurrentPropertyValue(NameProp) as string, key)}'");
        throw new InvalidOperationException($"{n} buttons are in the cell {key} (one is needed): {string.Join(", ", names)}{(n > 5 ? ", ..." : "")}");
    }

    /// <summary>
    /// パスワード欄に文字があるか(1.38A、W-3)。Value が空でも Text パターンの文字(伏せ字)があれば入っている
    /// (WPF の PasswordBox は Value を常に空で返す、S-9)。文字そのものは送らない。
    /// </summary>
    private static bool PasswordFilled(IUIAutomationElement e)
    {
        if (!string.IsNullOrEmpty(e.GetCurrentPropertyValue(ValueProp) as string)) return true;
        if (e.GetCurrentPropertyValue(TextAvailableProp) is not true || e.GetCurrentPattern(TextPattern) is not IUIAutomationTextPattern tp) return false;
        return !string.IsNullOrEmpty(tp.DocumentRange.GetText(1));
    }

    private List<IUIAutomationElement> Children(IUIAutomationElement e)
    {
        var cond = _uia.CreateOrConditionFromArray(new[]
        {
            _uia.CreatePropertyCondition(ControlTypeProp, 50007), // ListItem
            _uia.CreatePropertyCondition(ControlTypeProp, 50029), // DataItem
            _uia.CreatePropertyCondition(ControlTypeProp, 50024), // TreeItem
        });
        // 1.40A: UIA の FindAll は、要素が消えかけている間(コンボの一覧が閉じる最中など)に null を返すことがある。
        // 1.39A までは NullReferenceException でその周期の読み取り全体が失われ、全部の値が null になった(S-9)
        var arr = e.FindAll(TreeScope.TreeScope_Children, cond);
        var list = new List<IUIAutomationElement>(arr?.Length ?? 0);
        for (int i = 0; i < (arr?.Length ?? 0); i++) list.Add(arr!.GetElement(i));
        return list;
    }


    private JsonNode? Mask(JsonNode? v) => TerminalRuntime.Mask(v, _masks);

    private JsonNode? Mask(string? v, string element)
    {
        if (v is null) return null;
        var masks = _config.Screens.Elements.GetValueOrDefault(element)?.Mask is { } m ? _masks.Concat(m).ToList() : _masks;
        return Masks.Apply(v, masks);
    }

    /// <summary>
    /// 操作する。1.36A(X-5、[仮案-59]): 要素が見つかり押せる(enabled)ようになるまで、wait まで 100ms ごとに探し直してから操作する
    /// (起動の直後など、窓は出たがまだ押せない間の操作で中断しない)。
    /// 1.37A(X-8、03 §3.1.4): UIA の呼び出しは専用のスレッドで行い、戻るか、対象に新しい窓が出るか、1 秒で返す(戻らなければ pending)。
    /// 1.37A(X-10): Win32 の button の要素は WM_COMMAND を送って押す(端末の win32Dialogs が要る)。
    /// </summary>
    public Task<ActResult> ActAsync(string action, string key, string? text, TimeSpan wait) => ActAsync(action, key, text, wait, null);

    /// <summary>1.45A(D-1): dialogWaits のダイアログが開いている間は、待ちの期限を「そのダイアログを見た時刻 + 上限」まで延ばす。</summary>
    public Task<ActResult> ActAsync(string action, string key, string? text, TimeSpan wait, IReadOnlyDictionary<string, TimeSpan>? dialogWaits) =>
        Task.Run(async () => await (await PrepareCoreAsync(action, key, text, wait, dialogWaits)).Call());

    /// <summary>
    /// 1.43A(N-3): 操作の準備。ActAsync と同じに要素を探し押せると確かめ(待ちと使い回しも同じ)、呼び出しは返す Call で行う。
    /// Win32 のボタン(X-10)は準備をせず、Call で探して押す。
    /// </summary>
    public Task<PreparedAct> PrepareAsync(string action, string key, string? text, TimeSpan wait) => PrepareAsync(action, key, text, wait, null);

    public Task<PreparedAct> PrepareAsync(string action, string key, string? text, TimeSpan wait, IReadOnlyDictionary<string, TimeSpan>? dialogWaits) =>
        Task.Run(() => PrepareCoreAsync(action, key, text, wait, dialogWaits));

    private async Task<PreparedAct> PrepareCoreAsync(string action, string key, string? text, TimeSpan wait, IReadOnlyDictionary<string, TimeSpan>? dialogWaits = null)
    {
        // 1.68A: ステップの row で行を決めた表のセル(キーに添えて届く)
        (key, var givenRow) = ItemPick.SplitKey(key);
        var def = _config.Screens.Elements.GetValueOrDefault(key);
        if (givenRow is not null)
        {
            if (def?.Cell is not { } given) throw new InvalidOperationException($"element {key} is not a table cell (row was given)");
            def = def.WithRow(givenRow.ToString());
        }
        if (def is { Button: int bid, In: string bin }) return new PreparedAct(0, null, false, () => PressButtonAsync(action, key, bid, bin, wait));

        var sw = System.Diagnostics.Stopwatch.StartNew();
        int tries = 0;
        IUIAutomationElement e;
        int pidNow;
        bool reused = false;
        string? waitedFor = null; // 1.44A: 押せない窓・隠れた主ウィンドウで待った理由(待った後に通ったらログに出す)
        var limit = wait;          // 1.45A(D-1): wait の扱いのダイアログが開いている間は延びる
        var seenAt = new Dictionary<string, TimeSpan>(StringComparer.Ordinal); // そのダイアログを待ちの中で最初に見た時点
        while (true)
        {
            string why;
            int? pid = _host.Id;
            IntPtr main;
            lock (_lock) main = _main;
            var wins = pid is null ? [] : ProcessHost.Windows(pid.Value);
            string DialogNote() => OpenDialog(wins, main) is { } d ? $" (dialog '{d}' is open)" : ""; // 1.44A(D-2)
            // 1.45A(D-1): wait の扱いのダイアログが開いていれば、期限を延ばす(押せない窓・隠れた主ウィンドウのときだけ効く。下)
            void ExtendFor(IntPtr except)
            {
                if (dialogWaits is null || OpenDialog(wins, except) is not { } od || !dialogWaits.TryGetValue(od, out var dw)) return;
                if (!seenAt.ContainsKey(od)) seenAt[od] = sw.Elapsed;
                if (seenAt[od] + dw > limit) limit = seenAt[od] + dw;
            }
            if (pid is null) why = "application is not running";
            else if (main == IntPtr.Zero) why = "main window not found";
            else if (Blocked(wins)) why = "target UI is blocked by a modal dialog"; // 1.37A: 前の操作のモーダルが開いている間は UIA を呼ばない
            else if (def?.In is null && !wins.Any(w => w.Handle == main) && ProcessHost.Alive(main, pid.Value))
            {
                why = waitedFor = $"main window is hidden{DialogNote()}"; // 1.44A(D-3): 隠れた主ウィンドウの要素は UIA の木に出ない。戻るまで待つ
                ExtendFor(main);
            }
            else
            {
                IUIAutomationElement? found = null;
                int foundPid = 0;
                bool enabled = false;
                IntPtr rootWindow = main;
                why = $"element not found: {key}{DialogNote()}";
                // 1.42A(N-2): 保持している要素(参照要素・先に探した要素・前の操作で見つけた要素)があれば、探さずに使う
                var held = Reusable(def) ? Held(key, pid.Value) : null;
                reused = held is not null;
                if (held is { } h) { found = h.Element; foundPid = pid.Value; enabled = h.Enabled; }
                else try
                {
                    IUIAutomationElement? root = _uia.ElementFromHandle(main);
                    if (def?.In is { } inId)
                    {
                        var dlg = DialogWindowFor(wins, main, inId);
                        rootWindow = dlg;
                        root = dlg == IntPtr.Zero ? null : _uia.ElementFromHandle(dlg);
                        if (root is null) why = $"element not found: {key} (dialog '{inId}' is not open)";
                    }
                    if (root is not null)
                        found = def is { All: true } allDef
                            ? (Container(root, allDef) is { } c ? FindAllUnder(c, allDef, key).FirstOrDefault()?.Element : null) // all の要素は最初の1つを操作する
                            : Resolve(root, [key]).GetValueOrDefault(key);
                    if (found is not null && def?.Cell is { } cd)
                    {
                        found = CellOf(found, cd, def); // 1.40A(W-10): 表の中のセル
                        if (found is null) why = $"element not found: {key} (cell row '{cd.Row}', column '{cd.Column}')";
                        else if (action == "click") found = ButtonInCell(found, key); // 1.69B: 行のボタン。押せるか(enabled)もボタンで見る
                    }
                    if (found is not null)
                    {
                        foundPid = (int)found.GetCurrentPropertyValue(PidProp);
                        enabled = (bool)found.GetCurrentPropertyValue(EnabledProp);
                        if (Reusable(def) && OwnedByTarget(foundPid, pid.Value)) lock (_lock) _elements[key] = found; // 1.42A(N-2): 次の操作で使い回す
                    }
                }
                catch (COMException) { found = null; } // 窓や要素が入れ替わった最中。探し直す
                if (found is null) { }
                else if (!OwnedByTarget(foundPid, pid!.Value)) throw new InvalidOperationException($"element {key} does not belong to the target application"); // 1.49A: 子孫プロセスの要素も可
                else if (!enabled) why = $"element not enabled: {key}{DialogNote()}";
                else if (DisabledWindowOf(found, wins, rootWindow) is var off && off != IntPtr.Zero)
                {
                    // 1.44A(D-0): モーダルの下の窓。人には押せないので、UIA で押せても押さない。窓が押せるようになるまで待つ
                    var d = OpenDialog(wins, off);
                    why = waitedFor = $"element not enabled: {key} (window '{Short(ProcessHost.Title(off))}' is disabled{(d is null ? "" : $" while dialog '{d}' is open")})";
                    ExtendFor(off);
                }
                else { e = found; pidNow = pid!.Value; break; }
            }
            if (sw.Elapsed >= limit) throw new InvalidOperationException(tries > 0 ? $"{why} (waited {sw.Elapsed.TotalSeconds:0.0}s)" : why);
            tries++;
            await Task.Delay(100);
        }
        int waited = tries > 0 ? (int)sw.ElapsedMilliseconds : 0;
        if (waitedFor is not null) AgentLog.Info($"{_config.Name}: {action} {key} waited {waited}ms: {waitedFor}");
        int findMs = (int)sw.ElapsedMilliseconds; // 1.41A(N-1)

        Action call = action switch
        {
            "click" => () =>
            {
                if (def?.Cell is not null && FirstToggle(e) is { } cellToggle) cellToggle.Toggle(); // 1.40A: チェックボックスの列は切り替える
                else InvokeNow(e, key);
            },
            "type" => () =>
            {
                if (e.GetCurrentPattern(ValuePattern) is not IUIAutomationValuePattern vp)
                {
                    // 1.39A(W-6): Slider など RangeValue だけの要素は、文字を数として設定する
                    if (e.GetCurrentPattern(RangeValuePattern) is not IUIAutomationRangeValuePattern rp) throw new InvalidOperationException($"element {key} does not accept text");
                    if (rp.CurrentIsReadOnly != 0) throw new InvalidOperationException($"element {key} is read-only");
                    if (!double.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var number))
                        throw new InvalidOperationException($"element {key} needs a number");
                    rp.SetValue(number);
                    return;
                }
                if (vp.CurrentIsReadOnly != 0) throw new InvalidOperationException($"element {key} is read-only"); // 1.38A(W-11)
                vp.SetValue(text ?? "");
            },
            "select" => () => SelectNow(e, key, text ?? "", add: false, def),
            "addSelect" => () => SelectNow(e, key, text ?? "", add: true, def),   // 1.39A(W-7、[仮案-71])
            "expand" or "collapse" => () =>                                    // 1.39A(W-6)
            {
                if (e.GetCurrentPattern(ExpandCollapsePattern) is not IUIAutomationExpandCollapsePattern ecp)
                    throw new InvalidOperationException($"element {key} cannot be {(action == "expand" ? "expanded" : "collapsed")}");
                if (action == "expand") ecp.Expand(); else ecp.Collapse();
            },
            _ => throw new ArgumentException($"unknown action '{action}'"),
        };
        int pidCall = pidNow;
        return new PreparedAct(waited, findMs, reused, async () => await CallAsync(action, key, call, pidCall, waited) with { FindMs = findMs, Reused = reused });
    }

    /// <summary>
    /// UIA の呼び出しを専用のスレッドで行う(1.37A、X-8、[仮案-64])。戻ればその結果(誤りは投げる)。
    /// 戻らないまま対象のプロセスに新しいトップレベルの窓が出たら、その窓をふさがりの窓にして pending で返す。1 秒で戻らなければ pending で返す。
    /// pending で返した呼び出しが後で戻ったら ActionDone を出す。UIA の時間切れで戻ったときは、開いた窓が閉じるまでふさがりを続ける。
    /// </summary>
    private async Task<ActResult> CallAsync(string action, string key, Action call, int pid, int waited)
    {
        var before = ProcessHost.Windows(pid).Select(w => w.Handle).ToHashSet();
        var done = new TaskCompletionSource<Exception?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var gate = new object();
        bool reportedPending = false, completed = false; // gate で守る: 戻ったことと pending で返したことを同時に決める
        var sw = System.Diagnostics.Stopwatch.StartNew();
        lock (_lock) _inFlight++;
        var t = new Thread(() =>
        {
            Exception? err = null;
            try { call(); }
            catch (Exception ex) { err = ex; }
            bool timedOut = err is COMException ce && ce.HResult == UiaTimeoutHResult;
            bool report;
            lock (gate) { completed = true; report = reportedPending; }
            lock (_lock)
            {
                _inFlight--;
                if (report) _pendingCalls--;
                if (!timedOut) _blockingWindow = IntPtr.Zero; // 戻った: 対象の UIA は動いている(窓が開いたままでも読める)
            }
            if (report)
            {
                var data = new JsonObject { ["action"] = action, ["key"] = key, ["ms"] = (long)sw.Elapsed.TotalMilliseconds };
                if (timedOut) data["timedOut"] = true;
                else if (err is not null) data["error"] = err.Message;
                AgentLog.Info($"{_config.Name}: pending {action} {key} returned after {sw.Elapsed.TotalSeconds:0.0}s{(timedOut ? " (UIA timeout)" : err is not null ? $" ({err.Message})" : "")}");
                ActionDone?.Invoke(data);
            }
            done.TrySetResult(err);
            Changed?.Invoke();
        }) { IsBackground = true, Name = $"act-{_config.Name}" };
        t.SetApartmentState(ApartmentState.MTA);
        t.Start();

        ProcessHost.Win? opened = null;
        TimeSpan openedAt = default;
        while (true)
        {
            await Task.WhenAny(done.Task, Task.Delay(20));
            bool isCompleted;
            lock (gate) isCompleted = completed;
            if (isCompleted)
            {
                if (await done.Task is { } err) throw err is COMException ? new InvalidOperationException($"{action} {key} failed: {err.Message}") : err;
                return new ActResult(waited, CallMs: (int)sw.ElapsedMilliseconds);
            }
            if (opened is null && ProcessHost.Windows(pid).FirstOrDefault(w => !before.Contains(w.Handle)) is { } w)
            {
                opened = w;
                openedAt = sw.Elapsed;
            }
            // 新しい窓が出てから 150ms 戻らない(普通の窓を開いてすぐ戻る操作を pending にしない)、または 1 秒
            if ((opened is not null && sw.Elapsed - openedAt >= TimeSpan.FromMilliseconds(150)) || sw.Elapsed >= PendingAfter)
            {
                lock (gate)
                {
                    if (completed) continue; // ちょうど戻った。次の周回で結果を返す
                    reportedPending = true;
                    lock (_lock)
                    {
                        _pendingCalls++;
                        if (opened is not null) _blockingWindow = opened.Handle;
                    }
                }
                string? window = opened is null ? null : Win32Dialogs.Describe(opened.Handle);
                AgentLog.Info($"{_config.Name}: {action} {key} has not returned after {sw.Elapsed.TotalMilliseconds:0}ms{(window is null ? "" : $"; window opened: {window}")} -> pending");
                Changed?.Invoke();
                return new ActResult(waited, Pending: true, Window: window, CallMs: (int)sw.ElapsedMilliseconds);
            }
        }
    }

    /// <summary>
    /// 選ぶ(1.39A、W-7、spec 04 §4.4)。項目は SelectionItem を持つ子(無ければ子孫)から名前で探し、無ければ ItemContainer で探して
    /// 仮想化の項目を Realize する。" > " でつないだ経路は途中の項目を開く(ツリー)[仮案-70]。add は今の選択を残して足す [仮案-71]。
    /// 入れ物が開けるもの(コンボ)は開いてから選び、選んだら閉じる。
    /// </summary>
    private void SelectNow(IUIAutomationElement e, string key, string text, bool add, ElementDef? def)
    {
        var pick = ItemPick.Parse(text); // 1.68A: 条件では " > " の経路は使わない
        var parts = pick is null ? text.Split(" > ") : [text];
        bool opened = false;
        if (e.GetCurrentPattern(ExpandCollapsePattern) is IUIAutomationExpandCollapsePattern ec) { try { ec.Expand(); opened = true; } catch (COMException) { } }
        try
        {
            var scope = e;
            for (int i = 0; i < parts.Length; i++)
            {
                string where = parts.Length > 1 ? $"{key} (path '{text}')" : key;
                var item = pick is not null ? PickItem(scope, pick, wait: opened, def, key) : FindItem(scope, parts[i], wait: i > 0 || opened, def) ?? throw new InvalidOperationException(NotFound(scope, parts[i], where, def));
                if (i < parts.Length - 1)
                {
                    if (item.GetCurrentPattern(ExpandCollapsePattern) is not IUIAutomationExpandCollapsePattern iec) throw new InvalidOperationException($"item '{parts[i]}' in {where} cannot be expanded");
                    iec.Expand();
                    scope = item;
                    continue;
                }
                if (item.GetCurrentPattern(SelectionItemPattern) is not IUIAutomationSelectionItemPattern sp) throw new InvalidOperationException($"item '{parts[i]}' cannot be selected");
                if (add) sp.AddToSelection(); else sp.Select();
            }
        }
        finally
        {
            if (opened && e.GetCurrentPattern(ExpandCollapsePattern) is IUIAutomationExpandCollapsePattern ec2) { try { ec2.Collapse(); } catch (COMException) { } }
        }
    }

    /// <summary>
    /// 1.68A([仮案-101]): 選べる項目を条件で 1 つ選ぶ。ItemContainer があれば、仮想化で木に出ていない項目もたどって名前を見る(複数当たるかを確かめるため)。
    /// wait: 開いた直後なので、当たるまで 0.5 秒待つ。
    /// </summary>
    private IUIAutomationElement PickItem(IUIAutomationElement scope, ItemPick pick, bool wait, ElementDef? def, string where)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (true)
        {
            string? error;
            if (pick.Column is not null || pick.Kind == "selected")
            {
                (var row, error) = PickRow(scope, pick, def, where);
                if (row is not null) return row;
            }
            else
            {
                var items = new List<IUIAutomationElement>();
                if (scope.GetCurrentPattern(ItemContainerPattern) is IUIAutomationItemContainerPattern ic)
                    try
                    {
                        // 属性 0 = 条件なし: 前の項目の次を順に返す
                        for (IUIAutomationElement? p = null; items.Count < 5000 && ic.FindItemByProperty(p!, 0, null) is { } next; p = next) items.Add(next);
                    }
                    catch (COMException) { items.Clear(); }
                    catch (ArgumentException) { items.Clear(); }
                if (items.Count == 0)
                {
                    var selectable = _uia.CreatePropertyCondition(SelectionItemAvailableProp, true);
                    foreach (var kind in new[] { TreeScope.TreeScope_Children, TreeScope.TreeScope_Descendants })
                    {
                        var arr = scope.FindAll(kind, selectable);
                        for (int i = 0; i < (arr?.Length ?? 0); i++) items.Add(arr!.GetElement(i));
                        if (items.Count > 0) break;
                    }
                }
                (int at, error) = pick.Pick([.. items.Select(x => (string?)ItemNameOf(x, def))], where);
                if (at >= 0)
                {
                    if (items[at].GetCurrentPattern(VirtualizedItemPattern) is IUIAutomationVirtualizedItemPattern vi) vi.Realize();
                    return items[at];
                }
            }
            if (!wait || sw.ElapsedMilliseconds >= 500) throw new InvalidOperationException(Masks.Apply(error ?? "no item", _masks));
            Thread.Sleep(50);
        }
    }

    /// <summary>選べる項目(SelectionItem を持つ)を名前で探す。子 → 子孫 → ItemContainer(仮想化なら Realize)。wait: 開いた直後なので 0.5 秒まで待つ。</summary>
    private IUIAutomationElement? FindItem(IUIAutomationElement scope, string name, bool wait, ElementDef? def)
    {
        var cond = _uia.CreateAndCondition(_uia.CreatePropertyCondition(NameProp, name), _uia.CreatePropertyCondition(SelectionItemAvailableProp, true));
        var selectable = _uia.CreatePropertyCondition(SelectionItemAvailableProp, true);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (true)
        {
            if (def?.ItemName == "text")
            {
                // 1.40A(W-9): 項目の名前は中の最初の文字。子 → 子孫の順に、選べる項目の名前を比べる
                foreach (var scopeKind in new[] { TreeScope.TreeScope_Children, TreeScope.TreeScope_Descendants })
                {
                    var arr = scope.FindAll(scopeKind, selectable);
                    for (int i = 0; i < (arr?.Length ?? 0); i++)
                        if (ItemNameOf(arr!.GetElement(i), def) == name) return arr.GetElement(i);
                }
            }
            var item = scope.FindFirst(TreeScope.TreeScope_Children, cond) ?? scope.FindFirst(TreeScope.TreeScope_Descendants, cond);
            if (item is not null) return item;
            if (scope.GetCurrentPattern(ItemContainerPattern) is IUIAutomationItemContainerPattern ic)
            {
                try
                {
                    var found = ic.FindItemByProperty(null!, NameProp, name);
                    if (found is not null)
                    {
                        if (found.GetCurrentPattern(VirtualizedItemPattern) is IUIAutomationVirtualizedItemPattern vi) vi.Realize();
                        return found;
                    }
                }
                catch (COMException) { }
            }
            if (!wait || sw.ElapsedMilliseconds >= 500) return null;
            Thread.Sleep(50);
        }
    }

    /// <summary>
    /// 項目が見つからないときの文。名前の同じ選べない要素があればそう書き、今ある選べる項目の名前を 5 つまで添える
    /// (オブジェクトの項目の名前は ToString になる、S-9。添えた名前で気づける)。名前にはマスクをかける。
    /// </summary>
    private string NotFound(IUIAutomationElement scope, string name, string where, ElementDef? def)
    {
        var arr = scope.FindAll(TreeScope.TreeScope_Descendants, _uia.CreatePropertyCondition(SelectionItemAvailableProp, true));
        var names = new List<string>();
        for (int i = 0; i < Math.Min(arr?.Length ?? 0, 5); i++) names.Add(Masks.Apply(ItemNameOf(arr!.GetElement(i), def), _masks));
        string items = names.Count == 0 ? "" : $"; items: {string.Join(", ", names.Select(n => $"'{n}'"))}{((arr?.Length ?? 0) > 5 ? ", …" : "")}";
        return scope.FindFirst(TreeScope.TreeScope_Descendants, _uia.CreatePropertyCondition(NameProp, name)) is not null
            ? $"item '{name}' in {where} cannot be selected (an element with that name is not a list item{items})"
            : $"item '{name}' not found in {where}{(items.Length > 0 ? $" ({items[2..]})" : "")}";
    }

    /// <summary>UIA の時間切れ(UIA_E_TIMEOUT)。</summary>
    private const int UiaTimeoutHResult = unchecked((int)0x80131505);

    /// <summary>押す(呼び出しのスレッドの中で)。Invoke、無ければ Toggle / SelectionItem / LegacyIAccessible の既定の動作。</summary>
    private static void InvokeNow(IUIAutomationElement e, string key)
    {
        if (e.GetCurrentPattern(InvokePattern) is IUIAutomationInvokePattern ip) ip.Invoke();
        else if (e.GetCurrentPattern(TogglePattern) is IUIAutomationTogglePattern tp) tp.Toggle();
        else if (e.GetCurrentPattern(SelectionItemPattern) is IUIAutomationSelectionItemPattern sp) sp.Select();
        else if (e.GetCurrentPattern(LegacyPattern) is IUIAutomationLegacyIAccessiblePattern lp) lp.DoDefaultAction();
        else throw new InvalidOperationException($"element {key} cannot be clicked");
    }

    /// <summary>
    /// 標準のダイアログのボタンを押す(1.37A、X-10、決定 2.7-6)。端末の win32Dialogs が要る。ボタンが現れて押せるまで wait まで待つ。
    /// </summary>
    private async Task<ActResult> PressButtonAsync(string action, string key, int id, string dialogId, TimeSpan wait)
    {
        if (action != "click") throw new InvalidOperationException($"element {key} is a dialog button: only click works");
        if (!_config.Win32Dialogs) throw new InvalidOperationException($"win32 dialog buttons are not allowed on terminal '{_config.Name}' (win32Dialogs)");
        var sw = System.Diagnostics.Stopwatch.StartNew();
        int tries = 0;
        while (true)
        {
            string why;
            int? pid = _host.Id;
            IntPtr main;
            lock (_lock) main = _main;
            if (pid is null) why = "application is not running";
            else
            {
                var dlg = DialogWindowFor(ProcessHost.Windows(pid.Value), main, dialogId);
                var b = dlg == IntPtr.Zero ? null : Win32Dialogs.Button(dlg, id);
                if (dlg == IntPtr.Zero) why = $"element not found: {key} (dialog '{dialogId}' is not open)";
                else if (b is null) why = $"element not found: {key} (no button {id} in the dialog)";
                else if (!b.Visible || !b.Enabled) why = $"element not enabled: {key}";
                else
                {
                    int findMs = (int)sw.ElapsedMilliseconds; // 1.41A(N-1)
                    var described = Win32Dialogs.Describe(dlg);
                    Win32Dialogs.Press(dlg, pid.Value, id, key);
                    int waitedMs = tries > 0 ? (int)sw.ElapsedMilliseconds : 0;
                    // PostMessage はすぐ戻る。ダイアログが閉じるまで(2 秒まで)待ってから返す。待たないと、続けて開く次のダイアログ
                    // (WinForms の入力の変更が 2 回起きる形、S-8 j)への操作が、閉じかけの同じダイアログに届く
                    var closeSw = System.Diagnostics.Stopwatch.StartNew();
                    while (closeSw.Elapsed < TimeSpan.FromSeconds(2) && ProcessHost.Windows(pid.Value).Any(w => w.Handle == dlg)) await Task.Delay(20);
                    bool closed = !ProcessHost.Windows(pid.Value).Any(w => w.Handle == dlg);
                    AgentLog.Info($"{_config.Name}: pressed {key} (button {id} of {described}) by WM_COMMAND; dialog {(closed ? $"closed after {closeSw.ElapsedMilliseconds}ms" : "still open after 2s")}");
                    Changed?.Invoke();
                    return new ActResult(waitedMs, Method: "win32", FindMs: findMs, CallMs: (int)(sw.ElapsedMilliseconds - findMs));
                }
            }
            if (sw.Elapsed >= wait) throw new InvalidOperationException(tries > 0 ? $"{why} (waited {sw.Elapsed.TotalSeconds:0.0}s)" : why);
            tries++;
            await Task.Delay(100);
        }
    }

    private void OnWindowOpened(IUIAutomationElement sender)
    {
        try
        {
            int? pid = _host.Id;
            if (pid is null || sender.CachedProcessId != pid) return;
            IntPtr hwnd = sender.CachedNativeWindowHandle;
            if (hwnd == IntPtr.Zero) return; // ウィンドウそのものではない要素
            if (ProcessHost.IsHelper(hwnd)) return; // 疑似コンソールなどの補助ウィンドウ(1.28B、見張りと同じ一覧)
            // タイトルはウィンドウから読む(ポーリングと同じ)。UIA の Name は、WPF では中身の文字のことがある
            AnnounceDialog(hwnd, ProcessHost.Title(hwnd));
        }
        catch (Exception e)
        {
            AgentLog.Warn($"{_config.Name}: window-opened event dropped: {e.GetType().Name}: {e.Message}");
        }
    }

    public List<string> DrainTransientDialogs()
    {
        var list = new List<string>();
        while (_transient.TryDequeue(out var d)) list.Add(d);
        return list;
    }

    public List<LogLine> DrainLogs() => [];

    public Task<JsonNode?> ScreenshotAsync() => Task.Run<JsonNode?>(() =>
    {
        int? pid = _host.Id;
        var images = new JsonArray();
        if (pid is not null)
            foreach (var w in ProcessHost.Windows(pid.Value, includePopups: true)) // 1.38A: 開いているコンボの一覧・メニューも写す
                if (Capture(w.Handle) is { } png) images.Add(new JsonObject { ["title"] = w.Title, ["png"] = Convert.ToBase64String(png) });
        return new JsonObject { ["images"] = images };
    });

    public Task<JsonNode?> TreeAsync() => Task.Run<JsonNode?>(() =>
    {
        int? pid = _host.Id;
        var windows = new JsonArray();
        if (pid is null) return new JsonObject { ["windows"] = windows };
        if (Blocked(ProcessHost.Windows(pid.Value))) throw new InvalidOperationException("target UI is blocked by a modal dialog"); // 1.37A: UIA が止まっている
        var cache = _uia.CreateCacheRequest();
        foreach (var p in new[] { ControlTypeProp, AutomationIdProp, NameProp, ClassNameProp, EnabledProp, OffscreenProp, PasswordProp, ValueProp, ValueAvailableProp })
            cache.AddProperty(p);
        cache.TreeScope = TreeScope.TreeScope_Subtree;
        cache.AutomationElementMode = AutomationElementMode.AutomationElementMode_None;
        foreach (var w in ProcessHost.Windows(pid.Value))
        {
            try { windows.Add(Node(_uia.ElementFromHandle(w.Handle).BuildUpdatedCache(cache))); }
            catch (COMException) { }
        }
        return new JsonObject { ["windows"] = windows };
    });

    private JsonObject Node(IUIAutomationElement e)
    {
        bool password = e.GetCachedPropertyValue(PasswordProp) is true;
        string? value = e.GetCachedPropertyValue(ValueAvailableProp) is true ? e.GetCachedPropertyValue(ValueProp) as string : null;
        if (password) value = string.IsNullOrEmpty(value) ? "empty" : "filled";
        var o = new JsonObject
        {
            ["type"] = ControlTypes.Name(e.GetCachedPropertyValue(ControlTypeProp) is int ct ? ct : 0),
            ["id"] = e.GetCachedPropertyValue(AutomationIdProp) as string,
            ["name"] = e.GetCachedPropertyValue(NameProp) is string n ? Masks.Apply(n, _masks) : null,
            ["class"] = e.GetCachedPropertyValue(ClassNameProp) as string,
            ["enabled"] = e.GetCachedPropertyValue(EnabledProp) is true,
            ["offscreen"] = e.GetCachedPropertyValue(OffscreenProp) is true,
        };
        if (value is not null) o["value"] = Masks.Apply(value, _masks);
        var kids = e.GetCachedChildren();
        if (kids is not null && kids.Length > 0)
        {
            var arr = new JsonArray();
            for (int i = 0; i < kids.Length; i++) arr.Add(Node(kids.GetElement(i)));
            o["children"] = arr;
        }
        return o;
    }

    [DllImport("user32.dll")] private static extern bool PrintWindow(IntPtr hwnd, IntPtr hdc, uint flags);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }

    private static byte[]? Capture(IntPtr hwnd)
    {
        if (!GetWindowRect(hwnd, out var r) || r.Right <= r.Left || r.Bottom <= r.Top) return null;
        using var bmp = new Bitmap(r.Right - r.Left, r.Bottom - r.Top);
        using (var g = Graphics.FromImage(bmp))
        {
            IntPtr hdc = g.GetHdc();
            try { PrintWindow(hwnd, hdc, 2 /* PW_RENDERFULLCONTENT */); }
            finally { g.ReleaseHdc(hdc); }
            // WPF(GPU 描画)のウィンドウは PrintWindow で中身が黒くなることがある。そのときは画面からその範囲を写す
            // (他のウィンドウに隠れていればそれも写る)
            if (AllBlack(bmp)) g.CopyFromScreen(r.Left, r.Top, 0, 0, bmp.Size);
        }
        using var ms = new MemoryStream();
        bmp.Save(ms, ImageFormat.Png);
        return ms.ToArray();
    }

    /// <summary>タイトルバーより下の中身が、格子状に見た点ですべて黒か。</summary>
    private static bool AllBlack(Bitmap bmp)
    {
        for (int y = bmp.Height / 3; y < bmp.Height - 2; y += Math.Max(1, bmp.Height / 8))
            for (int x = 4; x < bmp.Width - 4; x += Math.Max(1, bmp.Width / 8))
            {
                var c = bmp.GetPixel(x, y);
                if (c.R > 8 || c.G > 8 || c.B > 8) return false;
            }
        return true;
    }

    public void Dispose()
    {
        _disposed = true;
        if (_handler is not null)
        {
            try { _uia.RemoveAutomationEventHandler(WindowOpenedEvent, _uia.GetRootElement(), _handler); } catch { }
        }
        _host.Dispose();
    }
}

/// <summary>ウィンドウが開いたイベントの受け手(UIA の COM から呼ばれる)。</summary>
[ComVisible(true)]
public sealed class WindowOpenedHandler(Action<IUIAutomationElement> callback) : IUIAutomationEventHandler
{
    public void HandleAutomationEvent(IUIAutomationElement sender, int eventId) => callback(sender);
}

static class ControlTypes
{
    private static readonly Dictionary<int, string> Names = new()
    {
        [50000] = "Button", [50001] = "Calendar", [50002] = "CheckBox", [50003] = "ComboBox", [50004] = "Edit", [50005] = "Hyperlink",
        [50006] = "Image", [50007] = "ListItem", [50008] = "List", [50009] = "Menu", [50010] = "MenuBar", [50011] = "MenuItem",
        [50012] = "ProgressBar", [50013] = "RadioButton", [50014] = "ScrollBar", [50015] = "Slider", [50016] = "Spinner",
        [50017] = "StatusBar", [50018] = "Tab", [50019] = "TabItem", [50020] = "Text", [50021] = "ToolBar", [50022] = "ToolTip",
        [50023] = "Tree", [50024] = "TreeItem", [50025] = "Custom", [50026] = "Group", [50027] = "Thumb", [50028] = "DataGrid",
        [50029] = "DataItem", [50030] = "Document", [50031] = "SplitButton", [50032] = "Window", [50033] = "Pane", [50034] = "Header",
        [50035] = "HeaderItem", [50036] = "Table", [50037] = "TitleBar", [50038] = "Separator",
    };

    public static string Name(int id) => Names.GetValueOrDefault(id, id.ToString());

    /// <summary>操作の対象になる種類(lint-ids で AutomationId が要る)。</summary>
    public static readonly HashSet<string> Interactive = ["Button", "CheckBox", "ComboBox", "Edit", "Hyperlink", "List", "RadioButton", "Slider", "Spinner", "Tab", "Tree", "DataGrid", "SplitButton", "MenuItem"];
}
