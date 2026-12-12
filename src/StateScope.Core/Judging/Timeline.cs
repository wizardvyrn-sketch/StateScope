using StateScope.Core.Definitions;
using StateScope.Core.Records;

namespace StateScope.Core.Judging;

/// <summary>端末の帯の1区間。Label はモデルの状態(Known)か、当てはまらないときの画面の名前など。時間はシナリオの始まりからの秒。</summary>
public sealed record TimelineSegment(string Terminal, double From, double To, string Label, bool Known);

/// <summary>帯の上の出来事の点。Kind: log / probe / action / mark / fault。Terminal が null なら帯の外(全体)。</summary>
public sealed record TimelinePoint(string? Terminal, double At, string Kind, string Text);

/// <summary>端末をまたぐ矢印(守られなかった制約: きっかけ → 期限、一致しなかった規則: A → B)。</summary>
public sealed record TimelineArrow(string FromTerminal, double From, string ToTerminal, double To, string Kind, string Text);

/// <summary>指摘の位置と、そのときの端末の状態(網羅の地図に重ねる)。</summary>
public sealed record TimelineFinding(Finding Finding, int Step, int Number, double At, string? State);

/// <summary>シナリオ1つの時系列(1.21A、ロードマップ E-1)。</summary>
public sealed record TimelineData
{
    public required string Scenario { get; init; }
    public required double Length { get; init; }
    public required List<string> Terminals { get; init; }
    public required List<TimelineSegment> Segments { get; init; }
    public required List<TimelinePoint> Points { get; init; }
    public required List<TimelineArrow> Arrows { get; init; }
    public required List<TimelineFinding> Findings { get; init; }
    public required List<(int Step, double At)> Steps { get; init; }

    /// <summary>その時刻の端末の状態(区間のラベル)。無ければ null。</summary>
    public string? StateAt(string terminal, double at) =>
        Segments.LastOrDefault(s => s.Terminal == terminal && s.From <= at + 1e-9 && at <= s.To + 1e-9)?.Label;
}

/// <summary>
/// 記録と判定から、シナリオごとの時系列を作る(純粋関数)。状態の当てはめは判定と同じ <see cref="Evaluator.MatchState"/>。
/// シナリオの前から続く端末の状態は、始まりの時点の状態として帯の先頭に置く。
/// </summary>
public static class Timeline
{
    public const string Inactive = "(not running)";

    public static List<TimelineData> Build(IReadOnlyList<RunEvent> events, ModelDef? model, RunJudgement judgement)
    {
        var result = new List<TimelineData>();
        var live = new Dictionary<string, TermState>(StringComparer.Ordinal);
        int k = 0;
        foreach (var sv in judgement.Scenarios)
        {
            // このシナリオの始まりまで、端末の状態を進める
            int startIdx = -1;
            for (; k < events.Count; k++)
            {
                var e = events[k];
                if (e.Ev == "scenario.start" && e.Scenario == sv.Id) { startIdx = k; break; }
                Apply(live, e);
            }
            if (startIdx < 0) break;
            var t0 = events[startIdx].Rt;
            var end = sv.End ?? t0;
            var inScenario = new List<RunEvent>();
            for (k = startIdx + 1; k < events.Count; k++)
            {
                if (events[k].Ev == "scenario.end" && events[k].Scenario == sv.Id) { end = events[k].Rt; k++; break; }
                inScenario.Add(events[k]);
            }
            var sdef = RecordJson.FromNode<ScenarioDef>(events[startIdx].Data?["def"]);
            result.Add(One(sv, t0, end, inScenario, live, model, sdef));
        }
        return result;
    }

