using System.Text.Json.Nodes;
using System.Xml.Linq;
using StateScope.Core.Definitions;
using StateScope.Core.Judging;
using StateScope.Core.Records;
using StateScope.Host;

namespace StateScope.Core.Tests;

/// <summary>1.47A(spec 06 §6.7): 既知の不具合(F-2)、履歴と比べる(F-1)、通知(F-4)。</summary>
public class NightlyTests : IDisposable
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 12, 2, 0, 0, TimeSpan.FromHours(9));
    private static readonly DateOnly Today = new(2026, 12, 12);
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "statescope-nightly-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    private static Finding F(string kind, string message, string? term = "display") => new() { Kind = kind, Terminal = term, At = T0, Message = message };

    private static ScenarioVerdict S(string id, Verdict v, params Finding[] findings) => new()
    {
        Id = id, Verdict = v, Completed = v != Verdict.Aborted, Start = T0, End = T0.AddSeconds(5),
        Steps = [new StepVerdict { Index = 1, Label = "step 1", Verdict = v, Findings = findings.ToList() }],
    };

    private static RunJudgement J(string runId, params ScenarioVerdict[] s) => new()
    {
        RunId = runId, ModelHash = "abc", JudgedBy = "1.47A",
        Verdict = s.Any(x => x.Verdict == Verdict.Fail) ? Verdict.Fail : s.Any(x => x.Verdict != Verdict.Pass) ? Verdict.NeedsReview : Verdict.Pass,
        Scenarios = s.ToList(),
    };

    private static readonly Finding Slow = F("constraint", "display did not reach Listing within 2s after reception entered Sent");
    private static readonly Finding Hash = F("forbidden", "reception: forbidden state 'hash in name'", "reception");
    private static readonly Finding Undef = F("undefined", "display: undefined state for 0.6s (screen=Main, dialog=-)");

    // ---- 既知の不具合 ----

    [Fact]
    public void Known_issues_mark_findings_without_changing_the_verdict()
    {
        var j = J("r", S("call", Verdict.Fail, Slow), S("name-hash", Verdict.Fail, Hash, Undef), S("register", Verdict.Pass));
        var known = new KnownDef
        {
            Known =
            [
                new KnownIssueDef { Reason = "BUG-1 slow display", Scenario = "call", Kind = "constraint", Contains = "did not reach Listing" },
                new KnownIssueDef { Reason = "BUG-2 hash", Pattern = "hash in name" },
                new KnownIssueDef { Reason = "BUG-3 old", Contains = "anything", Until = "2026-12-11" },
                new KnownIssueDef { Reason = "BUG-4 fixed?", Contains = "never appears" },
            ],
        };

        var r = KnownIssues.Apply(j, known, Today);

        Assert.Equal("BUG-1 slow display", r.ReasonFor("call", Slow));
        Assert.Equal("BUG-2 hash", r.ReasonFor("name-hash", Hash));
        Assert.Null(r.ReasonFor("name-hash", Undef));
        Assert.Null(r.ReasonFor("other", Slow)); // シナリオが違えば当てはめない
        Assert.Equal(["call"], r.AllKnownScenarios); // name-hash は既知でない指摘が残る
        Assert.Equal(["BUG-3 old (until 2026-12-11)"], r.Expired);
        Assert.Equal(["BUG-4 fixed?"], r.Unused);
        Assert.False(KnownIssues.AllNotPassedAreKnown(j, r));
        Assert.True(KnownIssues.AllNotPassedAreKnown(J("r", S("call", Verdict.Fail, Slow), S("register", Verdict.Pass)), KnownIssues.Apply(J("r", S("call", Verdict.Fail, Slow)), known, Today)));
        Assert.False(KnownIssues.AllNotPassedAreKnown(J("r", S("register", Verdict.Pass)), r)); // 合格は「既知で 0」ではない
        Assert.False(KnownIssues.AllNotPassedAreKnown(J("r") with { Verdict = Verdict.Aborted }, r)); // 何も流さなかった実行は既知にならない
    }

    [Fact]
    public void Known_issue_definitions_are_validated()
    {
        var defs = CopySample();
        File.WriteAllText(Path.Combine(defs, "known.yaml"), """
            schema: 1
            known:
              - reason: ok
                scenario: call
                contains: did not reach
              - reason: ""
                kind: nonsense
                scenario: no-such
                pattern: "("
                until: 2027/01/01
            """);
        var d = DefinitionSet.Load(defs);
        d.System.Notify = new NotifyDef { Command = "missing", When = "sometimes" };
        var errors = d.Validate();
        Assert.DoesNotContain(errors, e => e.Contains("known[0]"));
        Assert.Contains(errors, e => e.Contains("known.yaml: known[1]: reason is required"));
        Assert.Contains(errors, e => e.Contains("known.yaml: known[1]: unknown scenario 'no-such'"));
        Assert.Contains(errors, e => e.Contains("known.yaml: known[1]: unknown finding kind 'nonsense'"));
        Assert.Contains(errors, e => e.Contains("known.yaml: known[1]: pattern:"));
        Assert.Contains(errors, e => e.Contains("known.yaml: known[1]: until must be yyyy-MM-dd"));
        Assert.Contains(errors, e => e.Contains("system.yaml: notify: command 'missing' is not in commands"));
        Assert.Contains(errors, e => e.Contains("system.yaml: notify: when must be always, notPassed or changed"));
        Assert.Equal(DefinitionSet.Load(CliTests.SampleDefs()).ModelHash, d.ModelHash); // known.yaml はモデルのハッシュに入らない

        File.WriteAllText(Path.Combine(defs, "known.yaml"), "schema: 1\nknown:\n  - reason: kind only\n    kind: undefined\n");
        Assert.Contains(DefinitionSet.Load(defs).Validate(), e => e.Contains("known[0]: write contains or pattern"));
    }

    // ---- 履歴 ----

    [Fact]
    public void History_classifies_findings_against_earlier_runs()
    {
        var older = J("r1", S("call", Verdict.Fail, Slow), S("name-hash", Verdict.Pass), S("register", Verdict.Fail, Hash));
        var prev = J("r2", S("call", Verdict.Pass), S("name-hash", Verdict.Fail, Hash), S("register", Verdict.Fail, Hash));
        var now = J("r3", S("call", Verdict.Fail, Slow), S("name-hash", Verdict.NeedsReview, Undef), S("register", Verdict.Fail, Hash), S("brand-new", Verdict.Fail, Hash));

        var h = History.Compare(now, [prev, older]);

        Assert.Equal(["r2", "r1"], h.Compared);
        var call = Assert.Single(h.Items, i => i.Scenario == "call");
        Assert.Equal(("again", 1, 2), (call.Class, call.Seen, call.Of));
        Assert.Contains(h.Items, i => i.Scenario == "name-hash" && i.Class == "new" && i.Kind == "undefined");
        Assert.Contains(h.Items, i => i.Scenario == "name-hash" && i.Class == "fixed" && i.Kind == "forbidden");
        Assert.Equal("continuing", Assert.Single(h.Items, i => i.Scenario == "register").Class);
        Assert.DoesNotContain(h.Items, i => i.Scenario == "brand-new"); // 初めて流したシナリオは比べない
        Assert.Equal([new VerdictChange("call", "pass", "fail"), new VerdictChange("name-hash", "fail", "needsreview")], h.VerdictChanges);
        Assert.Equal("history: 1 new, 1 again, 1 continuing, 1 fixed (vs. 2 earlier run(s) with the same labels)", h.Summary());
        Assert.True(h.Changed);

        // 既知の指摘は new / again に数えない
        var known = KnownIssues.Apply(now, new KnownDef { Known = [new KnownIssueDef { Reason = "BUG-1", Contains = "did not reach Listing" }] }, Today);
        var hk = History.Compare(now, [prev, older], known);
        Assert.Equal("known", Assert.Single(hk.Items, i => i.Scenario == "call").Class);
        Assert.Equal("BUG-1", Assert.Single(hk.Items, i => i.Scenario == "call").Reason);

        // 変わらなければ changed でない。中断したシナリオは「直った」にしない
        Assert.False(History.Compare(J("r4", S("register", Verdict.Fail, Hash)), [J("r3", S("register", Verdict.Fail, Hash))]).Changed);
        var aborted = History.Compare(J("r5", S("register", Verdict.Aborted)), [J("r4", S("register", Verdict.Fail, Hash))]);
        Assert.DoesNotContain(aborted.Items, i => i.Class == "fixed");
        Assert.Equal("history: no earlier run with the same labels", History.Compare(now, []).Summary());
        Assert.True(History.Compare(now, []).Changed);
    }

    [Fact]
    public void Notify_decision_and_summary()
    {
        var now = J("r3", S("call", Verdict.Fail, Slow), S("register", Verdict.Pass));
        var same = History.Compare(now, [J("r2", S("call", Verdict.Fail, Slow), S("register", Verdict.Pass))]);
        Assert.True(NightlySummary.ShouldNotify("always", now, same));
        Assert.True(NightlySummary.ShouldNotify("notPassed", now, same));
        Assert.False(NightlySummary.ShouldNotify("changed", now, same));
        Assert.False(NightlySummary.ShouldNotify("notPassed", J("r", S("register", Verdict.Pass)), same));

        var known = KnownIssues.Apply(now, new KnownDef { Known = [new KnownIssueDef { Reason = "BUG-1", Contains = "Listing" }, new KnownIssueDef { Reason = "old", Contains = "x", Until = "2026-01-01" }] }, Today);
        string md = NightlySummary.Markdown("sample", now, known, History.Compare(now, [J("r2", S("call", Verdict.Pass))], known), true, @"runs\r3\report.html");
        Assert.Contains("# StateScope sample: fail (all findings are known issues)", md);
        Assert.Contains("## Known issues (1)", md);
        Assert.Contains("- call: [constraint] display did not reach Listing within 2s after reception entered Sent — BUG-1 (seen 0/1 before)", md);
        Assert.Contains("## Expired known issues", md);
        Assert.Contains(@"- report: runs\r3\report.html", md);
    }

    [Fact]
    public void JUnit_marks_all_known_scenarios_as_skipped()
    {
        var j = J("r", S("call", Verdict.Fail, Slow), S("name-hash", Verdict.Fail, Hash));
        var known = KnownIssues.Apply(j, new KnownDef { Known = [new KnownIssueDef { Reason = "BUG-1", Contains = "Listing" }] }, Today);
        var xml = XDocument.Parse(JUnit.Build(j, "s", null, known));
        Assert.Equal("1", (string?)xml.Root!.Attribute("failures"));
        Assert.Equal("1", (string?)xml.Root!.Attribute("skipped"));
        var call = xml.Root.Element("testsuite")!.Elements("testcase").Single(c => (string?)c.Attribute("name") == "call");
        Assert.Equal("known issue: BUG-1", (string?)call.Element("skipped")!.Attribute("message"));
    }

    // ---- ホスト: 過去の実行を読む・通知のコマンド ----

    private void WriteRun(string runs, string id, string bugs, RunJudgement j, string system = "fake")
    {
        var dir = Path.Combine(runs, id);
        Directory.CreateDirectory(dir);
        var start = new RunEvent { Ev = "run.start", Rt = T0, Data = new JsonObject { ["runId"] = id, ["system"] = system, ["labels"] = new JsonObject { ["bugs"] = bugs } } };
        File.WriteAllLines(Path.Combine(dir, "events.jsonl"), [RecordJson.Serialize(start)]);
        Artifacts.WriteJudgement(dir, j with { RunId = id });
    }

    [Fact]
    public void Earlier_runs_are_those_with_the_same_system_and_labels_newest_first()
    {
        var runs = Path.Combine(_dir, "runs");
        WriteRun(runs, "20261210-020000", "", J("x", S("call", Verdict.Pass)));
        WriteRun(runs, "20261211-020000", "slow", J("x", S("call", Verdict.Fail, Slow)));
        WriteRun(runs, "20261211-030000", "", J("x", S("call", Verdict.Fail, Slow)));
        WriteRun(runs, "20261212-020000", "", J("x", S("call", Verdict.Fail, Slow)));
        WriteRun(runs, "20261213-020000", "", J("x", S("call", Verdict.Pass))); // 後の実行は読まない
        Directory.CreateDirectory(Path.Combine(runs, "broken"));

        var earlier = NightlyRun.ReadEarlier(Path.Combine(runs, "20261212-020000"), 10);
        Assert.Equal(["20261211-030000", "20261210-020000"], earlier.Select(e => e.RunId));
        Assert.Single(NightlyRun.ReadEarlier(Path.Combine(runs, "20261212-020000"), 1));
    }

    /// <summary>1.69A: 環境の版が変わったことを、前の実行との比較に添える。鍵は変わらないので履歴は続く。</summary>
    [Fact]
    public void Changed_versions_of_the_environment_are_shown_with_the_history()
    {
        var runs = Path.Combine(_dir, "runs");
        void Env(string id, string browser, string? os, string term = "web")
        {
            var status = new JsonObject(); if (os is not null) status["osVersion"] = os; else status["os"] = "linux";   // 1.68B までの記録
            File.AppendAllLines(Path.Combine(runs, id, "events.jsonl"), [
                RecordJson.Serialize(new RunEvent { Ev = "preflight", Rt = T0, Data = new JsonObject { ["agent"] = "local", ["status"] = status } }),
                RecordJson.Serialize(new RunEvent { Ev = "launch", Rt = T0, Terminal = term, Data = new JsonObject { ["browser"] = browser } })]);
        }
        var d = DefinitionSet.Load(CopySample());
        d.System.Labels = new() { ["bugs"] = "" };
        foreach (var id in new[] { "20261210-020000", "20261211-020000", "20261212-020000" }) WriteRun(runs, id, "", J("x", S("call", Verdict.Pass)), d.System.Name);
        Env("20261210-020000", "chromium 1", "Windows 11"); Env("20261211-020000", "chromium 1", null); Env("20261212-020000", "chromium 2", "Windows 12"); Env("20261212-020000", "chromium 9", "Windows 12", "only-now");
        var runDir = Path.Combine(runs, "20261212-020000");
        var j = Artifacts.ReadJudgement(runDir)!;

        var o = NightlyRun.Compute(runDir, d, j, 10);

        Assert.Equal(2, o.History.Compared.Count);
        Assert.Equal([new EnvironmentChange("web", "chromium 1", "chromium 2")], o.History.EnvironmentChanges);   // 直前の実行と。片方にだけあるものは数えない
        Assert.False(o.History.Changed);   // 環境だけの変化では通知しない
        var output = new StringWriter(); NightlyRun.Print(o, output);
        Assert.Contains("environment changed since the last run: web: chromium 1 → chromium 2", output.ToString());
        Reporter.Write(runDir, RecordJson.ReadFile(Path.Combine(runDir, "events.jsonl")), j, "fake");
        var md = File.ReadAllText(Path.Combine(runDir, "summary.md"));
        Assert.Contains("- environment: agent local: Windows 12, only-now: chromium 9, web: chromium 2", md);
        Assert.Contains("- environment changed since the last run: web", md);
        Assert.Contains("environment changed since the last run", File.ReadAllText(Path.Combine(runDir, "report.html")));
        Assert.Contains("environment changed since the last run", NightlySummary.Markdown("x", j, o.Known, o.History, false, null));
    }

    [Fact]
    public void Compute_writes_history_and_known_and_notify_runs_the_command()
    {
        var defs = CopySample();
        File.WriteAllText(Path.Combine(defs, "known.yaml"), "schema: 1\nknown:\n  - reason: BUG-1\n    contains: did not reach Listing\n");
        var d = DefinitionSet.Load(defs);
        d.System.Commands["tell"] = new CommandDef { Run = OperatingSystem.IsWindows()   // 1.51A: OS のシェルの書き方
            ? "echo %STATESCOPE_VERDICT% %STATESCOPE_EXIT% %STATESCOPE_KNOWN% > notified.txt"
            : "echo $STATESCOPE_VERDICT $STATESCOPE_EXIT $STATESCOPE_KNOWN > notified.txt" };
        d.System.Notify = new NotifyDef { Command = "tell", When = "notPassed" };
        d.System.Labels = new() { ["bugs"] = "" };
        var runs = Path.Combine(_dir, "runs");
        WriteRun(runs, "20261210-020000", "", J("x", S("call", Verdict.Fail, Slow)), "other-system"); // システムが違う: 比べない
        WriteRun(runs, "20261211-020000", "", J("x", S("call", Verdict.Pass)), d.System.Name);
        WriteRun(runs, "20261212-020000", "", J("x", S("call", Verdict.Fail, Slow)), d.System.Name);
        var runDir = Path.Combine(runs, "20261212-020000");
        var j = Artifacts.ReadJudgement(runDir)!;

        var o = NightlyRun.Compute(runDir, d, j, 10);

        Assert.True(o.AllKnown);
        Assert.Equal(["20261211-020000"], o.History.Compared); // 鍵は定義のシステム名とラベル
        Assert.Equal("known", Assert.Single(o.History.Items).Class);
        Assert.Equal("BUG-1", NightlyRun.ReadKnown(runDir)!.ReasonFor("call", Slow));
        Assert.Single(NightlyRun.ReadHistory(runDir)!.VerdictChanges);
        var output = new StringWriter();
        NightlyRun.Notify(d, runDir, j, o, Cli.ExitOk, output);
        Assert.Contains("notify: tell exit 0", output.ToString());
        Assert.Equal("fail 0 1", File.ReadAllText(Path.Combine(defs, "notified.txt")).Trim());
        Assert.Contains("all findings are known issues", File.ReadAllText(Path.Combine(runDir, NightlyRun.NotifyFile)));

        Reporter.Write(runDir, RecordJson.ReadFile(Path.Combine(runDir, "events.jsonl")), j, "fake");
        Assert.Contains("Compared with earlier runs", File.ReadAllText(Path.Combine(runDir, "report.html")));
        Assert.Contains("known: call: [constraint]", File.ReadAllText(Path.Combine(runDir, "summary.md")));

        // when: notPassed で合格なら実行しない
        var pass = new StringWriter();
        NightlyRun.Notify(d, runDir, J("y", S("call", Verdict.Pass)), o, Cli.ExitOk, pass);
        Assert.Equal("", pass.ToString());
    }

    private string CopySample()
    {
        var to = Path.Combine(_dir, "defs");
        string from = CliTests.SampleDefs();
        foreach (var sub in new[] { "", "screens", "model", "scenarios" })
        {
            Directory.CreateDirectory(Path.Combine(to, sub));
            foreach (var f in Directory.EnumerateFiles(Path.Combine(from, sub), "*.yaml"))
                File.Copy(f, Path.Combine(to, sub, Path.GetFileName(f)));
        }
        return to;
    }
}
