using System.Text.Json.Nodes;
using StateScope.Core.Definitions;
using StateScope.Core.Judging;

namespace StateScope.Core.Exploring;

/// <summary>
/// 探索の乱数(SplitMix64)。.NET の版によらず、同じ種なら同じ列になる(System.Random の種つきの列は実装に依存するため使わない)。
/// </summary>
public sealed class ExploreRng
{
    private ulong _s;

    public ExploreRng(long seed) => _s = unchecked((ulong)seed);

    public ulong NextUInt64()
    {
        unchecked
        {
            ulong z = _s += 0x9E3779B97F4A7C15UL;
            z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
            z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
            return z ^ (z >> 31);
        }
    }

    /// <summary>[0, 1)。</summary>
    public double NextDouble() => (NextUInt64() >> 11) * (1.0 / (1UL << 53));

    /// <summary>[0, n)。</summary>
    public int Next(int n) => n <= 1 ? 0 : (int)(NextUInt64() % (ulong)n);
}

/// <summary>探索が選んだ操作: 網羅の数え方に使う鍵(端末.状態:名前、または fault:…)と、流すステップ。</summary>
public sealed record ExploreChoice(IReadOnlyList<string> Keys, StepDef Step);

/// <summary>
/// 自動の探索(1.8A、ロードマップ C-1 / C-3 / C-4)。今の端末の状態に当てはまるモデルの状態の <c>actions</c> から、乱数の種で
/// 操作を1つ選び、値の決まったステップにする。まだ選んでいない操作ほど選ばれやすい(1 / (1 + 選んだ回数) の重み、[仮案-41])。
/// 端末の状態は呼ぶ側が渡す(この型は時計・通信・OS に触らない)。同じ種で同じ状態の列を渡せば、同じ操作の列になる。
/// </summary>
public sealed class Explorer
{
    private readonly ModelDef _model;
    private readonly ExploreDef _def;
    private readonly ExploreRng _rng;
    private readonly List<string> _terminals;
    private readonly Dictionary<string, int> _used = new(StringComparer.Ordinal);

    public Explorer(ModelDef model, ExploreDef def, int seed)
    {
        _model = model;
        _def = def;
        _rng = new ExploreRng(seed);
        _terminals = (def.Terminals.Count > 0
                ? def.Terminals
                : model.Terminals.Where(t => t.Value.States.Values.Any(s => s.Actions.Count > 0)).Select(t => t.Key))
            .Distinct().Order(StringComparer.Ordinal).ToList();
    }

    /// <summary>選んだ回数(網羅の鍵 → 回数)。</summary>
    public IReadOnlyDictionary<string, int> Used => _used;

    /// <summary>モデルに書いた探索の操作の鍵すべて(端末.状態:名前)。網羅の分母。</summary>
    public static IEnumerable<string> AllKeys(ModelDef model, IEnumerable<string>? terminals = null)
    {
        var only = terminals?.ToHashSet(StringComparer.Ordinal);
        foreach (var (t, tm) in model.Terminals.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            if (only is { Count: > 0 } && !only.Contains(t)) continue;
            foreach (var (sn, sd) in tm.States)
                foreach (var a in sd.Actions) yield return $"{t}.{sn}:{Name(a)}";
        }
    }

    /// <summary>操作の名前(省略時は操作から作る)。</summary>
    public static string Name(ExploreActionDef a)
    {
        if (a.Name is not null) return a.Name;
        var parts = new List<string>();
        if (a.Type is not null) parts.Add("type " + string.Join(",", a.Type.Keys));
        if (a.Select is not null) parts.Add("select " + string.Join(",", a.Select.Keys));
        if (a.Click is not null) parts.Add("click " + a.Click);
        if (a.Goto is not null) parts.Add("goto " + a.Goto);
        if (a.Reload) parts.Add("reload");
        return string.Join(" + ", parts);
    }

    private sealed record Candidate(string Terminal, string State, ExploreActionDef Action, string Key);

    /// <summary>今選べる操作(端末が動いていて、状態がモデルの状態に当てはまり、from の値があるもの)。</summary>
    private List<Candidate> Candidates(IReadOnlyDictionary<string, TermState> live)
    {
        var list = new List<Candidate>();
        foreach (var t in _terminals)
        {
            if (!_model.Terminals.TryGetValue(t, out var tm) || !live.TryGetValue(t, out var st) || Evaluator.IsInactive(st)) continue;
            var state = Evaluator.MatchState(tm, st);
            if (state is null) continue;
            foreach (var a in tm.States[state].Actions)
            {
                var inputs = (a.Type ?? new()).Values.Concat((a.Select ?? new()).Values);
                if (inputs.All(i => Options(i, live).Count > 0)) list.Add(new Candidate(t, state, a, $"{t}.{state}:{Name(a)}"));
            }
        }
        return list;
    }

