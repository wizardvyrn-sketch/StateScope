using StateScope.Core.Definitions;
using StateScope.Core.Judging;
using StateScope.Probe;

namespace StateScope.Core.Tests;

/// <summary>1.31A(運用試行の改善案 T-2): シナリオからプローブへの命令 do.probe。</summary>
public class ProbeCommandTests
{
    [Theory]
    [InlineData("{\"cmd\":\"key return\",\"id\":12}", "key return")]
    [InlineData("{\"id\":3, \"cmd\" : \"a\\\"b\\\\c\"}", "a\"b\\c")]
    [InlineData("{\"cmd\":\"caf\\u00e9\\n\",\"id\":1}", "café\n")]
    [InlineData("{\"cmd\":12}", null)]
    [InlineData("{\"id\":1}", null)]
    [InlineData("{\"cmd\":\"unterminated", null)]
    public void The_csharp_probe_reads_the_command_text(string line, string? expected) =>
        Assert.Equal(expected, StateProbe.CommandText(line));

    [Fact]
    public void Probe_is_read_from_a_scenario_and_labelled()
    {
        var s = Yaml.Parse<ScenarioDef>("""
            schema: 1
            scenario: p
            steps:
              - { on: game, do: { probe: "key return" }, reach: { state: Playing, within: 3s } }
            """, "scenarios/p.yaml");
        Assert.Equal("key return", s.Steps[0].Do!.Probe);
        Assert.StartsWith("game: probe \"key return\"", Judge.Label(s.Steps[0]));
    }

    [Fact]
    public void Probe_is_validated()
    {
        var d = DefinitionSet.Load(CliTests.SampleDefs());
        var s = d.Scenarios.First(x => x.Setup.Launch.Contains("reception"));
        s.Steps.AddRange(
        [
            new StepDef { On = "reception", Do = new ActionDef { Probe = "new" } },                    // 正しい
            new StepDef { On = "server", Do = new ActionDef { Probe = "flush" } },                     // log の端末: 正しい
            new StepDef { On = "admin", Do = new ActionDef { Probe = "x" } },                          // web
            new StepDef { On = "reception", Do = new ActionDef { Probe = "x", Click = "btnNew" } },    // 混ぜた
            new StepDef { On = "reception", Do = new ActionDef { Probe = " " } },                      // 空
            new StepDef { On = "reception", Do = new ActionDef { Probe = "${secret:no-such-secret}" } },
        ]);
        int n = s.Steps.Count;
        var errors = d.Validate().Where(e => e.StartsWith($"scenarios/{s.Scenario}")).ToList();
        string Step(int fromEnd) => $"scenarios/{s.Scenario}: step {n - fromEnd}";
        Assert.DoesNotContain(errors, e => e.StartsWith(Step(5) + ":") || e.StartsWith(Step(4) + ":"));
        Assert.Contains($"{Step(3)}: probe commands work only on uia / atspi / log terminals ('admin' is web)", errors);
        Assert.Contains($"{Step(2)}: write probe alone in 'do' (without click, type, select, goto, reload or back)", errors);
        Assert.Contains($"{Step(1)}: probe needs a command line", errors);
        Assert.Contains(errors, e => e.Contains("secret 'no-such-secret' not found"));
    }

    // ---- 1.34A(U-1): プローブが有効になる条件(Python・Node と同じ規則) ----

    [Theory]
    [InlineData("0", "pipe-x", true, false)]   // 無効がエージェントのパイプより優先
    [InlineData("1", null, true, true)]        // 手で起動したアプリ(既定のパイプ)
    [InlineData("auto", "pipe-x", true, true)] // エージェントが起動した
    [InlineData("auto", null, true, false)]
    [InlineData(null, "pipe-x", true, true)]   // 未設定 = auto
    [InlineData(null, "", true, false)]        // ふだんの起動はつながない
    [InlineData(" yes ", null, true, false)]   // 知らない値 = auto
    [InlineData("1", "pipe-x", false, false)]  // Windows・Linux だけ(1.53A から Linux も)
    public void The_csharp_probe_is_on_by_the_same_rule_as_the_other_probes(string? probe, string? pipe, bool supported, bool on) =>
        Assert.Equal(on, StateProbe.Decide(StateProbe.Mode(probe), pipe, supported));

    [Fact]
    public void Flush_returns_false_at_once_when_the_probe_is_off_or_not_connected()
    {
        // テストのプロセスには STATESCOPE_PROBE_PIPE が無いので auto で無効(1 にしていても、エージェントがいないので未接続)
        var sw = System.Diagnostics.Stopwatch.StartNew();
        Assert.False(StateProbe.Flush(TimeSpan.FromSeconds(2)));
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(1));
        Assert.False(StateProbe.Connected);
    }
}
