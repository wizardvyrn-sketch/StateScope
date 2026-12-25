using System.Security.Cryptography;
using System.Text;
using System.Globalization;
using System.Text.RegularExpressions;

namespace StateScope.Core.Definitions;

/// <summary>
/// 定義フォルダ一式: system.yaml、screens/*.yaml、model/*.yaml、scenarios/*.yaml。
/// model/ の複数のファイルは1つにまとめる。
/// </summary>
public sealed partial class DefinitionSet
{
    public required string Root { get; init; }
    public required SystemDef System { get; init; }
    public required Dictionary<string, ScreensDef> Screens { get; init; }
    public required ModelDef Model { get; init; }
    public required List<ScenarioDef> Scenarios { get; init; }

    /// <summary>モデルのファイルの内容のハッシュ(判定結果に残し、どのモデルで判定したかを分かるようにする)。</summary>
    public required string ModelHash { get; init; }

    /// <summary>既知の不具合の一覧(known.yaml、1.47A)。無ければ null。</summary>
    public KnownDef? Known { get; init; }

    /// <summary>1.69A: launchWith を使わない端末か(--system で別のファイルにしたときの web。ふだんの system.yaml では検証の誤り)。</summary>
    public bool IgnoresLaunchWith(TerminalDef t) => SystemFile is not null && t.Adapter == "web";

    /// <summary>1.69A: system.yaml の代わりに読んだファイル(定義フォルダからの相対、/ 区切り)。system.yaml なら null。</summary>
    public string? SystemFile { get; init; }

    /// <summary>${env:NAME} の値の引き方(読み込みと同じもの。1.30A: シナリオの起動の上書きを起動するときに置き換える)。</summary>
    public Func<string, string?> Env { get; init; } = Environment.GetEnvironmentVariable;

    /// <summary>文字列の ${defs} / ${env:NAME} を置き換える(system.yaml を読むときと同じ規則)。</summary>
    public string ExpandPlaceholders(string text) => Placeholder().Replace(text, m =>
        m.Groups["defs"].Success ? Root.Replace('\\', '/') : Env(m.Groups["env"].Value) ?? "");

    [GeneratedRegex(@"\$\{(env:(?<env>[A-Za-z_][A-Za-z0-9_]*)|(?<defs>defs))\}")]
    private static partial Regex Placeholder();

    [GeneratedRegex(@"^[A-Za-z_][A-Za-z0-9_]*$")]
    private static partial Regex EnvName();

