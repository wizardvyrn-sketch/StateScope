using System.Text.Json.Nodes;
using StateScope.Core.Definitions;
using StateScope.Core.Judging;
using StateScope.Core.Protocol;
using StateScope.Host;

namespace StateScope.Core.Tests;

/// <summary>statescope check の分析(1.4A、P-5)を、サンプルの定義と架空の inspect の結果で確かめる。</summary>
public class LiveCheckTests
{
    private static DefinitionSet Sample() => DefinitionSet.Load(CliTests.SampleDefs());

    private static InspectResult Display(JsonNode? count, JsonNode? status, int listMatches = 1, string title = "呼出表示") => new()
    {
        Process = "running",
        Title = title,
        Values = new Dictionary<string, JsonNode?>
        {
            ["lstWaiting.count"] = count,
            ["lstWaiting.items"] = new JsonArray(),
            ["lblStatus.text"] = status,
        },
        Matches = new Dictionary<string, ElementMatch>
        {
            ["lstWaiting"] = new() { Count = listMatches },
            ["lblStatus"] = new() { Count = status is null ? 0 : 1 },
        },
    };

    [Fact]
    public void Request_lists_the_model_keys_and_their_elements()
    {
        var req = LiveCheck.Request(Sample(), "display");
        Assert.Contains("lstWaiting.count", req.Keys);
        Assert.Contains("lblStatus.text", req.Keys);
        Assert.DoesNotContain(req.Keys, k => k.StartsWith("process."));
        Assert.True(req.Elements.ContainsKey("lstWaiting"));
    }

    [Fact]
    public void Matching_screen_and_state_is_ok()
    {
        var r = LiveCheck.Analyze(Sample(), "display", Display(0, "接続中"));
        Assert.Equal("Board", r.Screen);
        Assert.Equal("Empty", r.MatchedState);
        Assert.Equal(0, r.Problems);
        Assert.Contains("result: ok", LiveCheck.Format(r));
    }

    [Fact]
    public void Element_not_found_is_reported_with_the_failed_conditions()
    {
        var r = LiveCheck.Analyze(Sample(), "display", Display(0, null));
        var e = r.Elements.Single(x => x.Name == "lblStatus");
        Assert.Equal("missing", e.Problem);
        Assert.Null(r.MatchedState);
        Assert.Equal(2, r.Problems); // 見つからない要素 + どの状態にも当たらない
        var empty = r.States.Single(s => s.Name == "Empty");
        Assert.Contains(empty.Failures, f => f.StartsWith("lblStatus.text is null"));
    }

    [Fact]
    public void Several_matches_and_invalid_selectors_are_problems()
    {
        var res = Display(1, "接続中", listMatches: 3);
        res.Matches["lblStatus"] = new ElementMatch { Error = "SyntaxError: bad selector" };
        var r = LiveCheck.Analyze(Sample(), "display", res);
        Assert.Equal("multiple", r.Elements.Single(x => x.Name == "lstWaiting").Problem);
        Assert.Equal("invalid", r.Elements.Single(x => x.Name == "lblStatus").Problem);
    }

    [Fact]
    public void All_elements_are_neither_missing_when_empty_nor_multiple()
    {
        var d = Sample();
        d.Screens["display"].Elements["lstWaiting"] = new ElementDef { Id = "lstWaiting", All = true }; // count / items だけを読む
        var empty = LiveCheck.Analyze(d, "display", Display(0, "接続中", listMatches: 0)).Elements.Single(x => x.Name == "lstWaiting");
        Assert.Null(empty.Problem);
        var r = LiveCheck.Analyze(d, "display", Display(3, "接続中", listMatches: 3));
        Assert.Null(r.Elements.Single(x => x.Name == "lstWaiting").Problem);
        var text = LiveCheck.Format(r);
        Assert.Contains("id lstWaiting (all)", text);
        Assert.DoesNotContain("the first one is used", text);
    }

    [Fact]
    public void Values_reported_by_the_probe_are_not_missing()
    {
        // 1.32A(T-6): プローブが申告する要素は、エージェントが画面で探さない(Matches に無い)。問題に数えない
        var res = Display(0, "接続中");
        res.Matches.Remove("lblStatus");
        res = res with { ProbeElements = ["lblStatus"] };
        var r = LiveCheck.Analyze(Sample(), "display", res);
        var e = r.Elements.Single(x => x.Name == "lblStatus");
        Assert.True(e.ByProbe);
        Assert.Null(e.Problem);
        Assert.Equal("probe value", e.How);
        Assert.Equal("Empty", r.MatchedState);
        Assert.Equal(0, r.Problems);
        var text = LiveCheck.Format(r);
        Assert.Contains("reported by the probe", text);
        Assert.Contains("result: ok", text);
    }

