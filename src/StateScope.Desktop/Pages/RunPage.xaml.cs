using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using StateScope.Core;
using StateScope.Core.Definitions;
using StateScope.Core.Judging;
using StateScope.Core.Records;
using StateScope.Host;

namespace StateScope.Desktop.Pages;

/// <summary>
/// 実行(spec 10 §10.5.2): シナリオを選んで流し、進捗(シナリオごとの状態・今のステップ)とホストの出力を見せ、
/// 終わったら判定結果とレポートを開く。実行は CLI の <c>run</c> と同じ <see cref="Runner"/> を使う(画面専用の実行経路は作らない)。
/// </summary>
public partial class RunPage : UserControl, IPage
{
    private readonly ObservableCollection<ScenarioPick> _picks = new();
    private readonly ObservableCollection<ScenarioProgress> _progress = new();
    private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private CancellationTokenSource? _cts;
    private string? _runDir;
    private RunJudgement? _last;

    public RunPage()
    {
        InitializeComponent();
        ScenarioList.ItemsSource = _picks;
        ProgressList.ItemsSource = _progress;
        _clock.Tick += (_, _) => { foreach (var p in _progress) p.Tick(); };
        Loc.Changed += () =>
        {
            foreach (var p in _progress) p.Refresh();
            if (_last is not null && _cts is null) ShowResult(_last); // 結果の文を今の言語で出し直す
        };
        AppState.Changed += () => { if (!AppState.Running) LoadScenarios(); };
    }

    public void OnShown()
    {
        EnvBox.Text = AppState.Settings.RunEnv;
        AttachBox.Text = AppState.Settings.RunAttach;
        LoadScenarios();
    }

    private void LoadScenarios()
    {
        if (_cts is not null) return; // 実行中は選択を変えない
        var keep = _picks.Where(p => !p.Selected).Select(p => p.Id).ToHashSet();
        _picks.Clear();
        foreach (var s in AppState.Defs?.Scenarios ?? [])
            _picks.Add(new ScenarioPick { Id = s.Scenario, Title = s.Title ?? "", Selected = !s.Skip && !keep.Contains(s.Scenario) });
        RunButton.IsEnabled = AppState.Defs is not null;
    }

    private void OnAll(object sender, RoutedEventArgs e) { foreach (var p in _picks) p.Selected = true; }
    private void OnNone(object sender, RoutedEventArgs e) { foreach (var p in _picks) p.Selected = false; }

    // ------------------------------------------------------------ 実行

