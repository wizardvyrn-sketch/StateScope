using System.Collections.ObjectModel;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using StateScope.Core.Definitions;

namespace StateScope.Desktop.Pages;

/// <summary>
/// 設定(spec 10 §10.5.1): 定義フォルダの選択と、system.yaml の編集(システム名、トークン、エージェント=接続先、端末=対象アプリ、
/// 上級者モードでポーリング周期・起動待ち・環境変数・ログの読み方)。モデルとシナリオはここでは編集しない。
/// 保存は YAML を書き直すため、元のファイルのコメントは残らない(元は system.yaml.bak に置く、[仮案-26])。
/// </summary>
public partial class SetupPage : UserControl, IPage
{
    private readonly ObservableCollection<AgentVm> _agents = new();
    private readonly ObservableCollection<TerminalVm> _terminals = new();
    private SystemDef? _raw;
    private bool _commentWarned;

    public SetupPage()
    {
        InitializeComponent();
        AgentList.ItemsSource = _agents;
        TerminalList.ItemsSource = _terminals;
        AdapterCombo.ItemsSource = new[] { "uia", "web", "log", "http" };
        BrowserCombo.ItemsSource = new[] { "msedge", "chrome", "firefox" };
        FormatCombo.ItemsSource = new[] { "json", "text" };
        AdvancedBox.IsChecked = AppState.Settings.Advanced;
        _agents.CollectionChanged += (_, _) => RefreshAgentChoices();
        Loc.Changed += () => { UpdateTokenState(); foreach (var t in _terminals) t.Refresh(); };
    }

    public void OnShown()
    {
        DefsBox.Text = DisplayPaths.Of(AppState.DefsPath);
        LoadEditor();
    }

    // ------------------------------------------------------------ 読み込み

    private void LoadEditor()
    {
        _agents.Clear();
        _terminals.Clear();
        _raw = null;
        LoadErrorText.Visibility = Visibility.Collapsed;
        Editor.IsEnabled = SaveButton.IsEnabled = false;
        if (AppState.DefsPath is not { } root) { ResultText.Text = Loc.T("setup.chooseDefs"); return; }

        var file = Path.Combine(root, "system.yaml");
        try
        {
            // ${env:...} を展開せずに読む(保存したときに置き換えた値が書き込まれないように)
            _raw = Yaml.Parse<SystemDef>(File.ReadAllText(file), "system.yaml");
        }
        catch (Exception e) when (e is DefinitionException or IOException or UnauthorizedAccessException)
        {
            LoadErrorText.Text = e.Message;
            LoadErrorText.Visibility = Visibility.Visible;
            return;
        }
        if (AppState.LoadError is { } err)
        {
            LoadErrorText.Text = err;
            LoadErrorText.Visibility = Visibility.Visible;
        }

        NameBox.Text = _raw.Name;
        TokenBox.Text = _raw.TokenFile;
        foreach (var (name, a) in _raw.Agents) _agents.Add(new AgentVm { Name = name, Address = a.Address });
        foreach (var (name, t) in _raw.Terminals) _terminals.Add(TerminalVm.From(name, t, AppState.Settings.Advanced));
        RefreshAgentChoices();
        UpdateTokenState();
        Editor.IsEnabled = SaveButton.IsEnabled = true;
        TerminalList.SelectedIndex = _terminals.Count > 0 ? 0 : -1;
        ResultText.Text = "";
    }

    private void RefreshAgentChoices()
    {
        var selected = (Detail.DataContext as TerminalVm)?.Agent;
        AgentCombo.ItemsSource = _agents.Select(a => a.Name).ToList();
        if (Detail.DataContext is TerminalVm t) t.Agent = selected ?? t.Agent;
    }

    private void UpdateTokenState()
    {
        if (AppState.DefsPath is null) { TokenState.Text = ""; return; }
        var path = Path.Combine(AppState.DefsPath, TokenBox.Text);
        TokenState.Text = File.Exists(path) ? "TOKEN // " + Loc.T("setup.tokenOk") : "TOKEN // " + Loc.T("setup.tokenMissing");
        TokenState.Foreground = (System.Windows.Media.Brush)FindResource(File.Exists(path) ? "Reactor" : "Amber");
    }