    [Fact]
    public void Missing_element_with_a_probe_connected_says_the_probe_has_not_reported_it()
    {
        // プローブは lstWaiting だけを申告し、lblStatus はまだ送っていない(画面にも無い)
        var res = Display(0, null) with { ProbeElements = ["lstWaiting"] };
        res.Matches.Remove("lstWaiting");
        var r = LiveCheck.Analyze(Sample(), "display", res);
        Assert.True(r.ProbeConnected);
        Assert.Equal("missing", r.Elements.Single(x => x.Name == "lblStatus").Problem);
        Assert.Contains("not reported by the probe yet", LiveCheck.Format(r));
        // プローブが無ければ注は付けない
        Assert.DoesNotContain("not reported by the probe", LiveCheck.Format(LiveCheck.Analyze(Sample(), "display", Display(0, null))));
    }

    [Fact]
    public void No_probe_and_a_missing_element_without_a_selector_suggests_the_probe_is_off()
    {
        // 1.34A(U-1): 表示端末の lblStatus は探し方を書いていない(既定の AutomationId)。プローブも無く、画面でも見つからない
        var r = LiveCheck.Analyze(Sample(), "display", Display(0, null));
        Assert.False(r.ProbeConnected);
        Assert.True(r.ProbeLikelyMissing);
        // 見つかれば(値があれば)案内しない。プローブがつながっていても案内しない
        Assert.False(LiveCheck.Analyze(Sample(), "display", Display(0, "接続中")).ProbeLikelyMissing);
        var withProbe = Display(0, null) with { ProbeElements = ["lstWaiting"] };
        withProbe.Matches.Remove("lstWaiting");
        Assert.False(LiveCheck.Analyze(Sample(), "display", withProbe).ProbeLikelyMissing);
        Assert.Equal("no probe connected for 'display'; an app started by hand needs STATESCOPE_PROBE=1", ProbeHint.Message("display"));
    }

    [Fact]
    public void Probe_hint_rule_for_an_attached_terminal()
    {
        TerminalConfig C(string adapter, List<string> watch, List<string>? events = null, Dictionary<string, ElementDef>? els = null) => new()
        {
            Name = "game", Adapter = adapter, Watch = watch, ProbeEvents = events ?? [],
            Screens = new ScreensDef { Elements = els ?? new() },
        };
        var none = new Dictionary<string, JsonNode?>();
        Assert.True(ProbeHint.Expected(C("uia", ["session.phase"]), none));                                    // 探し方なし・値なし
        Assert.False(ProbeHint.Expected(C("uia", ["session.phase"]), new Dictionary<string, JsonNode?> { ["session.phase"] = "PLAY" })); // 値がある
        Assert.False(ProbeHint.Expected(C("uia", ["btn.enabled"], els: new() { ["btn"] = new ElementDef() }), none)); // 探し方を書いた要素
        Assert.False(ProbeHint.Expected(C("uia", ["process.state"]), none));                                    // エージェントが読む値
        Assert.True(ProbeHint.Expected(C("log", [], ["song.ended"]), none));                                    // 出来事はプローブからだけ
        Assert.False(ProbeHint.Expected(C("web", ["session.phase"], ["x"]), none));                             // web はプローブの形が違う
    }

    [Fact]
    public void Unrecognized_screen_explains_each_rule()
    {
        var r = LiveCheck.Analyze(Sample(), "display", Display(0, "接続中", title: "別の窓"));
        Assert.Null(r.Screen);
        var rule = Assert.Single(r.Rules);
        Assert.Contains(rule.Failures, f => f.Contains("does not match"));
        Assert.Contains("Board", LiveCheck.Format(r));
    }

    [Fact]
    public void Not_running_has_no_problems_to_report()
    {
        var r = LiveCheck.Analyze(Sample(), "display", new InspectResult { Process = "notStarted" });
        Assert.Equal(0, r.Problems);
        Assert.Contains("not running", LiveCheck.Format(r));
    }

    [Theory]
    [InlineData("model/display.yaml", true)]
    [InlineData("scenarios/register.yml", true)]
    [InlineData("runs/20261205/defs/system.yaml", false)]
    [InlineData("secrets/agent.token", false)]
    [InlineData("README.md", false)]
    public void Watch_reacts_only_to_definition_files(string rel, bool expected)
    {
        var root = Path.GetFullPath("defs-root");
        Assert.Equal(expected, Watch.IsDefinitionFile(root, Path.Combine(root, rel)));
    }

    [Fact]
    public void Attached_command_alternative_is_validated()
    {
        var d = Sample();
        d.System.Commands["reset-db"].Attached = new AttachedCommandDef { Terminal = "nope", Http = "POST http://localhost:5080/api/reset" };
        Assert.Contains(d.Validate(), e => e.Contains("attached.terminal 'nope'"));
    }
}