    /// <param name="system">1.69A([仮案-102]): system.yaml の代わりに使うファイル(定義フォルダからの相対)。同じ画面・モデル・シナリオを、別の環境(窓とブラウザーなど)で流すため。</param>
    public static DefinitionSet Load(string root, Func<string, string?>? env = null, string? system = null)
    {
        env ??= Environment.GetEnvironmentVariable;
        root = Path.GetFullPath(root);
        string? systemFile = system is null or "system.yaml" ? null : system.Replace('\\', '/');
        string systemPath = Path.Combine(root, systemFile ?? "system.yaml");
        if (!File.Exists(systemPath)) throw new DefinitionException($"{systemPath}: not found");

        // 1.8C: 置き換えは YAML を読んだ後の文字列に行う。以前は読む前の文に行い、二重引用符の中に入った Windows のパス
        // (${env:SystemRoot} = C:\WINDOWS)の \ がエスケープと読まれて読み込めなかった(Uptime Kuma のサンプル、案 G-6)
        var sys = Yaml.Parse<SystemDef>(File.ReadAllText(systemPath), systemFile ?? "system.yaml");
        ExpandPlaceholders(sys, text => Placeholder().Replace(text, m =>
            m.Groups["defs"].Success ? root.Replace('\\', '/') : env(m.Groups["env"].Value) ?? ""));

        var screens = new Dictionary<string, ScreensDef>(StringComparer.Ordinal);
        foreach (var file in Files(root, "screens"))
        {
            var s = Yaml.Parse<ScreensDef>(File.ReadAllText(file), Rel(root, file));
            if (string.IsNullOrEmpty(s.Terminal)) s.Terminal = Path.GetFileNameWithoutExtension(file);
            if (!screens.TryAdd(s.Terminal, s)) throw new DefinitionException($"{Rel(root, file)}: screens for terminal '{s.Terminal}' are defined twice");
        }

        var model = new ModelDef { Schema = AppInfo.DefinitionSchema };
        var hash = new StringBuilder();
        foreach (var file in Files(root, "model"))
        {
            string text = File.ReadAllText(file);
            hash.Append(Rel(root, file)).Append('\n').Append(text.Replace("\r\n", "\n")).Append('\n');
            var part = Yaml.Parse<ModelDef>(text, Rel(root, file));
            CheckSchema(part.Schema, Rel(root, file));
            foreach (var (name, t) in part.Terminals)
                if (!model.Terminals.TryAdd(name, t)) throw new DefinitionException($"{Rel(root, file)}: terminal '{name}' is modeled in two files");
            model.Constraints.AddRange(part.Constraints);
            model.Agreements.AddRange(part.Agreements);
            model.Never.AddRange(part.Never);
            if (part.Settings is not null) model.Settings = part.Settings;
        }

        // 1.14A(G-2): like の端末に、元の端末の画面の見分け方とモデルを写す(自分のファイルがあればそちら)。
        // 写した結果はモデルのハッシュに含める(like を変えると判定が変わるため)
        foreach (var (name, t) in sys.Terminals.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            if (t.Like is not { } like || like == name || !sys.Terminals.ContainsKey(like)) continue;
            if (!screens.ContainsKey(name) && screens.TryGetValue(like, out var src))
            {
                var copy = Yaml.Parse<ScreensDef>(Yaml.Serialize(src), $"screens/{like} (like)");
                copy.Terminal = name;
                screens[name] = copy;
            }
            if (!model.Terminals.ContainsKey(name) && model.Terminals.TryGetValue(like, out var tm))
            {
                model.Terminals[name] = Yaml.Parse<TerminalModel>(Yaml.Serialize(tm), $"model {like} (like)");
                hash.Append("like ").Append(name).Append(" = ").Append(like).Append("\n");
            }
        }

        var scenarios = new List<ScenarioDef>();
        foreach (var file in Files(root, "scenarios"))
        {
            var s = Yaml.Parse<ScenarioDef>(File.ReadAllText(file), Rel(root, file));
            if (string.IsNullOrEmpty(s.Scenario)) s.Scenario = Path.GetFileNameWithoutExtension(file);
            scenarios.Add(s);
        }

        // 1.47A: 既知の不具合(任意)。判定を変えないのでモデルのハッシュに含めない
        KnownDef? known = null;
        string knownPath = Path.Combine(root, "known.yaml");
        if (File.Exists(knownPath))
        {
            known = Yaml.Parse<KnownDef>(File.ReadAllText(knownPath), "known.yaml");
            CheckSchema(known.Schema, "known.yaml");
        }

        CheckSchema(sys.Schema, systemFile ?? "system.yaml");
        foreach (var s in screens.Values) CheckSchema(s.Schema, $"screens/{s.Terminal}");
        foreach (var s in scenarios) CheckSchema(s.Schema, $"scenarios/{s.Scenario}");

        return new DefinitionSet
        {
            Root = root,
            System = sys,
            SystemFile = systemFile,
            Screens = screens,
            Model = model,
            Scenarios = scenarios,
            ModelHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(hash.ToString())))[..16].ToLowerInvariant(),
            Env = env,
            Known = known,
        };
    }

    /// <summary>定義フォルダからの相対パスを絶対パスにする(既に絶対ならそのまま)。</summary>
    public string Resolve(string path) => Path.GetFullPath(Path.IsPathRooted(path) ? path : Path.Combine(Root, path));

    public ScreensDef ScreensFor(string terminal) =>
        Screens.TryGetValue(terminal, out var s) ? s : new ScreensDef { Schema = AppInfo.DefinitionSchema, Terminal = terminal };

    /// <summary>参照の整合を調べる。誤りの一覧を返す(空なら問題なし)。</summary>
    public List<string> Validate()
    {
        var errors = new List<string>();
        var terms = System.Terminals;

        // 1.47A: 通知と既知の不具合
        if (System.Notify is { } notify)
        {
            if (!System.Commands.ContainsKey(notify.Command)) errors.Add($"system.yaml: notify: command '{notify.Command}' is not in commands");
            if (notify.When is not ("always" or "notPassed" or "changed")) errors.Add($"system.yaml: notify: when must be always, notPassed or changed (got '{notify.When}')");
        }
        if (Known is { } known)
            for (int i = 0; i < known.Known.Count; i++)
            {
                var k = known.Known[i];
                string w = $"known.yaml: known[{i}]";
                if (string.IsNullOrWhiteSpace(k.Reason)) errors.Add($"{w}: reason is required");
                if (string.IsNullOrEmpty(k.Contains) && string.IsNullOrEmpty(k.Pattern)) errors.Add($"{w}: write contains or pattern (a known issue must name the finding text)");
                if (k.Scenario is { } sc && Scenarios.All(x => x.Scenario != sc)) errors.Add($"{w}: unknown scenario '{sc}'");
                if (k.Kind is { } kind && !Judging.KnownIssues.Kinds.Contains(kind)) errors.Add($"{w}: unknown finding kind '{kind}' (one of {string.Join(", ", Judging.KnownIssues.Kinds)})");
                if (k.Pattern is { } pat) try { _ = new Regex(pat); } catch (ArgumentException e) { errors.Add($"{w}: pattern: {e.Message}"); }
                if (k.Until is { } until && !DateOnly.TryParseExact(until, "yyyy-MM-dd", out _)) errors.Add($"{w}: until must be yyyy-MM-dd (got '{until}')");
            }

        foreach (var (name, a) in System.Agents)
            if (!a.Address.Contains(':')) errors.Add($"system.yaml: agent '{name}': address must be host:port");
        foreach (var (name, t) in terms)
        {
            if (!System.Agents.ContainsKey(t.Agent)) errors.Add($"system.yaml: terminal '{name}': unknown agent '{t.Agent}'");
            if (t.Like is { } like)
            {
                if (like == name) errors.Add($"system.yaml: terminal '{name}': like must name another terminal");
                else if (!terms.TryGetValue(like, out var lt)) errors.Add($"system.yaml: terminal '{name}': like: unknown terminal '{like}'");
                else
                {
                    if (lt.Like is not null) errors.Add($"system.yaml: terminal '{name}': like: '{like}' is itself 'like {lt.Like}' (write the original terminal)");
                    if (lt.Adapter != t.Adapter) errors.Add($"system.yaml: terminal '{name}': like: '{like}' uses adapter {lt.Adapter}, this terminal {t.Adapter} (screens and model must be read the same way)");
                }
            }
            if (t.Adapter is not ("uia" or "atspi" or "web" or "log" or "http" or "android")) errors.Add($"system.yaml: terminal '{name}': adapter must be uia, atspi, web, log, http or android");
            // 1.62A(android): エミュレータ(serial か avd)と対象のパッケージ。launch は使わない
            if (t.Adapter == "android")
            {
                if (t.Android is not { } ad) errors.Add($"system.yaml: terminal '{name}': android terminal needs android (package, and serial or avd)");
                else
                {
                    if (string.IsNullOrWhiteSpace(ad.Package)) errors.Add($"system.yaml: terminal '{name}': android.package is required");
                    if (string.IsNullOrWhiteSpace(ad.Serial) && string.IsNullOrWhiteSpace(ad.Avd)) errors.Add($"system.yaml: terminal '{name}': android needs serial (a running emulator) or avd (the agent starts it)");
                    if (ad.Bridge is not ("auto" or "off")) errors.Add($"system.yaml: terminal '{name}': android.bridge must be auto or off");
                    Dur(ad.Ready, $"system.yaml: terminal '{name}': android.ready");
                }
                if (t.Launch is not null) errors.Add($"system.yaml: terminal '{name}': android terminals start the app from android.package (remove launch)");
            }
            else if (t.Android is not null) errors.Add($"system.yaml: terminal '{name}': android is for android terminals");
            if (t.Adapter == "http")
            {
                if (t.Http is null) errors.Add($"system.yaml: terminal '{name}': http terminal needs http");
                else
                {
                    if (!Uri.TryCreate(t.Http.Url, UriKind.Absolute, out var u) || u.Scheme is not ("http" or "https")) errors.Add($"system.yaml: terminal '{name}': http.url must be an absolute http(s) URL");
                    Dur(t.Http.Every, $"system.yaml: terminal '{name}': http.every");
                    if (t.Http.Values.Count == 0) errors.Add($"system.yaml: terminal '{name}': http.values is empty");
                    foreach (var (k, v) in t.Http.Values)
                    {
                        if (!k.Contains('.')) errors.Add($"system.yaml: terminal '{name}': http value '{k}' must be element.attribute");
                        if ((v.Count ? 1 : 0) + (v.First ? 1 : 0) + (v.Last ? 1 : 0) > 1) errors.Add($"system.yaml: terminal '{name}': http value '{k}': write only one of count, first, last");
                    }
                }
            }
            if (t.Adapter != "web" && (t.Launch?.Locale is not null || t.Launch?.Timezone is not null))
                errors.Add($"system.yaml: terminal '{name}': launch.locale and launch.timezone are for web terminals");
            if (t.Adapter == "web" && string.IsNullOrEmpty(t.Launch?.Url)) errors.Add($"system.yaml: terminal '{name}': web terminal needs launch.url");
            if (t.Adapter is "uia" or "atspi" && string.IsNullOrEmpty(t.Launch?.Path)) errors.Add($"system.yaml: terminal '{name}': {t.Adapter} terminal needs launch.path");
            if (t.Adapter == "log" && t.Log is null) errors.Add($"system.yaml: terminal '{name}': log terminal needs log");
            if (t.Log is { } lg)
            {
                if (lg.Stdout && !string.IsNullOrEmpty(lg.Path)) errors.Add($"system.yaml: terminal '{name}': log: write path or stdout: true, not both");
                if (!lg.Stdout && string.IsNullOrEmpty(lg.Path)) errors.Add($"system.yaml: terminal '{name}': log needs path (or stdout: true to read the launched process's output)");
                if (lg.Stdout && string.IsNullOrEmpty(t.Launch?.Path)) errors.Add($"system.yaml: terminal '{name}': log: stdout: true needs launch.path (the agent reads the output of the process it starts)");
                if (lg.Format is not ("json" or "text")) errors.Add($"system.yaml: terminal '{name}': log.format must be json or text");
                Regex(lg.Pattern, $"system.yaml: terminal '{name}': log.pattern");
                // 1.67A
                if (Logs.LogEncodings.Find(lg.Encoding) is null) errors.Add($"system.yaml: terminal '{name}': log.encoding: unknown encoding '{lg.Encoding}' (utf-8, shift_jis, euc-jp, iso-2022-jp, utf-16, utf-16be, …)");
                if (Path.GetDirectoryName(lg.Path)?.IndexOfAny(['*', '?']) >= 0) errors.Add($"system.yaml: terminal '{name}': log.path: * and ? are for the file name only (was '{lg.Path}')");
                if (lg.TimeFormat is { } tf)
                {
                    // 書いて読み戻せない書式は、どの行も読めない
                    var sample = new DateTimeOffset(2026, 2, 3, 4, 5, 6, TimeSpan.Zero).ToLocalTime();
                    string? text = null;
                    try { text = sample.ToString(tf, CultureInfo.InvariantCulture); } catch (FormatException) { }
                    if (string.IsNullOrWhiteSpace(tf) || tf.Contains('%') || text is null || !text.Any(char.IsAsciiDigit) || Logs.LogLineParser.Time(text, tf, sample) is null) errors.Add($"system.yaml: terminal '{name}': log.timeFormat: '{tf}' is not a usable time format (e.g. yyyy/MM/dd HH:mm:ss.fff, or HH:mm:ss without a date)");
                }
            }
            Dur(t.Poll, $"system.yaml: terminal '{name}': poll");
            foreach (var f in t.Faults)
                if (f is not ("restart" or "kill")) errors.Add($"system.yaml: terminal '{name}': faults: '{f}' must be restart or kill");
            if (t.Faults.Count > 0 && t.Launch is null) errors.Add($"system.yaml: terminal '{name}': faults need launch (the agent restarts the application)");
            if (t.Win32Dialogs && t.Adapter != "uia") errors.Add($"system.yaml: terminal '{name}': win32Dialogs works with uia terminals");
            Dur(t.Launch?.Ready, $"system.yaml: terminal '{name}': launch.ready");
        }
        if (System.Observe is { } ob)
        {
            foreach (var r in ob.Reset) if (!System.Commands.ContainsKey(r)) errors.Add($"system.yaml: observe.reset: '{r}' is not an allowed command");
            foreach (var l in ob.Launch) if (!terms.ContainsKey(l)) errors.Add($"system.yaml: observe.launch: '{l}' is not a terminal");
            Dur(ob.Settle, "system.yaml: observe.settle");
        }
        foreach (var (name, c) in System.Commands)
        {
            if ((c.Run is null) == (c.Http is null)) errors.Add($"system.yaml: command '{name}': write exactly one of run or http");
            Dur(c.Timeout, $"system.yaml: command '{name}': timeout");
            if (c.Attached is { } at)
            {
                if (!System.Terminals.ContainsKey(at.Terminal)) errors.Add($"system.yaml: command '{name}': attached.terminal '{at.Terminal}' is not a terminal");
                if ((at.Run is null) == (at.Http is null)) errors.Add($"system.yaml: command '{name}': attached: write exactly one of run or http");
            }
        }

        foreach (var s in Screens.Values)
        {
            if (!terms.ContainsKey(s.Terminal)) errors.Add($"screens/{s.Terminal}: unknown terminal");
            // all: true は web の css の要素と、uia の id / name の要素(1.26A)。ほかの種類の端末には画面の要素が無い
            foreach (var (en, ed) in s.Elements.Where(p => p.Value.All))
            {
                var adapter = terms.TryGetValue(s.Terminal, out var st) ? st.Adapter : null;
                if (adapter == "web" && ed.Css is null)
                    errors.Add($"screens/{s.Terminal}: element '{en}': all: true on a web terminal needs css");
                else if (adapter is not null and not "web" and not "uia" and not "atspi" and not "android")
                    errors.Add($"screens/{s.Terminal}: element '{en}': all: true works with web, uia, atspi and android elements");
            }
            foreach (var r in s.Screens)
            {
                Regex(r.Title, $"screens/{s.Terminal}: screen '{r.Id}': title");
                Regex(r.Url, $"screens/{s.Terminal}: screen '{r.Id}': url");
                Regex(r.Activity, $"screens/{s.Terminal}: screen '{r.Id}': activity");
            }
            var sAdapter = terms.TryGetValue(s.Terminal, out var sTerm) ? sTerm.Adapter : null;
            // 1.62A(android): activity の規則と exact は android だけ。system. で始まるダイアログの ID は組み込みの名前に取っておく
            if (sAdapter is not null and not "android")
            {
                foreach (var r in s.Screens.Where(r => r.Activity is not null)) errors.Add($"screens/{s.Terminal}: screen '{r.Id}': activity works with android terminals");
                foreach (var (en, _) in s.Elements.Where(p => p.Value.Exact)) errors.Add($"screens/{s.Terminal}: element '{en}': exact works with android terminals");
            }
            if (sAdapter == "android")
                foreach (var dr in s.Dialogs.Where(x => x.Id.StartsWith("system.", StringComparison.Ordinal)))
                    errors.Add($"screens/{s.Terminal}: dialog '{dr.Id}': ids starting with 'system.' are built in on android terminals ({string.Join(", ", Android.AndroidWindows.BuiltInDialogs)})");
            foreach (var d in s.Dialogs)
            {
                Regex(d.Title, $"screens/{s.Terminal}: dialog '{d.Id}': title");
                Regex(d.Class, $"screens/{s.Terminal}: dialog '{d.Id}': class");
                Regex(d.Text, $"screens/{s.Terminal}: dialog '{d.Id}': text");
                if (d.Title is null && d.Class is null && d.Text is null) errors.Add($"screens/{s.Terminal}: dialog '{d.Id}' needs title, class or text");
                if (d.Class is not null && sAdapter is not null and not "uia")
                    errors.Add($"screens/{s.Terminal}: dialog '{d.Id}': class works with uia terminals");
                if (d.Text is not null && sAdapter is not null and not ("uia" or "atspi" or "android"))
                    errors.Add($"screens/{s.Terminal}: dialog '{d.Id}': text works with uia, atspi and android terminals");
            }
            // 1.37A(X-4 / X-10): in(ダイアログの窓の下を探す)と button(標準のダイアログのボタン、Win32)
            foreach (var (en, ed) in s.Elements)
            {
                // 1.44A(D-3): window は記号の値 window.state の名前。ui(ui.blocked)・process(process.state)も同じくエージェントが自分で読む
                if (en is "window" or "ui" or "process") errors.Add($"screens/{s.Terminal}: element name '{en}' is reserved ({en}.* is read by the agent)");
                if (ed.In is { } inId)
                {
                    if (!s.Dialogs.Any(d => d.Id == inId) && !(sAdapter == "android" && Android.AndroidWindows.BuiltInDialogs.Contains(inId)))
                        errors.Add($"screens/{s.Terminal}: element '{en}': in '{inId}' is not a dialog of this terminal");
                    if (sAdapter is not null and not ("uia" or "atspi" or "android")) errors.Add($"screens/{s.Terminal}: element '{en}': in works with uia, atspi and android terminals");
                }
                if (ed.Button is { } bid)
                {
                    if (bid <= 0) errors.Add($"screens/{s.Terminal}: element '{en}': button must be a positive control ID");
                    if (ed.In is null) errors.Add($"screens/{s.Terminal}: element '{en}': button needs in (the dialog)");
                    if (ed.Id is not null || ed.Name is not null || ed.Path is not null || ed.All || ed.Css is not null)
                        errors.Add($"screens/{s.Terminal}: element '{en}': button cannot be combined with id, name, path, all or css");
                    if (sAdapter is not null and not "uia") errors.Add($"screens/{s.Terminal}: element '{en}': button works with uia terminals");
                    else if (sTerm is { Win32Dialogs: false }) errors.Add($"screens/{s.Terminal}: element '{en}': button needs win32Dialogs: true on terminal '{s.Terminal}' (system.yaml)");
                }
                // 1.40A(W-9 / W-10): itemName と cell は uia だけ
                if (ed.ItemName is { } inm)
                {
                    if (inm != "text") errors.Add($"screens/{s.Terminal}: element '{en}': itemName must be text");
                    if (sAdapter is not null and not "uia") errors.Add($"screens/{s.Terminal}: element '{en}': itemName works with uia terminals");
                }
                if (ed.Cell is { } cell)
                {
                    if (string.IsNullOrWhiteSpace(cell.Column)) errors.Add($"screens/{s.Terminal}: element '{en}': cell needs column");
                    if (ItemPick.Parse(cell.Row)?.Problem() is { } rowProblem) errors.Add($"screens/{s.Terminal}: element '{en}': cell row: {rowProblem}");
                    if (ed.All || ed.Button is not null) errors.Add($"screens/{s.Terminal}: element '{en}': cell cannot be combined with all or button");
                    if (sAdapter == "uia" && ed.Css is not null) errors.Add($"screens/{s.Terminal}: element '{en}': css is for web terminals");
                    if (sAdapter is not null and not ("uia" or "web")) errors.Add($"screens/{s.Terminal}: element '{en}': cell works with uia and web terminals"); // 1.68A: web も
                }
            }
            if (s.Main is { } mr)
            {
                Regex(mr.Title, $"screens/{s.Terminal}: main: title");
                Regex(mr.Class, $"screens/{s.Terminal}: main: class");
                if (mr.Title is null && mr.Class is null) errors.Add($"screens/{s.Terminal}: main needs title or class");
                if (terms.TryGetValue(s.Terminal, out var mt) && mt.Adapter != "uia") errors.Add($"screens/{s.Terminal}: main works with uia terminals");
            }
        }

        Dur(Model.Settings?.UndefinedSettle, "model: settings.undefinedSettle");
        Dur(Model.Settings?.EventLag, "model: settings.eventLag");
        Dur(Model.Settings?.TransientSettle, "model: settings.transientSettle");
        Dur(Model.Settings?.DeadlineWait, "model: settings.deadlineWait");
        Dur(Model.Settings?.ReachGiveUpAfter, "model: settings.reachGiveUpAfter");
        Dur(Model.Settings?.ActWait, "model: settings.actWait");
        Dur(Model.Settings?.StartupGrace, "model: settings.startupGrace");
        foreach (var (name, tm) in Model.Terminals)
        {
            if (!terms.ContainsKey(name)) errors.Add($"model: unknown terminal '{name}'");
            var screenIds = Screens.TryGetValue(name, out var sd) ? sd.Screens.Select(r => r.Id).ToHashSet() : null;
            DialogHandling(name, tm.Dialogs, $"model: {name}: dialogs", allowOff: false);
            foreach (var f in tm.Forbidden.Where(f => f.In is not null))
            {
                string fw = $"model: {name}: forbidden '{Judging.Evaluator.Name(f)}': in";
                if (f.Log is not null || f.Event is not null) errors.Add($"{fw}: works with dialog, screen, expect or process (not log or event)");
                if (f.In!.Count == 0) errors.Add($"{fw}: list at least one state");
                foreach (var st in f.In.Where(st => !tm.States.ContainsKey(st))) errors.Add($"{fw}: unknown state '{st}'");
            }
            foreach (var (sname, st) in tm.States)
            {
                if (st.Screen is not null && screenIds is not null && !screenIds.Contains(st.Screen))
                    errors.Add($"model: {name}.{sname}: screen '{st.Screen}' is not defined in screens/{name}");
                foreach (var (key, ev) in st.Expect) Expect(key, ev, $"model: {name}.{sname}", name);
                foreach (var a in st.Actions)
                {
                    string aw = $"model: {name}.{sname}.actions";
                    if (a.Goto is not null || a.Reload)
                        Navigation(a.Goto, a.Reload, a.Click is not null || a.Type is not null || a.Select is not null, name, aw);
                    else if (a.Click is null && a.Type is null && a.Select is null) errors.Add($"{aw}: an action needs click, type, select, goto or reload");
                    if (a.Weight < 0) errors.Add($"{aw}: weight must not be negative");
                    if (a.Hold is not null && !Duration.TryParse(a.Hold, out _)) errors.Add($"{aw}: invalid duration '{a.Hold}' in hold");
                    foreach (var (k, i) in (a.Type ?? new()).Concat(a.Select ?? new()))
                    {
                        if ((i.Values is null) == (i.From is null)) errors.Add($"{aw}: input '{k}': write exactly one of values or from");
                        if (i.Values is { Count: 0 }) errors.Add($"{aw}: input '{k}': values is empty");
                        if (i.From is not null)
                        {
                            var parts = i.From.Split('.', 2);
                            if (parts.Length != 2 || !parts[1].Contains('.')) errors.Add($"{aw}: input '{k}': from '{i.From}' must be terminal.element.attribute");
                            else if (!terms.ContainsKey(parts[0])) errors.Add($"{aw}: input '{k}': unknown terminal '{parts[0]}'");
                        }
                    }
                }
                if (st.Actions.Select(Exploring.Explorer.Name).GroupBy(x => x).FirstOrDefault(g => g.Count() > 1) is { } dup)
                    errors.Add($"model: {name}.{sname}.actions: duplicate action name '{dup.Key}' (give each a name)");
            }
            foreach (var f in tm.Forbidden)
            {
                int kinds = (f.Dialog is null ? 0 : 1) + (f.Process is null ? 0 : 1) + (f.Screen is null ? 0 : 1) + (f.Expect is null ? 0 : 1) + (f.Log is null ? 0 : 1) + (f.Event is null ? 0 : 1);
                if (kinds != 1) errors.Add($"model: {name}: forbidden entry must have exactly one of dialog, process, screen, expect, log, event");
                if (f.Event is not null && !tm.Events.ContainsKey(f.Event)) errors.Add($"model: {name}: forbidden event '{f.Event}' is not defined in {name}.events");
                if (f.Process is not null and not ("crashed" or "exited")) errors.Add($"model: {name}: forbidden process must be crashed or exited");
                if (f.Log?.Level is not null && LogLevels.Rank(f.Log.Level) < 0) errors.Add($"model: {name}: unknown log level '{f.Log.Level}'");
                Regex(f.Log?.Pattern, $"model: {name}: forbidden log pattern");
                if (f.Expect is not null) foreach (var (key, ev) in f.Expect) Expect(key, ev, $"model: {name}: forbidden", name);
            }
            foreach (var (ename, e) in tm.Events)
            {
                string ew = $"model: {name}.events.{ename}";
                if ((e.Log is null) == (e.Probe is null)) errors.Add($"{ew}: write exactly one of log or probe");
                if (e.Log is not null)
                {
                    if (terms.TryGetValue(name, out var td) && td.Adapter != "log") errors.Add($"{ew}: log events need a log terminal (adapter: log)");
                    if (e.Log.Level is not null && LogLevels.Rank(e.Log.Level) < 0) errors.Add($"{ew}: unknown log level '{e.Log.Level}'");
                    Regex(e.Log.Pattern, ew + ": pattern");
                }
                if (e.Probe is not null && e.Probe.Length == 0) errors.Add($"{ew}: probe needs the event name");
            }
        }
        foreach (var c in Model.Constraints)
        {
            string where = $"model: constraint '{c.Name}'";
            int triggers = (c.When.Enters is null ? 0 : 1) + (c.When.Changes is null ? 0 : 1) + (c.When.Event is null ? 0 : 1) + (c.When.Adds is null ? 0 : 1) + (c.When.Removes is null ? 0 : 1);
            if (triggers != 1) errors.Add($"{where} when: write exactly one of enters, changes, event, adds, removes");
            foreach (var k in new[] { c.When.Adds, c.When.Removes })
                if (k is not null && !k.Contains('.')) errors.Add($"{where} when: '{k}' must be element.attribute");
            if (c.When.Enters is not null) State(c.When.Terminal, c.When.Enters, where + " when");
            else if (!terms.ContainsKey(c.When.Terminal)) errors.Add($"{where} when: unknown terminal '{c.When.Terminal}'");
            if (c.When.Changes is not null && !c.When.Changes.Contains('.')) errors.Add($"{where} when: changes '{c.When.Changes}' must be element.attribute");
            if (c.When.Event is not null) Event(c.When.Terminal, c.When.Event, where + " when");
            if (c.Then.Reaches is not null && c.Then.Event is not null) errors.Add($"{where} then: write reaches or event, not both");
            if (c.Then.Reaches is not null) State(c.Then.Terminal, c.Then.Reaches, where + " then");
            else if (!Model.Terminals.ContainsKey(c.Then.Terminal) && !terms.ContainsKey(c.Then.Terminal)) errors.Add($"{where} then: unknown terminal '{c.Then.Terminal}'");
            if (c.Then.Event is not null) Event(c.Then.Terminal, c.Then.Event, where + " then");
            if (c.Then.Expect is not null)
            {
                if (c.Then.Event is not null) errors.Add($"{where} then: write expect or event, not both (expect is checked on the terminal's values)");
                if (c.Then.Expect.Count == 0) errors.Add($"{where} then: expect needs at least one element.attribute");
                foreach (var (key, ev) in c.Then.Expect) Expect(key, ev, where + " then.expect", c.Then.Terminal);
            }
            if (!Duration.TryParse(c.Then.Within, out _)) errors.Add($"{where}: then.within must be a duration");
            if (c.Data is not null)
            {
                DataRef(c.Data.Value, c.When.Terminal, c.When.Event, where + " data.value");
                int n = (c.Data.In is null ? 0 : 1) + (c.Data.NotIn is null ? 0 : 1) + (c.Data.EqualTo is null ? 0 : 1) + (c.Data.Contains is null ? 0 : 1);
                if (n != 1) errors.Add($"{where}: data needs exactly one of in, notIn, equalTo, contains");
                DataRef(c.Data.In ?? c.Data.NotIn ?? c.Data.EqualTo ?? c.Data.Contains, c.Then.Terminal, c.Then.Event, where + " data");
            }
            else if (c.Then.Reaches is null && c.Then.Event is null && c.Then.Expect is null) errors.Add($"{where} then: write reaches, event, expect or data");
        }

        foreach (var ag in Model.Agreements)
        {
            string where = $"model: agreement '{ag.Name}'";
            if (string.IsNullOrEmpty(ag.Name)) errors.Add("model: agreement needs a name");
            foreach (var r in new[] { ag.A, ag.B })
            {
                var parts = r.Split('.', 2);
                if (parts.Length != 2 || !parts[1].Contains('.')) errors.Add($"{where}: '{r}' must be terminal.element.attribute");
                else if (!terms.ContainsKey(parts[0])) errors.Add($"{where}: unknown terminal '{parts[0]}'");
            }
            Dur(ag.Settle, where + ": settle");
        }

        var neverNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var nv in Model.Never)
        {
            string where = $"model: never '{nv.Name}'";
            if (string.IsNullOrEmpty(nv.Name)) errors.Add("model: never needs a name");
            else if (!neverNames.Add(nv.Name)) errors.Add($"{where}: two rules have this name (setup.never could not tell them apart)");
            if (nv.When is not { Count: > 0 } && nv.States is not { Count: > 0 } && nv.Event is null) errors.Add($"{where}: write when, states or event");
            foreach (var (r, ev) in nv.When ?? new())
            {
                var parts = r.Split('.', 2);
                if (parts.Length != 2 || !parts[1].Contains('.')) errors.Add($"{where}: '{r}' must be terminal.element.attribute");
                else if (!terms.ContainsKey(parts[0])) errors.Add($"{where}: unknown terminal '{parts[0]}'");
                else Expect(parts[1], ev, where + " when", parts[0]);
            }
            foreach (var (t, st) in nv.States ?? new()) State(t, st, where + " states");
            if (nv.Event is { } nev)
            {
                var parts = nev.Split('.', 2);
                if (parts.Length != 2) errors.Add($"{where}: event '{nev}' must be terminal.event");
                else Event(parts[0], parts[1], where);
                if (nv.For is not null) errors.Add($"{where}: for cannot be used with event (an event has no length)");
            }
            Dur(nv.For, where + ": for");
        }
        void NeverSwitch(Dictionary<string, string>? map, string where)
        {
            foreach (var (name, v) in map ?? new())
            {
                if (!neverNames.Contains(name)) errors.Add($"{where}: the model has no never rule '{name}'");
                if (Judging.NeverRules.Switch(v) is null) errors.Add($"{where}.{name}: write on or off (was '{v}')");
            }
        }
        void Tolerate(List<TolerateDef>? list, string where, StepDef? step)
        {
            for (int i = 0; i < (list?.Count ?? 0); i++)
            {
                var t = list![i];
                string tw = $"{where}[{i + 1}]";
                if (string.IsNullOrWhiteSpace(t.Reason)) errors.Add($"{tw}: write a reason");
                if (string.IsNullOrEmpty(t.Contains) && string.IsNullOrEmpty(t.Pattern)) errors.Add($"{tw}: write contains or pattern (which finding is expected)");
                Regex(t.Pattern, tw + ".pattern");
                if (t.Terminal is not null && !terms.ContainsKey(t.Terminal)) errors.Add($"{tw}: unknown terminal '{t.Terminal}'");
                if (t.Max is <= 0) errors.Add($"{tw}: max must be positive");
                if (Judging.Tolerance.StepKinds.Contains(t.Kind))
                {
                    if (step is not { ContinueOnFailure: true }) errors.Add($"{tw}: {t.Kind} can be tolerated only on a step with continueOnFailure: true (otherwise the later steps do not run and nothing would be checked)");
                }
                else if (!Judging.Tolerance.Kinds.Contains(t.Kind))
                    errors.Add($"{tw}: kind '{t.Kind}' cannot be tolerated (use {string.Join(", ", Judging.Tolerance.Kinds)}{(step is null ? "" : ", " + string.Join(", ", Judging.Tolerance.StepKinds))})");
            }
        }

        var ids = new HashSet<string>();
        foreach (var s in Scenarios)
        {
            string where = $"scenarios/{s.Scenario}";
            if (!ids.Add(s.Scenario)) errors.Add($"{where}: duplicate scenario id");
            foreach (var r in s.Setup.Reset) if (!System.Commands.ContainsKey(r)) errors.Add($"{where}: setup.reset: '{r}' is not an allowed command in system.yaml");
            foreach (var l in s.Setup.Launch) if (!terms.ContainsKey(l)) errors.Add($"{where}: setup.launch: unknown terminal '{l}'");
            // 1.30A(T-3): 起動の上書きは、このシナリオが起動する uia / log の端末(実行ファイルのあるもの)だけ
            foreach (var (term, ov) in s.Setup.LaunchWith ?? new())
            {
                string lw = $"{where}: setup.launchWith.{term}";
                if (!terms.TryGetValue(term, out var td)) { errors.Add($"{lw}: unknown terminal '{term}'"); continue; }
                if (!s.Setup.Launch.Contains(term)) errors.Add($"{lw}: the terminal is not in setup.launch");
                // 1.69A: --system で替えた環境のブラウザーには args / env が無い。使わないと実行のときに知らせる(Runner)
                if (IgnoresLaunchWith(td)) continue;
                if (td.Adapter is not ("uia" or "atspi" or "log") || td.Launch?.Path is null) errors.Add($"{lw}: only uia / atspi / log terminals with launch.path can be overridden (adapter {td.Adapter})");
                if (ov is null || (ov.Args is null && ov.Env is null)) errors.Add($"{lw}: write args or env");
            }
            // 1.16A(G-11): 入力に書いた秘密のファイルがあるか(値は読まない・出さない)
            foreach (var name in s.Steps.Where(st => st.Do is not null)
                         .SelectMany(st => (st.Do!.Type?.Values ?? Enumerable.Empty<string>()).Concat(st.Do.Select?.Values ?? Enumerable.Empty<string>()).Concat(st.Do.AddSelect?.Values ?? Enumerable.Empty<string>()).Concat(st.Do.Probe is { } pr ? [pr] : []))
                         .SelectMany(Secrets.Names).Distinct(StringComparer.Ordinal))
                if (!File.Exists(Path.Combine(Root, Secrets.RelativePath(name))))
                    errors.Add($"{where}: secret '{name}' not found (secrets/{name}; secrets/ is not in Git, create it on each machine)");
            foreach (var (term, handles) in s.Setup.Dialogs ?? new())
                DialogHandling(term, handles, $"{where}: setup.dialogs.{term}", allowOff: true);
            NeverSwitch(s.Setup.Never, $"{where}: setup.never");
            Tolerate(s.Tolerate, $"{where}: tolerate", null);
            for (int i = 0; i < s.Steps.Count; i++)
            {
                var st = s.Steps[i];
                string sw = $"{where}: step {i + 1}";
                if (st.On is not null && !terms.ContainsKey(st.On)) errors.Add($"{sw}: unknown terminal '{st.On}'");
                if (st.Dialogs is not null)
                {
                    if (st.On is null) errors.Add($"{sw}: dialogs needs on (the terminal whose dialogs it handles)");
                    else DialogHandling(st.On, st.Dialogs, $"{sw}: dialogs", allowOff: true);
                }
                NeverSwitch(st.Never, $"{sw}: never");
                Tolerate(st.Tolerate, $"{sw}: tolerate", st);
                if (st.Do is not null) Do(st, sw);
                if (st.Parallel is not null)
                {
                    if (st.Parallel.Count < 2) errors.Add($"{sw}: parallel needs at least two steps");
                    if (st.Do is not null) errors.Add($"{sw}: write do inside parallel, not beside it");
                    for (int j = 0; j < st.Parallel.Count; j++)
                    {
                        var sub = st.Parallel[j];
                        string pw = $"{sw} parallel {j + 1}";
                        if (sub.On is not null && !terms.ContainsKey(sub.On)) errors.Add($"{pw}: unknown terminal '{sub.On}'");
                        if (sub.Reach is not null || sub.Capture is not null || sub.Parallel is not null || sub.Quiet is not null || sub.Hold is not null || sub.Check is not null || sub.Never is not null || sub.Tolerate is not null)
                            errors.Add($"{pw}: only on, do, wait, onlyIn and note are allowed inside parallel (write reach on the parallel step)");
                        if (sub.Do is not null) Do(sub, pw);
                        if (sub.OnlyIn is not null)
                        {
                            if (sub.On is null) errors.Add($"{pw}: onlyIn needs on");
                            else State(sub.On, sub.OnlyIn, pw + " onlyIn");
                        }
                        if (sub.Wait is not null) Dur(sub.Wait, pw + ": wait");
                        if (sub.Do is null && sub.Wait is null) errors.Add($"{pw}: empty step");
                        if (st.Sync)
                        {
                            // 1.43A(N-3): 同じ時刻に呼ぶのは、別々の端末の要素への操作 1 つずつ
                            if (sub.Wait is not null || sub.OnlyIn is not null) errors.Add($"{pw}: wait and onlyIn are not allowed in a sync parallel step");
                            if (sub.On is null) errors.Add($"{pw}: a sync parallel step needs on");
                            else if (st.Parallel.Take(j).Any(o => o.On == sub.On)) errors.Add($"{pw}: terminal '{sub.On}' appears twice in a sync parallel step (one action per terminal)");
                            if (sub.Do is { } sd && (sd.IsFault || sd.Ordered().Count != 1 || !sd.HasElementAction))
                                errors.Add($"{pw}: do in a sync parallel step needs exactly one element action (click, type, select, addSelect, expand or collapse)");
                            if (sub.On is not null && terms.TryGetValue(sub.On, out var std) && std.Adapter is not ("uia" or "web"))
                                errors.Add($"{pw}: terminal '{sub.On}' cannot be operated (adapter {std.Adapter})");
                        }
                    }
                }
                else if (st.Sync) errors.Add($"{sw}: sync needs parallel");
                if (st.Quiet is not null) Dur(st.Quiet, sw + ": quiet");
                if (st.Hold is not null) Dur(st.Hold, sw + ": hold");
                if (st.OnlyIn is not null)
                {
                    if (st.On is null) errors.Add($"{sw}: onlyIn needs on");
                    else State(st.On, st.OnlyIn, sw + " onlyIn");
                }
                if (st.Reach is not null)
                {
                    var rt = st.Reach.Terminal ?? st.On;
                    if (rt is null) errors.Add($"{sw}: reach needs a terminal (reach.terminal or on)");
                    else State(rt, st.Reach.State, sw + " reach");
                    if (!Duration.TryParse(st.Reach.Within, out var within)) errors.Add($"{sw}: reach.within must be a duration");
                    else if (st.Reach.GiveUpAfter is not null)
                    {
                        // 1.35A(U-2(B)): within より短くないと意味が無い
                        if (!Duration.TryParse(st.Reach.GiveUpAfter, out var gu) || gu <= TimeSpan.Zero) errors.Add($"{sw}: reach.giveUpAfter must be a positive duration");
                        else if (gu >= within) errors.Add($"{sw}: reach.giveUpAfter ({st.Reach.GiveUpAfter}) must be shorter than within ({st.Reach.Within})");
                    }
                    if (st.Reach.Expect is not null) foreach (var (key, ev) in st.Reach.Expect) Expect(key, ev, sw + " reach.expect", rt);
                }
                if (st.Capture is not null && (st.Reach?.Terminal ?? st.On) is null) errors.Add($"{sw}: capture needs a terminal");
                if (st.Wait is not null) Dur(st.Wait, sw + ": wait");
                if (st.Check is not null) Check(st.Check, sw + ": check");
                if (st.Do is null && st.Reach is null && st.Wait is null && st.Capture is null && st.Parallel is null && st.Quiet is null && st.Hold is null && st.Check is null) errors.Add($"{sw}: empty step");
            }
            if (s.Explore is { } ex)
            {
                string ew = $"{where}: explore";
                if (ex.Steps <= 0) errors.Add($"{ew}: steps must be positive");
                if (ex.FaultRate is < 0 or > 1) errors.Add($"{ew}: faultRate must be between 0 and 1");
                if (ex.Parallel is < 0 or > 1) errors.Add($"{ew}: parallel must be between 0 and 1");
                Dur(ex.Quiet, ew + ": quiet");
                foreach (var t in ex.Terminals)
                    if (!Model.Terminals.TryGetValue(t, out var tm)) errors.Add($"{ew}: terminals: '{t}' is not in the model");
                    else if (!tm.States.Values.Any(x => x.Actions.Count > 0)) errors.Add($"{ew}: terminals: '{t}' has no actions in the model");
                if (ex.Terminals.Count == 0 && !Model.Terminals.Values.Any(tm => tm.States.Values.Any(x => x.Actions.Count > 0)))
                    errors.Add($"{ew}: the model has no actions (write actions under the states)");
                foreach (var f in ex.Faults)
                {
                    if (!f.IsFault || f.HasElementAction) errors.Add($"{ew}: faults: write restart or kill");
                    else Fault(f, ew + ": faults");
                }
            }
        }
        return errors;

        void Do(StepDef st, string sw)
        {
            var d = st.Do!;
            if (d.IsFault)
            {
                if (d.HasElementAction || (d.Restart is not null && d.Kill is not null))
                    errors.Add($"{sw}: write restart or kill alone in 'do'");
                Fault(d, sw);
                return;
            }
            if (st.On is null) errors.Add($"{sw}: 'do' needs 'on'");
            // 1.68A([仮案-101]): 項目・行の条件
            var adapter = st.On is not null && terms.TryGetValue(st.On, out var ont) ? ont.Adapter : null;
            foreach (var (el, text) in (d.Select ?? new()).Concat(d.AddSelect ?? new()))
                if (ItemPick.Parse(text) is { } pick)
                {
                    if (pick.Problem() is { } pp) errors.Add($"{sw}: select {el}: {pp}");
                    if (adapter == "android") errors.Add($"{sw}: select {el}: write the item's name (contains and pattern do not work on android terminals)");
                    if (adapter == "atspi" && pick.Column is not null) errors.Add($"{sw}: select {el}: column works on uia and web terminals");
                    if (pick.Kind == "selected") errors.Add($"{sw}: select {el}: selected cannot be used to select");
                }
            CellDef? CellOf(string key) => st.On is not null && Screens.TryGetValue(st.On, out var sc) && sc.Elements.TryGetValue(key, out var ce) ? ce.Cell : null;
            var targets = new[] { d.Click, d.Expand, d.Collapse }.OfType<string>().Concat((d.Type ?? new()).Keys).Concat((d.Select ?? new()).Keys).Concat((d.AddSelect ?? new()).Keys).ToList();
            if (d.Row is { } rd)
            {
                if (rd.ToPick() is not { } rp) errors.Add($"{sw}: row: write exactly one of equal, contains, pattern or selected: true");
                else if (rp.Problem() is { } rpp) errors.Add($"{sw}: row: {rpp}");
                if (targets.Count == 0) errors.Add($"{sw}: row needs an element action in the same do");
                foreach (var k in targets.Where(k => CellOf(k) is null)) errors.Add($"{sw}: row: element '{k}' has no cell in screens (row chooses the row of a table cell)");
            }
            else
                foreach (var k in targets.Where(k => CellOf(k) is { Row.Length: 0 })) errors.Add($"{sw}: element '{k}' has a cell without a row (write row in this do)");
            if (d.Probe is not null)
            {
                // 1.31A(T-2): プローブへの命令は uia / log の端末だけ、単独で
                if (d.HasElementAction || d.IsNavigation) errors.Add($"{sw}: write probe alone in 'do' (without click, type, select, goto, reload or back)");
                if (string.IsNullOrWhiteSpace(d.Probe)) errors.Add($"{sw}: probe needs a command line");
                if (st.On is not null && System.Terminals.TryGetValue(st.On, out var pt) && pt.Adapter is not ("uia" or "atspi" or "log"))
                    errors.Add($"{sw}: probe commands work only on uia / atspi / log terminals ('{st.On}' is {pt.Adapter})");   // 1.53A: atspi(Linux のプローブ)も
                return;
            }
            if (d.IsNavigation)
            {
                Navigation(d.Goto, d.Reload, d.HasElementAction, st.On, sw, d.Back);
                return;
            }
            if (!d.HasElementAction) errors.Add($"{sw}: 'do' needs click, type, select, goto, reload, back or probe");
            // 1.39A(W-6 / W-7): addSelect は UIA の端末だけ。expand / collapse は 1.69A から web も(表のセルを除く)
            if (st.On is not null && System.Terminals.TryGetValue(st.On, out var ut) && ut.Adapter != "uia")
            {
                if (d.AddSelect is not null) errors.Add($"{sw}: addSelect works only on uia terminals ('{st.On}' is {ut.Adapter})");
                foreach (var key in new[] { d.Expand, d.Collapse }.OfType<string>())
                    if (ut.Adapter != "web") errors.Add($"{sw}: expand and collapse work only on uia and web terminals ('{st.On}' is {ut.Adapter})");
                    else if (Screens.GetValueOrDefault(st.On)?.Elements.GetValueOrDefault(key)?.Cell is not null) errors.Add($"{sw}: expand and collapse do not work on a table cell ('{key}') on web terminals");
            }
        }

        // 1.45A(D-1): ダイアログの扱い。uia の端末だけ、ID は screens の dialogs にあるもの、wait / do / allow / off のどれか 1 つ
        void DialogHandling(string term, Dictionary<string, DialogHandleDef> handles, string where, bool allowOff)
        {
            if (handles.Count == 0) return;
            if (!terms.TryGetValue(term, out var td)) { errors.Add($"{where}: unknown terminal '{term}'"); return; }
            if (td.Adapter is not ("uia" or "atspi" or "android")) errors.Add($"{where}: dialog handling works only on uia, atspi and android terminals ('{term}' is {td.Adapter})");   // 1.54A: atspi も、1.62A: android も
            var known = Screens.TryGetValue(term, out var dsd) ? dsd.Dialogs.Select(d => d.Id).ToHashSet(StringComparer.Ordinal) : new HashSet<string>();
            if (td.Adapter == "android") known.UnionWith(Android.AndroidWindows.BuiltInDialogs);   // 1.62A: system.anr / system.crash / system.permission
            foreach (var (id, h) in handles)
            {
                string hw = $"{where}.{id}";
                if (!known.Contains(id)) errors.Add($"{hw}: '{id}' is not a dialog of screens/{term} (name it under dialogs)");
                int kinds = (h.Wait is null ? 0 : 1) + (h.Do is null ? 0 : 1) + (h.Allow ? 1 : 0) + (h.Off ? 1 : 0);
                if (kinds != 1) { errors.Add($"{hw}: write exactly one of wait, do, allow, off"); continue; }
                if (h.Off && !allowOff) errors.Add($"{hw}: off works only in a scenario (setup.dialogs) or a step (dialogs)");
                if (h.Max is not null && h.Do is null) errors.Add($"{hw}: max works only with do");
                if (h.Max is < 0) errors.Add($"{hw}: max must be 0 or more");
                if (h.Wait is not null && (!Duration.TryParse(h.Wait, out var wt) || wt <= TimeSpan.Zero)) errors.Add($"{hw}: wait must be a positive duration");
                if (h.Do is { } d)
                {
                    if (d.IsFault || d.IsNavigation) errors.Add($"{hw}: do can click, type, select or send a probe command (not restart, kill, goto, reload or back)");
                    else if (d.Probe is not null && d.HasElementAction) errors.Add($"{hw}: write probe alone in do");
                    else if (d.Probe is null && !d.HasElementAction) errors.Add($"{hw}: do needs click, type, select or probe");
                }
            }
        }

        // 1.23A / 1.24A(P-6): goto / reload は Web の端末だけ、単独で、秘密なし(シナリオの do と探索の操作で同じ決まり)
        void Navigation(string? go, bool reload, bool others, string? term, string where, bool back = false)
        {
            if (back)
            {
                // 1.63B(android): back は android の端末だけ、単独で
                if (others || go is not null || reload) errors.Add($"{where}: write back alone (without click, type, select, goto or reload)");
                if (term is not null && System.Terminals.TryGetValue(term, out var bt) && bt.Adapter != "android")
                    errors.Add($"{where}: back works only on android terminals ('{term}' is {bt.Adapter})");
                return;
            }
            if (others || (go is not null && reload)) errors.Add($"{where}: write goto or reload alone (without click, type, select or each other)");
            if (term is not null && System.Terminals.TryGetValue(term, out var nt) && nt.Adapter != "web")
                errors.Add($"{where}: goto and reload work only on web terminals ('{term}' is {nt.Adapter})");
            if (go is not null && string.IsNullOrWhiteSpace(go)) errors.Add($"{where}: goto needs a URL or a path");
            if (Secrets.Names(go).Count > 0) errors.Add($"{where}: goto cannot use ${{secret:}} (a URL stays in the browser history and server logs)");
        }

        void Fault(ActionDef d, string where)
        {
            var (kind, term) = d.Restart is not null ? ("restart", d.Restart) : ("kill", d.Kill!);
            if (!System.Terminals.TryGetValue(term, out var td)) errors.Add($"{where}: {kind}: unknown terminal '{term}'");
            else if (!td.Faults.Contains(kind)) errors.Add($"{where}: {kind} is not allowed for terminal '{term}' (add it to faults in system.yaml)");
        }

        // 1.61A: ステップの確認。実行してよいのは commands に書いた run だけ(http は合否を返さない)
        void Check(CheckDef c, string where)
        {
            if (c.Http is { } h)
            {
                if (c.Command is not null || c.Pass is not null || c.Env is not null) errors.Add($"{where}: write http alone (command, pass and env are for commands)");
                HttpCheck(h, c, where + ".http");
            }
            else if (string.IsNullOrEmpty(c.Command)) errors.Add($"{where}: write command or http");
            else if (!System.Commands.TryGetValue(c.Command, out var cmd)) errors.Add($"{where}: '{c.Command}' is not an allowed command in system.yaml");
            else if (cmd.Run is null) errors.Add($"{where}: command '{c.Command}' needs run (an http command cannot decide a check; write check: {{ http: {{ url: … }} }})");
            if (!Judging.CheckRule.IsValidPass(c.Pass)) errors.Add($"{where}: pass must be exit0 or true (was '{c.Pass}')");
            foreach (var (name, from) in c.Capture ?? new())
            {
                if (!EnvName().IsMatch(name)) errors.Add($"{where}.capture: '{name}' is not a variable name (letters, digits, _)");
                if (c.Http is null && from != Judging.CheckRule.Last) errors.Add($"{where}.capture.{name}: write last (the last line the command prints; was '{from}')");
            }
            if (c.Capture is { Count: > 0 } && c.Http is null && c.Pass == Judging.CheckRule.True) errors.Add($"{where}.capture: with pass: true the last line is always True (use pass: exit0)");
            if (c.Capture is { Count: > 0 } && c.Http is { } hh && Judging.HttpCheckRule.MethodOf(hh) == "HEAD") errors.Add($"{where}.capture: HEAD returns no body");
            Dur(c.Within, where + ".within");
            if (c.Every is not null && (!Duration.TryParse(c.Every, out var every) || every <= TimeSpan.Zero)) errors.Add($"{where}.every: must be a positive duration");
            foreach (var (name, value) in c.Env ?? new())
            {
                if (!EnvName().IsMatch(name)) errors.Add($"{where}.env: '{name}' is not an environment variable name (letters, digits, _)");
                foreach (var secret in Secrets.Names(value).Distinct(StringComparer.Ordinal))
                    if (!File.Exists(Path.Combine(Root, Secrets.RelativePath(secret))))
                        errors.Add($"{where}.env: secret '{secret}' not found (secrets/{secret}; secrets/ is not in Git, create it on each machine)");
            }
        }

        // 1.64A: ネットワーク応答の確認([仮案-97])
        void HttpCheck(HttpCheckDef h, CheckDef c, string where)
        {
            var allowed = Judging.HttpCheckRule.AllowedOrigins(System);
            if (Judging.HttpCheckRule.OriginOf(h.Url) is not { } origin) errors.Add($"{where}.url: '{h.Url}' must be an http(s) URL whose host is written out (variables only in the path and query)");
            else if (!allowed.Contains(origin)) errors.Add($"{where}.url: {origin} is not in system.yaml (add it to checkOrigins; allowed: {(allowed.Count == 0 ? "none" : string.Join(", ", allowed))})");
            if (Secrets.Names(h.Url).Count > 0) errors.Add($"{where}.url: a secret in the URL would be recorded (write it in headers or body)");
            var method = Judging.HttpCheckRule.MethodOf(h);
            if (!Judging.HttpCheckRule.Methods.Contains(method)) errors.Add($"{where}.method: '{h.Method}' must be one of {string.Join(", ", Judging.HttpCheckRule.Methods)}");
            else if (c.Within is not null && !Judging.HttpCheckRule.IsRepeatable(h)) errors.Add($"{where}: within sends the request again and again, so it is only for GET and HEAD (was {method})");
            if (method is "GET" or "HEAD" && h.Body is not null) errors.Add($"{where}: {method} has no body");
            if (method == "HEAD" && (h.Expect is not null || h.Text is not null)) errors.Add($"{where}: HEAD returns no body (only status can be checked)");
            if (h.Status is { List: not null }) errors.Add($"{where}.status: write one code or a range ({{ min: 400, max: 499 }})");
            foreach (var (path, ev) in h.Expect ?? new()) if (ev.Pattern is not null) Regex(ev.Pattern, $"{where}.expect.{path}");
            Regex(h.Text?.Pattern, where + ".text");
            if (h.Timeout is not null && (!Duration.TryParse(h.Timeout, out var to) || to <= TimeSpan.Zero)) errors.Add($"{where}.timeout: must be a positive duration");
            foreach (var secret in (h.Headers?.Values ?? Enumerable.Empty<string>()).Append(h.Body ?? "").SelectMany(Secrets.Names).Distinct(StringComparer.Ordinal))
                if (!File.Exists(Path.Combine(Root, Secrets.RelativePath(secret))))
                    errors.Add($"{where}: secret '{secret}' not found (secrets/{secret}; secrets/ is not in Git, create it on each machine)");
        }

        void Dur(string? text, string where)
        {
            if (text is not null && !Duration.TryParse(text, out _)) errors.Add($"{where}: invalid duration '{text}'");
        }

        void Regex(string? pattern, string where)
        {
            if (pattern is null) return;
            try { _ = new Regex(pattern); }
            catch (ArgumentException e) { errors.Add($"{where}: invalid regex: {e.Message}"); }
        }

        void Expect(string key, ExpectValue ev, string where, string? terminal = null)
        {
            if (!key.Contains('.')) errors.Add($"{where}: key '{key}' must be element.attribute");
            // 1.25A(G-13): covered は Web だけ(UIA には中心の点で一番上の要素を調べる手段を入れていない)
            if (key.EndsWith(".covered", StringComparison.Ordinal) && terminal is not null && terms.TryGetValue(terminal, out var td) && td.Adapter == "uia")
                errors.Add($"{where}: {key}: covered is read only on web terminals ('{terminal}' is uia)");
            // 1.44A(D-3): window.state は UIA の端末の主ウィンドウの状態(03 §3.1)。window に state のほかの属性は無い
            if (key.StartsWith("window.", StringComparison.Ordinal))
            {
                if (key != "window.state") errors.Add($"{where}: {key}: window has only the attribute state");
                else if (terminal is not null && terms.TryGetValue(terminal, out var wtd) && wtd.Adapter != "uia")
                    errors.Add($"{where}: {key}: window.state is read only on uia terminals ('{terminal}' is {wtd.Adapter})");
                else if (ev.Equal is { } wv && !Judging.WindowKinds.States.Contains(wv))
                    errors.Add($"{where}: {key}: '{wv}' is not a window state ({string.Join(" / ", Judging.WindowKinds.States)})");
            }
            Regex(ev.Pattern, $"{where}: {key}: pattern");
        }

        void State(string terminal, string state, string where)
        {
            if (!Model.Terminals.TryGetValue(terminal, out var tm)) errors.Add($"{where}: terminal '{terminal}' has no model");
            else if (!tm.States.ContainsKey(state)) errors.Add($"{where}: unknown state '{terminal}.{state}'");
        }

        void Event(string terminal, string ev, string where)
        {
            if (!Model.Terminals.TryGetValue(terminal, out var tm) || !tm.Events.ContainsKey(ev)) errors.Add($"{where}: unknown event '{terminal}.{ev}' (define it in model terminals.{terminal}.events)");
        }

        // 出来事の側は event.<値の名前>、端末の側は 端末.要素.属性
        void DataRef(string? reference, string terminal, string? ev, string where)
        {
            if (reference is null) return;
            if (ev is not null)
            {
                if (!reference.StartsWith("event.", StringComparison.Ordinal) || reference.Length <= 6) { errors.Add($"{where}: '{reference}' must be event.<field> (the side is the event '{terminal}.{ev}')"); return; }
                var field = reference[6..];
                if (Model.Terminals.TryGetValue(terminal, out var tm) && tm.Events.TryGetValue(ev, out var ed) && ed.Log?.Pattern is { } pat)
                {
                    try
                    {
                        if (!new Regex(pat).GetGroupNames().Contains(field)) errors.Add($"{where}: the pattern of event '{terminal}.{ev}' has no group '{field}'");
                    }
                    catch (ArgumentException) { } // パターンの誤りは別に出す
                }
                return;
            }
            var parts = reference.Split('.', 2);
            if (parts.Length != 2 || !parts[1].Contains('.')) errors.Add($"{where}: '{reference}' must be terminal.element.attribute");
            else if (parts[0] != terminal) errors.Add($"{where}: '{reference}' must refer to terminal '{terminal}'");
        }
    }

    /// <summary>
    /// system.yaml を読んだ後の値の文字列(項目、一覧の要素、辞書の値)の <c>${env:NAME}</c> / <c>${defs}</c> を置き換える。
    /// 定義の型(この名前空間のクラス)をたどる。辞書のキーは置き換えない。
    /// </summary>
    internal static void ExpandPlaceholders(object? node, Func<string, string> expand)
    {
        switch (node)
        {
            case null or string: return;
            case List<string> list:
                for (int i = 0; i < list.Count; i++) list[i] = expand(list[i]);
                return;
            case Dictionary<string, string> map:
                foreach (var k in map.Keys.ToList()) map[k] = expand(map[k]);
                return;
            case global::System.Collections.IDictionary dict:
                foreach (var v in dict.Values) ExpandPlaceholders(v, expand);
                return;
            case global::System.Collections.IList items:
                foreach (var v in items) ExpandPlaceholders(v, expand);
                return;
        }
        var type = node.GetType();
        if (type.Namespace != typeof(DefinitionSet).Namespace) return;
        foreach (var prop in type.GetProperties(global::System.Reflection.BindingFlags.Public | global::System.Reflection.BindingFlags.Instance))
        {
            if (!prop.CanRead || prop.GetIndexParameters().Length > 0) continue;
            if (prop.PropertyType == typeof(string))
            {
                if (prop.CanWrite && prop.GetValue(node) is string text) prop.SetValue(node, expand(text));
            }
            else if (!prop.PropertyType.IsValueType) ExpandPlaceholders(prop.GetValue(node), expand);
        }
    }

    /// <summary>
    /// 1.42A(N-2): 端末で操作する要素(モデルの探索の操作の click / type / select と、シナリオの do の click / type / select / addSelect /
    /// expand / collapse。parallel の中も)。configure の targets になり、エージェントが先に探して操作に使い回す([仮案-74]、03 §3.1.3)。
    /// </summary>
    public SortedSet<string> ActionKeys(string terminal)
    {
        var keys = new SortedSet<string>(StringComparer.Ordinal);
        if (Model.Terminals.TryGetValue(terminal, out var tm))
            foreach (var a in tm.States.Values.SelectMany(s => s.Actions))
            {
                if (a.Click is not null) keys.Add(a.Click);
                keys.UnionWith(a.Type?.Keys ?? Enumerable.Empty<string>());
                keys.UnionWith(a.Select?.Keys ?? Enumerable.Empty<string>());
            }
        IEnumerable<StepDef> Flat(IEnumerable<StepDef> steps) => steps.SelectMany(st => st.Parallel is { } par ? Flat(par).Prepend(st) : [st]);
        foreach (var st in Scenarios.SelectMany(sc => Flat(sc.Steps)))
        {
            if (st.On != terminal || st.Do is not { } d) continue;
            foreach (var k in new[] { d.Click, d.Expand, d.Collapse }) if (k is not null) keys.Add(k);
            foreach (var m in new[] { d.Type, d.Select, d.AddSelect }) if (m is not null) keys.UnionWith(m.Keys);
        }
        return keys;
    }

    /// <summary>端末ごとに、エージェントに読ませる参照要素のキー(モデル、画面判定ルール、シナリオの capture / reach.expect から集める)。</summary>
    public SortedSet<string> WatchKeys(string terminal)
    {
        var keys = new SortedSet<string>(StringComparer.Ordinal);
        if (Model.Terminals.TryGetValue(terminal, out var tm))
        {
            foreach (var st in tm.States.Values) keys.UnionWith(st.Expect.Keys);
            foreach (var f in tm.Forbidden) if (f.Expect is not null) keys.UnionWith(f.Expect.Keys);
        }
        foreach (var c in Model.Constraints)
            foreach (var k in new[] { c.When.Changes, c.When.Adds, c.When.Removes })
                if (k is not null && c.When.Terminal == terminal) keys.Add(k);
        foreach (var ag in Model.Agreements)
            foreach (var r in new[] { ag.A, ag.B })
                if (r.StartsWith(terminal + ".", StringComparison.Ordinal)) keys.Add(r[(terminal.Length + 1)..]);
        foreach (var r in Model.Never.SelectMany(n => n.When?.Keys ?? Enumerable.Empty<string>())) // 1.65A
            if (r.StartsWith(terminal + ".", StringComparison.Ordinal)) keys.Add(r[(terminal.Length + 1)..]);
        foreach (var c in Model.Constraints)
            if (c.Then.Expect is not null && c.Then.Terminal == terminal) keys.UnionWith(c.Then.Expect.Keys);
        foreach (var c in Model.Constraints)
            if (c.Data is not null)
                foreach (var r in new[] { c.Data.Value, c.Data.In, c.Data.NotIn, c.Data.EqualTo, c.Data.Contains })
                    if (r is not null && r.StartsWith(terminal + ".", StringComparison.Ordinal)) keys.Add(r[(terminal.Length + 1)..]);
        if (Screens.TryGetValue(terminal, out var sd))
            foreach (var r in sd.Screens) foreach (var e in r.Exists) keys.Add(e + ".exists");
        foreach (var mt in Model.Terminals.Values)
            foreach (var a in mt.States.Values.SelectMany(x => x.Actions))
                foreach (var i in (a.Type ?? new()).Values.Concat((a.Select ?? new()).Values))
                    if (i.From is not null && i.From.StartsWith(terminal + ".", StringComparison.Ordinal)) keys.Add(i.From[(terminal.Length + 1)..]);
        foreach (var s in Scenarios)
            foreach (var st in s.Steps)
            {
                var term = st.Reach?.Terminal ?? st.On;
                if (term != terminal) continue;
                if (st.Capture is not null) keys.UnionWith(st.Capture.Values);
                if (st.Reach?.Expect is not null) keys.UnionWith(st.Reach.Expect.Keys);
            }
        keys.Remove("process.state");
        return keys;
    }

    /// <summary>端末ごとに、エージェントが送るプローブの出来事の名前(モデルの events に書いたものだけ。1.5A)。</summary>
    public SortedSet<string> ProbeEvents(string terminal) =>
        new(Model.Terminals.TryGetValue(terminal, out var tm) ? tm.Events.Values.Where(e => e.Probe is not null).Select(e => e.Probe!) : [], StringComparer.Ordinal);

    private static void CheckSchema(int schema, string where)
    {
        if (schema != AppInfo.DefinitionSchema)
            throw new DefinitionException($"{where}: schema must be {AppInfo.DefinitionSchema} (found {schema})");
    }

    private static IEnumerable<string> Files(string root, string sub)
    {
        var dir = Path.Combine(root, sub);
        if (!Directory.Exists(dir)) return [];
        return Directory.EnumerateFiles(dir, "*.yaml").Concat(Directory.EnumerateFiles(dir, "*.yml")).Order(StringComparer.Ordinal);
    }

    private static string Rel(string root, string file) => Path.GetRelativePath(root, file).Replace('\\', '/');
}

/// <summary>ログの重さ(Microsoft.Extensions.Logging の名前に合わせる。短い名前も受け付ける)。</summary>
public static class LogLevels
{
    public static int Rank(string? level) => level?.ToLowerInvariant() switch
    {
        "trace" or "trc" or "verbose" or "トレース" => 0,
        "debug" or "dbg" or "デバッグ" => 1,
        "information" or "info" or "inf" or "情報" or "通知" => 2,
        // 1.67A: 日本語のログの重さの語
        "warning" or "warn" or "wrn" or "警告" or "注意" => 3,
        "error" or "err" or "fail" or "エラー" or "異常" or "障害" => 4,
        "critical" or "crit" or "fatal" or "致命的" or "致命的エラー" or "重大" => 5,
        _ => -1,
    };
}
