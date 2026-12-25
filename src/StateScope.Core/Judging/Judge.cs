using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using StateScope.Core.Definitions;
using StateScope.Core.Records;

namespace StateScope.Core.Judging;

/// <summary>判定の根拠1件。</summary>
public sealed record Finding
{
    /// <summary>dialog(ダイアログの扱いの違反、1.45A)/ unreached / forbidden / undefined / constraint / action-failed / agent-lost / not-executed / unknown-state / at-start(観測の開始の前からあった、1.4A)/ agreement(一致の規則の違反、1.6A)/ constraint-open(期限の前に記録が終わって決められない制約、1.11A)/ check-failed(ステップの確認が不合格、1.61A)</summary>
    public required string Kind { get; init; }
    public string? Terminal { get; init; }
    public required DateTimeOffset At { get; init; }
    public required string Message { get; init; }
    public JsonObject? Detail { get; init; }

    /// <summary>そのシナリオの開始からの秒数(レポート用)。</summary>
    public double Offset { get; init; }
}

public sealed record StepVerdict
{
    /// <summary>0 は準備(setup)、1 から各ステップ。</summary>
    public required int Index { get; init; }
    public required string Label { get; init; }

    /// <summary>実行されなかったステップは null。</summary>
    public Verdict? Verdict { get; init; }
    public required List<Finding> Findings { get; init; }

    /// <summary>1.66A: シナリオの tolerate に当てはまり、判定に数えなかった指摘。無ければ null。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public List<ToleratedFinding>? Tolerated { get; init; }
    public DateTimeOffset? Start { get; init; }
    public DateTimeOffset? End { get; init; }
}

public sealed record ScenarioVerdict
{
    public required string Id { get; init; }
    public string? Title { get; init; }
    public required Verdict Verdict { get; init; }
    public required bool Completed { get; init; }
    public required List<StepVerdict> Steps { get; init; }
    public required DateTimeOffset Start { get; init; }
    public DateTimeOffset? End { get; init; }

    /// <summary>制約の名前 → きっかけの数(相手の端末が動いていて当てはめたもの。網羅の数え方、1.8A)。</summary>
    public Dictionary<string, int>? ConstraintTriggers { get; init; }

    /// <summary>
    /// 不合格が確定して止めた理由(1.35A、U-2(A)、記録の scenario.stop の文)。止めていなければ null。
    /// 止めたシナリオの後ろのステップは行っていない(Verdict が null のステップ)。
    /// </summary>
    public string? StoppedBy { get; init; }

    /// <summary>止めた理由の指摘の種類(1.46A、記録の scenario.stop の data.kind。JUnit の failure の type)。止めていなければ null。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? StoppedKind { get; init; }

    /// <summary>
    /// 途中の判定(<see cref="Judge.Interim"/>)で、まだ満たされず期限も来ていない制約(1.11A、G-5)。実行の側はシナリオの終わりにこれが空になるまで待つ。
    /// 終わってからの判定では null。verdicts.json には書かない。
    /// </summary>
    [JsonIgnore] public List<OpenDeadline>? Open { get; init; }
}

/// <summary>期限の残る制約1件。Until は、これより後なら満たせなかったと決められる時刻(相手が出来事なら期限 + eventLag)。</summary>
public sealed record OpenDeadline(string Constraint, string Terminal, DateTimeOffset Deadline, DateTimeOffset Until);

public sealed record RunJudgement
{
    public required string RunId { get; init; }
    public required string ModelHash { get; init; }
    public required string JudgedBy { get; init; }
    public required Verdict Verdict { get; init; }
    public required List<ScenarioVerdict> Scenarios { get; init; }

    /// <summary>実行全体についての一言(1.19B: シナリオが1つも流れなかった理由など)。無ければ null。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Note { get; init; }

    /// <summary>1.66A: 判定に数えなかった指摘(シナリオ・ステップの順)。</summary>
    [JsonIgnore] public IEnumerable<ToleratedFinding> AllTolerated => Scenarios.SelectMany(s => s.Steps).SelectMany(s => s.Tolerated ?? []);

    [JsonIgnore] public IEnumerable<Finding> AllFindings => Scenarios.SelectMany(s => s.Steps).SelectMany(s => s.Findings);
}

/// <summary>
/// 判定エンジン(concept §8)。実行の記録とモデルだけから判定する。同じ記録と同じモデルなら必ず同じ結果になる。
/// 時間はホストが受け取った時刻(rt)で測る([仮案-10])。
/// </summary>
public static partial class Judge
{
    public static readonly TimeSpan DefaultSettle = TimeSpan.FromMilliseconds(500);
    public static readonly TimeSpan DefaultEventLag = TimeSpan.FromMilliseconds(500);
    public static readonly TimeSpan DefaultTransient = TimeSpan.FromMilliseconds(300);
    public static readonly TimeSpan DefaultDeadlineWait = TimeSpan.FromSeconds(30);
    public static readonly TimeSpan DefaultStartupGrace = TimeSpan.FromSeconds(10);

    /// <summary>
    /// 途中の判定(1.7A、機能案 P-3): 実行中・観測中の記録を、その時点までで判定する。まだ終わっていないシナリオは now で終わったものとして
    /// 判定するが、期限がまだ来ていない制約と到達の待ちは「保留」として出さない。だから途中で出る指摘は、終わってからの判定にも必ず出る
    /// (時点・種類・端末が同じ。続いている食い違いの秒数などの文は伸びうる)。判定の仕組みは <see cref="Run"/> と同じ1つ。
    /// </summary>
    public static RunJudgement Interim(IReadOnlyList<RunEvent> events, ModelDef model, string modelHash, DateTimeOffset now)
    {
        var list = events.ToList();
        var open = list.LastOrDefault(e => e.Ev is "scenario.start" or "scenario.end");
        if (open?.Ev == "scenario.start")
            list.Add(new RunEvent { Ev = "scenario.end", Rt = now, Scenario = open.Scenario, Data = new JsonObject { ["aborted"] = false, ["interim"] = true } });
        return Run(list, model, modelHash, now);
    }

    public static RunJudgement Run(IReadOnlyList<RunEvent> events, ModelDef model, string modelHash) => Run(events, model, modelHash, null);

    private static RunJudgement Run(IReadOnlyList<RunEvent> events, ModelDef model, string modelHash, DateTimeOffset? now)
    {
        var settle = Duration.Parse(model.Settings?.UndefinedSettle, DefaultSettle);
        var transient = Duration.Parse(model.Settings?.TransientSettle, DefaultTransient);
        string runId = events.FirstOrDefault(e => e.Ev == "run.start")?.Data?["runId"]?.GetValue<string>() ?? "";

        var states = new Dictionary<string, TermState>(StringComparer.Ordinal);
        var scenarios = new List<ScenarioVerdict>();
        ScenarioTrace? cur = null;

        foreach (var e in events)
        {
            switch (e.Ev)
            {
                case "scenario.start":
                    cur = new ScenarioTrace(e);
                    foreach (var (tname, st) in states) cur.Snap(tname, e.Rt, st.Clone(), carried: true);
                    break;
                case "symbol" when e.Symbol is not null:
                    var term = e.Symbol.Terminal;
                    if (!states.TryGetValue(term, out var ts)) states[term] = ts = new TermState();
                    ts.Apply(e.Symbol);
                    cur?.Snap(term, e.Rt, ts.Clone());
                    break;
                case "scenario.end" when cur is not null:
                    cur.End = e;
                    scenarios.Add(Evaluate(cur, model, settle, transient, now));
                    cur = null;
                    break;
                default:
                    cur?.Events.Add(e);
                    break;
            }
        }
        if (cur is not null) scenarios.Add(Evaluate(cur, model, settle, transient, now)); // 記録が途中で切れた(ホストが落ちた)

        // 1.19B: シナリオが1つも判定されなかった実行(事前診断の失敗など)は、何も確かめていないので合格にしない
        string? note = null;
        if (scenarios.Count == 0)
        {
            var errors = events.Where(e => e.Ev == "preflight" && e.Ok == false).Select(e => e.Error).Where(x => !string.IsNullOrEmpty(x)).Distinct().ToList();
            note = errors.Count > 0 ? $"no scenario was run: preflight failed ({string.Join("; ", errors)})" : "no scenario was run";
        }
        return new RunJudgement
        {
            RunId = runId,
            ModelHash = modelHash,
            JudgedBy = AppInfo.Version,
            Verdict = scenarios.Count == 0 ? Verdict.Aborted : Worst(scenarios.Select(s => s.Verdict)),
            Scenarios = scenarios,
            Note = note,
        };
    }

    /// <summary>シナリオ全体の結果の順位: 不合格 &gt; 中断 &gt; 要確認 &gt; 合格([仮案-12])。</summary>
    public static Verdict Worst(IEnumerable<Verdict> verdicts)
    {
        var list = verdicts.ToList();
        if (list.Contains(Verdict.Fail)) return Verdict.Fail;
        if (list.Contains(Verdict.Aborted)) return Verdict.Aborted;
        if (list.Contains(Verdict.NeedsReview)) return Verdict.NeedsReview;
        return Verdict.Pass;
    }

    private sealed class ScenarioTrace(RunEvent start)
    {
        public RunEvent Start { get; } = start;
        public RunEvent? End { get; set; }
        public List<RunEvent> Events { get; } = new();
        public Dictionary<string, List<(DateTimeOffset Rt, TermState State, bool Carried)>> Snaps { get; } = new(StringComparer.Ordinal);

