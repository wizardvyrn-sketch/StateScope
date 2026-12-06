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

/// <summary>実行の網羅: 通った状態・遷移、制約のきっかけ、探索の操作(1.8A)。記録とモデルだけから数える(再判定と同じく決定的)。</summary>
public sealed record CoverageReport
{
    public required Dictionary<string, TerminalCoverage> Terminals { get; init; }

    /// <summary>制約の名前 → きっかけの数(相手の端末が動いていて当てはめたもの)。0 は一度もきっかけが無かった。</summary>
    public required Dictionary<string, int> Constraints { get; init; }

    /// <summary>探索の操作の鍵(端末.状態:名前、fault:…)→ 選んだ回数。モデルに書いた操作で選ばなかったものは 0。</summary>
    public required Dictionary<string, int> Actions { get; init; }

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
        var actions = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var e in events)
        {
            switch (e.Ev)
            {
                case "scenario.start": inScenario = true; last.Clear(); break;
                case "scenario.end": inScenario = false; break;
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
                    last[s.Terminal] = state;
                    break;
            }
        }
        foreach (var k in Explorer.AllKeys(model)) actions.TryAdd(k, 0);

        var constraints = model.Constraints.ToDictionary(c => c.Name, _ => 0, StringComparer.Ordinal);
        foreach (var sv in judgement.Scenarios)
            foreach (var (name, n) in sv.ConstraintTriggers ?? new())
                constraints[name] = constraints.GetValueOrDefault(name) + n;

        return new CoverageReport
        {
            Terminals = terms,
            Constraints = constraints,
            Actions = actions.OrderBy(p => p.Key, StringComparer.Ordinal).ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal),
        };
    }
}
