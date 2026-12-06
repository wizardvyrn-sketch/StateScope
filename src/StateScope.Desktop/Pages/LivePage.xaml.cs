using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using StateScope.Core.Judging;
using StateScope.Host;

namespace StateScope.Desktop.Pages;

/// <summary>
/// ライブ(spec 10 §10.5.3): エージェントにつないで、端末ごとの今の状態(プロセス、画面、ダイアログ、モデルの該当状態、値)を見せる。
/// シナリオは流さず、記録も判定もしない。エージェントは同時に1接続だけ([仮案-15])なので、実行中は使えない。
/// 「端末を設定」はエージェントの設定を system.yaml の内容で置き換える(エージェントが前に起動したアプリは閉じる)ので確認を取る。
/// </summary>
public partial class LivePage : UserControl, IPage
{
    private readonly ObservableCollection<TerminalCard> _cards = new();
    private readonly DispatcherTimer _refresh = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private volatile bool _dirty;
    private bool _busy;

    public LivePage()
    {
        InitializeComponent();
        Cards.ItemsSource = _cards;
        _refresh.Tick += (_, _) => { if (_dirty) { _dirty = false; Render(); } };
        AppState.Changed += UpdateButtons;
    }

    public void OnShown()
    {
        BuildCards();
        Render();
        UpdateButtons();
    }

    private void BuildCards()
    {
        var defs = AppState.Defs;
        var names = defs?.System.Terminals.Keys.ToList() ?? [];
        if (_cards.Select(c => c.Name).SequenceEqual(names)) return;
        _cards.Clear();
        foreach (var n in names)
        {
            var t = defs!.System.Terminals[n];
            _cards.Add(new TerminalCard(n, $"{t.Adapter.ToUpperInvariant()} // {t.Agent.ToUpperInvariant()}"));
        }
        EmptyText.Visibility = _cards.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateButtons()
    {
        bool live = AppState.Live is not null;
        ConnectButton.IsEnabled = !live && !_busy && !AppState.Running && AppState.Defs is not null;
        DisconnectButton.IsEnabled = live && !_busy;
        ConfigureButton.IsEnabled = live && !_busy;
        foreach (var c in _cards) c.SetOperable(live && !_busy);
        if (!live)
        {
            _refresh.Stop();
            AgentText.Text = AppState.Running ? Loc.T("live.running") : Loc.T("live.notConnected");
            AgentText.Foreground = (Brush)FindResource("Muted");
            foreach (var c in _cards) c.Clear();
        }
    }

    // ------------------------------------------------------------ 接続

    private async void OnConnect(object sender, RoutedEventArgs e)
    {
        if (AppState.Defs is not { } defs || AppState.Running) return;
        if (!File.Exists(defs.Resolve(defs.System.TokenFile)))
        {
            ThemedDialog.Show(Window.GetWindow(this), Loc.T("live.connect"), Loc.T("setup.tokenMissing"), ThemedDialog.Kind.Error);
            return;
        }
        BuildCards();
        var live = new LiveSession(defs);
        live.Changed += () => _dirty = true;
        AppState.Live = live;
        await Busy(async () =>
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            int n = await live.ConnectAsync(cts.Token);
            if (n == 0)
            {
                ShowAgents(live);
                await AppState.StopLiveAsync();
                ThemedDialog.Show(Window.GetWindow(this), Loc.T("live.connect"), Loc.T("live.noAgent") + "\n" + AgentLines(live), ThemedDialog.Kind.Error);
                return;
            }
            _refresh.Start();
            Render();
        });
    }

    private async void OnDisconnect(object sender, RoutedEventArgs e) => await Busy(AppState.StopLiveAsync);

