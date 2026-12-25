using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace StateScope.Core.Definitions;

/// <summary>
/// 1.50A: 定義の索引(<c>statescope export &lt;defs&gt; --index</c>、spec 04 §4.5.1)。読み込んだ定義(<c>like:</c> を写した後)から、
/// 端末・要素の選び方・状態・操作・禁止・出来事・ダイアログの扱い・制約・一致の規則・シナリオの手順を、ほかの道具(追跡の台帳の道具など)が
/// 読める JSON(<c>statescope-index/1</c>)にする純粋関数。
/// 書くのは名前と参照だけ: 入力の値(<c>type</c> / <c>select</c> の文字、<c>probe</c> の命令、<c>${secret:}</c>)、起動の引数・環境変数・
/// トークンは書かない。時刻も書かない(同じ定義なら同じ内容。差分で比べられる)。
/// </summary>
public static class DefinitionIndex
{
    public const string Format = "statescope-index/1";

    public static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static string ToJson(IndexDoc doc) => JsonSerializer.Serialize(doc, Json);

    public static IndexDoc Build(DefinitionSet d)
    {
        var terminals = new List<IndexTerminal>();
        foreach (var (name, t) in d.System.Terminals.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            d.Screens.TryGetValue(name, out var screens);
            d.Model.Terminals.TryGetValue(name, out var model);
            terminals.Add(Terminal(d, name, t, screens, model));
        }
        var constraints = d.Model.Constraints.Select(Constraint).ToList();
        var agreements = d.Model.Agreements.Select(a => new IndexAgreement(a.Name, a.A, a.B,
            Refs(new[] { a.A, a.B }))).ToList();
        var scenarios = d.Scenarios.Select(s => Scenario(d, s)).ToList();
        // 1.61A: 確認に使うコマンド(名前と、コマンド行に書いた定義フォルダの中のファイル。コマンド行そのものは入れない)
        var checkCommands = d.Scenarios.SelectMany(sc => Flatten(sc.Steps)).Where(st => st.Check?.Command is not null).Select(st => st.Check!.Command!)
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)
            .Select(n => new IndexCommand(n, d.System.Commands.TryGetValue(n, out var c) ? CommandFiles(d, c.Run) : null)).ToList();
        return new IndexDoc(Format, AppInfo.Version, AppInfo.DefinitionSchema, d.System.Name, d.ModelHash,
            terminals, constraints, agreements, scenarios, checkCommands.Count > 0 ? checkCommands : null,
            d.Model.Never.Count == 0 ? null : d.Model.Never.Select(n => new IndexNever(n.Name, n.States, n.Event, n.Off ? true : null, Refs(n.When?.Keys.ToArray() ?? []))).ToList());   // 1.65A
    }

    /// <summary>
    /// 1.61A: コマンド行の語のうち、定義フォルダの中にあるファイル(定義フォルダからの相対、区切りは /)。
    /// 他の道具が「確認のスクリプトを変えたら、それを使うシナリオを流す」と決めるため。無ければ null。
    /// </summary>
    internal static List<string>? CommandFiles(DefinitionSet d, string? run)
    {
        if (string.IsNullOrWhiteSpace(run)) return null;
        var root = Path.GetFullPath(d.Root);
        var files = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var raw in run.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries))
        {
            var word = raw.Trim('"', '\'');
            if (word.Length == 0 || Path.IsPathRooted(word) || word.StartsWith('-')) continue;
            string full;
            try { full = Path.GetFullPath(Path.Combine(root, word.Replace('\\', Path.DirectorySeparatorChar))); }
            catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { continue; }
            if (!File.Exists(full) || !full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal)) continue;
            files.Add(Path.GetRelativePath(root, full).Replace('\\', '/'));
        }
        return files.Count > 0 ? files.ToList() : null;
    }

    // ---- 端末

    private static IndexTerminal Terminal(DefinitionSet d, string name, TerminalDef t, ScreensDef? screens, TerminalModel? model)
    {
        string adapter = t.Adapter;
        var used = new SortedSet<string>(StringComparer.Ordinal);       // モデル・シナリオが参照する要素
        var states = new List<IndexState>();
        var forbidden = new List<IndexForbidden>();
        var events = new List<IndexEvent>();
        var dialogs = new List<IndexDialogHandle>();
        if (model is not null)
        {
            foreach (var (sn, s) in model.States.OrderBy(p => p.Key, StringComparer.Ordinal))
            {
                var keys = s.Expect.Keys.OrderBy(k => k, StringComparer.Ordinal).ToList();
                var els = Elements(keys);
                var actions = s.Actions.Select(a => new IndexAction(a.Name, Ops(a.Click, a.Type?.Keys, a.Select?.Keys, null, null, null),
                    a.Goto is null ? null : true, a.Reload ? true : null)).ToList();
                foreach (var a in actions) foreach (var op in a.Ops) used.Add(op.Element);
                foreach (var e in els) used.Add(e);
                states.Add(new IndexState(sn, s.Screen, s.Dialog, keys, els, actions.Count > 0 ? actions : null));
            }
            foreach (var f in model.Forbidden)
            {
                var keys = f.Expect?.Keys.OrderBy(k => k, StringComparer.Ordinal).ToList();
                if (keys is not null) foreach (var e in Elements(keys)) used.Add(e);
                forbidden.Add(new IndexForbidden(f.Name, f.Dialog, f.Process, f.Screen, keys, f.Log is null ? null : new IndexLog(f.Log.Level, f.Log.Pattern),
                    f.Event, f.In));
            }
            foreach (var (en, e) in model.Events.OrderBy(p => p.Key, StringComparer.Ordinal))
                events.Add(new IndexEvent(en, e.Probe, e.Log is null ? null : new IndexLog(e.Log.Level, e.Log.Pattern)));
            foreach (var (dn, h) in model.Dialogs.OrderBy(p => p.Key, StringComparer.Ordinal))
            {
                var ops = h.Do is null ? null : ActionOps(h.Do);
                if (ops is not null) foreach (var op in ops) used.Add(op.Element);
                dialogs.Add(new IndexDialogHandle(dn, HandleKind(h), ops));
            }
        }
        foreach (var s in d.Scenarios)
            foreach (var step in Flatten(s.Steps))
            {
                if (TerminalOf(step) != name) continue;
                if (step.Do is not null) foreach (var op in ActionOps(step.Do)) used.Add(op.Element);
                if (step.Reach?.Expect is { } rx) foreach (var e in Elements(rx.Keys)) used.Add(e);
            }
        if (screens is not null)                                         // 画面の判定の exists も参照
            foreach (var r in screens.Screens) foreach (var e in r.Exists) used.Add(e);
        foreach (var c in d.Model.Constraints)
            foreach (var r in ConstraintRefs(c))
                if (r.Terminal == name && r.Element is not null) used.Add(r.Element);

        // 要素の選び方: screens に書いたもの + 書いていないが参照されるもの(キーをそのまま AutomationId / data-testid・id として探す)
        var elements = new List<IndexElement>();
        var defined = screens?.Elements ?? new Dictionary<string, ElementDef>();
        foreach (var key in defined.Keys.Union(used.Where(u => !Reserved(u) && !IsDataKey(adapter, u)), StringComparer.Ordinal)
                     .OrderBy(k => k, StringComparer.Ordinal))
        {
            if (defined.TryGetValue(key, out var el))
                elements.Add(new IndexElement(key, el.Id, el.Name, el.Css, el.Path, el.All ? true : null, el.In, el.Button,
                    el.Cell is null ? null : true, null, used.Contains(key) ? null : false));
            else
                elements.Add(new IndexElement(key, adapter is "uia" or "atspi" or "android" ? key : null, null, null, null, null, null, null, null, true, null));
        }
        var rules = screens?.Screens.Select(r => new IndexScreen(r.Id, r.Title, r.Url, r.Exists.Count > 0 ? r.Exists : null)).ToList();
        var dialogRules = screens?.Dialogs.Select(r => new IndexDialogRule(r.Id, r.Title, r.Class, r.Text)).ToList();
        IndexLaunch? launch = t.Launch is null ? null : new IndexLaunch(FileName(t.Launch.Path), t.Launch.Url is null ? null : PathOfUrl(t.Launch.Url));
        var data = adapter == "http" ? t.Http?.Values.Keys.OrderBy(k => k, StringComparer.Ordinal).ToList() : null;
        IndexHttp? http = adapter == "http" && t.Http is { } hs ? new IndexHttp(PathOfUrl(hs.Url)) : null;   // データ源をサーバーの API に結ぶため
        return new IndexTerminal(name, adapter, t.Like, launch, t.Log is null ? null : new IndexLogSource(t.Log.Format, t.Log.Stdout ? true : null),
            http, data, rules is { Count: > 0 } ? rules : null, dialogRules is { Count: > 0 } ? dialogRules : null,
            elements, states, forbidden, events, dialogs);
    }

    private static string HandleKind(DialogHandleDef h) => h.Off ? "off" : h.Allow ? "allow" : h.Do is not null ? "do" : "wait";

    /// <summary>予約の名前(1.44A: window / ui / process)は要素ではない。</summary>
    private static bool Reserved(string element) => element is "window" or "ui" or "process";

    /// <summary>データ源・ログの端末の値は画面の要素ではない(選び方を持たない)。</summary>
    private static bool IsDataKey(string adapter, string element) => adapter is "http" or "log";

    // ---- 制約

    private static IndexConstraint Constraint(ConstraintDef c) => new(c.Name,
        new IndexWhen(c.When.Terminal, c.When.Enters, c.When.Changes, c.When.Event, c.When.Adds, c.When.Removes),
        new IndexThen(c.Then.Terminal, c.Then.Reaches, c.Then.Event, c.Then.Expect?.Keys.OrderBy(k => k, StringComparer.Ordinal).ToList(), c.Then.Within),
        c.Data is null ? null : new IndexData(c.Data.Value, c.Data.In, c.Data.NotIn, c.Data.EqualTo, c.Data.Contains),
        ConstraintRefs(c).Select(r => r.Element is null ? r.Terminal : $"{r.Terminal}.{r.Element}").Distinct().OrderBy(x => x, StringComparer.Ordinal).ToList());

    private static IEnumerable<(string Terminal, string? Element)> ConstraintRefs(ConstraintDef c)
    {
        yield return (c.When.Terminal, null);
        foreach (var key in new[] { c.When.Changes, c.When.Adds, c.When.Removes })
            if (key is not null) yield return (c.When.Terminal, First(key));
        yield return (c.Then.Terminal, null);
        if (c.Then.Expect is { } ex) foreach (var e in Elements(ex.Keys)) yield return (c.Then.Terminal, e);
        if (c.Data is { } data)
            foreach (var v in new[] { data.Value, data.In, data.NotIn, data.EqualTo, data.Contains })
                if (v is not null && TerminalRef(v) is { } r) yield return r;
    }

    /// <summary><c>terminal.element.attribute</c> → (terminal, element)。<c>event.x</c> と <c>${…}</c> は端末の参照ではない。</summary>
    private static (string, string?)? TerminalRef(string value)
    {
        if (value.StartsWith("event.", StringComparison.Ordinal) || value.Contains("${", StringComparison.Ordinal)) return null;
        var parts = value.Split('.');
        return parts.Length >= 3 ? (parts[0], parts[1]) : null;
    }

    private static List<string> Refs(IEnumerable<string> values) =>
        values.Select(TerminalRef).Where(r => r is not null).Select(r => r!.Value.Item2 is null ? r.Value.Item1 : $"{r.Value.Item1}.{r.Value.Item2}")
            .Distinct().OrderBy(x => x, StringComparer.Ordinal).ToList();

    // ---- シナリオ

    private static IndexScenario Scenario(DefinitionSet d, ScenarioDef s)
    {
        var steps = new List<IndexStep>();
        int i = 0;
        foreach (var step in s.Steps)
        {
            i++;
            AddStep(steps, step, i.ToString(System.Globalization.CultureInfo.InvariantCulture), step.Sync, d.Model.Settings?.ReachGiveUpAfter);
        }
        return new IndexScenario(s.Scenario, s.Title, s.Skip ? true : null, s.Setup.Launch.Count > 0 ? s.Setup.Launch : null,
            s.Explore is null ? null : new IndexExplore(s.Explore.Terminals.Count > 0 ? s.Explore.Terminals : d.Model.Terminals.Keys.OrderBy(k => k, StringComparer.Ordinal).ToList(),
                s.Explore.Faults.Count > 0 ? true : null),
            steps, s.StopOnFailure);
    }

    /// <param name="modelGiveUp">1.60A: モデルの settings.reachGiveUpAfter(到達に書いていなければこれが効く)。</param>
    private static void AddStep(List<IndexStep> steps, StepDef step, string path, bool sync, string? modelGiveUp)
    {
        if (step.Parallel is { } par)
        {
            int j = 0;
            foreach (var p in par) AddStep(steps, p, $"{path}.{++j}", step.Sync, modelGiveUp);
            return;
        }
        var ops = step.Do is null ? null : ActionOps(step.Do);
        string? fault = step.Do?.Restart is not null ? "restart" : step.Do?.Kill is not null ? "kill" : null;
        string? faultTarget = step.Do?.Restart ?? step.Do?.Kill;
        IndexReach? reach = step.Reach is null ? null : new IndexReach(step.Reach.Terminal ?? step.On, step.Reach.State,
            step.Reach.Expect?.Keys.OrderBy(k => k, StringComparer.Ordinal).ToList(), step.Reach.GiveUpAfter ?? modelGiveUp);
        steps.Add(new IndexStep(path, step.On, ops is { Count: > 0 } ? ops : null,
            step.Do?.Goto is not null ? true : null, step.Do?.Reload == true ? true : null, step.Do?.Probe is not null ? true : null,
            fault, faultTarget, reach, step.Wait, sync ? true : null, step.OnlyIn, step.Note,
            step.Check is null ? null
                : step.Check.Http is { } hc ? new IndexCheck(null, null, new IndexHttpCheck(Judging.HttpCheckRule.MethodOf(hc), PathOfUrl(hc.Url), hc.Expect?.Keys.OrderBy(k => k, StringComparer.Ordinal).ToList()))   // 1.64A
                : new IndexCheck(step.Check.Command, step.Check.Pass ?? Judging.CheckRule.Exit0)));   // 1.61A
    }

    private static IEnumerable<StepDef> Flatten(IEnumerable<StepDef> steps)
    {
        foreach (var s in steps)
        {
            if (s.Parallel is { } par) foreach (var p in Flatten(par)) yield return p;
            else yield return s;
        }
    }

    private static string? TerminalOf(StepDef s) => s.Do is not null ? s.On : s.Reach?.Terminal ?? s.On;

    // ---- 共通

    private static List<IndexOp> ActionOps(ActionDef a) => Ops(a.Click, a.Type?.Keys, a.Select?.Keys, a.AddSelect?.Keys, a.Expand, a.Collapse);

    private static List<IndexOp> Ops(string? click, IEnumerable<string>? type, IEnumerable<string>? select, IEnumerable<string>? addSelect,
        string? expand, string? collapse)
    {
        var list = new List<IndexOp>();
        if (expand is not null) list.Add(new IndexOp("expand", expand));
        if (type is not null) list.AddRange(type.Select(k => new IndexOp("type", k)));
        if (select is not null) list.AddRange(select.Select(k => new IndexOp("select", k)));
        if (addSelect is not null) list.AddRange(addSelect.Select(k => new IndexOp("addSelect", k)));
        if (click is not null) list.Add(new IndexOp("click", click));
        if (collapse is not null) list.Add(new IndexOp("collapse", collapse));
        return list;
    }

    /// <summary><c>element.attribute</c> のキーの要素の名前(最初の区切りまで)。</summary>
    private static string First(string key) { int i = key.IndexOf('.'); return i < 0 ? key : key[..i]; }

    private static List<string> Elements(IEnumerable<string> keys) =>
        keys.Select(First).Distinct().OrderBy(x => x, StringComparer.Ordinal).ToList();

    /// <summary>起動のパスはファイルの名前だけ(PC ごとの場所・利用者名を書かない)。</summary>
    private static string? FileName(string? path) => path is null ? null : path.Replace('\\', '/').Split('/')[^1];

    /// <summary>URL はパスだけ(ホスト・ポート・問い合わせは書かない)。</summary>
    private static string PathOfUrl(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) ? u.AbsolutePath : url.Split('?')[0];
}

