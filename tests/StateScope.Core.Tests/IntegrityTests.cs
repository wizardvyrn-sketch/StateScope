using System.Text.Json.Nodes;
using StateScope.Core.Definitions;
using StateScope.Core.Judging;
using StateScope.Core.Records;
using StateScope.Core.Symbols;

namespace StateScope.Core.Tests;

/// <summary>1.6A: データ源の値の取り出し、一致の規則、項目が増えた・減ったきっかけ(架空の記録)。</summary>
public class IntegrityTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 5, 21, 0, 0, TimeSpan.FromHours(9));

    private const string ModelYaml = """
        schema: 1
        terminals:
          display:
            states:
              Board: { screen: Board }
          server:
            events:
              registered: { log: { pattern: '^registered (?<num>A\d+)$' } }
        agreements:
          - name: display list equals the database
            a: display.lstWaiting.items
            b: db.waiting.items
            settle: 2s
        constraints:
          - name: a number on the display was registered
            when: { terminal: display, adds: lstWaiting.items }
            then: { terminal: server, event: registered, within: 2s }
            data: { value: display.lstWaiting.items, equalTo: event.num }
        """;

    private sealed class Rec
    {
        public readonly List<RunEvent> Events = new();
        private readonly Dictionary<string, long> _seq = new();

        public Rec()
        {
            var def = new ScenarioDef { Schema = 1, Scenario = "s1" };
            Events.Add(new RunEvent { Ev = "run.start", Rt = T0, Data = new JsonObject { ["runId"] = "r1" } });
            Events.Add(new RunEvent { Ev = "scenario.start", Rt = T0, Scenario = "s1", Data = new JsonObject { ["def"] = RecordJson.ToObject(def) } });
        }

        public Rec Sym(double sec, string term, string? screen, string process = "running", params (string K, JsonNode? V)[] values)
        {
            _seq[term] = _seq.GetValueOrDefault(term) + 1;
            var dict = values.ToDictionary(v => v.K, v => v.V);
            dict["process.state"] = process;
            Events.Add(new RunEvent
            {
                Ev = "symbol", Rt = T0.AddSeconds(sec), Scenario = "s1",
                Symbol = new StateSymbol { Kind = SymbolKind.Full, Time = T0.AddSeconds(sec), Terminal = term, Seq = _seq[term], Screen = screen, Values = dict },
            });
            return this;
        }

        public Rec Display(double sec, params string[] items) => Sym(sec, "display", "Board", "running", ("lstWaiting.items", List(items)));
        public Rec Db(double sec, params string[] items) => Sym(sec, "db", null, "running", ("waiting.items", List(items)));

        public Rec Log(double sec, string message)
        {
            Events.Add(new RunEvent { Ev = "log", Rt = T0.AddSeconds(sec), Scenario = "s1", Terminal = "server", Level = "Information", Message = message });
            return this;
        }

        public RunJudgement End(double sec, string yaml = ModelYaml)
        {
            Events.Add(new RunEvent { Ev = "scenario.end", Rt = T0.AddSeconds(sec), Scenario = "s1", Data = new JsonObject { ["aborted"] = false } });
            return Judge.Run(Events, Yaml.Parse<ModelDef>(yaml, "model.yaml"), "h");
        }
    }

    private static JsonArray List(params string[] items) => new(items.Select(i => (JsonNode?)i).ToArray());

    private static Rec Base() => new Rec().Sym(0.05, "server", null).Db(0.1).Display(0.2);

    // ------------------------------------------------------------ データ源の値の取り出し

    private static readonly JsonNode Tickets = JsonNode.Parse("""
        [ { "number": "A0001", "status": "called" }, { "number": "A0002", "status": "waiting" }, { "number": "A0003", "status": "waiting" } ]
        """)!;

    [Fact]
    public void Http_values_are_extracted_by_where_select_first_and_count()
    {
        var waiting = HttpValues.Extract(Tickets, new HttpValueDef { Where = new() { ["status"] = "waiting" }, Select = "number" });
        Assert.Equal("""["A0002","A0003"]""", waiting!.ToJsonString());
        Assert.Equal("A0001", HttpValues.Extract(Tickets, new HttpValueDef { Where = new() { ["status"] = "called" }, Select = "number", First = true })!.GetValue<string>());
        Assert.Null(HttpValues.Extract(Tickets, new HttpValueDef { Where = new() { ["status"] = "done" }, Select = "number", First = true }));
        Assert.Equal(2, HttpValues.Extract(Tickets, new HttpValueDef { Where = new() { ["status"] = "waiting" }, Count = true })!.GetValue<int>());
    }

    [Fact]
    public void Http_values_follow_a_path_into_objects()
    {
        var doc = JsonNode.Parse("""{ "data": { "items": [ { "id": 1 }, { "id": 2 } ], "total": 2 } }""");
        Assert.Equal("[1,2]", HttpValues.Extract(doc, new HttpValueDef { Path = "data.items", Select = "id" })!.ToJsonString());
        Assert.Equal(2, HttpValues.Extract(doc, new HttpValueDef { Select = "data.total" })!.GetValue<int>());
        Assert.Null(HttpValues.Extract(doc, new HttpValueDef { Select = "data.nope" }));
    }

    // ------------------------------------------------------------ 一致の規則

    [Fact]
    public void Short_disagreement_while_propagating_passes()
    {
        // DB に入ってから 0.8 秒で表示に出る(伝わるまでの食い違い)
        var j = Base().Db(2.0, "A0001").Display(2.8, "A0001").Log(2.0, "registered A0001").End(6.0);
        Assert.Equal(Verdict.Pass, j.Verdict);
    }

    [Fact]
    public void Disagreement_longer_than_settle_is_a_violation_with_both_values()
    {
        // 通知の前に一覧を作ってしまうバグ: 表示に最新の番号が出ないまま
        var j = Base().Db(2.0, "A0001").Log(2.0, "registered A0001").Display(2.3).End(7.0);
        var f = Assert.Single(j.AllFindings);
        Assert.Equal("agreement", f.Kind);
        Assert.Contains("display.lstWaiting.items=[]", f.Message);
        Assert.Contains("db.waiting.items=[A0001]", f.Message);
        Assert.Contains("until the scenario ended", f.Message);
    }

    [Fact]
    public void Agreement_is_not_checked_while_a_terminal_is_not_running()
    {
        // DB が読めない間(starting)は比べない
        var j = new Rec().Sym(0.05, "server", null).Display(0.2, "A0001").Sym(0.3, "db", null, "starting").End(6.0);
        Assert.Equal(Verdict.Pass, j.Verdict);
    }

    [Fact]
    public void Agreement_can_ignore_the_order()
    {
        var yaml = ModelYaml.Replace("settle: 2s", "settle: 2s\n    ignoreOrder: true");
        var j = Base().Db(1.0, "A0001", "A0002").Display(1.1, "A0002", "A0001").Log(1.0, "registered A0001").Log(1.0, "registered A0002").End(6.0, yaml);
        Assert.Equal(Verdict.Pass, j.Verdict);
        var ordered = Base().Db(1.0, "A0001", "A0002").Display(1.1, "A0002", "A0001").Log(1.0, "registered A0001").Log(1.0, "registered A0002").End(6.0);
        Assert.Equal("agreement", Assert.Single(ordered.AllFindings).Kind);
    }

    // ------------------------------------------------------------ 項目が増えた・減ったきっかけ(原因の無い変化)

    [Fact]
    public void Added_item_without_a_cause_is_a_violation()
    {
        // 登録されていない番号が表示に出る(幽霊の番号)
        var j = Base().Db(1.0, "A0001").Log(1.0, "registered A0001").Display(1.2, "A0001")
            .Db(3.0, "A0001", "A0009").Display(3.1, "A0001", "A0009")
            .End(7.0);
        var f = Assert.Single(j.AllFindings);
        Assert.Equal("constraint", f.Kind);
        Assert.Contains("display.lstWaiting.items added \"A0009\"", f.Message);
    }

    [Fact]
    public void Each_added_item_is_a_trigger_and_launch_is_not()
    {
        const string yaml = """
            schema: 1
            terminals:
              display: { states: { Board: { screen: Board } } }
              server:
                events:
                  canceled: { log: { pattern: '^canceled (?<num>A\d+)$' } }
            constraints:
              - name: removed number was canceled
                when: { terminal: display, removes: lstWaiting.items }
                then: { terminal: server, event: canceled, within: 2s }
                data: { value: display.lstWaiting.items, equalTo: event.num }
            """;
        // 起動したときから出ている番号は「増えた」ではない。A0002 は取消で消え、A0001 は理由なく消えた
        var j = new Rec().Sym(0.05, "server", null).Display(0.5, "A0001", "A0002")
            .Log(2.0, "canceled A0002").Display(2.2, "A0001")
            .Display(4.0)
            .End(8.0, yaml);
        var f = Assert.Single(j.AllFindings);
        Assert.Contains("removed \"A0001\"", f.Message);
    }

    [Fact]
    public void A_list_that_is_empty_for_an_instant_while_redrawn_does_not_add_its_items()
    {
        // 表示端末は一覧を作り直すとき、一瞬(10〜16ms)空になる(1.6A の試験で見つけた)。前からの番号を「増えた」と数えない
        var j = Base().Db(1.0, "A0001").Log(1.0, "registered A0001").Display(1.2, "A0001")
            .Log(5.0, "registered A0002").Db(5.0, "A0001", "A0002")
            .Display(5.10).Display(5.116, "A0001", "A0002")
            .End(9.0);
        Assert.Equal(Verdict.Pass, j.Verdict);
    }

    [Fact]
    public void Agreements_are_loaded_from_the_model_files()
    {
        // 1.6A の試験で見つけた漏れ: モデルを複数のファイルから読むとき、agreements をまとめていなかった
        var d = DefinitionSet.Load(CliTests.SampleDefs());
        Assert.NotEmpty(d.Model.Agreements);
        Assert.Contains("waiting.items", d.WatchKeys("db"));
    }

    [Fact]
    public void Http_terminals_and_agreements_are_validated()
    {
        var d = DefinitionSet.Load(CliTests.SampleDefs());
        d.System.Terminals["db2"] = new TerminalDef { Agent = "local", Adapter = "http", Http = new HttpSourceDef { Url = "ftp://x", Values = new() { ["bad"] = new HttpValueDef() } } };
        d.Model.Agreements.Add(new AgreementDef { Name = "a1", A = "nope.x.y", B = "display.lstWaiting" });
        var errors = d.Validate();
        Assert.Contains(errors, e => e.Contains("http.url must be an absolute http(s) URL"));
        Assert.Contains(errors, e => e.Contains("http value 'bad' must be element.attribute"));
        Assert.Contains(errors, e => e.Contains("agreement 'a1': unknown terminal 'nope'"));
        Assert.Contains(errors, e => e.Contains("'display.lstWaiting' must be terminal.element.attribute"));
    }
}
