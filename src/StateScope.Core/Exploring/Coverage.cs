using StateScope.Core.Definitions;
using StateScope.Core.Judging;
using StateScope.Core.Records;

namespace StateScope.Core.Exploring;

/// <summary>端末ごとの網羅(1.8A、ロードマップ C-2)。</summary>
public sealed record TerminalCoverage
{
    /// <summary>状態 → 入った回数(モデルの順)。0 は一度も入っていない。</summary>
    public required Dictionary<string, int> States { get; init; }

    /// <summary>通った遷移 "A -> B" → 回数。</summary>
    public required Dictionary<string, int> Transitions { get; init; }
}

/// <summary>
/// シナリオ別の網羅(1.55A、V-1、[仮案-89])。1 回以上のものだけ(0 は実行全体の <see cref="CoverageReport.Terminals"/> で分かる)。
/// キーは定義の索引(statescope-index/1)と同じ書き方: 状態 "端末.状態"、遷移 "端末: A -> B"、制約の名前、出来事 "端末.出来事"。値は書かない。
/// </summary>
public sealed record ScenarioCoverage
{
    public required Dictionary<string, int> States { get; init; }
    public required Dictionary<string, int> Transitions { get; init; }

    /// <summary>制約の名前 → きっかけの数(判定の constraintTriggers と同じ数)。</summary>
    public required Dictionary<string, int> Constraints { get; init; }

    /// <summary>"端末.出来事"(モデルの events の名前)→ 起きた回数。判定が出来事として数えたもの(プローブの名前・ログの規則に当たったもの)。</summary>
    public required Dictionary<string, int> Events { get; init; }
}

/// <summary>実行の網羅: 通った状態・遷移、制約のきっかけ、探索の操作(1.8A)。記録とモデルだけから数える(再判定と同じく決定的)。</summary>
public sealed record CoverageReport
{
    public required Dictionary<string, TerminalCoverage> Terminals { get; init; }

    /// <summary>制約の名前 → きっかけの数(相手の端末が動いていて当てはめたもの)。0 は一度もきっかけが無かった。</summary>
    public required Dictionary<string, int> Constraints { get; init; }

    /// <summary>探索の操作の鍵(端末.状態:名前、fault:…)→ 選んだ回数。モデルに書いた操作で選ばなかったものは 0。</summary>
    public required Dictionary<string, int> Actions { get; init; }

    /// <summary>1.55A(V-1): シナリオの ID → シナリオ別の網羅(記録に出た順)。同じ ID が何度も出れば足す(探索のエピソードは 1 つのシナリオの中)。</summary>
    public Dictionary<string, ScenarioCoverage> Scenarios { get; init; } = new(StringComparer.Ordinal);

    public int StatesVisited => Terminals.Values.Sum(t => t.States.Count(s => s.Value > 0));
    public int StatesTotal => Terminals.Values.Sum(t => t.States.Count);
    public int ConstraintsTriggered => Constraints.Count(c => c.Value > 0);

    /// <summary>入っていない状態("端末.状態")。</summary>
    public IEnumerable<string> NotVisited => Terminals.SelectMany(t => t.Value.States.Where(s => s.Value == 0).Select(s => $"{t.Key}.{s.Key}"));

    /// <summary>1行の要約(CLI とレポート)。</summary>
    public string Summary()
    {
        var parts = new List<string> { $"states {StatesVisited}/{StatesTotal}", $"transitions {Terminals.Values.Sum(t => t.Transitions.Count)}" };
        if (Constraints.Count > 0) parts.Add($"constraints triggered {ConstraintsTriggered}/{Constraints.Count}");
        var modelActions = Actions.Where(a => !a.Key.StartsWith("fault:", StringComparison.Ordinal)).ToList();
        if (modelActions.Any(a => a.Value > 0)) parts.Add($"explore actions {modelActions.Count(a => a.Value > 0)}/{modelActions.Count}");
        return string.Join(", ", parts);
    }
}

