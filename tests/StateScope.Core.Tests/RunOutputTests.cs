using System.Text.Json.Nodes;
using System.Xml.Linq;
using StateScope.Core.Definitions;
using StateScope.Core.Judging;
using StateScope.Core.Records;
using StateScope.Core.Symbols;
using StateScope.Host;

namespace StateScope.Core.Tests;

/// <summary>1.46A: JUnit の XML(F-3)、まとめて再判定(G-3)と再判定の差(RejudgeDiff)、時系列の図の扱いのあるダイアログ(R3-2)。</summary>
public class RunOutputTests : IDisposable
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 12, 22, 0, 0, TimeSpan.FromHours(9));
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "statescope-output-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    private static Finding F(string kind, string message, string? term = "t") => new() { Kind = kind, Terminal = term, At = T0, Message = message };

    private static ScenarioVerdict S(string id, Verdict v, double seconds, params Finding[] findings) => new()
    {
        Id = id, Verdict = v, Completed = v != Verdict.Aborted, Start = T0, End = T0.AddSeconds(seconds),
        Steps = [new StepVerdict { Index = 1, Label = "step 1", Verdict = v, Findings = findings.ToList() }],
    };

    private static RunJudgement J(params ScenarioVerdict[] s) => new()
    {
        RunId = "20261212-220000", ModelHash = "abc", JudgedBy = "1.46A", Verdict = Verdict.Fail, Scenarios = s.ToList(),
    };

    // ---- JUnit ----

    [Fact]
    public void JUnit_maps_verdicts_to_testcases()
    {
        var j = J(
            S("register", Verdict.Pass, 6.8),
            S("cancel", Verdict.Fail, 7.0, F("constraint", "display did not reach Listing within 2s"), F("forbidden", "reception: forbidden state 'error dialog'")),
            S("server-restart", Verdict.Aborted, 12.5, F("unreached", "reception did not reach Home within 3s")),
            S("call", Verdict.NeedsReview, 5.0, F("undefined", "display: undefined state for 0.6s (screen=Main, dialog=-)")));
        var xml = XDocument.Parse(JUnit.Build(j, "Sample <受付>", @"runs\r1\report.html"));

        var suites = xml.Root!;
        Assert.Equal("testsuites", suites.Name.LocalName);
        Assert.Equal("4", (string?)suites.Attribute("tests"));
        Assert.Equal("1", (string?)suites.Attribute("failures"));
        Assert.Equal("1", (string?)suites.Attribute("errors"));
        Assert.Equal("1", (string?)suites.Attribute("skipped"));
        var suite = suites.Element("testsuite")!;
        Assert.Equal("Sample <受付>", (string?)suite.Attribute("name"));
        var cases = suite.Elements("testcase").ToDictionary(c => (string)c.Attribute("name")!);
        Assert.Equal("6.800", (string?)cases["register"].Attribute("time"));
        Assert.Null(cases["register"].Element("failure"));
        var failure = cases["cancel"].Element("failure")!;
        Assert.Equal("constraint", (string?)failure.Attribute("type"));
        Assert.Equal("display did not reach Listing within 2s", (string?)failure.Attribute("message"));
        Assert.Contains("[forbidden] reception: forbidden state 'error dialog'", failure.Value);
        Assert.NotNull(cases["server-restart"].Element("error"));
        Assert.StartsWith("needs review: display: undefined state", (string?)cases["call"].Element("skipped")!.Attribute("message"));
        Assert.Contains(@"report: runs\r1\report.html", cases["call"].Element("system-out")!.Value);
        Assert.Contains("verdict: needsreview", cases["call"].Element("system-out")!.Value);
    }

    [Fact]
    public void JUnit_uses_the_stop_reason_and_drops_control_characters()
    {
        var stopped = S("double", Verdict.Fail, 3, F("forbidden", "value \u0001 with control")) with { StoppedBy = "reception: dialog 'Notice' appeared 3 times (max 2)", StoppedKind = "dialog" };
        var xml = XDocument.Parse(JUnit.Build(J(stopped), "", null));
        var failure = xml.Root!.Element("testsuite")!.Element("testcase")!.Element("failure")!;
        Assert.Equal("reception: dialog 'Notice' appeared 3 times (max 2)", (string?)failure.Attribute("message"));
        Assert.Equal("dialog", (string?)failure.Attribute("type")); // 最初の指摘(forbidden)でなく、止めた理由の種類
        Assert.Contains("value  with control", failure.Value);
        Assert.Equal("statescope", (string?)xml.Root!.Element("testsuite")!.Attribute("name"));
    }

    // ---- 再判定の差 ----

    [Fact]
    public void RejudgeDiff_lists_verdict_changes_and_findings_by_signature()
    {
        var before = J(S("a", Verdict.NeedsReview, 1, F("undefined", "t: undefined state for 2.0s (screen=Home, dialog=-)")), S("b", Verdict.Pass, 1));
        var after = J(S("a", Verdict.Pass, 1), S("b", Verdict.Pass, 1));
        Assert.Equal(["a: needsreview → pass", "  - [undefined] t: undefined state for 2.0s (screen=Home, dialog=-)"], RejudgeDiff.Lines(before, after));

        // 時刻・秒数だけ違う指摘は同じもの(署名で突き合わせる)
        var again = J(S("a", Verdict.NeedsReview, 1, F("undefined", "t: undefined state for 2.4s (screen=Home, dialog=-)")), S("b", Verdict.Pass, 1));
        Assert.Empty(RejudgeDiff.Lines(before, again));

        // 同じ結果のまま指摘が増えた
        var more = J(S("a", Verdict.NeedsReview, 1, F("undefined", "t: undefined state for 2.0s (screen=Home, dialog=-)"), F("undefined", "t: undefined state for 1.0s (screen=Edit, dialog=-)")), S("b", Verdict.Pass, 1));
        Assert.Equal(["a: needsreview → needsreview", "  + [undefined] t: undefined state for 1.0s (screen=Edit, dialog=-)"], RejudgeDiff.Lines(before, more));
    }

    // ---- まとめて再判定(CLI) ----

    private const string Model = """
        schema: 1
        terminals:
          t:
            states:
              Home: { screen: Home, expect: { a.enabled: true } }
        """;

    private static RunEvent Sym(DateTimeOffset t, long seq, bool enabled) => new()
    {
        Ev = "symbol", Rt = t, Scenario = "s1", Terminal = "t",
        Symbol = new StateSymbol { Kind = SymbolKind.Full, Time = t, Terminal = "t", Seq = seq, Screen = "Home",
            Values = new Dictionary<string, JsonNode?> { ["a.enabled"] = enabled, ["process.state"] = "running" } },
    };

    private void WriteRun(string runsDir, string id, bool undefinedInside, string defs)
    {
        var dir = Path.Combine(runsDir, id);
        Directory.CreateDirectory(dir);
        var events = new List<RunEvent>
        {
            new() { Ev = "run.start", Rt = T0, Data = new JsonObject { ["runId"] = id, ["system"] = "fake", ["defsRoot"] = defs } },
            new() { Ev = "scenario.start", Rt = T0, Scenario = "s1", Data = new JsonObject { ["def"] = RecordJson.ToObject(new ScenarioDef { Schema = 1, Scenario = "s1" }) } },
            Sym(T0.AddSeconds(1), 1, true),
            Sym(T0.AddSeconds(2), 2, !undefinedInside),
            Sym(T0.AddSeconds(4), 3, true),
            new() { Ev = "scenario.end", Rt = T0.AddSeconds(5), Scenario = "s1", Data = new JsonObject { ["aborted"] = false } },
        };
        File.WriteAllLines(Path.Combine(dir, "events.jsonl"), events.Select(RecordJson.Serialize));
        Artifacts.WriteJudgement(dir, Judge.Run(events, Yaml.Parse<ModelDef>(Model, "m"), "h"));
    }

    [Fact]
    public void Rejudge_of_a_runs_folder_lists_only_changed_runs_and_writes_nothing()
    {
        var defs = Path.Combine(_dir, "defs");
        Directory.CreateDirectory(Path.Combine(defs, "model"));
        File.WriteAllText(Path.Combine(defs, "system.yaml"), "schema: 1\nname: fake\n");
        File.WriteAllText(Path.Combine(defs, "model", "t.yaml"), Model);
        var runs = Path.Combine(_dir, "runs");
        WriteRun(runs, "20261212-010000", undefinedInside: true, defs);
        WriteRun(runs, "20261212-020000", undefinedInside: false, defs);
        Directory.CreateDirectory(Path.Combine(runs, "not-a-run"));
        File.WriteAllText(Path.Combine(runs, "eval-20261212.md"), "x");
        // モデルを広げる: a.enabled=false も状態にする → 1 つ目の実行だけ要確認 → 合格
        File.WriteAllText(Path.Combine(defs, "model", "t.yaml"), Model + "\n      Busy: { screen: Home, expect: { a.enabled: false } }\n");
        var stdout = new StringWriter();
        var stderr = new StringWriter();

        int code = Cli.Run(["rejudge", runs], stdout, stderr);

        Assert.Equal(Cli.ExitOk, code);
        string text = stdout.ToString();
        Assert.Contains("* 20261212-010000: needsreview → pass", text);
        Assert.Contains("- [undefined] t: undefined state for 2.0s", text);
        Assert.DoesNotContain("20261212-020000:", text);
        Assert.Contains("rejudged 2 run(s) with model ", text);
        Assert.Contains(": 1 changed, 1 unchanged, 0 skipped", text);
        Assert.Equal(Verdict.NeedsReview, Artifacts.ReadJudgement(Path.Combine(runs, "20261212-010000"))!.Verdict); // 書き換えない
        Assert.Empty(Directory.GetFiles(Path.Combine(runs, "20261212-010000"), "verdicts.rejudged-*"));

        Assert.Equal(Cli.ExitOk, Cli.Run(["rejudge", runs, "--write"], new StringWriter(), stderr));
        Assert.Equal(Verdict.Pass, Artifacts.ReadJudgement(Path.Combine(runs, "20261212-010000"))!.Verdict);

        Assert.Equal(Cli.ExitUsage, Cli.Run(["rejudge", Path.Combine(runs, "not-a-run")], new StringWriter(), new StringWriter()));
    }

    [Fact]
    public void Report_writes_a_JUnit_file()
    {
        var defs = Path.Combine(_dir, "defs");
        Directory.CreateDirectory(Path.Combine(defs, "model"));
        File.WriteAllText(Path.Combine(defs, "model", "t.yaml"), Model);
        var runs = Path.Combine(_dir, "runs");
        WriteRun(runs, "r1", undefinedInside: true, defs);
        var junit = Path.Combine(_dir, "out", "junit.xml");

        Assert.Equal(Cli.ExitOk, Cli.Run(["report", Path.Combine(runs, "r1"), "--junit", junit], new StringWriter(), new StringWriter()));

        var xml = XDocument.Load(junit);
        Assert.Equal("1", (string?)xml.Root!.Attribute("skipped"));
        Assert.Equal("fake", (string?)xml.Root.Element("testsuite")!.Attribute("name"));
    }

    // ---- 時系列の図(R3-2) ----

    [Fact]
    public void Timeline_keeps_the_state_while_a_handled_dialog_is_open()
    {
        var model = Yaml.Parse<ModelDef>(Model + "\n    dialogs: { Notice: allow }\n", "m");
        var events = new List<RunEvent>
        {
            new() { Ev = "run.start", Rt = T0, Data = new JsonObject { ["runId"] = "r1" } },
            new() { Ev = "scenario.start", Rt = T0, Scenario = "s1", Data = new JsonObject { ["def"] = RecordJson.ToObject(new ScenarioDef { Schema = 1, Scenario = "s1" }) } },
            Sym(T0.AddSeconds(1), 1, true),
            new() { Ev = "symbol", Rt = T0.AddSeconds(2), Scenario = "s1", Terminal = "t", Symbol = new StateSymbol { Kind = SymbolKind.Diff, Time = T0.AddSeconds(2), Terminal = "t", Seq = 2, Screen = "Home", Dialog = "Notice", Values = new Dictionary<string, JsonNode?>() } },
            new() { Ev = "symbol", Rt = T0.AddSeconds(3), Scenario = "s1", Terminal = "t", Symbol = new StateSymbol { Kind = SymbolKind.Diff, Time = T0.AddSeconds(3), Terminal = "t", Seq = 3, Screen = "Home", Values = new Dictionary<string, JsonNode?>() } },
            new() { Ev = "scenario.end", Rt = T0.AddSeconds(5), Scenario = "s1", Data = new JsonObject { ["aborted"] = false } },
        };
        var j = Judge.Run(events, model, "h");
        var tl = Assert.Single(Timeline.Build(events, model, j));
        var seg = Assert.Single(tl.Segments, s => s.Terminal == "t");
        Assert.Equal("Home", seg.Label);
        Assert.True(seg.Known);
    }
}