    private async void OnRun(object sender, RoutedEventArgs e)
    {
        var owner = Window.GetWindow(this);
        // 実行時の環境変数を保存して、定義を読み直す(${env:...} を置き換えるため)
        AppState.Settings.RunEnv = EnvBox.Text;
        AppState.Settings.RunAttach = AttachBox.Text;
        AppState.Settings.Save();
        AppState.Reload();
        if (AppState.Defs is not { } defs)
        {
            ThemedDialog.Show(owner, Loc.T("run.heading"), AppState.LoadError ?? Loc.T("setup.chooseDefs"), ThemedDialog.Kind.Error);
            return;
        }
        var errors = defs.Validate();
        if (errors.Count > 0)
        {
            ThemedDialog.Show(owner, Loc.T("setup.validate"), string.Join("\n", errors.Take(20)), ThemedDialog.Kind.Error);
            return;
        }
        var only = _picks.Where(p => p.Selected).Select(p => p.Id).ToList();
        if (only.Count == 0)
        {
            ThemedDialog.Show(owner, Loc.T("run.heading"), Loc.T("run.noneSelected"), ThemedDialog.Kind.Warn);
            return;
        }
        if (!File.Exists(defs.Resolve(defs.System.TokenFile)))
        {
            ThemedDialog.Show(owner, Loc.T("run.heading"), Loc.T("setup.tokenMissing"), ThemedDialog.Kind.Error);
            return;
        }
        // エージェントは同時に1接続だけ([仮案-15])。ライブ表示を切ってから実行する。
        if (AppState.Live is not null)
        {
            if (!ThemedDialog.Confirm(owner, Loc.T("run.heading"), Loc.T("run.stopLive"))) return;
            await AppState.StopLiveAsync();
        }

        bool triage = TriageBox.IsChecked == true;
        _progress.Clear();
        foreach (var id in only)
            _progress.Add(new ScenarioProgress(id, defs.Scenarios.First(s => s.Scenario == id).Title ?? ""));
        ConsoleBox.Clear();
        SetBanner(null, Loc.T("run.running"));
        ReportButton.IsEnabled = FolderButton.IsEnabled = false;
        _runDir = null;
        _last = null;

        _cts = new CancellationTokenSource();
        RunButton.IsEnabled = false;
        StopButton.IsEnabled = true;
        ScenarioList.IsHitTestVisible = false; // 無効にすると文字が読めなくなるので、触れないだけにする
        AppState.SetRunning(true);
        _clock.Start();

        var console = new LineWriter(line => Dispatcher.BeginInvoke(() => AppendConsole(line)));
        var attach = AttachBox.Text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        var options = new RunOptions { Defs = defs, OutRoot = AppState.RunsRoot!, Only = only, Attach = attach };
        var runner = new Runner(options, console);
        runner.EventWritten += ev => Dispatcher.BeginInvoke(() => OnEvent(ev));
        RunJudgement? judgement = null;
        string? failure = null;
        try
        {
            var ct = _cts.Token;
            judgement = await Task.Run(() => runner.RunAsync(ct));
            _runDir = runner.RunDir;
            if (triage && judgement.AllFindings.Any(f => f.Kind == "undefined"))
            {
                var dir = runner.RunDir;
                var cmd = AppState.Settings.AiCommand;
                var max = AppState.Settings.MaxTokens;
                await Task.Run(() => Triage.Run(dir, cmd, max, false, console, console));
            }
        }
        catch (Exception ex) when (ex is DefinitionException or IOException or UnauthorizedAccessException or AgentException or OperationCanceledException)
        {
            failure = ex.Message;
            _runDir = string.IsNullOrEmpty(runner.RunDir) ? null : runner.RunDir;
        }
        finally
        {
            await runner.DisposeAsync();
            console.Flush();
            _clock.Stop();
            _cts.Dispose();
            _cts = null;
            RunButton.IsEnabled = true;
            StopButton.IsEnabled = false;
            ScenarioList.IsHitTestVisible = true;
            AppState.SetRunning(false);
        }

        _last = judgement;
        if (judgement is not null) ShowResult(judgement);
        else SetBanner(Verdict.Aborted, failure ?? Loc.T("run.failed"));
        ReportButton.IsEnabled = _runDir is not null && File.Exists(Path.Combine(_runDir, "report.html"));
        FolderButton.IsEnabled = _runDir is not null && Directory.Exists(_runDir);
    }

    private void OnStop(object sender, RoutedEventArgs e)
    {
        if (_cts is null) return;
        _cts.Cancel();
        StopButton.IsEnabled = false;
        SetBanner(null, Loc.T("run.stopping"));
    }

    /// <summary>実行の出来事から、シナリオごとの進捗を更新する(UI スレッド)。</summary>
    private void OnEvent(RunEvent ev)
    {
        if (ev.Scenario is null) return;
        var p = ProgressOf(ev.Scenario);
        if (p is null) return;
        switch (ev.Ev)
        {
            case "scenario.start":
                p.Begin(ev.Rt);
                break;
            case "step.start":
                var def = RecordJson.FromNode<StepDef>(ev.Data?["def"]);
                p.Step(ev.Step ?? 0, def is null ? "" : Judge.Label(def));
                break;
            case "action" when ev.Ok == false:
            case "launch" when ev.Ok == false:
            case "agent.lost":
                p.Problem(ev.Error ?? ev.Ev);
                break;
            case "scenario.end":
                p.End(ev.Rt, ev.Data?["aborted"]?.GetValue<bool>() == true);
                break;
        }
    }