    // ------------------------------------------------------------ 操作

    private void OnBrowseDefs(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog { Title = Loc.T("setup.defs") };
        if (AppState.DefsPath is { } p && Directory.Exists(p)) dlg.InitialDirectory = p;
        if (dlg.ShowDialog(Window.GetWindow(this)) != true) return;
        if (!File.Exists(Path.Combine(dlg.FolderName, "system.yaml")))
        {
            ThemedDialog.Show(Window.GetWindow(this), Loc.T("setup.defs"), Loc.T("setup.noSystemYaml"), ThemedDialog.Kind.Warn);
            return;
        }
        AppState.SetDefsPath(dlg.FolderName);
        OnShown();
    }

    private void OnReload(object sender, RoutedEventArgs e)
    {
        AppState.Reload();
        OnShown();
    }

    private void OnAdvanced(object sender, RoutedEventArgs e)
    {
        AppState.Settings.Advanced = AdvancedBox.IsChecked == true;
        AppState.Settings.Save();
        foreach (var t in _terminals) t.Advanced = AppState.Settings.Advanced;
    }

    private void OnAddAgent(object sender, RoutedEventArgs e) =>
        _agents.Add(new AgentVm { Name = UniqueName("pc", _agents.Select(a => a.Name)), Address = "127.0.0.1:7700" });