        /// <param name="carried">前のシナリオから持ち越した状態(シナリオの開始時点)。それ自体からは根拠を作らない。</param>
        public void Snap(string term, DateTimeOffset rt, TermState s, bool carried = false)
        {
            if (!Snaps.TryGetValue(term, out var list)) Snaps[term] = list = new();
            list.Add((rt, s, carried));
        }
    }

    private static ScenarioVerdict Evaluate(ScenarioTrace tr, ModelDef model, TimeSpan settle, TimeSpan transient, DateTimeOffset? now)
    {
        string id = tr.Start.Scenario ?? "";
        var def = RecordJson.FromNode<ScenarioDef>(tr.Start.Data?["def"]) ?? new ScenarioDef { Scenario = id };
        var t0 = tr.Start.Rt;
        var endRt = tr.End?.Rt ?? tr.Events.LastOrDefault()?.Rt ?? t0;
        bool aborted = tr.End is null || tr.End.Data?["aborted"]?.GetValue<bool>() == true;

        // ステップの区切り: 0 = 準備、i = step.start(i) から次の step.start まで
        var starts = tr.Events.Where(e => e.Ev == "step.start" && e.Step is not null).ToDictionary(e => e.Step!.Value);
        var bounds = new List<(int Index, DateTimeOffset From, DateTimeOffset To)>();
        var marks = starts.OrderBy(p => p.Key).ToList();
        bounds.Add((0, t0, marks.Count > 0 ? marks[0].Value.Rt : endRt));
        for (int i = 0; i < marks.Count; i++)
            bounds.Add((marks[i].Key, marks[i].Value.Rt, i + 1 < marks.Count ? marks[i + 1].Value.Rt : endRt));

        var findings = new List<Finding>();
        Finding F(string kind, string? term, DateTimeOffset at, string msg, JsonObject? detail = null) =>
            new() { Kind = kind, Terminal = term, At = at, Message = msg, Detail = detail, Offset = Math.Round((at - t0).TotalSeconds, 3) };

        // 1.35A(U-2(A)): 不合格が確定して止めた時点(記録の scenario.stop)
        var stoppedAt = tr.Events.FirstOrDefault(e => e.Ev == "scenario.stop")?.Rt;

        // 故障の注入(1.8A): 注入してから起動し直すまでの間、その端末のプロセスの禁止状態(crashed / exited)は意図したもの
        var faults = FaultWindows(tr.Events, endRt);
        bool Faulted(string term, DateTimeOffset t) => faults.TryGetValue(term, out var ws) && ws.Any(w => t >= w.From && t <= w.To);

        // 1.36A(X-1): 端末の局面。起動中(starting)= 画面を持つ端末のプロセスが動き出してから、最初の画面を認識するまで(上限 startupGrace、[仮案-60])。
        // 起動中は未定義の状態・一致の規則・制約の相手にしない(窓が出るまでの空の値を比べない、Q-2)
        var grace = Duration.Parse(model.Settings?.StartupGrace, DefaultStartupGrace);
        var startingWins = tr.Snaps.ToDictionary(
            p => p.Key,
            p => StartingWindows(p.Value, model.Terminals.TryGetValue(p.Key, out var stm) && stm.States.Values.Any(d => d.Screen is not null), grace, endRt),
            StringComparer.Ordinal);
        bool Starting(string term, DateTimeOffset t) => startingWins.TryGetValue(term, out var ws) && ws.Any(w => t >= w.From && t < w.To);
        // 停止中(stopping)= 後片付けの開始(teardown.start)から。ここから後は新しい制約のきっかけ・未定義の状態・一致の規則の食い違いを数えない
        // (端末を順に閉じるので、閉じた端末の切断が開いている端末への制約を起こす、Q-3、[仮案-61])。禁止状態は見続ける
        var teardownAt = tr.Events.FirstOrDefault(e => e.Ev == "teardown.start")?.Rt;
        var activeEnd = teardownAt is { } tdEnd && tdEnd < endRt ? tdEnd : endRt;

        // 1.45A(D-1): ダイアログの扱い。その時点のステップで有効な扱い(モデル < シナリオ < ステップ)。扱いのあるダイアログが開いている間は
        // 未定義の状態にせず、一致の規則の相手にしない(05 §5.1.1)
        var stepDefs = starts.ToDictionary(p => p.Key, p => RecordJson.FromNode<StepDef>(p.Value.Data?["def"]));
        var handleCache = new Dictionary<(string, int), Dictionary<string, DialogHandleDef>>();
        Dictionary<string, DialogHandleDef> HandlesAt(string term, DateTimeOffset t)
        {
            int idx = bounds.LastOrDefault(b => b.From <= t).Index;
            if (!handleCache.TryGetValue((term, idx), out var h))
                handleCache[(term, idx)] = h = DialogHandles.Effective(model, def, idx > 0 ? stepDefs.GetValueOrDefault(idx) : null, term);
            return h;
        }
        bool HandledDialog(string term, DateTimeOffset t, TermState st) => st.HandledDialog is not null || DialogHandles.Handled(HandlesAt(term, t), st.Dialog);

        // 1) 状態の時系列から: 禁止状態(一瞬でも)、未定義の状態(settle 以上続いたもの)
        var matched = new Dictionary<string, List<(DateTimeOffset Rt, TermState S, string? State)>>(StringComparer.Ordinal);
        foreach (var (term, snaps) in tr.Snaps)
        {
            var seq = new List<(DateTimeOffset, TermState, string?)>();
            model.Terminals.TryGetValue(term, out var tm);
            var prevHits = new HashSet<string>();
            var prevSig = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
            var gone = new Dictionary<string, (DateTimeOffset At, HashSet<string> Sig)>(StringComparer.Ordinal); // 途切れた禁止状態(1.6A)
            DateTimeOffset? undefSince = null;
            TermState? undefState = null;
            string? lastState = null; // 状態ごとの禁止(in、1.17A)のため、直前に当てはまった状態
            // 1.36A: 起動中が上限(startupGrace)で終わった時点。記号が来なくても、その時点から未定義の状態を数え始める
            var graceEnds = startingWins.TryGetValue(term, out var sws) ? sws.Where(w => w.ByGrace).Select(w => w.To).ToList() : [];
            int ge = 0;
            (TermState S, bool Undefined)? prev = null;
            void Track(DateTimeOffset at, TermState st, bool undef)
            {
                if (teardownAt is { } td && at >= td)
                {
                    // 後片付けに入った: 続いていた未定義の状態は後片付けの開始で区切る。新しく数え始めない
                    if (undefSince is not null && td - undefSince.Value >= settle) findings.Add(Undefined(term, undefSince.Value, td, undefState!));
                    undefSince = null;
                    return;
                }
                if (undef && undefSince is null) { undefSince = at; undefState = st; }
                else if (!undef && undefSince is not null)
                {
                    if (at - undefSince.Value >= settle) findings.Add(Undefined(term, undefSince.Value, at, undefState!));
                    undefSince = null;
                }
                else if (undef && undefState is not null && !SameState(undefState, st) && at - undefSince!.Value < settle)
                {
                    undefState = st; // 落ち着く前の中身の変化は、最後の中身を代表にする
                }
            }
            foreach (var (rt, s, carried) in snaps)
            {
                while (ge < graceEnds.Count && graceEnds[ge] <= rt)
                {
                    if (prev is { } p0 && graceEnds[ge] < rt) Track(graceEnds[ge], p0.S, p0.Undefined);
                    ge++;
                }
                // 1.45A(D-1): 扱いのあるダイアログは、状態の当てはめでは見えないもの(DialogHandles.MatchView)。到達・制約もこの見え方で見る
                var view = DialogHandles.MatchView(tm, HandlesAt(term, rt), s);
                string? state = tm is null ? null : Evaluator.MatchState(tm, view);
                seq.Add((rt, view, state));
                if (tm is null) continue;
                if (state is not null) lastState = state;

                var hits = Evaluator.Forbidden(tm, s, state ?? lastState);
                if (Faulted(term, rt)) hits = hits.Where(h => !tm.Forbidden.Any(f => f.Process is not null && Evaluator.Name(f) == h)).ToList();
                var sig = hits.Distinct().ToDictionary(h => h, h => Evaluator.ForbiddenSignature(tm, h, s), StringComparer.Ordinal);
                if (carried) { prevHits = hits.ToHashSet(); prevSig = sig; continue; } // 前のシナリオで起きたことは、このシナリオの根拠にしない
                foreach (var h in prevHits.Where(h => !hits.Contains(h))) gone[h] = (rt, prevSig.GetValueOrDefault(h) ?? new());
                foreach (var h in hits.Distinct())
                {
                    if (!prevHits.Contains(h))
                    {
                        // [仮案-38] 一瞬だけ途切れて同じ中身で戻ったもの(一覧の作り直しで一瞬空になった、など)は同じ発生の続き
                        // 値の組み合わせの禁止状態だけ(ダイアログ・画面・プロセスは出るたびに別の発生)
                        if (gone.TryGetValue(h, out var g) && rt - g.At < transient && tm.Forbidden.Any(f => f.Expect is not null && Evaluator.Name(f) == h))
                        {
                            if (sig[h].Except(g.Sig).ToList() is { Count: > 0 } added2)
                                findings.Add(F("forbidden", term, rt, $"{term}: forbidden state '{h}' again (new: {string.Join(", ", added2)})", s.ToJson()));
                        }
                        else findings.Add(F("forbidden", term, rt, $"{term}: forbidden state '{h}'", s.ToJson()));
                    }
                    else if (prevSig.TryGetValue(h, out var old) && sig[h].Except(old).ToList() is { Count: > 0 } added)
                        // 1.6A: 続いている禁止状態の中身が新しくなった(重複の番号が増えた、など)。前からの禁止状態に隠れないように別の指摘にする
                        findings.Add(F("forbidden", term, rt, $"{term}: forbidden state '{h}' again (new: {string.Join(", ", added)})", s.ToJson()));
                }
                prevHits = hits.ToHashSet();
                prevSig = sig;

                // 状態を1つも持たない端末(ログ転送など、禁止状態だけを書いた端末)は未定義の状態を問わない
                bool undefined = tm.States.Count > 0 && state is null && hits.Count == 0 && !Evaluator.IsInactive(s) && s.Values.Count > 0
                    && !HandledDialog(term, rt, s); // 1.45A(D-1): 扱いのあるダイアログが開いている間
                prev = (s, undefined);
                Track(rt, s, undefined && !Starting(term, rt));
            }
            while (ge < graceEnds.Count && graceEnds[ge] < activeEnd)
            {
                if (prev is { } p1 && tm is not null) Track(graceEnds[ge], p1.S, p1.Undefined);
                ge++;
            }
            if (undefSince is not null && activeEnd - undefSince.Value >= settle) findings.Add(Undefined(term, undefSince.Value, activeEnd, undefState!));
            matched[term] = seq;
        }

        Finding Undefined(string term, DateTimeOffset from, DateTimeOffset to, TermState s) =>
            F("undefined", term, from, $"{term}: undefined state for {(to - from).TotalSeconds:0.0}s (screen={s.Screen ?? "-"}, dialog={s.Dialog ?? "-"})", s.ToJson());

        // 1.45A(D-1): ダイアログの扱いの指摘(dialog)。wait の上限を超えて開いていた、do の回数(max)を超えた、答えなかった・答えが失敗した・答えても閉じなかった
        var episodes = new Dictionary<string, List<DialogEpisode>>(StringComparer.Ordinal);
        foreach (var (term, snaps) in tr.Snaps)
            episodes[term] = DialogHandles.Episodes(snaps.Where(x => !x.Carried).Select(x => (x.Rt, x.State.Dialog)));
        var inv0 = System.Globalization.CultureInfo.InvariantCulture;
        string Sec(TimeSpan d) => d.TotalSeconds.ToString("0.0", inv0);
        foreach (var (term, eps) in episodes)
        {
            var answers = tr.Events.Where(e => e.Ev == "action" && e.Terminal == term && e.Data?["handler"] is not null).OrderBy(e => e.Rt).ToList();
            var used = new HashSet<RunEvent>();
            var doCount = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var ep in eps.Where(x => x.From < activeEnd))
            {
                if (HandlesAt(term, ep.From).GetValueOrDefault(ep.Id) is not { } h) continue;
                var end = ep.To is { } to && to < activeEnd ? to : activeEnd;
                bool stillOpen = ep.To is null || ep.To >= activeEnd;
                switch (h.KindOf())
                {
                    case "wait":
                        var limit = DialogHandles.WaitOf(h);
                        if (end - ep.From > limit)
                            findings.Add(F("dialog", term, ep.From + limit,
                                $"{term}: dialog '{ep.Id}' stayed open {Sec(end - ep.From)}s{(stillOpen ? " (still open)" : "")} (wait {h.Wait})",
                                new JsonObject { ["dialog"] = ep.Id, ["handling"] = "wait", ["seconds"] = Math.Round((end - ep.From).TotalSeconds, 3) }));
                        break;
                    case "do":
                        int n = doCount[ep.Id] = doCount.GetValueOrDefault(ep.Id) + 1;
                        int max = DialogHandles.MaxOf(h);
                        if (n > max)
                        {
                            if (n == max + 1)
                            {
                                int total = eps.Count(x => x.Id == ep.Id && x.From < activeEnd && HandlesAt(term, x.From).GetValueOrDefault(ep.Id)?.KindOf() == "do");
                                findings.Add(F("dialog", term, ep.From, $"{term}: dialog '{ep.Id}' appeared {total} time{(total == 1 ? "" : "s")} (max {max}); the rest were not answered",
                                    new JsonObject { ["dialog"] = ep.Id, ["handling"] = "do", ["count"] = total, ["max"] = max }));
                            }
                            break;
                        }
                        var ans = answers.FirstOrDefault(a => !used.Contains(a) && a.Rt >= ep.From && (string?)a.Data?["handler"] == ep.Id);
                        if (ans is not null) used.Add(ans);
                        string what = ans is null ? "" : ActionText(ans.Op, (string?)ans.Data?["key"], (string?)ans.Data?["text"]);
                        if (ans is null)
                        {
                            if (end - ep.From > DialogHandles.AnswerClose && !(now is not null && endRt - ep.From <= DialogHandles.AnswerClose))
                                findings.Add(F("dialog", term, ep.From, $"{term}: dialog '{ep.Id}' was not answered (open {Sec(end - ep.From)}s)",
                                    new JsonObject { ["dialog"] = ep.Id, ["handling"] = "do" }));
                        }
                        else if (ans.Ok == false)
                        {
                            if (ep.To is null || ep.To > ans.Rt) // 自分で閉じた後に答えが失敗したのは数えない
                                findings.Add(F("dialog", term, ans.Rt, $"{term}: answer {what} to dialog '{ep.Id}' failed: {ans.Error}",
                                    new JsonObject { ["dialog"] = ep.Id, ["handling"] = "do", ["error"] = ans.Error }));
                        }
                        else if (end - ans.Rt > DialogHandles.AnswerClose)
                            findings.Add(F("dialog", term, ans.Rt + DialogHandles.AnswerClose,
                                $"{term}: dialog '{ep.Id}' still open {Sec(end - ans.Rt)}s after the answer {what}",
                                new JsonObject { ["dialog"] = ep.Id, ["handling"] = "do" }));
                        break;
                }
            }
        }
        // 到達の期限を延ばす wait のダイアログの区間(端末ごと)
        List<(DateTimeOffset From, DateTimeOffset? To)> WaitIntervals(string term) =>
            episodes.GetValueOrDefault(term)?.Where(ep => HandlesAt(term, ep.From).GetValueOrDefault(ep.Id)?.KindOf() == "wait")
                .Select(ep => (ep.From, ep.To)).ToList() ?? [];