public static class Coverage
{
    /// <summary>
    /// 記録から網羅を数える。状態と遷移は、シナリオの間に受け取った状態記号を端末ごとにモデルの状態に当てはめて数える
    /// (どの状態にも当てはまらない間は遷移の途中とみなし、前の状態からの遷移として数える)。制約のきっかけは判定の結果から。
    /// </summary>
    public static CoverageReport Compute(IReadOnlyList<RunEvent> events, ModelDef model, RunJudgement judgement)
    {
        var terms = new Dictionary<string, TerminalCoverage>(StringComparer.Ordinal);
        foreach (var (t, tm) in model.Terminals.OrderBy(p => p.Key, StringComparer.Ordinal))
            if (tm.States.Count > 0)
                terms[t] = new TerminalCoverage { States = tm.States.Keys.ToDictionary(k => k, _ => 0, StringComparer.Ordinal), Transitions = new(StringComparer.Ordinal) };

        var live = new Dictionary<string, TermState>(StringComparer.Ordinal);
        var last = new Dictionary<string, string?>(StringComparer.Ordinal);
        bool inScenario = false;
        ScenarioCoverage? sc = null;
        var scEvents = new List<RunEvent>();
        var byScenario = new Dictionary<string, ScenarioCoverage>(StringComparer.Ordinal);
        var eventsByScenario = new Dictionary<string, List<RunEvent>>(StringComparer.Ordinal);
        var actions = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var e in events)
        {
            switch (e.Ev)
            {
                case "scenario.start":
                    inScenario = true; last.Clear();
                    // 判定(Judge.Run)と同じく、記録の位置で区切る(scenario.start 〜 scenario.end)
                    string id = e.Scenario ?? "";
                    if (!byScenario.TryGetValue(id, out sc))
                        byScenario[id] = sc = new ScenarioCoverage { States = new(StringComparer.Ordinal), Transitions = new(StringComparer.Ordinal), Constraints = new(StringComparer.Ordinal), Events = new(StringComparer.Ordinal) };
                    if (eventsByScenario.TryGetValue(id, out var list)) scEvents = list;
                    else eventsByScenario[id] = scEvents = new();
                    break;
                case "scenario.end": inScenario = false; sc = null; break;
                case "explore.choice":
                    foreach (var k in e.Data?["keys"]?.AsArray() ?? []) if (k?.GetValue<string>() is { } key) actions[key] = actions.GetValueOrDefault(key) + 1;
                    break;
                case "symbol" when e.Symbol is { } s:
                    if (!live.TryGetValue(s.Terminal, out var st)) live[s.Terminal] = st = new TermState();
                    st.Apply(s);
                    if (!inScenario || !terms.TryGetValue(s.Terminal, out var cov)) break;
                    var state = Evaluator.MatchState(model.Terminals[s.Terminal], st);
                    if (state is null) break;
                    var prev = last.GetValueOrDefault(s.Terminal);
                    if (prev == state) break;
                    cov.States[state]++;
                    if (prev is not null) cov.Transitions[$"{prev} -> {state}"] = cov.Transitions.GetValueOrDefault($"{prev} -> {state}") + 1;
                    if (sc is not null)
                    {
                        Add(sc.States, $"{s.Terminal}.{state}");
                        if (prev is not null) Add(sc.Transitions, $"{s.Terminal}: {prev} -> {state}");
                    }
                    last[s.Terminal] = state;
                    break;
                case "log" or "probe.event" when inScenario:
                    scEvents.Add(e);
                    break;
            }
        }
        foreach (var k in Explorer.AllKeys(model)) actions.TryAdd(k, 0);

        var constraints = model.Constraints.ToDictionary(c => c.Name, _ => 0, StringComparer.Ordinal);
        foreach (var sv in judgement.Scenarios)
            foreach (var (name, n) in sv.ConstraintTriggers ?? new())
                constraints[name] = constraints.GetValueOrDefault(name) + n;

        foreach (var (id, c) in byScenario)
        {
            foreach (var sv in judgement.Scenarios.Where(v => v.Id == id))
                foreach (var (name, n) in sv.ConstraintTriggers ?? new())
                    if (n > 0) c.Constraints[name] = c.Constraints.GetValueOrDefault(name) + n;
            foreach (var (key, n) in Judge.EventCounts(eventsByScenario[id], model)) c.Events[key] = n;
        }

        return new CoverageReport
        {
            Terminals = terms,
            Constraints = constraints,
            Actions = actions.OrderBy(p => p.Key, StringComparer.Ordinal).ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal),
            Scenarios = byScenario.ToDictionary(p => p.Key, p => new ScenarioCoverage
            {
                States = Sorted(p.Value.States),
                Transitions = Sorted(p.Value.Transitions),
                Constraints = Sorted(p.Value.Constraints),
                Events = Sorted(p.Value.Events),
            }, StringComparer.Ordinal),
        };
    }

    private static void Add(Dictionary<string, int> d, string key) => d[key] = d.GetValueOrDefault(key) + 1;

    private static Dictionary<string, int> Sorted(Dictionary<string, int> d) =>
        d.OrderBy(p => p.Key, StringComparer.Ordinal).ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);
}