    private void OnRemoveAgent(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: AgentVm a }) _agents.Remove(a);
    }

    private void OnAddTerminal(object sender, RoutedEventArgs e)
    {
        var t = new TerminalVm
        {
            Name = UniqueName("terminal", _terminals.Select(x => x.Name)),
            Agent = _agents.FirstOrDefault()?.Name ?? "",
            Adapter = "uia",
            Advanced = AppState.Settings.Advanced,
        };
        _terminals.Add(t);
        TerminalList.SelectedItem = t;
    }

    private void OnRemoveTerminal(object sender, RoutedEventArgs e)
    {
        if (TerminalList.SelectedItem is not TerminalVm t) return;
        if (!ThemedDialog.Confirm(Window.GetWindow(this), Loc.T("setup.remove"), Loc.F("setup.removeTerminalConfirm", t.Name))) return;
        _terminals.Remove(t);
        TerminalList.SelectedIndex = _terminals.Count > 0 ? 0 : -1;
    }

    private void OnTerminalSelected(object sender, SelectionChangedEventArgs e)
    {
        Detail.DataContext = TerminalList.SelectedItem;
        Detail.Visibility = TerminalList.SelectedItem is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void OnBrowseExe(object sender, RoutedEventArgs e)
    {
        if (Detail.DataContext is not TerminalVm t || AppState.DefsPath is not { } root) return;
        var dlg = new OpenFileDialog { Filter = Loc.T("setup.exeFilter") + "|*.exe|*.*|*.*", InitialDirectory = root };
        if (dlg.ShowDialog(Window.GetWindow(this)) != true) return;
        // 定義フォルダからの相対パスにする(別の PC でも同じ配置なら使えるように、[仮案-11])
        t.Path = Path.GetRelativePath(root, dlg.FileName).Replace('\\', '/');
    }

    private void OnNewToken(object sender, RoutedEventArgs e)
    {
        if (AppState.DefsPath is not { } root) return;
        var path = Path.Combine(root, TokenBox.Text);
        if (File.Exists(path))
        {
            ThemedDialog.Show(Window.GetWindow(this), Loc.T("setup.tokenNew"), Loc.T("setup.tokenExists"), ThemedDialog.Kind.Warn);
            return;
        }
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_'));
        UpdateTokenState();
        ThemedDialog.Show(Window.GetWindow(this), Loc.T("setup.tokenNew"), Loc.F("setup.tokenCreated", DisplayPaths.Of(path)));
    }

    private void OnValidate(object sender, RoutedEventArgs e)
    {
        AppState.Reload();
        ShowValidation();
    }

    private void ShowValidation()
    {
        if (AppState.Defs is not { } d)
        {
            ResultText.Text = AppState.LoadError ?? Loc.T("setup.chooseDefs");
            ResultText.Foreground = (System.Windows.Media.Brush)FindResource("CorpRedText");
            return;
        }
        var errors = d.Validate();
        if (errors.Count == 0)
        {
            ResultText.Text = Loc.F("setup.validOk", d.System.Terminals.Count, d.Model.Constraints.Count, d.Scenarios.Count);
            ResultText.Foreground = (System.Windows.Media.Brush)FindResource("Reactor");
        }
        else
        {
            ResultText.Text = Loc.F("setup.validErrors", errors.Count) + " " + errors[0];
            ResultText.Foreground = (System.Windows.Media.Brush)FindResource("CorpRedText");
            ThemedDialog.Show(Window.GetWindow(this), Loc.T("setup.validate"), string.Join("\n", errors.Take(20)), ThemedDialog.Kind.Error);
        }
    }

    private void OnSave(object sender, RoutedEventArgs e)
    {
        if (_raw is null || AppState.DefsPath is not { } root) return;
        var problems = Check();
        if (problems is not null)
        {
            ThemedDialog.Show(Window.GetWindow(this), Loc.T("setup.save"), problems, ThemedDialog.Kind.Error);
            return;
        }
        var file = Path.Combine(root, "system.yaml");
        var original = File.ReadAllText(file);
        if (!_commentWarned && original.Contains('#'))
        {
            if (!ThemedDialog.Confirm(Window.GetWindow(this), Loc.T("setup.save"), Loc.T("setup.commentWarning"))) return;
            _commentWarned = true;
        }

        _raw.Name = NameBox.Text.Trim();
        _raw.TokenFile = TokenBox.Text.Trim();
        _raw.Agents = _agents.ToDictionary(a => a.Name.Trim(), a => new AgentDef { Address = a.Address.Trim() }, StringComparer.Ordinal);
        _raw.Terminals = _terminals.ToDictionary(t => t.Name.Trim(), t => t.ToDef(), StringComparer.Ordinal);

        var text = "# Saved by StateScope Desktop. The previous file (with its comments) is system.yaml.bak.\n" + Yaml.Serialize(_raw);
        File.WriteAllText(file + ".bak", original, new UTF8Encoding(false));
        File.WriteAllText(file, text, new UTF8Encoding(false));
        AppState.Reload();
        LoadEditor();
        ShowValidation();
    }

    /// <summary>保存の前の点検(名前の空・重複、端末のエージェント)。問題が無ければ null。</summary>
    private string? Check()
    {
        var list = new List<string>();
        if (_agents.Any(a => string.IsNullOrWhiteSpace(a.Name))) list.Add(Loc.T("setup.errAgentName"));
        if (_agents.GroupBy(a => a.Name.Trim()).Any(g => g.Count() > 1)) list.Add(Loc.T("setup.errAgentDup"));
        if (_terminals.Any(t => string.IsNullOrWhiteSpace(t.Name))) list.Add(Loc.T("setup.errTermName"));
        if (_terminals.GroupBy(t => t.Name.Trim()).Any(g => g.Count() > 1)) list.Add(Loc.T("setup.errTermDup"));
        foreach (var t in _terminals.Where(t => _agents.All(a => a.Name.Trim() != t.Agent)))
            list.Add(Loc.F("setup.errTermAgent", t.Name));
        return list.Count == 0 ? null : string.Join("\n", list);
    }

    private static string UniqueName(string stem, IEnumerable<string> existing)
    {
        var set = existing.ToHashSet();
        for (int i = 1; ; i++) if (!set.Contains($"{stem}{i}")) return $"{stem}{i}";
    }
}