        // 2) ログの禁止状態、出来事(1.5A: ログの行とプローブの申告から、モデルの events で作る)と出来事の禁止状態
        foreach (var e in tr.Events.Where(e => e.Ev == "log" && e.Terminal is not null))
        {
            if (!model.Terminals.TryGetValue(e.Terminal!, out var tm)) continue;
            foreach (var f in tm.Forbidden.Where(f => f.Log is not null))
                if (Evaluator.LogForbidden(f, e.Level, e.Message ?? ""))
                    findings.Add(F("forbidden", e.Terminal, e.Rt, $"{e.Terminal}: forbidden log '{Evaluator.Name(f)}': [{e.Level}] {Trim(e.Message)}"));
        }
        var occurrences = Occurrences(tr.Events, model);
        foreach (var o in occurrences)
            foreach (var f in model.Terminals[o.Term].Forbidden.Where(f => f.Event == o.Name))
                findings.Add(F("forbidden", o.Term, o.At, $"{o.Term}: forbidden event '{Evaluator.Name(f)}'{FieldsText(o.Fields)}", new JsonObject { ["event"] = o.Name, ["fields"] = FieldsJson(o.Fields) }));

        // 3) 端末間の制約
        var triggerCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        var open = new List<OpenDeadline>();
        var lag = Duration.Parse(model.Settings?.EventLag, DefaultEventLag);
        foreach (var c in model.Constraints)
        {
            var within = Duration.Parse(c.Then.Within, TimeSpan.Zero);
            matched.TryGetValue(c.Then.Terminal, out var thenSeq);
            thenSeq ??= new();
            foreach (var (t, received, whenSide, trigger) in Triggers(c, matched, occurrences, transient, endRt))
            {
                // 1.36A(Q-3): 後片付けで起きたきっかけは数えない。ログの出来事は行の時刻(ミリ秒まで)でさかのぼるので、受け取った時点で比べる
                // (後片付けで閉じた端末の切断の行が、後片付けの開始より 1ms 未満だけ前の時刻になった、試用 E の記録)
                if (teardownAt is not null && received >= teardownAt) continue;
                var deadline = t + within;
                // [仮案-14] then の端末がそのシナリオで動いていない(起動していない・閉じている)なら、この制約は当てはめない。1.36A: 起動中も同じ
                var thenAtTrigger = LastAtOrBefore(thenSeq, t);
                if (thenSeq.Count == 0 || thenAtTrigger is null || Evaluator.IsInactive(thenAtTrigger.Value.S) || Starting(c.Then.Terminal, t)) continue;
                triggerCounts[c.Name] = triggerCounts.GetValueOrDefault(c.Name) + 1;
                var value = c.Data is null ? null : whenSide.Get(c.Data.Value);
                bool ok = c.Then.Event is not null
                    // [仮案-35] 出来事の相手は、きっかけの前後 within の間に起きればよい(届く順序は決まらない)
                    ? occurrences.Any(o => o.Term == c.Then.Terminal && o.Name == c.Then.Event && o.At >= t - within && o.At <= deadline && Data(c.Data, value, Side.Of(o)))
                    : Satisfied(thenSeq, t, deadline, s => (c.Then.Reaches is null || s.State == c.Then.Reaches) && ThenExpect(c.Then, s.S) && Data(c.Data, value, Side.Of(s.S)));
                if (ok) continue;
                // 相手が出来事なら、期限の直前に起きた出来事が届くまで eventLag かかる(出来事の時刻はさかのぼって付く、[仮案-36])
                var until = deadline + (c.Then.Event is not null ? lag : TimeSpan.Zero);
                if (now is not null && until > now)
                {
                    open.Add(new OpenDeadline(c.Name, c.Then.Terminal, deadline, until)); // 途中の判定: 期限がまだ来ていない(保留)
                    continue;
                }
                string what = c.Then.Event is not null ? $"report event {c.Then.Event}" : $"reach {ThenWhat(c.Then, c.Data)}";
                var detail = new JsonObject { ["constraint"] = c.Name, ["trigger"] = trigger, ["value"] = value?.DeepClone(), ["deadline"] = deadline };
                if (until > endRt && stoppedAt is not null)
                    continue; // 1.35A(U-2(A)): 不合格で止めたので待たなかった。止めたシナリオの「後ろは試していない」に含め、要確認にしない
                if (until > endRt)
                    // 1.11A(G-5、[仮案-48]): 期限の前に記録が終わった(待ちの上限、中断、観測の停止)。守られなかったとは決められないので要確認
                    findings.Add(F("constraint-open", c.Then.Terminal, t,
                        $"constraint '{c.Name}' not settled: the scenario ended {(until - endRt).TotalSeconds:0.0}s before it could be judged whether {c.Then.Terminal} would {what} within {c.Then.Within} after {trigger}", detail));
                else
                    findings.Add(F("constraint", c.Then.Terminal, t,
                        $"constraint '{c.Name}' violated: {c.Then.Terminal} did not {what} within {c.Then.Within} after {trigger}", detail));
            }
        }

