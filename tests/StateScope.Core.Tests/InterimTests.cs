using System.Text.Json.Nodes;
using StateScope.Core.Definitions;
using StateScope.Core.Judging;
using StateScope.Core.Records;
using StateScope.Core.Symbols;

namespace StateScope.Core.Tests;

/// <summary>1.7A: 途中の判定(確定した指摘だけを出す)と試験者の印(架空の記録)。</summary>
public class InterimTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 5, 21, 0, 0, TimeSpan.FromHours(9));

    private const string ModelYaml = """
        schema: 1
        terminals:
          reception:
            states:
              Home: { screen: Home }
              Sent: { screen: Done, expect: { lblNumber.value: { pattern: "^A[0-9]{4}$" } } }
            forbidden:
              - { dialog: ErrorDialog, name: error dialog }
          display:
            states:
              Board: { screen: Board }
          server:
            events:
              registered: { log: { pattern: '^registered (?<num>A\d+)$' } }
        constraints:
          - name: number shows on display
            when: { terminal: reception, enters: Sent }
            then: { terminal: display, within: 2s }
            data: { value: reception.lblNumber.value, in: display.lstWaiting.items }
        agreements:
          - name: display equals db
            a: display.lstWaiting.items
            b: db.waiting.items
            settle: 2s
        """;

    private static ModelDef Model() => Yaml.Parse<ModelDef>(ModelYaml, "model.yaml");

    private sealed class Rec
    {
        public readonly List<RunEvent> Events = new();
        private readonly Dictionary<string, long> _seq = new();

        public Rec(params StepDef[] steps)
        {
            var def = new ScenarioDef { Schema = 1, Scenario = "s1", Steps = steps.ToList() };
            Events.Add(new RunEvent { Ev = "run.start", Rt = T0, Data = new JsonObject { ["runId"] = "r1" } });
            Events.Add(new RunEvent { Ev = "scenario.start", Rt = T0, Scenario = "s1", Data = new JsonObject { ["def"] = RecordJson.ToObject(def) } });
        }

        public Rec Sym(double sec, string term, string? screen, string? dialog = null, params (string K, JsonNode? V)[] values)
        {
            _seq[term] = _seq.GetValueOrDefault(term) + 1;
            var dict = values.ToDictionary(v => v.K, v => v.V);
            dict["process.state"] = "running";
            Events.Add(new RunEvent
            {
                Ev = "symbol", Rt = T0.AddSeconds(sec), Scenario = "s1",
                Symbol = new StateSymbol { Kind = SymbolKind.Full, Time = T0.AddSeconds(sec), Terminal = term, Seq = _seq[term], Screen = screen, Dialog = dialog, Values = dict },
            });
            return this;
        }

        public Rec Add(string ev, double sec, int? step = null, string? message = null, JsonObject? data = null)
        {
            Events.Add(new RunEvent { Ev = ev, Rt = T0.AddSeconds(sec), Scenario = "s1", Step = step, Message = message, Data = data });
            return this;
        }

        public Rec End(double sec)
        {
            Events.Add(new RunEvent { Ev = "scenario.end", Rt = T0.AddSeconds(sec), Scenario = "s1", Data = new JsonObject { ["aborted"] = false } });
            return this;
        }
    }

    private static (string, JsonNode?) List(string key, params string[] items) => (key, new JsonArray(items.Select(i => (JsonNode?)i).ToArray()));

    private static List<Finding> InterimAt(Rec r, double sec)
    {
        var now = T0.AddSeconds(sec);
        return Judge.Interim(r.Events.Where(e => e.Rt <= now).ToList(), Model(), "h", now).AllFindings.ToList();
    }

    private static List<OpenDeadline> OpenAt(Rec r, double sec)
    {
        var now = T0.AddSeconds(sec);
        return Judge.Interim(r.Events.Where(e => e.Rt <= now).ToList(), Model(), "h", now).Scenarios.Single().Open!;
    }

    [Fact]
    public void Constraint_is_pending_until_its_deadline()
    {
        // 受付が Sent に入ったのは 1.0 秒。表示には出ない。期限 3.0 秒までは保留、過ぎたら違反
        var r = new Rec()
            .Sym(0.1, "display", "Board", null, List("lstWaiting.items"))
            .Sym(1.0, "reception", "Done", null, ("lblNumber.value", "A0001"));
        Assert.Empty(InterimAt(r, 2.5));
        Assert.Equal("constraint", Assert.Single(InterimAt(r, 3.5)).Kind);
    }

    [Fact]
    public void Pending_constraints_are_listed_as_open_until_their_deadline()
    {
        // 1.11A(G-5): 実行の側がシナリオの終わりに待つ相手。期限 3.0 秒までは Open にあり、満たされたら消える
        var r = new Rec()
            .Sym(0.1, "display", "Board", null, List("lstWaiting.items"))
            .Sym(1.0, "reception", "Done", null, ("lblNumber.value", "A0001"));
        var open = Assert.Single(OpenAt(r, 2.0));
        Assert.Equal("number shows on display", open.Constraint);
        Assert.Equal(T0.AddSeconds(3.0), open.Deadline);
        Assert.Equal(open.Deadline, open.Until); // 相手が画面なら期限そのもの
        Assert.Empty(OpenAt(r, 3.5)); // 期限が過ぎた(違反として出る)
        r.Sym(2.5, "display", "Board", null, List("lstWaiting.items", "A0001"));
        Assert.Empty(OpenAt(r, 2.6)); // 満たされた
        Assert.Null(Judge.Run(r.Events, Model(), "h").Scenarios.Single().Open); // 終わってからの判定では持たない
    }

    [Fact]
    public void An_event_on_the_then_side_stays_open_for_the_event_lag_after_the_deadline()
    {
        // 相手が出来事なら、期限の直前に起きた出来事が届くまで eventLag(既定 500ms)待つ
        const string yaml = """
            schema: 1
            terminals:
              reception:
                states:
                  Sent: { screen: Done }
              server:
                events:
                  registered: { log: { pattern: '^registered (?<num>A\d+)$' } }
            constraints:
              - name: server registers
                when: { terminal: reception, enters: Sent }
                then: { terminal: server, event: registered, within: 2s }
            """;
        var model = Yaml.Parse<ModelDef>(yaml, "model.yaml");
        var r = new Rec()
            .Sym(0.1, "server", null)
            .Sym(1.0, "reception", "Done");
        List<OpenDeadline> Open(double sec)
        {
            var now = T0.AddSeconds(sec);
            return Judge.Interim(r.Events.Where(e => e.Rt <= now).ToList(), model, "h", now).Scenarios.Single().Open!;
        }
        var open = Assert.Single(Open(3.2));
        Assert.Equal(T0.AddSeconds(3.0), open.Deadline);
        Assert.Equal(T0.AddSeconds(3.5), open.Until);
        Assert.Empty(Open(3.6));
    }

    [Fact]
    public void Reach_is_pending_until_its_deadline()
    {
        var step = new StepDef { On = "reception", Reach = new ReachDef { State = "Sent", Within = "3s" } };
        var r = new Rec(step).Sym(0.1, "reception", "Home").Add("step.start", 1.0, step: 1, data: new JsonObject { ["def"] = RecordJson.ToObject(step) });
        Assert.Empty(InterimAt(r, 3.0));
        Assert.Equal("unreached", Assert.Single(InterimAt(r, 4.5)).Kind);
    }

    [Fact]
    public void An_undefined_state_that_goes_on_is_one_finding()
    {
        // 1.68B: 文の秒数が伸びても同じ指摘(実行中の表示に 1 秒ごとに新しい行として出ていた)
        var r = new Rec().Sym(0.1, "reception", "Home").Sym(1.0, "reception", "Nowhere");
        var seen = new[] { 3.0, 5.0, 8.0 }.Select(t => Assert.Single(InterimAt(r, t), f => f.Kind == "undefined")).ToList();
        Assert.Equal(3, seen.Select(f => f.Message).Distinct().Count());
        Assert.Single(seen.Select(Judge.FindingKey).Distinct());
    }

    [Fact]
    public void Interim_findings_are_always_in_the_final_judgement()
    {
        // 禁止状態(一瞬のダイアログ)、制約の違反、続く食い違い、の混ざった記録。0.25 秒ごとに途中の判定をして、
        // 出た指摘はすべて終わってからの判定にもある(同じ種類・端末・時点・名前)
        var r = new Rec()
            .Sym(0.1, "display", "Board", null, List("lstWaiting.items"))
            .Sym(0.1, "db", null, null, List("waiting.items"))
            .Sym(1.0, "reception", "Done", null, ("lblNumber.value", "A0001"))
            .Sym(1.1, "db", null, null, List("waiting.items", "A0001"))
            .Sym(1.5, "reception", "Done", "ErrorDialog", ("lblNumber.value", "A0001"))
            .Sym(1.8, "reception", "Done", null, ("lblNumber.value", "A0001"))
            .Sym(6.0, "display", "Board", null, List("lstWaiting.items", "A0001"))
            .Sym(7.0, "reception", "Home")
            .End(9.0);
        var final = Judge.Run(r.Events, Model(), "h").AllFindings.Select(Judge.FindingKey).ToHashSet();
        Assert.Equal(4, final.Count); // 制約の違反 2 件(ダイアログで状態を出て戻った入り直し、[仮案-22])、食い違い、ダイアログ
        var seen = new HashSet<string>();
        for (double t = 0.25; t <= 9.0; t += 0.25)
            foreach (var f in InterimAt(r, t))
            {
                Assert.Contains(Judge.FindingKey(f), final);
                seen.Add(Judge.FindingKey(f));
            }
        Assert.Equal(final, seen); // どれも、終わる前に途中の判定で出ていた
    }

    [Fact]
    public void Ongoing_disagreement_is_reported_as_still_differing()
    {
        var r = new Rec()
            .Sym(0.1, "display", "Board", null, List("lstWaiting.items"))
            .Sym(0.1, "db", null, null, List("waiting.items"))
            .Sym(1.0, "db", null, null, List("waiting.items", "A0001"));
        var f = Assert.Single(InterimAt(r, 4.0));
        Assert.Equal("agreement", f.Kind);
        Assert.Contains("(still differing)", f.Message);
        Assert.Contains("(until the scenario ended)", Assert.Single(Judge.Run(r.End(4.0).Events, Model(), "h").AllFindings).Message);
    }

    [Fact]
    public void Findings_carry_the_last_mark_before_them()
    {
        var r = new Rec()
            .Add("mark", 0.5, message: "step 1: open the form")
            .Sym(1.0, "reception", "Home", "ErrorDialog")
            .Add("mark", 2.0, message: "step 2: submit")
            .Sym(3.0, "reception", "Home")
            .Sym(3.5, "reception", "Home", "ErrorDialog")
            .End(5.0);
        var marks = Judge.Run(r.Events, Model(), "h").AllFindings.Select(f => f.Detail?["mark"]?.GetValue<string>()).ToList();
        Assert.Equal(["step 1: open the form", "step 2: submit"], marks);
    }

    [Fact]
    public void Triage_groups_the_same_undefined_state_across_marks()
    {
        // 印は状態ではない: 印の違う同じ未定義の状態は1つのまとまりにし、AI に印を渡さない
        var r = new Rec()
            .Add("mark", 0.5, message: "step 1")
            .Sym(1.0, "reception", "Weird", null, ("lblNumber.value", "x"))
            .Sym(5.0, "reception", "Home")
            .Add("mark", 6.0, message: "step 2")
            .Sym(7.0, "reception", "Weird", null, ("lblNumber.value", "x"))
            .Sym(11.0, "reception", "Home")
            .End(12.0);
        var j = Judge.Run(r.Events, Model(), "h");
        Assert.Equal(2, j.AllFindings.Count(f => f.Kind == "undefined"));
        var g = Assert.Single(StateScope.Host.Triage.GroupReviewItems(j));
        Assert.Equal(2, g.Occurrences.Count);
        Assert.Null(g.State["mark"]);
    }

    [Fact]
    public void Interim_of_a_finished_record_equals_the_final_judgement()
    {
        var r = new Rec().Sym(0.1, "reception", "Home", "ErrorDialog").End(3.0);
        var a = Judge.Run(r.Events, Model(), "h");
        var b = Judge.Interim(r.Events, Model(), "h", T0.AddSeconds(100));
        Assert.Equal(a.AllFindings.Select(Judge.FindingKey), b.AllFindings.Select(Judge.FindingKey));
        Assert.Equal(a.Verdict, b.Verdict);
    }
}