    /// <summary>
    /// 1.22A(E-3): その時刻(rt)の、各端末の状態の名前(モデルの状態。当てはまらなければ画面の名前など、帯と同じ書き方)。
    /// 記録の頭から、その時刻までの状態記号を当てる。
    /// </summary>
    public static SortedDictionary<string, string> StatesAt(IReadOnlyList<RunEvent> events, ModelDef? model, DateTimeOffset at)
    {
        var live = new Dictionary<string, TermState>(StringComparer.Ordinal);
        foreach (var e in events)
        {
            if (e.Rt > at) break;
            Apply(live, e);
        }
        var result = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var (term, st) in live)
            if (Label(term, st, model, out _) is { } label) result[term] = label;
        return result;
    }

    /// <summary>判定の詳細の時刻(作ったばかりなら DateTimeOffset、verdicts.json から読んだなら文字列)。</summary>
    private static DateTimeOffset? Time(System.Text.Json.Nodes.JsonNode? node)
    {
        if (node is null) return null;
        try { return node.GetValue<DateTimeOffset>(); }
        catch (Exception e) when (e is InvalidOperationException or FormatException) { }
        return DateTimeOffset.TryParse(node.ToJsonString().Trim('"'), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var v) ? v : null;
    }

    private static void Apply(Dictionary<string, TermState> live, RunEvent e)
    {
        if (e.Ev != "symbol" || e.Symbol is not { } s) return;
        if (!live.TryGetValue(s.Terminal, out var st)) live[s.Terminal] = st = new TermState();
        st.Apply(s);
    }

    private static string? Label(string term, TermState st, ModelDef? model, out bool known, Dictionary<string, DialogHandleDef>? handles = null)
    {
        known = false;
        if (Evaluator.IsInactive(st)) return Inactive;
        // 1.46A(R3-2): 判定と同じく、扱いのあるダイアログは状態の当てはめで見えない(DialogHandles.MatchView)
        if (model is not null && model.Terminals.TryGetValue(term, out var tm) && tm.States.Count > 0
            && Evaluator.MatchState(tm, handles is null ? st : DialogHandles.MatchView(tm, handles, st)) is { } state)
        {
            known = true;
            return state;
        }
        if (st.Dialog is { } d) return $"[{d}]";
        if (st.Screen is { } sc) return $"({sc})";
        return st.Process is "running" ? "(running)" : null; // 画面の無い端末(ログ・データ源)
    }

    private static TimelineData One(ScenarioVerdict sv, DateTimeOffset t0, DateTimeOffset end, List<RunEvent> events, Dictionary<string, TermState> live, ModelDef? model, ScenarioDef? sdef)
    {
        StepDef? stepDef = null;
        Dictionary<string, DialogHandleDef>? Handles(string term) => model is null ? null : DialogHandles.Effective(model, sdef, stepDef, term);
        double S(DateTimeOffset t) => Math.Max(0, (t - t0).TotalSeconds);
        double length = Math.Max(S(end), 0.001);
        var terminals = new List<string>();
        void Use(string? t) { if (t is not null && !terminals.Contains(t)) terminals.Add(t); }

        var segments = new List<TimelineSegment>();
        var open = new Dictionary<string, (double From, string Label, bool Known)>(StringComparer.Ordinal);
        void Mark(string term, double at)
        {
            var label = Label(term, live[term], model, out bool known, Handles(term));
            if (open.TryGetValue(term, out var cur))
            {
                if (cur.Label == label) return;
                if (at > cur.From) segments.Add(new TimelineSegment(term, cur.From, at, cur.Label, cur.Known));
                open.Remove(term);
            }
            if (label is not null) open[term] = (at, label, known);
        }
        foreach (var term in live.Keys.OrderBy(x => x, StringComparer.Ordinal)) { Use(term); Mark(term, 0); }

        var points = new List<TimelinePoint>();
        var steps = new List<(int, double)>();
        foreach (var e in events)
        {
            double at = Math.Min(S(e.Rt), length);
            switch (e.Ev)
            {
                case "symbol" when e.Symbol is { } s:
                    Apply(live, e);
                    Use(s.Terminal);
                    Mark(s.Terminal, at);
                    break;
                case "log":
                    Use(e.Terminal);
                    points.Add(new TimelinePoint(e.Terminal, at, "log", $"[{e.Level}] {e.Message}"));
                    break;
                case "probe.event":
                    Use(e.Terminal);
                    points.Add(new TimelinePoint(e.Terminal, at, "probe", $"{e.Message} {e.Data?["data"]?.ToJsonString() ?? ""}".TrimEnd()));
                    break;
                case "action":
                    Use(e.Terminal);
                    points.Add(new TimelinePoint(e.Terminal, at, "action", $"{e.Op} {e.Data?["key"]}{(e.Ok == false ? " FAILED" : "")}"));
                    break;
                case "fault":
                    points.Add(new TimelinePoint(e.Terminal, at, "fault", $"{e.Op ?? "fault"} {e.Terminal}"));
                    break;
                case "mark":
                    points.Add(new TimelinePoint(null, at, "mark", e.Message ?? ""));
                    break;
                case "step.start" when e.Step is { } n:
                    steps.Add((n, at));
                    stepDef = RecordJson.FromNode<StepDef>(e.Data?["def"]);
                    foreach (var term in live.Keys.ToList()) Mark(term, at); // ステップの dialogs で扱いが変わりうる
                    break;
            }
        }
        foreach (var (term, cur) in open) segments.Add(new TimelineSegment(term, cur.From, length, cur.Label, cur.Known));

        var findings = new List<TimelineFinding>();
        var arrows = new List<TimelineArrow>();
        foreach (var st in sv.Steps)
            for (int i = 0; i < st.Findings.Count; i++)
            {
                var f = st.Findings[i];
                double at = Math.Min(S(f.At), length);
                Use(f.Terminal);
                findings.Add(new TimelineFinding(f, st.Index, i + 1, at, null));
                if (f.Kind is "constraint" or "constraint-open" && f.Terminal is not null
                    && model?.Constraints.FirstOrDefault(c => c.Name == f.Detail?["constraint"]?.ToString()) is { } c)
                {
                    double to = Time(f.Detail?["deadline"]) is { } dl ? Math.Min(S(dl), length) : at;
                    Use(c.When.Terminal);
                    arrows.Add(new TimelineArrow(c.When.Terminal, at, f.Terminal, to, f.Kind, c.Name));
                }
                if (f.Kind == "agreement" && f.Terminal is not null
                    && model?.Agreements.FirstOrDefault(a => a.Name == f.Detail?["agreement"]?.ToString()) is { } ag)
                {
                    var from = ag.A.Split('.')[0];
                    Use(from);
                    arrows.Add(new TimelineArrow(from, at, f.Terminal, at, f.Kind, ag.Name));
                }
            }

        var data = new TimelineData
        {
            Scenario = sv.Id,
            Length = length,
            Terminals = terminals,
            Segments = segments.OrderBy(s => terminals.IndexOf(s.Terminal)).ThenBy(s => s.From).ToList(),
            Points = points,
            Arrows = arrows,
            Findings = findings,
            Steps = steps,
        };
        return data with
        {
            Findings = findings.Select(x => x with { State = x.Finding.Terminal is { } t ? data.StateAt(t, x.At) : null }).ToList(),
        };
    }
}