        // 4) 一致の規則(1.6A): 両方の端末が動いている間に、食い違ったまま settle を超えたら違反
        foreach (var ag in model.Agreements)
        {
            var (ta, ka) = SplitRef(ag.A);
            var (tb, kb) = SplitRef(ag.B);
            if (!matched.TryGetValue(ta, out var sa) || !matched.TryGetValue(tb, out var sb)) continue;
            var agSettle = Duration.Parse(ag.Settle, TimeSpan.FromSeconds(2));
            // 1.36A: 起動中の終わり・後片付けの開始の時点でも見直す(記号が来なくても局面が変わる)
            var phaseTimes = new[] { ta, tb }.SelectMany(x => startingWins.GetValueOrDefault(x) ?? []).Select(w => w.To);
            var times = sa.Select(x => x.Rt).Concat(sb.Select(x => x.Rt)).Concat(phaseTimes).Where(x => x < activeEnd).Append(activeEnd).Distinct().Order().ToList();
            DateTimeOffset? since = null;
            string? va = null, vb = null;
            foreach (var t in times.Append(endRt).Distinct())
            {
                var xa = LastAtOrBefore(sa, t);
                var xb = LastAtOrBefore(sb, t);
                bool active = t < activeEnd && xa is not null && xb is not null && !Evaluator.IsInactive(xa.Value.S) && !Evaluator.IsInactive(xb.Value.S)
                    && !Starting(ta, t) && !Starting(tb, t)
                    && !Blocked(xa.Value.S) && !Blocked(xb.Value.S) // 1.37A(X-9): ふさがりの間の値は最後の値のまま(古い値で食い違いを数えない)
                    && !HandledDialog(ta, t, xa.Value.S) && !HandledDialog(tb, t, xb.Value.S); // 1.45A(D-1): 扱いのあるダイアログの間
                bool differ = active && !Agree(xa!.Value.S.Get(ka), xb!.Value.S.Get(kb), ag.IgnoreOrder);
                if (differ && since is null) { since = t; va = ExpectValue.Text(xa!.Value.S.Get(ka)); vb = ExpectValue.Text(xb!.Value.S.Get(kb)); }
                else if (!differ && since is not null)
                {
                    if (t - since.Value >= agSettle)
                    {
                        string until = t >= activeEnd
                            ? (now is not null && endRt >= now.Value && activeEnd >= endRt ? " (still differing)" : activeEnd < endRt ? " (until teardown)" : " (until the scenario ended)")
                            : "";
                        findings.Add(F("agreement", tb, since.Value,
                            $"agreement '{ag.Name}' violated: {ag.A} and {ag.B} differed for {(t - since.Value).TotalSeconds:0.0}s{until} ({ag.A}=[{va}], {ag.B}=[{vb}])",
                            new JsonObject { ["agreement"] = ag.Name, ["a"] = va, ["b"] = vb, ["seconds"] = Math.Round((t - since.Value).TotalSeconds, 3) }));
                    }
                    since = null;
                }
            }
        }

        // 5) 起きてはいけない組み合わせ(1.65A、[仮案-98])
        foreach (var nv in model.Never)
        {
            var nterms = NeverRules.Terminals(nv);
            // process.state を条件に書いた端末は、止まっていることも見る
            var procTerms = (nv.When?.Keys ?? Enumerable.Empty<string>()).Where(k => NeverRules.KeyOf(k) == "process.state").Select(NeverRules.TermOf).ToHashSet(StringComparer.Ordinal);
            var evTerm = nv.Event is null ? null : NeverRules.TermOf(nv.Event);
            var watched = nterms.Where(x => nv.States?.ContainsKey(x) == true || nv.When?.Keys.Any(k => NeverRules.TermOf(k) == x) == true).ToList();
            bool HoldsAt(DateTimeOffset t)
            {
                if (t >= activeEnd) return false;
                int idx = bounds.LastOrDefault(b => b.From <= t).Index;
                if (!NeverRules.Enabled(nv, def, idx > 0 ? stepDefs.GetValueOrDefault(idx) : null)) return false;
                foreach (var x in watched)
                {
                    if (!matched.TryGetValue(x, out var seq) || LastAtOrBefore(seq, t) is not { } at) return false;
                    if (procTerms.Contains(x) ? Faulted(x, t) : Evaluator.IsInactive(at.S) || Starting(x, t) || Blocked(at.S)) return false;
                    if (nv.States?.TryGetValue(x, out var want) == true && at.State != want) return false;
                    if (nv.When?.Any(p => NeverRules.TermOf(p.Key) == x && !p.Value.Matches(at.S.Get(NeverRules.KeyOf(p.Key)))) == true) return false;
                }
                return true;
            }
            string Values(DateTimeOffset t) => string.Join(", ", (nv.States ?? new()).Select(p => $"{p.Key} in {p.Value}")
                .Concat((nv.When ?? new()).Select(p => $"{p.Key}={Evaluator.Show(matched.TryGetValue(NeverRules.TermOf(p.Key), out var sq) ? LastAtOrBefore(sq, t)?.S.Get(NeverRules.KeyOf(p.Key)) : null)}")));
            void Hit(DateTimeOffset at, string what, double? seconds) => findings.Add(F("forbidden", nterms.FirstOrDefault(), at, $"never '{nv.Name}': {what}",
                seconds is { } sec ? new JsonObject { ["never"] = nv.Name, ["seconds"] = Math.Round(sec, 3) } : new JsonObject { ["never"] = nv.Name }));
            if (nv.Event is not null)
            {
                foreach (var o in occurrences.Where(o => o.Term == evTerm && o.Name == NeverRules.KeyOf(nv.Event) && (teardownAt is null || o.Rt < teardownAt)))
                    if (HoldsAt(o.At)) Hit(o.At, $"event {nv.Event}{FieldsText(o.Fields)}{(watched.Count > 0 ? " while " + Values(o.At) : "")}", null);
                continue;
            }
            var times = watched.SelectMany(x => matched.GetValueOrDefault(x)?.Select(s => s.Rt) ?? []).Concat(watched.SelectMany(x => startingWins.GetValueOrDefault(x) ?? []).Select(w => w.To))
                .Concat(watched.SelectMany(x => faults.GetValueOrDefault(x) ?? []).Select(w => w.To + TimeSpan.FromTicks(1))).Concat(bounds.Select(b => b.From))
                .Select(x => x < t0 ? t0 : x).Where(x => x < activeEnd).Distinct().Order().ToList();
            // 成り立っていた区間。transient より短い途切れ(一覧の作り直しなど)は続きとみなす
            var spans = new List<(DateTimeOffset From, DateTimeOffset To)>();
            for (int i = 0; i < times.Count; i++)
            {
                if (!HoldsAt(times[i])) continue;
                var to = i + 1 < times.Count ? times[i + 1] : activeEnd;
                if (spans.Count > 0 && times[i] - spans[^1].To < transient) spans[^1] = (spans[^1].From, to);
                else spans.Add((times[i], to));
            }
            var min = NeverRules.ForOf(nv);
            foreach (var (from, to) in spans)
                if (to - from >= min) Hit(from, $"{Values(from)} for {Sec(to - from)}s", (to - from).TotalSeconds);
        }

        // 観測(P-2): 開始の印より前に見つかったことは「開始の時点で既にあった」(要確認)。前の実行の残りや、
        // 借りたアプリの状態で、人が何もしていないのに不合格になるのを避ける。消さずに残すので、見落としにはしない
        if (tr.Events.FirstOrDefault(e => e.Ev == "observe.start") is { } mark)
            findings = findings.Select(f => f.At < mark.Rt
                ? f with { Kind = "at-start", Message = $"already present when the observation started: {f.Message}", Detail = WithKind(f) }
                : f).ToList();

        // 試験者の印(1.7A、機能案 P-7): 指摘の直前の印を detail.mark に付ける(手動試験の手順のどこで起きたか)
        var testerMarks = tr.Events.Where(e => e.Ev == "mark" && e.Message is not null).OrderBy(e => e.Rt).ToList();
        if (testerMarks.Count > 0)
            findings = findings.Select(f => testerMarks.LastOrDefault(m => m.Rt <= f.At) is { } m ? f with { Detail = WithMark(f, m.Message!) } : f).ToList();

