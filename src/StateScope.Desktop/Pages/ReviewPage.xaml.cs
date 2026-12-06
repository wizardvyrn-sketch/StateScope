using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using StateScope.Core;
using StateScope.Core.Definitions;
using StateScope.Core.Judging;
using StateScope.Host;

namespace StateScope.Desktop.Pages;

/// <summary>
/// 要確認の仕分け(spec 10 §10.5.4): 実行の記録を選び、未定義の状態(要確認)を同じ状態ごとにまとめて見せる。
/// AI の仕分け(CLI の <c>triage</c> と同じ <see cref="Triage.Run"/>)の結果を、まとまりごとに並べる。
/// モデルを直したあとは「今のモデルで再判定」(CLI の <c>rejudge</c>、元の判定は書き換えない)で効果を確かめる。
/// </summary>
public partial class ReviewPage : UserControl, IPage
{
    private readonly ObservableCollection<RunItem> _runs = new();
    private readonly ObservableCollection<ReviewGroup> _groups = new();
    private RunItem? _current;
    private bool _busy;

    public ReviewPage()
    {
        InitializeComponent();
        RunList.ItemsSource = _runs;
        GroupList.ItemsSource = _groups;
        Loc.Changed += () => { foreach (var g in _groups) g.Refresh(); ShowRun(); };
        AppState.Changed += () => { if (!AppState.Running && IsVisible) LoadRuns(); };
    }

    public void OnShown() => LoadRuns();

    private void OnRefresh(object sender, RoutedEventArgs e) => LoadRuns();

    private void LoadRuns()
    {
        var keep = _current?.Id;
        _runs.Clear();
        if (AppState.RunsRoot is { } root && Directory.Exists(root))
        {
            // 実行の記録(events.jsonl がある)だけ。explore の出力などは除く
            foreach (var dir in Directory.EnumerateDirectories(root).Where(d => File.Exists(Path.Combine(d, "events.jsonl")))
                         .OrderByDescending(Path.GetFileName, StringComparer.Ordinal).Take(200))
            {
                RunJudgement? j = null;
                try { j = Artifacts.ReadJudgement(dir); }
                catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException) { }
                _runs.Add(new RunItem(dir, j));
            }
        }
        RunList.SelectedItem = _runs.FirstOrDefault(r => r.Id == keep) ?? _runs.FirstOrDefault(r => r.ReviewCount > 0) ?? _runs.FirstOrDefault();
        if (_runs.Count == 0) { _current = null; ShowRun(); }
    }

    private void OnRunSelected(object sender, SelectionChangedEventArgs e)
    {
        _current = RunList.SelectedItem as RunItem;
        ShowRun();
    }

    /// <summary>選んだ実行の要確認のまとまりと、あれば AI の仕分け(triage.json)を並べる。</summary>
    private void ShowRun()
    {
        _groups.Clear();
        ReviewConsole.Clear();
        var r = _current;
        TriageButton.IsEnabled = RejudgeButton.IsEnabled = ReviewReportButton.IsEnabled = false;
        if (r is null)
        {
            RunLabel.Text = "RUN // ---";
            RunSummary.Text = Loc.T("review.noRuns");
            NoItems.Visibility = Visibility.Collapsed;
            return;
        }
        RunLabel.Text = $"RUN // {r.Id}";
        ReviewReportButton.IsEnabled = File.Exists(Path.Combine(r.Dir, "report.html"));
        RejudgeButton.IsEnabled = !_busy && File.Exists(Path.Combine(r.Dir, "events.jsonl"));
        if (r.Judgement is not { } j)
        {
            RunSummary.Text = Loc.T("review.noVerdicts");
            return;
        }

        var triage = ReadTriage(r.Dir);
        foreach (var g in Triage.GroupReviewItems(j))
            _groups.Add(new ReviewGroup(g, triage.GetValueOrDefault(g.Id)));
        RunSummary.Text = Loc.F("review.summary", RunPage.VerdictName(j.Verdict), _groups.Count, _groups.Sum(g => g.Count), triage.Count);
        NoItems.Text = Loc.T("review.none");
        NoItems.Visibility = _groups.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        TriageButton.IsEnabled = !_busy && _groups.Count > 0;
    }

    private static Dictionary<string, JsonObject> ReadTriage(string dir)
    {
        var path = Path.Combine(dir, "triage.json");
        var map = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
        if (!File.Exists(path)) return map;
        try
        {
            foreach (var it in JsonNode.Parse(File.ReadAllText(path))?["items"]?.AsArray() ?? [])
                if (it is JsonObject o && o["id"]?.ToString() is { } id) map[id] = o;
        }
        catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException or InvalidOperationException) { }
        return map;
    }

    // ------------------------------------------------------------ 操作

    private async void OnTriage(object sender, RoutedEventArgs e)
    {
        if (_current is not { } r) return;
        bool dry = DryRunBox.IsChecked == true;
        // AI に送るのは要確認の状態と前後のタイムライン(画面の値を含む)。送る前に必ず確認する(SECURITY.md)。
        if (!dry && !ThemedDialog.Confirm(Window.GetWindow(this), Loc.T("review.triage"), Loc.F("review.sendConfirm", AppState.Settings.AiCommand, AppState.Settings.MaxTokens)))
            return;
        var cmd = AppState.Settings.AiCommand;
        var max = AppState.Settings.MaxTokens;
        await RunTool(w => Triage.Run(r.Dir, cmd, max, dry, w, w));
        ShowRunKeepConsole();
    }

    private async void OnRejudge(object sender, RoutedEventArgs e)
    {
        if (_current is not { } r || AppState.DefsPath is not { } defs) return;
        await RunTool(w => Cli.Rejudge(r.Dir, defs, write: false, w, w));
    }

    /// <summary>CLI と同じ処理を別スレッドで動かし、出力を下のコンソールに出す。</summary>
    private async Task RunTool(Func<TextWriter, int> work)
    {
        _busy = true;
        TriageButton.IsEnabled = RejudgeButton.IsEnabled = false;
        ReviewConsole.Clear();
        var w = new LineWriter(line => Dispatcher.BeginInvoke(() => { ReviewConsole.AppendText(DisplayPaths.Of(line) + "\n"); ReviewConsole.ScrollToEnd(); }));
        try
        {
            int code = await Task.Run(() => work(w));
            w.Flush();
            if (code != Cli.ExitOk) w.WriteLine($"exit {code}");
        }
        catch (Exception ex) when (ex is DefinitionException or UsageException or IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            w.WriteLine(ex.Message);
        }
        finally
        {
            w.Flush();
            _busy = false;
            TriageButton.IsEnabled = _groups.Count > 0;
            RejudgeButton.IsEnabled = _current is not null;
        }
    }

    /// <summary>仕分けのあとに一覧を読み直す(出力は残す)。</summary>
    private void ShowRunKeepConsole()
    {
        var text = ReviewConsole.Text;
        if (_current is { } r) _current = new RunItem(r.Dir, Artifacts.ReadJudgement(r.Dir));
        ShowRun();
        ReviewConsole.Text = text;
        ReviewConsole.ScrollToEnd();
    }

    private void OnCopy(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: ReviewGroup g } && g.Suggestion.Length > 0)
        {
            try { Clipboard.SetText(g.Suggestion); }
            catch (System.Runtime.InteropServices.COMException) { /* クリップボードが使えなくても止めない */ }
        }
    }

    private void OnOpenReport(object sender, RoutedEventArgs e)
    {
        if (_current is null) return;
        try { Process.Start(new ProcessStartInfo(Path.Combine(_current.Dir, "report.html")) { UseShellExecute = true }); }
        catch (System.ComponentModel.Win32Exception) { }
    }
}

