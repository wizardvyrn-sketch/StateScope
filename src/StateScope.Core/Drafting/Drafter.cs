using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using StateScope.Core.Definitions;
using StateScope.Core.Judging;
using StateScope.Core.Records;

namespace StateScope.Core.Drafting;

/// <summary>下書きの結果。Yaml = draft.yaml の中身、Steps = 手順の数、Operations = 使った操作のイベントの数、Notes = 出力に出す注意。</summary>
public sealed record DraftResult(string Scenario, string Yaml, int Steps, int Operations, List<string> Notes);

/// <summary>
/// 観測の記録から、シナリオの下書きを作る(1.48A、spec 06 §6.8、[仮案-84])。純粋関数: 同じ記録・同じ定義なら同じ下書き。
/// 手順は <see cref="OperationRules"/>、到達は記録の状態記号をモデルに当てて決める(判定と同じ <see cref="Evaluator.MatchState"/>)。
/// </summary>
public static partial class Drafter
{
    private static readonly TimeSpan MinWithin = TimeSpan.FromSeconds(3);

    /// <summary>
    /// 状態の変化が操作のイベントより先に届く分の見込み([仮案-84])。エージェントの読み取りが、UIA の Invoked の通知より先に
    /// 押した結果を読むことがある(サンプルで、登録の押下の「送信中」が Invoked より前の時刻で記録された)。
    /// 操作 i の区間は [時刻_i − これ, 時刻_i+1 − これ]。
    /// </summary>
    public static readonly TimeSpan Lead = TimeSpan.FromMilliseconds(300);