    private async void OnConfigure(object sender, RoutedEventArgs e)
    {
        if (AppState.Live is not { } live) return;
        if (!ThemedDialog.Confirm(Window.GetWindow(this), Loc.T("live.configure"), Loc.T("live.configureConfirm"))) return;
        await Busy(async () =>
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            await live.ConfigureAsync(cts.Token);
        });
    }

    private async void OnLaunch(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: TerminalCard c } || AppState.Live is not { } live) return;
        await Busy(async () =>
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(70));
            await live.LaunchAsync(c.Name, cts.Token);
        });
    }

    private async void OnClose(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: TerminalCard c } || AppState.Live is not { } live) return;
        await Busy(async () =>
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            await live.CloseAsync(c.Name, cts.Token);
        });
    }

    /// <summary>今の画面でセレクタとモデルの状態を確かめる(statescope check と同じ)。結果はダイアログで見せる。</summary>
    private async void OnCheck(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: TerminalCard c } || AppState.Live is not { } live) return;
        await Busy(async () =>
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(35));
            var text = await live.InspectAsync(c.Name, cts.Token);
            ThemedDialog.Show(Window.GetWindow(this), Loc.T("live.check") + " — " + c.Name, text, ThemedDialog.Kind.Info);
        });
    }

    /// <summary>操作中はボタンを止め、失敗はダイアログで見せる(画面は落とさない)。</summary>
    private async Task Busy(Func<Task> work)
    {
        _busy = true;
        UpdateButtons();
        try { await work(); }
        catch (Exception ex) when (ex is AgentException or IOException or OperationCanceledException or System.Net.WebSockets.WebSocketException)
        {
            ThemedDialog.Show(Window.GetWindow(this), Loc.T("live.heading"), ex.Message, ThemedDialog.Kind.Error);
        }
        finally
        {
            _busy = false;
            UpdateButtons();
            Render();
        }
    }

    // ------------------------------------------------------------ 表示

    private void Render()
    {
        if (AppState.Live is not { } live) return;
        ShowAgents(live);
        var snap = live.Snapshot();
        foreach (var c in _cards)
        {
            // 状態を1つも持たない端末(禁止状態だけ)は、判定と同じく「当てはまる状態」を見ない
            bool modeled = AppState.Defs?.Model.Terminals.TryGetValue(c.Name, out var tm) == true && tm!.States.Count > 0;
            if (snap.TryGetValue(c.Name, out var s)) c.Update(s, modeled, live.MatchedState(c.Name, s));
            else c.Clear();
        }
    }

    private void ShowAgents(LiveSession live)
    {
        AgentText.Text = AgentLines(live);
        bool allOk = live.AgentStatus.Count > 0 && live.AgentStatus.Values.All(v => v == "connected");
        AgentText.Foreground = (Brush)FindResource(allOk ? "Reactor" : "Amber");
    }

    private static string AgentLines(LiveSession live)
    {
        var defs = AppState.Defs;
        return string.Join("\n", live.AgentStatus.Select(kv =>
            $"{kv.Key.ToUpperInvariant()} @ {defs?.System.Agents.GetValueOrDefault(kv.Key)?.Address ?? "?"} // {(kv.Value == "connected" ? "LINKED" : kv.Value)}"));
    }
}

/// <summary>端末1つのカード。</summary>
public sealed class TerminalCard(string name, string summary) : Notifier
{
    private string _process = "--", _screen = "--", _dialog = "--", _matched = "--", _values = "";
    private bool _hasState, _isMatched, _operable, _modeled;

    public string Name { get; } = name;
    public string Summary { get; } = summary;
    public string Process => _process;
    public string Screen => _screen;
    public string Dialog => _dialog;
    public string Matched => _matched;
    public string ValuesText => _values;
    public bool CanOperate => _operable;

    private static Brush R(string key) => (Brush)Application.Current.FindResource(key);

    public Brush Lamp => !_hasState ? R("Steel") : _process == "running" ? R("Reactor") : R("Amber");
    public Brush Edge => _hasState && _process == "running" ? R("Steel") : R("Hairline");
    public Brush MatchedBrush => !_hasState || !_modeled ? R("Muted") : _isMatched ? R("Reactor") : R("Amber");

    /// <param name="modeled">モデルにこの端末があるか(無ければ「当てはまる状態」は出さない)。</param>
    public void Update(TermState s, bool modeled, string? matched)
    {
        _hasState = true;
        _process = s.Process ?? "--";
        _screen = s.Screen ?? "--";
        _dialog = s.Dialog ?? "--";
        _modeled = modeled;
        _isMatched = matched is not null;
        bool running = s.Process is null or "running";
        _matched = !modeled ? "NO STATE MODEL" : !running ? "--" : matched ?? "UNDEFINED";
        if (!running) _modeled = false; // 色を落とす(止まっているアプリの状態は判断しない)
        _values = string.Join("\n", s.Values
            .Where(kv => kv.Key != "process.state")
            .OrderBy(kv => kv.Key, StringComparer.Ordinal)
            .Select(kv => $"{kv.Key} = {Show(kv.Value)}"));
        RaiseAll();
    }

    /// <summary>値の表示(文字列は \u エスケープせずにそのまま)。</summary>
    private static string Show(System.Text.Json.Nodes.JsonNode? v) =>
        v is null ? "null"
        : v is System.Text.Json.Nodes.JsonValue jv && jv.TryGetValue<string>(out var s) ? $"\"{s}\""
        : v.ToJsonString();

    public void Clear()
    {
        if (!_hasState && _values.Length == 0) return;
        _hasState = false;
        _process = _screen = _dialog = _matched = "--";
        _values = "";
        RaiseAll();
    }

    public void SetOperable(bool on)
    {
        _operable = on;
        Raise(nameof(CanOperate));
    }

    private void RaiseAll()
    {
        foreach (var n in new[] { nameof(Process), nameof(Screen), nameof(Dialog), nameof(Matched), nameof(ValuesText), nameof(Lamp), nameof(Edge), nameof(MatchedBrush) }) Raise(n);
    }
}