        // 4) ステップごと: 到達、操作の失敗
        var steps = new List<StepVerdict>();
        var tolerance = new Tolerance.Splitter(def); // 1.66A
        foreach (var (idx, from, to) in bounds)
        {
            var sf = findings.Where(f => f.At >= from && (f.At < to || (idx == bounds[^1].Index && f.At <= to))).ToList();
            string label = "setup";
            if (idx > 0)
            {
                var start = starts[idx];
                var step = RecordJson.FromNode<StepDef>(start.Data?["def"]) ?? new StepDef();
                label = Label(step);
                // 1.45A(D-1): ダイアログへの答え(data.handler)の失敗は dialog の指摘にする(上)
                foreach (var a in tr.Events.Where(e => e.Step == idx && e.Ev is "action" or "launch" or "command" or "fault" && e.Ok == false && e.Data?["handler"] is null))
                    sf.Add(F("action-failed", a.Terminal, a.Rt, $"{a.Ev} failed on {a.Terminal ?? "host"}: {a.Error}"));
                // 1.61A: ステップの確認。記録の check の結果だけで決める(再判定でコマンドを動かし直さない)
                foreach (var c in tr.Events.Where(e => e.Step == idx && e.Ev == "check"))
                {
                    var name = (string?)c.Data?["name"] ?? "?";
                    var reason = (string?)c.Data?["reason"] ?? "";
                    int tries = c.Data?["tries"]?.GetValue<int>() ?? 1;
                    var span = tries > 1 ? $" after {tries} tries" : "";
                    var detail = new JsonObject { ["command"] = name, ["tries"] = tries, ["last"] = (string?)c.Data?["last"] };
                    switch ((string?)c.Data?["result"])
                    {
                        case "fail": sf.Add(F("check-failed", null, c.Rt, $"check {name} failed{span}: {reason}", detail)); break;
                        case "error": sf.Add(F("action-failed", null, c.Rt, $"check {name} could not decide{span}: {reason}", detail)); break;
                    }
                }
                if (step.Reach is not null)
                {
                    var rterm = step.Reach.Terminal ?? step.On ?? "";
                    if (!model.Terminals.TryGetValue(rterm, out var tm) || !tm.States.TryGetValue(step.Reach.State, out var sdef))
                        sf.Add(F("unknown-state", rterm, from, $"model has no state '{rterm}.{step.Reach.State}'"));
                    else if (StepOutcome(tr.Events, idx) != "stopped") // 1.35A(U-2(A)): 止めたステップは待ち切っていないので到達を判定しない
                    {
                        // 1.45A(D-1): wait の扱いのダイアログが開いていた時間だけ期限を延ばす(実行の待ちと同じ規則)
                        var within = Duration.Parse(step.Reach.Within, TimeSpan.FromSeconds(5));
                        var deadline = DialogHandles.ExtendedDeadline(from, within, WaitIntervals(rterm), endRt);
                        var extended = deadline - (from + within);
                        // 1.35A(U-2(B)): 実行があきらめた時点(記録の reach.giveup)までで判定する
                        var giveUp = tr.Events.FirstOrDefault(e => e.Ev == "reach.giveup" && e.Step == idx && e.Terminal == rterm && e.Rt < deadline);
                        if (giveUp is not null) deadline = giveUp.Rt;
                        matched.TryGetValue(rterm, out var seq);
                        // 1.36A(X-1、Q-1、[仮案-62]): 故障の注入(このステップか、前の到達の後のステップ)の後は、注入より後に状態が変わってから満たしたものだけ
                        DateTimeOffset? faultAt = null, changedAt = null;
                        if (!step.Reach.AllowUnchanged)
                        {
                            int prevReach = marks.Where(m => m.Key < idx && RecordJson.FromNode<StepDef>(m.Value.Data?["def"])?.Reach is not null).Select(m => m.Key).DefaultIfEmpty(0).Max();
                            faultAt = tr.Events.Where(e => e.Ev == "fault" && e.Ok == true && e.Step is int fs && fs > prevReach && fs <= idx).Select(e => (DateTimeOffset?)e.Rt).Max();
                            if (faultAt is not null) changedAt = FirstChangeAfter(seq ?? new(), faultAt.Value);
                        }
                        bool reached = faultAt is null
                            ? Satisfied(seq ?? new(), from, deadline, s => Evaluator.Matches(sdef, s.S, step.Reach.Expect))
                            : changedAt is not null && changedAt <= deadline && Satisfied(seq ?? new(), from, deadline, s => s.Rt >= changedAt && Evaluator.Matches(sdef, s.S, step.Reach.Expect));
                        if (!reached && !(now is not null && deadline > now))
                        {
                            var last = LastAtOrBefore(seq ?? new(), deadline);
                            var (why, detail) = Unreached(seq ?? new(), from, deadline, sdef, step.Reach.Expect, t0, last?.S.ToJson(), faultAt is null ? null : changedAt ?? deadline);
                            var (act, actDetail) = LastActionClause(tr.Events, idx, from, deadline, rterm, seq ?? new(), t0);
                            if (actDetail is not null) (detail ??= new JsonObject())["lastAction"] = actDetail;
                            var inv = System.Globalization.CultureInfo.InvariantCulture;
                            var head = giveUp is null
                                ? $"{rterm} did not reach {step.Reach.State} within {step.Reach.Within}{(extended > TimeSpan.Zero ? $" (+{Sec(extended)}s while a wait dialog was open)" : "")} (was {last?.State ?? "undefined"})"
                                : $"{rterm} gave up on {step.Reach.State} after {(string?)giveUp.Data?["after"]} without change (waited {(deadline - from).TotalSeconds.ToString("0.0", inv)}s from +{(from - t0).TotalSeconds.ToString("0.0", inv)}s, was {last?.State ?? "undefined"})";
                            if (giveUp is not null) (detail ??= new JsonObject())["gaveUp"] = new JsonObject { ["after"] = (string?)giveUp.Data?["after"], ["offset"] = Math.Round((giveUp.Rt - t0).TotalSeconds, 3) };
                            string fault = "";
                            if (faultAt is not null)
                            {
                                var fo = (faultAt.Value - t0).TotalSeconds.ToString("0.0", inv);
                                fault = changedAt is null || changedAt > deadline
                                    ? $"; {rterm} did not change after the fault at +{fo}s (a state from before the fault does not count; write allowUnchanged: true if it should stay)"
                                    : $"; only states after the fault at +{fo}s count";
                                (detail ??= new JsonObject())["afterFault"] = Math.Round((faultAt.Value - t0).TotalSeconds, 3);
                            }
                            sf.Add(F("unreached", rterm, from, head + fault + act + why, detail));
                        }
                    }
                }
            }
            else
            {
                foreach (var a in tr.Events.Where(e => e.Step is null && e.Ev is "launch" or "command" && e.Ok == false))
                    sf.Add(F("action-failed", a.Terminal, a.Rt, $"{a.Ev} failed on {a.Terminal ?? "host"}: {a.Error}"));
            }
            foreach (var lost in tr.Events.Where(e => e.Ev == "agent.lost" && e.Rt >= from && e.Rt <= to))
                sf.Add(F("agent-lost", lost.Terminal, lost.Rt, $"lost connection to agent: {lost.Error}"));

            sf = sf.OrderBy(f => f.At).ThenBy(f => f.Kind, StringComparer.Ordinal).ToList();
            // 1.66A([仮案-99]): シナリオに書いた「起きてよい異常」を外す。外したものは別に残す
            (sf, var tolerated) = tolerance.Split(sf, idx > 0 ? stepDefs.GetValueOrDefault(idx) : null);
            steps.Add(new StepVerdict { Index = idx, Label = label, Verdict = StepResult(sf), Findings = sf, Tolerated = tolerated.Count > 0 ? tolerated : null, Start = from, End = to });
        }

        // 実行されなかったステップ
        for (int i = 1; i <= def.Steps.Count; i++)
            if (!starts.ContainsKey(i))
                steps.Add(new StepVerdict { Index = i, Label = Label(def.Steps[i - 1]), Verdict = null, Findings = new() });
        steps = steps.OrderBy(s => s.Index).ToList();

        var executed = steps.Where(s => s.Verdict is not null).Select(s => s.Verdict!.Value).ToList();
        Verdict verdict = executed.Contains(Verdict.Fail) ? Verdict.Fail
            : aborted || executed.Contains(Verdict.Aborted) ? Verdict.Aborted
            : executed.Contains(Verdict.NeedsReview) ? Verdict.NeedsReview
            : Verdict.Pass;

