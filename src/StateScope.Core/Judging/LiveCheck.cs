using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using StateScope.Core.Definitions;
using StateScope.Core.Protocol;
using StateScope.Core.Symbols;

namespace StateScope.Core.Judging;

/// <summary>
/// 要素の指定とモデルの状態を、今の画面で確かめる(1.4A、statescope check、機能案 P-5)。純粋関数。
/// 要素の指定の誤り(見つからない、複数に当たる、CSS の書き方の誤り)は、実行では黙って null になり、
/// 「未定義の状態」として後で出るまで気付けない。ここでは、今の画面で使う要素だけを調べ、状態ごとにどの条件が外れたかを示す。
/// </summary>
public static class LiveCheck
{
    /// <summary>エージェントに送る要求: モデルが読むキーと、screens に書いた要素すべて。</summary>
    public static InspectRequest Request(DefinitionSet defs, string terminal)
    {
        var sd = defs.ScreensFor(terminal);
        var keys = defs.WatchKeys(terminal).Where(k => k.Contains('.') && !k.StartsWith("process.", StringComparison.Ordinal)).ToList();
        var names = new SortedSet<string>(keys.Select(Element), StringComparer.Ordinal);
        names.UnionWith(sd.Elements.Keys);
        var uses = ScenarioUses(defs, terminal);
        names.UnionWith(uses.Select(u => Element(u.Key)));
        foreach (var u in uses.Where(u => u.Key.Contains('.') && !keys.Contains(u.Key))) keys.Add(u.Key);
        return new InspectRequest
        {
            Term = terminal,
            Elements = names.ToDictionary(n => n, n => sd.Elements.GetValueOrDefault(n) ?? new ElementDef(), StringComparer.Ordinal),
            Keys = keys,
        };
    }