    /// <summary>
    /// シナリオの進捗の行。探索のシナリオ(1.8A)は記録の ID が「元の ID-s種」になるので、その形も元の行に当てる
    /// (種を変えて複数回流すと、同じ行に最後の回が出る)。
    /// </summary>
    private ScenarioProgress? ProgressOf(string id) =>
        _progress.FirstOrDefault(x => x.Id == id)
        ?? _progress.FirstOrDefault(x => id.StartsWith(x.Id + "-s", StringComparison.Ordinal) && id[(x.Id.Length + 2)..].All(char.IsAsciiDigit));

    private void ShowResult(RunJudgement j)
    {
        foreach (var s in j.Scenarios)
        {
            var p = ProgressOf(s.Id);
            if (p is null) continue;
            var findings = s.Steps.SelectMany(x => x.Findings).ToList();
            var first = findings.FirstOrDefault(f => f.Kind != "undefined") ?? findings.FirstOrDefault();
            p.Judged(s.Verdict, findings.Count, first is null ? null : $"{first.Kind}: {first.Message}");
        }
        int pass = j.Scenarios.Count(s => s.Verdict == Verdict.Pass);
        SetBanner(j.Verdict, Loc.F("run.summary", pass, j.Scenarios.Count, j.AllFindings.Count(f => f.Kind == "undefined")));
    }

    private void SetBanner(Verdict? v, string text)
    {
        BannerLabel.Text = "RESULT // " + (v is null ? "---" : VerdictName(v.Value));
        BannerText.Text = text;
        var (brush, _) = VerdictColors(v);
        Banner.BorderBrush = v is null ? (Brush)FindResource("Hairline") : brush;
        BannerLabel.Foreground = v is null ? (Brush)FindResource("Muted") : brush;
    }

    private void AppendConsole(string line)
    {
        // 長い実行で重くならないよう、末尾だけ残す
        if (ConsoleBox.LineCount > 2000) ConsoleBox.Text = string.Join("\n", ConsoleBox.Text.Split('\n').TakeLast(1500)) + "\n";
        ConsoleBox.AppendText(DisplayPaths.Of(line) + "\n");
        ConsoleBox.ScrollToEnd();
    }

    private void OnOpenReport(object sender, RoutedEventArgs e) => Open(Path.Combine(_runDir!, "report.html"));
    private void OnOpenFolder(object sender, RoutedEventArgs e) => Open(_runDir!);

    private static void Open(string path)
    {
        try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or FileNotFoundException) { /* 開けなくても画面は止めない */ }
    }

    public static string VerdictName(Verdict v) => v switch
    {
        Verdict.Pass => "PASS",
        Verdict.Fail => "FAIL",
        Verdict.NeedsReview => "REVIEW",
        _ => "ABORTED",
    };

    /// <summary>判定の色(前景, 札の背景)。合格 reactor、不合格 corp-red、要確認・中断 amber。</summary>
    public static (Brush Fore, Brush Back) VerdictColors(Verdict? v)
    {
        var app = Application.Current;
        Brush R(string k) => (Brush)app.FindResource(k);
        return v switch
        {
            Verdict.Pass => (R("Reactor"), R("ReactorSoft")),
            Verdict.Fail => (R("CorpRedText"), R("CorpRedSoft")),
            Verdict.NeedsReview or Verdict.Aborted => (R("Amber"), R("AmberSoft")),
            _ => (R("Muted"), R("PanelRaised")),
        };
    }
}

public sealed class ScenarioPick : Notifier
{
    private bool _selected;
    public string Id { get; init; } = "";
    public string Title { get; init; } = "";
    public bool Selected { get => _selected; set => Set(ref _selected, value); }

    /// <summary>一覧の行の名前(UIA の Name。自己試験が一覧の項目を ID で読む、1.12A)。</summary>
    public override string ToString() => Id;
}