    /// <summary>入力の値の候補。</summary>
    private static List<string> Options(InputDef input, IReadOnlyDictionary<string, TermState> live)
    {
        if (input.Values is { } v) return v;
        if (input.From is not { } from) return [];
        var dot = from.IndexOf('.');
        if (dot <= 0 || !live.TryGetValue(from[..dot], out var st)) return [];
        var node = st.Get(from[(dot + 1)..]);
        if (node is JsonArray arr) return arr.Select(ExpectValue.Text).Where(x => !string.IsNullOrEmpty(x)).Select(x => x!).ToList();
        var text = ExpectValue.Text(node);
        return string.IsNullOrEmpty(text) ? [] : [text];
    }

    /// <summary>次の操作を選ぶ。選べる操作も故障も無ければ null(行き止まり)。</summary>
    public ExploreChoice? Next(IReadOnlyDictionary<string, TermState> live)
    {
        string quiet = _def.Quiet ?? "500ms";
        if (_def.Faults.Count > 0 && _def.FaultRate > 0 && _rng.NextDouble() < _def.FaultRate)
        {
            var f = _def.Faults[_rng.Next(_def.Faults.Count)];
            string what = f.Restart is not null ? $"restart {f.Restart}" : $"kill {f.Kill}";
            var key = "fault:" + what;
            _used[key] = _used.GetValueOrDefault(key) + 1;
            return new ExploreChoice([key], new StepDef { Do = new ActionDef { Restart = f.Restart, Kill = f.Kill }, Quiet = quiet, Note = $"explore: fault: {what}" });
        }

        var cands = Candidates(live);
        if (cands.Count == 0) return null;
        bool parallel = _def.Parallel > 0 && _rng.NextDouble() < _def.Parallel && cands.Select(c => c.Terminal).Distinct().Count() >= 2;
        var first = Pick(cands);
        if (!parallel)
        {
            var step = Concrete(first, live);
            step.Quiet = quiet;
            step.Hold = first.Action.Hold;
            return new ExploreChoice([first.Key], step);
        }
        var second = Pick(cands.Where(c => c.Terminal != first.Terminal).ToList());
        var a = Concrete(first, live);
        var b = Concrete(second, live);
        return new ExploreChoice([first.Key, second.Key], new StepDef
        {
            Parallel = [a, b],
            Quiet = quiet,
            Hold = Longer(first.Action.Hold, second.Action.Hold),
            Note = $"explore: parallel [{a.Note?["explore: ".Length..]} | {b.Note?["explore: ".Length..]}]",
        });
    }

    /// <summary>2つの保持の長い方(どちらも無ければ null)。</summary>
    private static string? Longer(string? a, string? b) =>
        a is null ? b : b is null ? a : Duration.Parse(a, TimeSpan.Zero) >= Duration.Parse(b, TimeSpan.Zero) ? a : b;

    /// <summary>重み(Weight / (1 + 選んだ回数))で1つ選び、選んだ回数を数える。</summary>
    private Candidate Pick(List<Candidate> cands)
    {
        var weights = cands.Select(c => Math.Max(0, c.Action.Weight) / (1 + _used.GetValueOrDefault(c.Key))).ToList();
        double total = weights.Sum();
        var chosen = cands[^1];
        if (total > 0)
        {
            double r = _rng.NextDouble() * total;
            for (int i = 0; i < cands.Count; i++)
            {
                if (r < weights[i]) { chosen = cands[i]; break; }
                r -= weights[i];
            }
        }
        else chosen = cands[_rng.Next(cands.Count)];
        _used[chosen.Key] = _used.GetValueOrDefault(chosen.Key) + 1;
        return chosen;
    }

    /// <summary>入力の値を候補から選んで、値の決まったステップにする(記録から再現できるように、値はすべて書き込む)。</summary>
    private StepDef Concrete(Candidate c, IReadOnlyDictionary<string, TermState> live)
    {
        Dictionary<string, string>? Resolve(Dictionary<string, InputDef>? inputs)
        {
            if (inputs is null) return null;
            var d = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var (k, i) in inputs)
            {
                var opts = Options(i, live);
                d[k] = opts[_rng.Next(opts.Count)];
            }
            return d;
        }
        var act = new ActionDef { Type = Resolve(c.Action.Type), Select = Resolve(c.Action.Select) is { } sel ? Copy(sel) : null, Click = c.Action.Click, Goto = c.Action.Goto, Reload = c.Action.Reload };
        static PickMap Copy(Dictionary<string, string> d) { var m = new PickMap(); foreach (var (k, v) in d) m[k] = v; return m; }
        var values = (act.Type ?? new()).Concat(act.Select ?? new()).Select(p => $"{p.Key}=\"{p.Value}\"").ToList();
        return new StepDef
        {
            On = c.Terminal,
            OnlyIn = c.State,
            Do = act,
            Note = $"explore: {c.Key}{(values.Count > 0 ? $" ({string.Join(", ", values)})" : "")}",
        };
    }
}
