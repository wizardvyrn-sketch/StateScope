using System.Text.Json.Nodes;
using StateScope.Core.Definitions;
using StateScope.Core.Judging;
using StateScope.Core.Records;
using StateScope.Core.Symbols;

namespace StateScope.Core.Tests;

/// <summary>1.21A(E-1 / E-2): 記録(架空)から作る時系列。状態の帯、指摘のときの状態、守られなかった制約の矢印。</summary>
public class TimelineTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 6, 9, 0, 0, TimeSpan.FromHours(9));

    private const string ModelYaml = """
        schema: 1
        terminals:
          reception:
            states:
              Home:    { screen: Home }
              Sent:    { screen: Done }
          display:
            states:
              Empty:   { screen: Board, expect: { lstWaiting.count: 0 } }
              Listing: { screen: Board, expect: { lstWaiting.count: { min: 1 } } }
        constraints:
          - name: number shows on display
            when: { terminal: reception, enters: Sent }
            then: { terminal: display, reaches: Listing, within: 2s }
        """;

    private static readonly Dictionary<string, long> Seq = new();

    private static RunEvent Sym(double sec, string term, string? screen, params (string K, JsonNode? V)[] values)
    {
        Seq[term] = Seq.GetValueOrDefault(term) + 1;
        var dict = values.ToDictionary(v => v.K, v => v.V);
        dict.TryAdd("process.state", "running");
        return new RunEvent
        {
            Ev = "symbol", Rt = T0.AddSeconds(sec), Scenario = "s1",
            Symbol = new StateSymbol { Kind = SymbolKind.Full, Time = T0.AddSeconds(sec), Terminal = term, Seq = Seq[term], Screen = screen, Values = dict },
        };
    }

    private static List<RunEvent> Record()
    {
        var def = new ScenarioDef { Schema = 1, Scenario = "s1", Steps = [new StepDef { On = "reception", Do = new ActionDef { Click = "btnSubmit" } }] };
        return
        [
            new() { Ev = "run.start", Rt = T0, Data = new JsonObject { ["runId"] = "r1" } },
            Sym(-1, "display", "Board", ("lstWaiting.count", 0)),                          // シナリオの前から出ている
            new() { Ev = "scenario.start", Rt = T0, Scenario = "s1", Data = new JsonObject { ["def"] = RecordJson.ToObject(def) } },
            Sym(0.2, "reception", "Home"),
            new() { Ev = "step.start", Rt = T0.AddSeconds(1), Scenario = "s1", Step = 1, Data = new JsonObject { ["def"] = RecordJson.ToObject(def.Steps[0]) } },
            new() { Ev = "action", Rt = T0.AddSeconds(1.1), Scenario = "s1", Terminal = "reception", Op = "click", Ok = true, Data = new JsonObject { ["key"] = "btnSubmit" } },
            Sym(1.5, "reception", "Done"),
            Sym(2.0, "reception", "Oops"),                                                // モデルに無い画面
            new() { Ev = "log", Rt = T0.AddSeconds(2.5), Scenario = "s1", Terminal = "server", Level = "Info", Message = "saved" },
            new() { Ev = "step.end", Rt = T0.AddSeconds(5), Scenario = "s1", Step = 1, Data = new JsonObject { ["outcome"] = "done" } },
            new() { Ev = "scenario.end", Rt = T0.AddSeconds(6), Scenario = "s1", Data = new JsonObject { ["aborted"] = false } },
        ];
    }

    [Fact]
    public void Bands_points_and_the_violated_constraint_are_placed_on_the_time_axis()
    {
        var model = Yaml.Parse<ModelDef>(ModelYaml, "model.yaml");
        var events = Record();
        var j = Judge.Run(events, model, "h");
        var t = Assert.Single(Timeline.Build(events, model, j));

        Assert.Equal(6, t.Length, 3);
        Assert.Equal(["display", "reception", "server"], t.Terminals.Order().ToList());
        // 帯: 表示は始まりから Empty のまま、受付は Home → Sent → モデルに無い画面
        var display = Assert.Single(t.Segments, s => s.Terminal == "display");
        Assert.Equal(("Empty", 0.0, 6.0, true), (display.Label, display.From, display.To, display.Known));
        var rec = t.Segments.Where(s => s.Terminal == "reception").Select(s => (s.Label, s.Known)).ToList();
        Assert.Equal([("Home", true), ("Sent", true), ("(Oops)", false)], rec);
        Assert.Equal("Sent", t.StateAt("reception", 1.7));

        Assert.Contains(t.Points, p => p.Kind == "action" && p.Terminal == "reception" && p.Text.Contains("btnSubmit"));
        Assert.Contains(t.Points, p => p.Kind == "log" && p.Terminal == "server" && Math.Abs(p.At - 2.5) < 1e-6);
        Assert.Equal([(1, 1.0)], t.Steps);

        // 受付が Sent に入って 2 秒たっても表示が Listing にならない → 制約の矢印(きっかけ 1.5s → 期限 3.5s)と、そのときの表示の状態
        var arrow = Assert.Single(t.Arrows);
        Assert.Equal(("reception", "display", "constraint"), (arrow.FromTerminal, arrow.ToTerminal, arrow.Kind));
        Assert.Equal(1.5, arrow.From, 2);
        Assert.Equal(3.5, arrow.To, 2);
        var f = Assert.Single(t.Findings, x => x.Finding.Kind == "constraint");
        Assert.Equal("Empty", f.State);
        Assert.Equal(1, f.Step);
    }

    [Fact]
    public void Without_a_model_the_bands_show_screen_names()
    {
        var events = Record();
        var j = Judge.Run(events, Yaml.Parse<ModelDef>(ModelYaml, "model.yaml"), "h");
        var t = Assert.Single(Timeline.Build(events, null, j));
        Assert.Equal(["(Home)", "(Done)", "(Oops)"], t.Segments.Where(s => s.Terminal == "reception").Select(s => s.Label).ToList());
        Assert.Empty(t.Arrows);
    }
}