// ---- 索引の形(statescope-index/1)。名前は JSON の camelCase になる

public sealed record IndexDoc(string Format, string Tool, int Schema, string System, string ModelHash,
    List<IndexTerminal> Terminals, List<IndexConstraint> Constraints, List<IndexAgreement> Agreements, List<IndexScenario> Scenarios,
    List<IndexCommand>? Commands = null, List<IndexNever>? Never = null);

/// <summary>1.65A: 起きてはいけない組み合わせ。Refs は when の値(端末.要素.属性)。Off はふだん効かせない規則。</summary>
public sealed record IndexNever(string Name, Dictionary<string, string>? States, string? Event, bool? Off, List<string> Refs);

/// <summary>1.61A: 確認に使うコマンド。<see cref="Files"/> はコマンド行に書いた定義フォルダの中のファイル(相対、/ 区切り)。</summary>
public sealed record IndexCommand(string Name, List<string>? Files);

public sealed record IndexTerminal(string Name, string Adapter, string? Like, IndexLaunch? Launch, IndexLogSource? Log, IndexHttp? Http, List<string>? Data,
    List<IndexScreen>? Screens, List<IndexDialogRule>? DialogRules, List<IndexElement> Elements, List<IndexState> States,
    List<IndexForbidden> Forbidden, List<IndexEvent> Events, List<IndexDialogHandle> Dialogs);