        return new ScenarioVerdict
        {
            Id = id,
            Title = def.Title,
            Verdict = verdict,
            Completed = !aborted,
            Steps = steps,
            Start = t0,
            End = tr.End?.Rt,
            ConstraintTriggers = triggerCounts,
            StoppedBy = tr.Events.FirstOrDefault(e => e.Ev == "scenario.stop")?.Message,
            StoppedKind = tr.Events.FirstOrDefault(e => e.Ev == "scenario.stop")?.Data?["kind"]?.GetValue<string>(),
            Open = now is null ? null : open,
        };
    }

    /// <summary>起動中の区間 [From, To)(1.36A)。ByGrace は、画面を認識しないまま上限で終わったもの。</summary>
    /// <summary>ふさがり(1.37A、X-9、05 §5.1.1): エージェントが、操作の UIA の呼び出しが戻らない間と、その間に開いた窓が開いている間に付ける値。</summary>
    internal static bool Blocked(TermState s) => s.Get("ui.blocked") is JsonValue v && v.TryGetValue<bool>(out var b) && b;

    internal readonly record struct PhaseWindow(DateTimeOffset From, DateTimeOffset To, bool ByGrace);

    /// <summary>
    /// 起動中の区間(1.36A、X-1、[仮案-60]): 画面を持つ端末で、動いていない(<see cref="Evaluator.IsInactive"/>)状態から動いている状態に変わり、
    /// まだ画面を認識していない時点から、画面かダイアログを認識するまで(上限 grace)。また止まったら(閉じた・落ちた)そこで終わる。
    /// ダイアログで終えるのは、主ウィンドウの規則(screens の main)に当たらない窓(起動し直した後の確認窓など)を隠さないため。記録の記号だけから決まる(rejudge で同じ)。
    /// </summary>
    internal static List<PhaseWindow> StartingWindows(List<(DateTimeOffset Rt, TermState S, bool Carried)> snaps, bool screenBased, TimeSpan grace, DateTimeOffset endRt)
    {
        var list = new List<PhaseWindow>();
        if (!screenBased) return list;
        bool wasInactive = true;
        DateTimeOffset? open = null;
        foreach (var (rt, s, _) in snaps)
        {
            bool inactive = Evaluator.IsInactive(s);
            if (open is { } o)
            {
                if (rt - o >= grace) { list.Add(new(o, o + grace, true)); open = null; }
                else if (s.Screen is not null || s.Dialog is not null || inactive) { list.Add(new(o, rt, false)); open = null; }
            }
            if (open is null && !inactive && wasInactive && s.Screen is null && s.Dialog is null) open = rt;
            wasInactive = inactive;
        }
        if (open is { } last) list.Add(new(last, last + grace < endRt ? last + grace : endRt, last + grace < endRt));
        return list;
    }

    /// <summary>t より後に、端末の状態が初めて変わった時点(1.36A、Q-1)。変わらなければ null。</summary>
    private static DateTimeOffset? FirstChangeAfter(List<(DateTimeOffset Rt, TermState S, string? State)> seq, DateTimeOffset t)
    {
        for (int i = 0; i < seq.Count; i++)
        {
            if (seq[i].Rt <= t) continue;
            if (i == 0 || !SameState(seq[i - 1].S, seq[i].S)) return seq[i].Rt;
        }
        return null;
    }

    /// <summary>故障の注入の区間(端末 → [注入, 次に起動した時点 + 1 秒])。起動し直さなければシナリオの終わりまで。</summary>
    private static Dictionary<string, List<(DateTimeOffset From, DateTimeOffset To)>> FaultWindows(List<RunEvent> events, DateTimeOffset endRt)
    {
        var map = new Dictionary<string, List<(DateTimeOffset, DateTimeOffset)>>(StringComparer.Ordinal);
        foreach (var f in events.Where(e => e.Ev == "fault" && e.Terminal is not null))
        {
            var relaunch = events.FirstOrDefault(e => e.Ev == "launch" && e.Terminal == f.Terminal && e.Rt >= f.Rt);
            // 起動の応答より前に読んだ「落ちた」状態が、応答の後に届くことがあるので 1 秒の余裕を見る
            var to = relaunch is null ? endRt : relaunch.Rt.AddSeconds(1);
            if (!map.TryGetValue(f.Terminal!, out var list)) map[f.Terminal!] = list = new();
            list.Add((f.Rt, to));
        }
        return map;
    }

    private static Verdict StepResult(List<Finding> f)
    {
        if (f.Any(x => x.Kind is "action-failed" or "agent-lost")) return Verdict.Aborted;
        if (f.Any(x => x.Kind is "unreached" or "forbidden" or "constraint" or "agreement" or "unknown-state" or "dialog" or "check-failed")) return Verdict.Fail;
        if (f.Any(x => x.Kind is "undefined" or "at-start" or "constraint-open")) return Verdict.NeedsReview;
        return Verdict.Pass;
    }

    /// <summary>[from, deadline] の間に条件を満たした時点があるか(from の直前の状態も含む)。</summary>
    private static bool Satisfied(List<(DateTimeOffset Rt, TermState S, string? State)> seq, DateTimeOffset from, DateTimeOffset deadline,
        Func<(DateTimeOffset Rt, TermState S, string? State), bool> ok)
    {
        var before = LastAtOrBefore(seq, from);
        if (before is not null && ok(before.Value)) return true;
        return seq.Any(x => x.Rt > from && x.Rt <= deadline && ok(x));
    }

    /// <summary>
    /// 到達の時間切れの理由(1.29A、T-1、[仮案-57]): 待っている間(from の直前の状態から期限まで)で一番近かった時点と、外れた条件。
    /// 一番近い時点 = 画面が合う → 外れた条件が少ない → 遅い、の順。画面が一度も合わなければ、見えた画面の一覧。
    /// 返す文は指摘の文の後ろに付ける("; " で始まる)。detail は期限の時点の状態に closest / screensSeen を足したもの。
    /// </summary>
    private static (string Why, JsonObject? Detail) Unreached(List<(DateTimeOffset Rt, TermState S, string? State)> seq, DateTimeOffset from, DateTimeOffset deadline,
        StateDef def, IReadOnlyDictionary<string, ExpectValue>? extra, DateTimeOffset t0, JsonObject? last, DateTimeOffset? notBefore = null)
    {
        var window = new List<(DateTimeOffset Rt, TermState S, string? State)>();
        if (LastAtOrBefore(seq, from) is { } before) window.Add(before);
        window.AddRange(seq.Where(x => x.Rt > from && x.Rt <= deadline));
        // 1.36A: 故障の後の到達では、故障より後に変わってからの状態だけを「一番近かった時点」の候補にする(前の状態は数えないので)
        if (notBefore is { } nb) window = window.Where(x => x.Rt >= nb).ToList();
        var detail = last ?? new JsonObject();
        var seen = window.Select(x => x.S.Screen).Where(x => x is not null).Distinct(StringComparer.Ordinal).ToList();
        detail["screensSeen"] = new JsonArray(seen.Select(x => (JsonNode?)JsonValue.Create(x)).ToArray());
        if (window.Count == 0) return ("", detail);

        var ranked = window
            .Select(x => (x.Rt, x.S, x.State, M: Evaluator.Mismatches(def, x.S, extra)))
            .OrderBy(x => x.M.Any(m => m.Kind == "screen") ? 1 : 0)
            .ThenBy(x => x.M.Count)
            .ThenByDescending(x => x.Rt)
            .First();
        if (ranked.M.Any(m => m.Kind == "screen"))
            return ($"; screen {def.Screen} never appeared (seen: {(seen.Count == 0 ? "none" : string.Join(", ", seen))})", detail);

        double offset = Math.Round((ranked.Rt - t0).TotalSeconds, 3);
        detail["closest"] = new JsonObject
        {
            ["offset"] = offset,
            ["state"] = ranked.State,
            ["at"] = ranked.S.ToJson(),
            ["mismatches"] = new JsonArray(ranked.M.Select(m => (JsonNode?)m.ToJson()).ToArray()),
        };
        const int shown = 3;
        var text = string.Join("; ", ranked.M.Take(shown).Select(m => m.Past()));
        if (ranked.M.Count > shown) text += $" (+{ranked.M.Count - shown} more)";
        var where = ranked.S.Screen is null ? "" : $" on screen {ranked.S.Screen}";
        var at = offset.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture);
        return ($"; closest at +{at}s{where}: {text}", detail);
    }

    /// <summary>
    /// 到達の時間切れの「直前の操作」(1.33A、U-3、D-3-1 / D-3-2): そのステップで成功した最後の操作。無ければ同じシナリオの前のステップの最後の操作。
    /// 操作の後、期限までに到達を待つ端末の状態(モデルが読んでいる値)が変わらなければ「no change seen」を添える。
    /// 返す文は "; " で始まり、指摘の文の "(was …)" の直後に置く(FindingSignature は "; " より前だけを比べるので、手順を縮めても同じ不具合とみなされる)。
    /// </summary>
    private static (string Text, JsonObject? Detail) LastActionClause(List<RunEvent> events, int idx, DateTimeOffset from, DateTimeOffset deadline,
        string rterm, List<(DateTimeOffset Rt, TermState S, string? State)> seq, DateTimeOffset t0)
    {
        var acts = events.Where(e => e.Ev == "action" && e.Ok == true && e.Step is not null && e.Rt <= deadline).ToList();
        var act = acts.LastOrDefault(e => e.Step == idx) ?? acts.LastOrDefault(e => e.Step < idx);
        if (act is null) return ("", null);

        var at = LastAtOrBefore(seq, act.Rt);
        bool changed = seq.Any(x => x.Rt > act.Rt && x.Rt <= deadline && (at is null || !SameState(at.Value.S, x.S)));
        var what = ActionText(act.Op, (string?)act.Data?["key"], (string?)act.Data?["text"]);
        if (act.Terminal is not null && act.Terminal != rterm) what = $"{act.Terminal}: {what}";
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        var text = act.Step == idx
            ? $"; after {what} (step {act.Step})"
            : $"; last action {what} (step {act.Step}, {(from - act.Rt).TotalSeconds.ToString("0.0", inv)}s before)";
        if (!changed) text += $", no change seen on {rterm}";
        var detail = new JsonObject
        {
            ["step"] = act.Step,
            ["terminal"] = act.Terminal,
            ["op"] = act.Op,
            ["key"] = (string?)act.Data?["key"],
            ["text"] = (string?)act.Data?["text"],
            ["offset"] = Math.Round((act.Rt - t0).TotalSeconds, 3),
            ["changedAfter"] = changed,
        };
        return (text, detail);
    }

    /// <summary>記録した操作の書き方(Label と同じ形)。値は記録のまま(${secret:…} は置き換えない)で 60 字で切る。</summary>
    private static string ActionText(string? op, string? key, string? text)
    {
        static string Cut(string? v) => v is null ? "" : v.Length <= 60 ? v : v[..60] + "…";
        return op switch
        {
            "probe" => $"probe \"{Cut(text)}\"",
            "click" => $"click {key}",
            "type" => $"type {key}=\"{Cut(text)}\"",
            "select" => $"select {key}={Cut(text)}",
            "addSelect" => $"addSelect {key}={Cut(text)}",
            "goto" => $"goto {Cut(text)}",
            "reload" => "reload",
            "back" => "back",
            _ => $"{op} {key}".TrimEnd(),
        };
    }

    /// <summary>記録の step.end の outcome(1.35A: stopped / gave-up も入る)。無ければ null。</summary>
    private static string? StepOutcome(List<RunEvent> events, int idx) =>
        (string?)events.LastOrDefault(e => e.Ev == "step.end" && e.Step == idx)?.Data?["outcome"];

    private static (DateTimeOffset Rt, TermState S, string? State)? LastAtOrBefore(List<(DateTimeOffset Rt, TermState S, string? State)> seq, DateTimeOffset t)
    {
        (DateTimeOffset, TermState, string?)? last = null;
        foreach (var x in seq) { if (x.Rt <= t) last = x; else break; }
        return last;
    }

    /// <summary>then.expect(1.9A): then の端末の値が、状態(画面)に依らずに条件を満たすか。</summary>
    private static bool ThenExpect(ConstraintThen then, TermState s) =>
        then.Expect is null || then.Expect.All(p => p.Value.Matches(s.Get(p.Key)));

    private static string ThenWhat(ConstraintThen then, ConstraintData? data)
    {
        var parts = new List<string>();
        if (then.Reaches is not null) parts.Add(then.Reaches);
        if (then.Expect is not null) parts.Add(string.Join(", ", then.Expect.Select(p => $"{p.Key} {p.Value}")));
        if (data is not null) parts.Add("the data condition");
        return string.Join(" with ", parts);
    }

    private static bool Data(ConstraintData? d, JsonNode? value, Side side)
    {
        if (d is null) return true;
        string? v = ExpectValue.Text(value);
        if (d.In is not null) return v is not null && ExpectValue.Items(side.Get(d.In)).Contains(v);
        if (d.NotIn is not null) return v is null || !ExpectValue.Items(side.Get(d.NotIn)).Contains(v);
        if (d.EqualTo is not null) return v == ExpectValue.Text(side.Get(d.EqualTo));
        if (d.Contains is not null) return v is not null && (ExpectValue.Text(side.Get(d.Contains)) ?? "").Contains(v, StringComparison.Ordinal);
        return true;
    }

    /// <summary>出来事1件(ログの行かプローブの申告を、モデルの events で名前を付けたもの。1.5A)。</summary>
    /// <remarks>
    /// At: 出来事が起きた時刻の見込み(1.6A、[仮案-36])。出来事は起きてからホストに届くまで遅れる(ログは 0.1 秒ごとに読む)。
    /// その間に相手の画面が先に変わり、さらに次へ進むことがある(続けて2回呼び出すと、1回目の表示はログが届く前に2回目に変わった)。
    /// そこで端末の時刻(ホストがずれを直した data.at、無ければ data.t)を使い、[届いた時刻 − eventLag, 届いた時刻] に収める。
    /// 一律に eventLag だけさかのぼると、登録の直後の取消で「登録の前の表示」に当たってしまう(1.6A の評価で発見)。
    /// </remarks>
    private sealed record Occurrence(DateTimeOffset Rt, DateTimeOffset At, string Term, string Name, Dictionary<string, string?> Fields);

    /// <summary>制約の片側: 端末の状態か、出来事の値。参照は「端末.要素.属性」か「event.値の名前」。</summary>
    /// <remarks>Item: adds / removes のきっかけで、そのキー(要素.属性)を増えた・減った項目に置き換える(1.6A)。</remarks>
    private readonly record struct Side(TermState? S, IReadOnlyDictionary<string, string?>? Fields, string? ItemKey = null, string? Item = null)
    {
        public static Side Of(TermState s) => new(s, null);
        public static Side Of(Occurrence o) => new(null, o.Fields);

        public JsonNode? Get(string reference)
        {
            if (reference.StartsWith("event.", StringComparison.Ordinal))
                return Fields is not null && Fields.TryGetValue(reference[6..], out var v) && v is not null ? JsonValue.Create(v) : null;
            if (ItemKey is not null && After(reference) == ItemKey) return Item is null ? null : JsonValue.Create(Item);
            return S?.Get(After(reference));
        }
    }

    private static (string Term, string Key) SplitRef(string reference)
    {
        int i = reference.IndexOf('.');
        return i < 0 ? (reference, "") : (reference[..i], reference[(i + 1)..]);
    }

    /// <summary>一致の規則の比較。空(null、空文字、空リスト)どうしは一致とみなす(画面の空の一覧と、データ源の「無し」)。</summary>
    private static bool Agree(JsonNode? a, JsonNode? b, bool ignoreOrder)
    {
        if (string.IsNullOrEmpty(ExpectValue.Text(a)) && string.IsNullOrEmpty(ExpectValue.Text(b))) return true;
        if (!ignoreOrder || (a is not JsonArray && b is not JsonArray)) return ExpectValue.Text(a) == ExpectValue.Text(b);
        var la = ExpectValue.Items(a).Order(StringComparer.Ordinal);
        var lb = ExpectValue.Items(b).Order(StringComparer.Ordinal);
        return la.SequenceEqual(lb);
    }

    /// <summary>a にあって b に無い項目(同じ項目が複数あれば数の差も)。</summary>
    private static List<string> Minus(List<string> a, List<string> b)
    {
        var rest = b.GroupBy(x => x).ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
        var result = new List<string>();
        foreach (var x in a)
        {
            if (rest.TryGetValue(x, out int n) && n > 0) rest[x] = n - 1;
            else result.Add(x);
        }
        return result;
    }

    /// <summary>1.55A(V-1): 記録の中の出来事(モデルの events に当たったログの行・プローブの出来事)を "端末.出来事" ごとに数える。網羅のシナリオ別の数。</summary>
    public static Dictionary<string, int> EventCounts(IEnumerable<RunEvent> events, ModelDef model) =>
        Occurrences(events, model).GroupBy(o => $"{o.Term}.{o.Name}", StringComparer.Ordinal)
            .OrderBy(g => g.Key, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);

    private static List<Occurrence> Occurrences(IEnumerable<RunEvent> events, ModelDef model)
    {
        var lag = Duration.Parse(model.Settings?.EventLag, DefaultEventLag);
        var list = new List<Occurrence>();
        foreach (var e in events)
        {
            if (e.Terminal is null || !model.Terminals.TryGetValue(e.Terminal, out var tm) || tm.Events.Count == 0) continue;
            var at = e.Rt;
            // 実行中は記録を書いたままの値(DateTimeOffset)、ファイルから読んだ記録では文字列
            if ((e.Data?["at"] ?? e.Data?["t"]) is JsonValue tv &&
                (tv.TryGetValue<DateTimeOffset>(out var src) || (tv.TryGetValue<string>(out var ts) && DateTimeOffset.TryParse(ts, out src))))
                at = src > e.Rt ? e.Rt : src < e.Rt - lag ? e.Rt - lag : src;
            if (e.Ev == "log")
            {
                foreach (var (name, def) in tm.Events)
                {
                    if (def.Log is null) continue;
                    if (def.Log.Level is not null && LogLevels.Rank(e.Level) < LogLevels.Rank(def.Log.Level)) continue;
                    var fields = new Dictionary<string, string?>(StringComparer.Ordinal);
                    if (def.Log.Pattern is not null)
                    {
                        var m = Regex.Match(e.Message ?? "", def.Log.Pattern, RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
                        if (!m.Success) continue;
                        foreach (Group g in m.Groups)
                            if (g.Success && !int.TryParse(g.Name, out _)) fields[g.Name] = g.Value;
                    }
                    list.Add(new Occurrence(e.Rt, at, e.Terminal, name, fields));
                }
            }
            else if (e.Ev == "probe.event" && e.Message is { } probeName)
            {
                foreach (var (name, _) in tm.Events.Where(p => p.Value.Probe == probeName))
                {
                    var fields = new Dictionary<string, string?>(StringComparer.Ordinal);
                    if (e.Data?["data"] is JsonObject d)
                        foreach (var (k, v) in d) fields[k] = ExpectValue.Text(v);
                    list.Add(new Occurrence(e.Rt, at, e.Terminal, name, fields));
                }
            }
        }
        return list;
    }

    /// <summary>制約のきっかけの時点: 状態に入った / 値が変わった / 出来事が起きた。Received はホストが受け取った時点(出来事は時刻をさかのぼって付けるので T より遅い、1.36A)。</summary>
    private static IEnumerable<(DateTimeOffset T, DateTimeOffset Received, Side Side, string Trigger)> Triggers(ConstraintDef c,
        Dictionary<string, List<(DateTimeOffset Rt, TermState S, string? State)>> matched, List<Occurrence> occurrences, TimeSpan transient, DateTimeOffset endRt)
    {
        if (c.When.Event is not null)
        {
            foreach (var o in occurrences.Where(o => o.Term == c.When.Terminal && o.Name == c.When.Event))
                yield return (o.At, o.Rt, Side.Of(o), $"event {o.Term}.{o.Name}{FieldsText(o.Fields)}");
            yield break;
        }
        if (!matched.TryGetValue(c.When.Terminal, out var seq)) yield break;
        if ((c.When.Adds ?? c.When.Removes) is { } listKey)
        {
            // 1.6A: 増えた(減った)項目ごと。transient 以上続いた値どうしで比べる(一覧の作り直しで一瞬空になるのを数えない、[仮案-38])。
            // 起動の後に最初に落ち着いた値は基準にするだけ(起動・終了による出入りは数えない)
            bool adds = c.When.Adds is not null;
            List<string>? stable = null;
            for (int i = 0; i < seq.Count; i++)
            {
                if (Evaluator.IsInactive(seq[i].S)) { stable = null; continue; }
                var until = i + 1 < seq.Count ? seq[i + 1].Rt : endRt;
                if (until - seq[i].Rt < transient) continue;
                var now = ExpectValue.Items(seq[i].S.Get(listKey));
                if (stable is not null)
                    foreach (var item in adds ? Minus(now, stable) : Minus(stable, now))
                        yield return (seq[i].Rt, seq[i].Rt, new Side(seq[i].S, null, listKey, item), $"{c.When.Terminal}.{listKey} {(adds ? "added" : "removed")} \"{item}\"");
                stable = now;
            }
            yield break;
        }
        if (c.When.Enters is not null)
        {
            for (int i = 0; i < seq.Count; i++)
            {
                // 同じ状態に入り直したことは数えない([仮案-22])
                if (seq[i].State != c.When.Enters || (i > 0 && seq[i - 1].State == c.When.Enters)) continue;
                yield return (seq[i].Rt, seq[i].Rt, Side.Of(seq[i].S), $"{c.When.Terminal} entered {c.When.Enters}");
            }
            yield break;
        }
        if (c.When.Changes is not { } key) yield break;
        // changes: 動いている間の変化だけ(起動・終了による値の出入りは数えない)。空の値は数えず、基準にもしない。
        // 落ち着いた値(transient 以上続いた、空でない値)どうしで比べ、きっかけの時点はその値が出た時点。
        // 1.8A: 起動の後に最初に落ち着いた値までは基準にするだけ([仮案-45])。
        // 1.8C: それより後も、transient より短い値は数えない。Uptime Kuma のサンプルで、サーバーを起動し直したときの
        // ページの読み直しの 0.2 秒の空の値(一覧が消えて戻る)を変化と数えて誤検出した(案 G-4)
        bool haveStable = false;
        string? stableText = null;
        for (int i = 0; i < seq.Count;)
        {
            if (Evaluator.IsInactive(seq[i].S)) { haveStable = false; i++; continue; }
            var now = ExpectValue.Text(seq[i].S.Get(key));
            int j = i + 1; // 同じ値が続く間(ほかの要素の値が変わって記録が分かれても、同じ値なら続いているとみなす)
            while (j < seq.Count && !Evaluator.IsInactive(seq[j].S) && ExpectValue.Text(seq[j].S.Get(key)) == now) j++;
            // 一瞬の値 = transient より短い間に、動いたまま別の値に置き換わった値。置き換わらずに終わった(閉じた・記録の終わり)値は数える
            bool replaced = j < seq.Count && !Evaluator.IsInactive(seq[j].S);
            bool lasted = !replaced || seq[j].Rt - seq[i].Rt >= transient;
            if (lasted && !string.IsNullOrEmpty(now)) // 空の値は「出ていない」: 基準にもしない(読み込み中の空のあとの最初の値は変化ではない)
            {
                if (haveStable && now != stableText)
                    yield return (seq[i].Rt, seq[i].Rt, Side.Of(seq[i].S), $"{c.When.Terminal}.{key} changed to \"{now}\"");
                stableText = now;
                haveStable = true;
            }
            i = j;
        }
    }

    private static string FieldsText(Dictionary<string, string?> fields) =>
        fields.Count == 0 ? "" : " (" + string.Join(", ", fields.Select(p => $"{p.Key}={p.Value}")) + ")";

    private static JsonObject FieldsJson(Dictionary<string, string?> fields)
    {
        var o = new JsonObject();
        foreach (var (k, v) in fields) o[k] = v;
        return o;
    }

    /// <summary>"端末.要素.属性" から "要素.属性" を取り出す。</summary>
    private static string After(string reference)
    {
        int i = reference.IndexOf('.');
        return i < 0 ? reference : reference[(i + 1)..];
    }

    /// <summary>
    /// 指摘の同一性(途中の判定で、同じ指摘を二度出さないため): 種類・端末・時点・制約や規則の名前(無ければ文)。
    /// 続いている食い違いの秒数のように、時間とともに伸びる文は含めない。
    /// </summary>
    public static string FindingKey(Finding f) =>
        // 1.68B: 未定義の状態の文も秒数が伸びる(1 秒ごとに新しい指摘として出ていた)
        f.Kind == "undefined" ? $"undefined|{f.Terminal}|{f.At.UtcTicks}" :
        $"{f.Kind}|{f.Terminal}|{f.At.UtcTicks}|{f.Detail?["constraint"] ?? f.Detail?["agreement"] ?? f.Detail?["never"] ?? (JsonNode?)f.Message}";

    /// <summary>
    /// 指摘の中身の同一性(1.8A、再現の手順を縮めるとき「同じ不具合がまだ出るか」を比べる): 種類・端末・制約や規則の名前(無ければ数を伏せた文)。
    /// 時点は含めない。
    /// </summary>
    public static string FindingSignature(Finding f) =>
        $"{f.Kind}|{f.Terminal}|{(string?)f.Detail?["constraint"] ?? (string?)f.Detail?["agreement"] ?? (string?)f.Detail?["never"] ?? Numbers().Replace(SignatureText(f), "#")}";

    /// <summary>到達の時間切れ(1.29A)は、一番近い時点の理由("; " より後)を比べない。値が不具合と関係なく揺れるため。</summary>
    private static string SignatureText(Finding f) =>
        f.Kind == "unreached" && f.Message.IndexOf("; ", StringComparison.Ordinal) is var i and >= 0 ? f.Message[..i] : f.Message;

    [GeneratedRegex(@"\d+(\.\d+)?")]
    private static partial Regex Numbers();

    private static JsonObject WithMark(Finding f, string mark)
    {
        var d = f.Detail?.DeepClone().AsObject() ?? new JsonObject();
        d["mark"] = mark;
        return d;
    }

    private static JsonObject WithKind(Finding f)
    {
        var d = f.Detail?.DeepClone().AsObject() ?? new JsonObject();
        d["kind"] = f.Kind;
        return d;
    }

    private static bool SameState(TermState a, TermState b) => a.ToJson().ToJsonString() == b.ToJson().ToJsonString();

    public static string Label(StepDef s)
    {
        if (s.Note is not null) return s.Note;
        var parts = new List<string>();
        if (s.Parallel is not null) parts.Add((s.Sync ? "parallel sync [" : "parallel [") + string.Join(" | ", s.Parallel.Select(Label)) + "]");
        if (s.Do?.Restart is not null) parts.Add($"restart {s.Do.Restart}");
        if (s.Do?.Kill is not null) parts.Add($"kill {s.Do.Kill}");
        if (s.Do?.Goto is not null) parts.Add($"{s.On}: goto {s.Do.Goto}");
        if (s.Do?.Reload == true) parts.Add($"{s.On}: reload");
        if (s.Do?.Back == true) parts.Add($"{s.On}: back");
        if (s.Do?.Probe is not null) parts.Add($"{s.On}: probe \"{s.Do.Probe}\"");
        if (s.Do?.Click is not null) parts.Add($"{s.On}: click {s.Do.Click}");
        if (s.Do?.Type is not null) parts.Add($"{s.On}: type " + string.Join(", ", s.Do.Type.Select(p => $"{p.Key}=\"{p.Value}\"")));
        if (s.Do?.Select is not null) parts.Add($"{s.On}: select " + string.Join(", ", s.Do.Select.Select(p => $"{p.Key}={p.Value}")));
        if (s.Do?.AddSelect is not null) parts.Add($"{s.On}: addSelect " + string.Join(", ", s.Do.AddSelect.Select(p => $"{p.Key}={p.Value}")));
        if (s.Do?.Expand is not null) parts.Add($"{s.On}: expand {s.Do.Expand}");
        if (s.Do?.Collapse is not null) parts.Add($"{s.On}: collapse {s.Do.Collapse}");
        if (s.Wait is not null) parts.Add($"wait {s.Wait}");
        if (s.Reach is not null) parts.Add($"reach {s.Reach.Terminal ?? s.On}.{s.Reach.State} within {s.Reach.Within}");
        if (s.Capture is not null) parts.Add("capture " + string.Join(", ", s.Capture.Keys));
        if (s.Quiet is not null) parts.Add($"quiet {s.Quiet}");
        if (s.Hold is not null) parts.Add($"hold {s.Hold}");
        if (s.OnlyIn is not null) parts.Add($"only in {s.On}.{s.OnlyIn}");
        if (s.Check is not null) parts.Add($"check {s.Check.Command ?? (s.Check.Http is { } hc ? HttpCheckRule.NameOf(hc) : "")}");
        return string.Join(" → ", parts);
    }

    private static string Trim(string? s) => s is null ? "" : s.Length <= 200 ? s : s[..200] + "…";
}