/// <summary>進捗の1行(シナリオ1つ)。</summary>
public sealed class ScenarioProgress(string id, string title) : Notifier
{
    private enum Phase { Waiting, Running, Ended, Judged }
    private Phase _phase = Phase.Waiting;
    private Verdict? _verdict;
    private bool _aborted;
    private DateTimeOffset? _start, _end;
    private int _step;
    private string _label = "", _problem = "";
    private int _findings;
    private string? _first;

    public string Id { get; } = id;
    public string Title { get; } = title;

    public string StatusText => _phase switch
    {
        Phase.Waiting => "WAITING",
        Phase.Running => "RUNNING",
        Phase.Ended => _aborted ? "ABORTED" : "JUDGING",
        _ => RunPage.VerdictName(_verdict!.Value),
    };

    private Verdict? ColorVerdict => _phase switch
    {
        Phase.Judged => _verdict,
        Phase.Ended when _aborted => Verdict.Aborted,
        _ => null,
    };

    public Brush TagForeground => _phase == Phase.Running ? (Brush)Application.Current.FindResource("Void") : RunPage.VerdictColors(ColorVerdict).Fore;
    public Brush TagBackground => _phase == Phase.Running ? (Brush)Application.Current.FindResource("Reactor") : RunPage.VerdictColors(ColorVerdict).Back;
    public Brush Lamp => _phase == Phase.Running ? (Brush)Application.Current.FindResource("Reactor") : RunPage.VerdictColors(ColorVerdict).Fore;

    public string Time => _start is null ? "--" : $"{((_end ?? DateTimeOffset.Now) - _start.Value).TotalSeconds:0}s";

    public string Detail => _phase switch
    {
        Phase.Waiting => "",
        Phase.Judged => _findings == 0 ? Loc.T("run.noFindings") : Loc.F("run.findings", _findings) + (_first is null ? "" : "\n" + _first),
        _ => (_step == 0 ? Loc.T("run.setup") : $"STEP {_step:00} // {_label}") + (_problem.Length > 0 ? "\n! " + _problem : ""),
    };

    public void Begin(DateTimeOffset at) { _phase = Phase.Running; _start = at; Refresh(); }
    public void Step(int index, string label) { _step = index; _label = label; Refresh(); }
    public void Problem(string message) { _problem = message; Refresh(); }
    public void End(DateTimeOffset at, bool aborted) { _phase = Phase.Ended; _end = at; _aborted = aborted; Refresh(); }

    public void Judged(Verdict v, int findings, string? first)
    {
        _phase = Phase.Judged;
        _verdict = v;
        _findings = findings;
        _first = first;
        Refresh();
    }

    public void Tick() { if (_phase == Phase.Running) Raise(nameof(Time)); }

    public void Refresh()
    {
        foreach (var n in new[] { nameof(StatusText), nameof(TagForeground), nameof(TagBackground), nameof(Lamp), nameof(Time), nameof(Detail) }) Raise(n);
    }
}

/// <summary>Runner の出力を1行ずつ受け取る TextWriter(別スレッドから書かれる)。</summary>
internal sealed class LineWriter(Action<string> onLine) : TextWriter
{
    private readonly StringBuilder _buf = new();
    private readonly object _lock = new();

    public override Encoding Encoding => Encoding.UTF8;

    public override void Write(char value)
    {
        lock (_lock)
        {
            if (value == '\n') { Emit(); return; }
            if (value != '\r') _buf.Append(value);
        }
    }

    public override void Write(string? value)
    {
        if (value is null) return;
        foreach (var c in value) Write(c);
    }

    public override void WriteLine(string? value) { Write(value); Write('\n'); }

    public override void Flush() { lock (_lock) if (_buf.Length > 0) Emit(); }

    private void Emit()
    {
        var line = _buf.ToString();
        _buf.Clear();
        onLine(line);
    }
}