    public static DraftResult Draft(IReadOnlyList<RunEvent> events, DefinitionSet defs, string? name = null)
    {
        var notes = new List<string>();
        string runId = events.FirstOrDefault(e => e.Ev == "run.start")?.Data?["runId"]?.GetValue<string>() ?? "run";
        string scenario = name ?? $"draft-{runId}";
        int startIdx = events.ToList().FindIndex(e => e.Ev == "observe.start");
        if (startIdx < 0)
        {
            notes.Add("the record has no observation start (observe.start): nothing to draft");
            return new DraftResult(scenario, Write(scenario, runId, new SetupDef(), [], notes), 0, 0, notes);
        }
        var start = events[startIdx];
        var setup = RecordJson.FromNode<ScenarioDef>(events.Take(startIdx).LastOrDefault(e => e.Ev == "scenario.start")?.Data?["def"])?.Setup ?? new SetupDef();
        var endEvent = events.Skip(startIdx).FirstOrDefault(e => e.Ev is "teardown.start" or "scenario.end");
        var end = endEvent?.Rt ?? events[^1].Rt;

        // 操作(開始の印より後)と、試験者の印
        var ops = events.Skip(startIdx).Where(e => e.Ev == "operation" && e.Terminal is not null && e.Data is not null)
            .Select(ToOperation).Where(o => o.At >= start.Rt && o.At <= end).ToList();
        var items = ops.GroupBy(o => o.Terminal).SelectMany(g => OperationRules.Steps(g)).ToList();
        items.AddRange(events.Skip(startIdx).Where(e => e.Ev == "mark" && e.Rt <= end).Select(e => new DraftItem(e.Rt, "", null, null, null, $"mark: {e.Message}")));
        items = items.OrderBy(i => i.At).ToList();

        // 端末ごとの状態の移り変わり(記号を順に当て、モデルの状態と画面)
        var history = StateHistory(events, defs.Model);
        var steps = new List<string>();
        foreach (var (term, st) in (start.Data?["states"] as JsonObject ?? new JsonObject()).OrderBy(p => p.Key, StringComparer.Ordinal))
            if (st?.GetValue<string>() is { } state)
                steps.Add($"- {{ on: {Key(term)}, reach: {{ state: {Key(state)}, within: 10s }} }}");

        var actions = items.Where(i => i.IsAction).ToList();
        foreach (var it in items)
        {
            if (!it.IsAction) { steps.Add($"# {OneLine(it.Comment!)}"); continue; }
            var element = ElementName(defs, it.Terminal, it.Element!, it.ByName);
            var doText = it.Action switch
            {
                "click" => $"click: {Key(element)}",
                "type" => $"type: {{ {Key(element)}: {Str(it.Text!)} }}",
                _ => $"select: {{ {Key(element)}: {Str(it.Text!)} }}",
            };
            var comments = new List<string>();
            if (it.ByName) comments.Add($"no AutomationId: add elements: {{ {element}: {{ name: \"{it.Element}\" }} }} to screens/{it.Terminal}.yaml");
            if (it.Text?.Contains("${", StringComparison.Ordinal) == true) comments.Add("the value contains '${': it is replaced as a variable when the scenario runs");

            // この操作から次の操作(どの端末でも)まで。最後は観測の終わりまで
            int k = actions.IndexOf(it);
            var from = it.At - Lead;
            var until = k + 1 < actions.Count ? actions[k + 1].At - Lead : end;
            string? ownReach = null;
            var others = new List<string>();
            foreach (var (term, list) in history.OrderBy(p => p.Key, StringComparer.Ordinal))
            {
                var before = At(list, from);
                var after = At(list, until);
                if (after.State == before.State && after.Screen == before.Screen) continue;
                if (after.State is null || after.State == before.State)
                {
                    if (term == it.Terminal && after.Screen != before.Screen && after.State is null) comments.Add($"after this: screen '{after.Screen ?? "-"}' (no model state)");
                    continue;
                }
                var changedAt = list.LastOrDefault(p => p.At <= until && p.State == after.State && (list.IndexOf(p) == 0 || list[list.IndexOf(p) - 1].State != after.State))?.At ?? until;
                var within = Within(changedAt - it.At);   // 先に届いた変化は 0 秒(最低 3 秒)
                if (term == it.Terminal) ownReach = $"reach: {{ state: {Key(after.State)}, within: {within} }}";
                else others.Add($"- {{ reach: {{ terminal: {Key(term)}, state: {Key(after.State)}, within: {within} }} }}");
            }
            steps.Add($"- {{ on: {Key(it.Terminal)}, do: {{ {doText} }}{(ownReach is null ? "" : ", " + ownReach)} }}{(comments.Count > 0 ? "   # " + OneLine(string.Join("; ", comments)) : "")}");
            steps.AddRange(others);
        }

        if (ops.Count == 0) notes.Add("no operations were recorded (only uia terminals are recorded; an agent older than 1.48A does not record)");
        var yaml = Write(scenario, runId, setup, steps, notes);
        foreach (var err in Check(yaml, scenario, defs)) notes.Add($"check: {err}");
        if (notes.Any(n => n.StartsWith("check: ", StringComparison.Ordinal)))
            yaml = Write(scenario, runId, setup, steps, notes); // 誤りは先頭の注記にも書く(書き出しは止めない)
        return new DraftResult(scenario, yaml, steps.Count(l => l.StartsWith("- ", StringComparison.Ordinal)), ops.Count, notes);
    }

    // ---------------------------------------------------------------- 状態

    private sealed record Point(DateTimeOffset At, string? State, string? Screen);

    private static Dictionary<string, List<Point>> StateHistory(IReadOnlyList<RunEvent> events, ModelDef model)
    {
        var live = new Dictionary<string, TermState>(StringComparer.Ordinal);
        var result = new Dictionary<string, List<Point>>(StringComparer.Ordinal);
        foreach (var e in events)
        {
            if (e.Ev != "symbol" || e.Symbol is not { } s || e.Terminal is not { } term) continue;
            if (!live.TryGetValue(term, out var st)) live[term] = st = new TermState();
            st.Apply(s);
            var state = model.Terminals.TryGetValue(term, out var tm) ? Evaluator.MatchState(tm, st) : null;
            var screen = st.Dialog ?? st.Screen;
            if (!result.TryGetValue(term, out var list)) result[term] = list = new();
            if (list.Count == 0 || list[^1].State != state || list[^1].Screen != screen) list.Add(new Point(e.Rt, state, screen));
        }
        return result;
    }

    private static Point At(List<Point> list, DateTimeOffset t) => list.LastOrDefault(p => p.At <= t) ?? new Point(t, null, null);

    /// <summary>測った時間の 2 倍を秒に切り上げ、最低 3 秒([仮案-84])。</summary>
    public static string Within(TimeSpan measured)
    {
        var s = Math.Max(MinWithin.TotalSeconds, Math.Ceiling(Math.Max(0, measured.TotalSeconds) * 2));
        return $"{s:0}s";
    }

    // ---------------------------------------------------------------- 名前

    /// <summary>AutomationId(Name で指したときは Name)→ screens の要素の名前。当たらなければそのまま。</summary>
    public static string ElementName(DefinitionSet defs, string terminal, string idOrName, bool byName)
    {
        var els = defs.ScreensFor(terminal).Elements;
        foreach (var (key, def) in els.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            if (def.Path is { Count: > 0 } || def.Cell is not null || def.In is not null || def.Css is not null) continue;
            if (!byName && def.Id == idOrName) return key;
            if (byName && def.Id is null && def.Name == idOrName) return key;
        }
        return idOrName;
    }

    private static Operation ToOperation(RunEvent e)
    {
        var d = e.Data!;
        string S(string k) => d[k]?.GetValue<string>() ?? "";
        var at = d["at"] is { } a ? a.GetValue<DateTimeOffset>() : e.Rt;
        return new Operation(at, e.Terminal!, S("kind"), S("el"), S("ctrl"), S("name"), S("value"), S("owner"));
    }

    // ---------------------------------------------------------------- 書き出し

    private static string Write(string scenario, string runId, SetupDef setup, List<string> steps, List<string> notes)
    {
        var sb = new StringBuilder();
        sb.Append("# Draft written by `statescope observe --draft` from run ").Append(runId).Append(" (spec 06 §6.8).\n");
        sb.Append("# Review it before copying it to scenarios/: check each step, the states and the waits; replace real values with fictitious ones.\n");
        foreach (var n in notes) sb.Append("# NOTE: ").Append(OneLine(n)).Append('\n');
        sb.Append("schema: 1\n");
        sb.Append("scenario: ").Append(Key(scenario)).Append('\n');
        sb.Append("title: ").Append(Str($"draft from observation {runId}")).Append('\n');
        sb.Append("setup:\n");
        if (setup.Reset.Count > 0) sb.Append("  reset: [").Append(string.Join(", ", setup.Reset.Select(Key))).Append("]\n");
        sb.Append("  launch: [").Append(string.Join(", ", setup.Launch.Select(Key))).Append("]\n");
        sb.Append(steps.Count(l => l.StartsWith("- ", StringComparison.Ordinal)) == 0 ? "steps: []\n" : "steps:\n");
        foreach (var l in steps) sb.Append("  ").Append(l).Append('\n');
        return sb.ToString();
    }

    /// <summary>下書きを定義と一緒に読み直し、その下書きについての誤りを返す。</summary>
    private static List<string> Check(string yaml, string scenario, DefinitionSet defs)
    {
        ScenarioDef parsed;
        try { parsed = Yaml.Parse<ScenarioDef>(yaml, "draft.yaml"); }
        catch (Exception e) { return [e.Message]; }
        if (parsed.Steps.Count == 0) return [];
        var copy = new DefinitionSet
        {
            Root = defs.Root, System = defs.System, Screens = defs.Screens, Model = defs.Model, ModelHash = defs.ModelHash, Env = defs.Env, Known = defs.Known,
            Scenarios = defs.Scenarios.Where(s => s.Scenario != scenario).Append(parsed).ToList(),
        };
        return copy.Validate().Where(m => m.StartsWith($"scenarios/{scenario}", StringComparison.Ordinal)).ToList();
    }

    [GeneratedRegex(@"^[A-Za-z_][A-Za-z0-9_.\-]*$")]
    private static partial Regex PlainKey();

    private static readonly HashSet<string> YamlWords = new(StringComparer.OrdinalIgnoreCase) { "true", "false", "null", "yes", "no", "on", "off", "y", "n", "~" };

    /// <summary>YAML のキー・名前: 単純な名前はそのまま、ほかは二重引用符。</summary>
    public static string Key(string s) => PlainKey().IsMatch(s) && !YamlWords.Contains(s) ? s : Str(s);

    /// <summary>YAML の二重引用符の文字列(JSON の書き方は YAML の二重引用符として読める)。</summary>
    public static string Str(string s) => JsonSerializer.Serialize(s, RecordJson.Options);

    private static string OneLine(string s) => s.Replace("\r", " ").Replace("\n", " ");
}