    public static CheckReport Analyze(DefinitionSet defs, string terminal, InspectResult r)
    {
        var sd = defs.ScreensFor(terminal);
        var adapter = defs.System.Terminals.GetValueOrDefault(terminal)?.Adapter ?? "";
        var tm = defs.Model.Terminals.GetValueOrDefault(terminal);
        bool Exists(string name) => r.Values.TryGetValue(name + ".exists", out var v) && v is JsonValue jv && jv.TryGetValue<bool>(out var b) && b;

        string? screen = r.ProbeScreen ?? ScreenResolver.Resolve(sd.Screens, r.Title, r.Url, Exists);
        var rules = sd.Screens.Select(rule => new RuleCheck(rule.Id, RuleFailures(rule, r, Exists))).ToList();

        var values = new Dictionary<string, JsonNode?>(r.Values, StringComparer.Ordinal) { ["process.state"] = r.Process };
        var state = new TermState();
        state.Apply(new StateSymbol { Kind = SymbolKind.Full, Time = DateTimeOffset.MinValue, Terminal = terminal, Seq = 0, Screen = screen, Dialog = r.Dialog, Values = values });

        var states = new List<StateCheck>();
        var relevant = new List<(string Owner, IEnumerable<string> Keys)>();
        if (tm is not null)
        {
            foreach (var (name, def) in tm.States)
            {
                var failures = Evaluator.Mismatches(def, state).Select(m => m.Present()).ToList();
                bool onThisScreen = def.Screen is null || def.Screen == screen;
                states.Add(new StateCheck(name, def.Screen, onThisScreen, failures));
                if (onThisScreen) relevant.Add(($"state {name}", def.Expect.Keys));
            }
            foreach (var f in tm.Forbidden.Where(f => f.Expect is not null && (f.Screen is null || f.Screen == screen)))
                relevant.Add(($"forbidden {Evaluator.Name(f)}", f.Expect!.Keys));
        }
        foreach (var rule in sd.Screens.Where(x => x.Id == screen))
            relevant.Add(($"screen {rule.Id}", rule.Exists.Select(e => e + ".exists")));
        foreach (var u in ScenarioUses(defs, terminal).Where(u => u.Screen == screen))
            relevant.Add((u.Owner, [u.Key]));

        var elements = new List<ElementCheck>();
        var byProbe = new HashSet<string>(r.ProbeElements, StringComparer.Ordinal);
        foreach (var name in r.Matches.Keys.Union(sd.Elements.Keys).Union(byProbe).Distinct().Order(StringComparer.Ordinal))
        {
            var m = r.Matches.GetValueOrDefault(name) ?? new ElementMatch();
            var usedBy = relevant.Where(x => x.Keys.Any(k => Element(k) == name)).Select(x => x.Owner).Distinct().ToList();
            var attrs = relevant.SelectMany(x => x.Keys).Where(k => Element(k) == name).Select(Attr).Distinct().ToList();
            // all: true の要素(1.19A / 1.26A)は、複数が普通で、空の一覧(0 個)も正しい値。items / count / exists 以外の属性を読むときだけ 0 個が問題
            bool all = sd.Elements.GetValueOrDefault(name)?.All == true;
            // プローブが値を申告している要素は画面で探さないので、数を問題にしない(1.32A、T-6)
            string? problem =
                byProbe.Contains(name) ? null :
                m.Error is not null ? "invalid" :
                usedBy.Count == 0 ? null :
                m.Count == 0 && attrs.Any(a => a != "exists" && !(all && a is "items" or "count")) ? "missing" :
                m.Count > 1 && !all ? "multiple" : null;
            var shown = r.Values.Where(p => Element(p.Key) == name).ToDictionary(p => Attr(p.Key), p => p.Value, StringComparer.Ordinal);
            var how = byProbe.Contains(name) ? "probe value" : How(sd.Elements.GetValueOrDefault(name), name, adapter);
            elements.Add(new ElementCheck(name, how, m.Count, m.Error, usedBy, problem, shown, byProbe.Contains(name)));
        }

        return new CheckReport
        {
            Terminal = terminal,
            Adapter = adapter,
            Process = r.Process,
            Title = r.Title,
            Url = r.Url,
            Dialog = r.Dialog,
            Screen = screen,
            ScreenByProbe = r.ProbeScreen is not null,
            ProbeConnected = r.ProbeScreen is not null || byProbe.Count > 0,
            // 1.34A(U-1): プローブがつながっていないのに、探し方を書いていない要素が見つからない(プローブの値の見込み)
            ProbeLikelyMissing = r.ProbeScreen is null && byProbe.Count == 0 && adapter is "uia" or "atspi" or "log"
                && elements.Any(e => e.Problem == "missing" && e.Name != "process" && !sd.Elements.ContainsKey(e.Name)),
            MatchedState = tm is null ? null : Evaluator.MatchState(tm, state),
            Modeled = tm is { States.Count: > 0 },
            Rules = rules,
            States = states,
            Elements = elements,
        };
    }

    /// <summary>
    /// シナリオがこの端末で使う要素と、その画面: 操作(click / type / select)と、到達の追加の条件(reach.expect)。
    /// 操作の画面は、同じ端末で直前に到達を待った状態の画面とする(シナリオを流さずに、どの画面で使うかを決めるため)。
    /// 操作だけの要素はキーに属性を付けない(数だけを確かめる)。
    /// </summary>
    public static List<(string Screen, string Key, string Owner)> ScenarioUses(DefinitionSet defs, string terminal)
    {
        var uses = new List<(string, string, string)>();
        var tm = defs.Model.Terminals.GetValueOrDefault(terminal);
        if (tm is null) return uses;
        foreach (var sc in defs.Scenarios)
        {
            string? screen = null;
            for (int i = 0; i < sc.Steps.Count; i++)
            {
                var st = sc.Steps[i];
                if (st.On == terminal && st.Do is { } d && screen is not null)
                {
                    var owner = $"scenario {sc.Scenario} step {i + 1}";
                    if (d.Click is not null) uses.Add((screen, d.Click, owner));
                    foreach (var k in d.Type?.Keys ?? Enumerable.Empty<string>()) uses.Add((screen, k, owner));
                    foreach (var k in d.Select?.Keys ?? Enumerable.Empty<string>()) uses.Add((screen, k, owner));
                }
                if (st.Reach is { } r && (r.Terminal ?? st.On) == terminal && tm.States.GetValueOrDefault(r.State) is { } def)
                {
                    screen = def.Screen;
                    if (screen is not null)
                        foreach (var k in r.Expect?.Keys ?? Enumerable.Empty<string>()) uses.Add((screen, k, $"scenario {sc.Scenario} step {i + 1}"));
                }
            }
        }
        return uses;
    }

