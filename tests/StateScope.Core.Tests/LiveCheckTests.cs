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