public sealed record IndexLaunch(string? File, string? UrlPath);
public sealed record IndexLogSource(string Format, bool? Stdout);
public sealed record IndexHttp(string UrlPath);
public sealed record IndexScreen(string Id, string? Title, string? Url, List<string>? Exists);
public sealed record IndexDialogRule(string Id, string? Title, string? Class, string? Text);

/// <param name="Implicit">screens に書いておらず、キーをそのまま AutomationId(uia)/ data-testid・id(web)として探す要素。</param>
/// <param name="Used">false = screens に書いたが、画面の判定・モデル・シナリオ・制約のどれも参照しない要素。</param>
public sealed record IndexElement(string Key, string? Id, string? Name, string? Css, List<string>? Path, bool? All, string? In, int? Button,
    bool? Cell, bool? Implicit, bool? Used);

public sealed record IndexState(string Name, string? Screen, string? Dialog, List<string> ExpectKeys, List<string> Elements, List<IndexAction>? Actions);
public sealed record IndexAction(string? Name, List<IndexOp> Ops, bool? Goto, bool? Reload);
public sealed record IndexOp(string Kind, string Element);
public sealed record IndexForbidden(string? Name, string? Dialog, string? Process, string? Screen, List<string>? ExpectKeys, IndexLog? Log, string? Event, List<string>? In);
public sealed record IndexLog(string? Level, string? Pattern);
public sealed record IndexEvent(string Name, string? Probe, IndexLog? Log);
public sealed record IndexDialogHandle(string Name, string Kind, List<IndexOp>? Ops);
public sealed record IndexConstraint(string Name, IndexWhen When, IndexThen Then, IndexData? Data, List<string> Refs);
public sealed record IndexWhen(string Terminal, string? Enters, string? Changes, string? Event, string? Adds, string? Removes);
public sealed record IndexThen(string Terminal, string? Reaches, string? Event, List<string>? ExpectKeys, string Within);
public sealed record IndexData(string Value, string? In, string? NotIn, string? EqualTo, string? Contains);
public sealed record IndexAgreement(string Name, string A, string B, List<string> Refs);
/// <param name="StopOnFailure">1.60A: シナリオに書いた stopOnFailure(書いていなければ null = 既定の true)。ほかの道具が「この機能を使うシナリオ」を選ぶため。</param>
public sealed record IndexScenario(string Id, string? Title, bool? Skip, List<string>? Launch, IndexExplore? Explore, List<IndexStep> Steps, bool? StopOnFailure = null);
public sealed record IndexExplore(List<string> Terminals, bool? Faults);

/// <param name="Path">手順の番号(1 から)。parallel の中は <c>3.1</c>。</param>
public sealed record IndexStep(string Path, string? On, List<IndexOp>? Ops, bool? Goto, bool? Reload, bool? Probe, string? Fault, string? FaultTarget,
    IndexReach? Reach, string? Wait, bool? Sync, string? OnlyIn, string? Note, IndexCheck? Check = null);

/// <summary>1.61A: ステップの確認。コマンドの名前と合否の約束だけ(コマンド行・環境変数の値は入れない)。1.64A: http の確認では Http だけ。</summary>
public sealed record IndexCheck(string? Command, string? Pass, IndexHttpCheck? Http = null);

/// <summary>1.64A: ネットワーク応答の確認。ホスト・ポート・ヘッダー・本文・期待値は入れない(UrlPath の変数はそのまま)。</summary>
public sealed record IndexHttpCheck(string Method, string UrlPath, List<string>? ExpectPaths);

/// <param name="GiveUpAfter">1.60A: 早めにあきらめる時間(到達の giveUpAfter、無ければモデルの settings.reachGiveUpAfter)。無ければ null。</param>
public sealed record IndexReach(string? Terminal, string State, List<string>? ExpectKeys, string? GiveUpAfter = null);