/// <summary>実行の記録1つ(一覧の行)。</summary>
public sealed class RunItem(string dir, RunJudgement? judgement)
{
    public string Dir { get; } = dir;
    public string Id { get; } = Path.GetFileName(dir);
    public RunJudgement? Judgement { get; } = judgement;
    public int ReviewCount { get; } = judgement?.AllFindings.Count(f => f.Kind == "undefined") ?? 0;
    public string VerdictText => Judgement is null ? "NO VERDICT" : RunPage.VerdictName(Judgement.Verdict);
    public Brush VerdictBrush => RunPage.VerdictColors(Judgement?.Verdict).Fore;
    public string ReviewText => ReviewCount == 0 ? "" : $"REVIEW x{ReviewCount}";
}

/// <summary>要確認のまとまり1つ(同じ端末・同じ状態)と、その AI の仕分け。</summary>
public sealed class ReviewGroup(Triage.Group g, JsonObject? ai) : Notifier
{
    public string Id { get; } = g.Id;
    public int Count { get; } = g.Occurrences.Count;
    public string Head { get; } = $"{g.Terminal.ToUpperInvariant()} // x{g.Occurrences.Count}";
    public string Where { get; } = string.Join(", ", g.Occurrences.Select(o => o.Scenario).Distinct()) + $" // {g.Occurrences[0].Finding.Message}";

    /// <summary>観測した状態。values は1行に1つの値に開く。</summary>
    public string StateText { get; } = string.Join("\n", g.State.SelectMany(kv =>
        kv.Value is JsonObject o && kv.Key == "values"
            ? o.OrderBy(x => x.Key, StringComparer.Ordinal).Select(x => $"{x.Key} = {Show(x.Value)}")
            : [$"{kv.Key} = {Show(kv.Value)}"]));

    private readonly string _category = ai?["category"]?.ToString() ?? "";

    public string CategoryText => _category switch
    {
        "bug-suspect" => "BUG SUSPECT",
        "model-candidate" => "MODEL CANDIDATE",
        "unclassified" => "UNCLASSIFIED",
        "" => Loc.T("review.notTriaged"),
        var c => c.ToUpperInvariant(),
    };

    private static Brush R(string key) => (Brush)Application.Current.FindResource(key);
    public Brush TagForeground => _category switch { "bug-suspect" => R("CorpRedText"), "model-candidate" => R("Reactor"), "" => R("Muted"), _ => R("Amber") };
    public Brush TagBackground => _category switch { "bug-suspect" => R("CorpRedSoft"), "model-candidate" => R("ReactorSoft"), "" => R("PanelRaised"), _ => R("AmberSoft") };

    public string Title { get; } = ai?["title"]?.ToString() ?? "";
    public string Reason { get; } = ai?["reason"]?.ToString() ?? "";
    public string Suggestion { get; } = ai?["suggestion"]?.ToString() ?? "";
    public Visibility SuggestionVisibility => Suggestion.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

    public void Refresh() => Raise(nameof(CategoryText));

    private static string Show(JsonNode? v) =>
        v is null ? "null"
        : v is JsonValue jv && jv.TryGetValue<string>(out var s) ? s
        : v.ToJsonString();
}