    private static List<string> RuleFailures(ScreenRule rule, InspectResult r, Func<string, bool> exists)
    {
        var f = new List<string>();
        if (rule.Title is not null && (r.Title is null || !Regex.IsMatch(r.Title, rule.Title))) f.Add($"title {Show(r.Title)} does not match /{rule.Title}/");
        if (rule.Url is not null && (r.Url is null || !Regex.IsMatch(r.Url, rule.Url))) f.Add($"url {Show(r.Url)} does not match /{rule.Url}/");
        foreach (var e in rule.Exists.Where(e => !exists(e))) f.Add($"{e} does not exist");
        return f;
    }

    private static string HowOne(ElementDef? d, string name, string adapter) =>
        d?.Css is not null ? $"css {d.Css}" :
        d?.Path is { Count: > 0 } p ? $"path {string.Join("/", p)}/{d.Id ?? name}" :
        d?.Id is not null ? $"id {d.Id}" :
        d?.Name is not null ? $"name \"{d.Name}\"" :
        adapter == "web" ? $"default [data-testid=\"{name}\"], #{name}" : $"default id {name}";

    private static string How(ElementDef? d, string name, string adapter) => HowOne(d, name, adapter) + (d?.All == true ? " (all)" : "");

    private static string Element(string key) => key.Contains('.') ? key[..key.LastIndexOf('.')] : key;
    private static string Attr(string key) => key.Contains('.') ? key[(key.LastIndexOf('.') + 1)..] : "";

    public static string Show(JsonNode? v) => Evaluator.Show(v);

    private static string Show(string? s) => s is null ? "null" : Show(JsonValue.Create(s));

    /// <summary>人が読む形(CLI と画面で同じ文)。</summary>
    public static string Format(CheckReport c)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"{c.Terminal} ({c.Adapter})  process {c.Process ?? "-"}");
        if (c.Process is not "running")
        {
            sb.AppendLine("  not running: nothing to check (use --launch or --attach, or start it from the desktop's live view)");
            return sb.ToString();
        }
        if (c.Adapter is "log" or "http") return sb.ToString(); // ログを追うだけの端末・データ源: 画面も要素も無い
        var where = string.Join(", ", new[] { c.Title is null ? null : $"title {Show(c.Title)}", c.Url is null ? null : $"url {c.Url}" }.Where(x => x is not null));
        sb.AppendLine($"  screen  {c.Screen ?? "(none)"}  ({(c.ScreenByProbe ? "reported by the probe" : "by the screen rules")}; {where})");
        if (c.Dialog is not null) sb.AppendLine($"  dialog  {c.Dialog}");
        if (c.Screen is null && !c.ScreenByProbe)
            foreach (var rule in c.Rules)
                sb.AppendLine($"    {rule.Id,-14} no: {string.Join("; ", rule.Failures)}");
        if (c.Modeled) sb.AppendLine($"  state   {c.MatchedState ?? "UNDEFINED (no state matches)"}");

        var used = c.Elements.Where(e => e.UsedBy.Count > 0 || e.Problem == "invalid").ToList();
        sb.AppendLine(used.Count == 0 ? "  elements used on this screen: none" : "  elements used on this screen:");
        foreach (var e in used)
        {
            var label = e.Problem?.ToUpperInvariant() ?? "ok";
            var count = e.ByProbe ? "reported by the probe" :
                e.Error is not null ? $"error: {e.Error}" :
                $"{e.Count} match{(e.Count == 1 ? "" : "es")}{(e.Count > 1 && !e.How.EndsWith(" (all)") ? " (the first one is used)" : "")}" +
                (e.Problem == "missing" && c.ProbeConnected ? " (not found on screen, not reported by the probe yet)" : "");
            var vals = string.Join(" ", e.Values.Where(v => v.Key != "exists" || e.Values.Count == 1).Select(v => $"{v.Key}={Show(v.Value)}"));
            sb.AppendLine($"    {label,-8} {e.Name,-16} {e.How,-44} {count}{(vals.Length > 0 ? "  " + vals : "")}");
        }
        var others = c.Elements.Count - used.Count;
        if (others > 0) sb.AppendLine($"  other elements (not used on this screen): {others}, found now: {c.Elements.Where(e => e.UsedBy.Count == 0 && e.Problem != "invalid").Count(e => e.Count > 0)}");

        var onScreen = c.States.Where(s => s.OnThisScreen).ToList();
        if (onScreen.Count > 0)
        {
            sb.AppendLine("  states for this screen:");
            foreach (var s in onScreen)
                sb.AppendLine(s.Failures.Count == 0 ? $"    {s.Name,-14} yes" : $"    {s.Name,-14} no: {string.Join("; ", s.Failures)}");
        }
        sb.AppendLine(c.Problems == 0 ? "  result: ok" : $"  result: {c.Problems} problem(s)");
        return sb.ToString();
    }
}

public sealed record CheckReport
{
    public required string Terminal { get; init; }
    public required string Adapter { get; init; }
    public string? Process { get; init; }
    public string? Title { get; init; }
    public string? Url { get; init; }
    public string? Dialog { get; init; }
    public string? Screen { get; init; }
    public bool ScreenByProbe { get; init; }

    /// <summary>プローブがつながっている(画面か値を申告している、1.32A)。</summary>
    public bool ProbeConnected { get; init; }

    /// <summary>
    /// プローブがつながっておらず、探し方を書いていない要素が見つからない(1.34A、U-1)。手で起動したアプリを借りた(check --attach)ときは、
    /// <c>STATESCOPE_PROBE=1</c> で起動し直すよう案内する(<see cref="Protocol.ProbeHint"/>)。
    /// </summary>
    public bool ProbeLikelyMissing { get; init; }
    public string? MatchedState { get; init; }
    public bool Modeled { get; init; }
    public required List<RuleCheck> Rules { get; init; }
    public required List<StateCheck> States { get; init; }
    public required List<ElementCheck> Elements { get; init; }

    /// <summary>問題の数: 要素の指定の誤り、画面が決まらない(画面の規則があるとき)、どの状態にも当たらない(モデルがあるとき)。</summary>
    public int Problems => Process != "running" ? 0 :
        Elements.Count(e => e.Problem is not null) +
        (Screen is null && Rules.Count > 0 ? 1 : 0) +
        (Modeled && MatchedState is null ? 1 : 0);
}

public sealed record RuleCheck(string Id, List<string> Failures);

public sealed record StateCheck(string Name, string? Screen, bool OnThisScreen, List<string> Failures);

/// <summary>
/// 要素1つの結果。Problem: invalid(指定の書き方の誤り)/ missing(今の画面で使うのに見つからない)/ multiple(複数に当たる)/ null。
/// ByProbe: 値をプローブが申告している(画面では探さない、1.32A)。
/// </summary>
public sealed record ElementCheck(string Name, string How, int Count, string? Error, List<string> UsedBy, string? Problem, Dictionary<string, JsonNode?> Values, bool ByProbe = false);
