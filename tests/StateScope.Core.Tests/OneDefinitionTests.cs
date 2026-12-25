using System.Text.Json.Nodes;
using StateScope.Core.Definitions;
using StateScope.Core.Judging;
using StateScope.Host;

namespace StateScope.Core.Tests;

/// <summary>1.69A([仮案-102]・[仮案-103]): 1 つの定義を別の環境でも使う(--system、web の id と expand)、確認の値を後の手順で使う。</summary>
public class OneDefinitionTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("statescope-one-").FullName;
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    const string Window = "schema: 1\nname: app\ntokenFile: t\nagents: { a: { address: \"127.0.0.1:7700\" } }\nterminals:\n  app: { agent: a, adapter: uia, launch: { path: App.exe } }\n";
    const string Web = "schema: 1\nname: app\ntokenFile: t\nagents: { a: { address: \"127.0.0.1:7700\" } }\nterminals:\n  app: { agent: a, adapter: web, launch: { url: \"http://localhost:1/\" } }\n";

    string Write(string scenario, string elements = "{ go: { id: act-go }, more: { id: more } }")
    {
        foreach (var d in new[] { "screens", "model", "scenarios" }) Directory.CreateDirectory(Path.Combine(_dir, d));
        File.WriteAllText(Path.Combine(_dir, "t"), "x");
        File.WriteAllText(Path.Combine(_dir, "system.yaml"), Window);
        File.WriteAllText(Path.Combine(_dir, "system.web.yaml"), Web);
        File.WriteAllText(Path.Combine(_dir, "screens", "app.yaml"), $"schema: 1\nscreens: [ {{ id: Main, exists: [go] }} ]\nelements: {elements}\n");
        File.WriteAllText(Path.Combine(_dir, "model", "app.yaml"), "schema: 1\nterminals: { app: { states: { Main: { screen: Main } } } }\n");
        File.WriteAllText(Path.Combine(_dir, "scenarios", "s.yaml"), "schema: 1\nsetup: { launch: [app] }\nsteps:\n" + scenario);
        return _dir;
    }

    static (int Code, string Out, string Err) Run(params string[] args)
    {
        var (o, e) = (new StringWriter(), new StringWriter());
        return (Cli.Run(args, o, e), o.ToString(), e.ToString());
    }

    [Fact]
    public void Another_system_file_runs_the_same_definitions()
    {
        Write("  - { on: app, do: { expand: more }, reach: { state: Main, within: 3s } }\n");
        var w = DefinitionSet.Load(_dir);
        var b = DefinitionSet.Load(_dir, system: "system.web.yaml");
        Assert.Null(w.SystemFile);
        Assert.Null(DefinitionSet.Load(_dir, system: "system.yaml").SystemFile);
        Assert.Equal(("system.web.yaml", "web"), (b.SystemFile, b.System.Terminals["app"].Adapter));
        Assert.Equal(w.ModelHash, b.ModelHash);
        Assert.Empty(b.Validate());
        Assert.Equal(0, Run("validate", _dir, "--system", "system.web.yaml").Code);
        Assert.Contains("not found", Run("validate", _dir, "--system", "system.none.yaml").Err);
        Assert.Contains("--system needs a file", Run("validate", _dir, "--system").Err);
    }

    /// <summary>端末を使わないシナリオを --system で流す: 記録に使ったファイルが残り、写しの system.yaml はそのファイルになる。コマンドの値も次の手順へ渡る。</summary>
    [Fact]
    public void A_run_records_the_system_file_and_passes_command_values_on()
    {
        Write("  - check: { command: make, capture: { num: last } }\n  - check: { command: same, env: { NUM: \"${num}\" } }\n");
        File.WriteAllText(Path.Combine(_dir, "scenarios", "s.yaml"), File.ReadAllText(Path.Combine(_dir, "scenarios", "s.yaml")).Replace("setup: { launch: [app] }\n", ""));
        foreach (var d in new[] { "screens", "model" }) Directory.Delete(Path.Combine(_dir, d), true);
        bool win = OperatingSystem.IsWindows();
        File.WriteAllText(Path.Combine(_dir, "system.web.yaml"), "schema: 1\nname: commands-only\ntokenFile: t\ncommands:\n  make: { run: 'echo A0042' }\n  same: { run: '" + (win ? "if not %NUM%==A0042 exit 1" : "test $NUM = A0042") + "' }\n");
        var r = Run("run", _dir, "--system", "system.web.yaml", "--out", Path.Combine(_dir, "runs"));
        Assert.True(r.Code == 0, r.Out + r.Err);
        var run = Directory.GetDirectories(Path.Combine(_dir, "runs")).Single();
        Assert.Contains("\"systemFile\":\"system.web.yaml\"", File.ReadAllText(Path.Combine(run, "events.jsonl")));
        Assert.Equal("commands-only", DefinitionSet.Load(Path.Combine(run, "defs")).System.Name);
    }

    [Fact]
    public void The_environments_are_not_compared_in_the_history()
    {
        var labels = new[] { new KeyValuePair<string, string?>("os", "x") };
        Assert.NotEqual(NightlyRun.Key("app", labels), NightlyRun.Key("app", labels, "system.web.yaml"));
        Assert.Equal(NightlyRun.Key("app", labels), NightlyRun.Key("app", labels, null));
    }

    [Fact]
    public void A_recorded_run_is_read_with_the_file_it_was_run_with()
    {
        // like の写しは system の側で決まるので、違うファイルで読み直すとモデルが変わる
        Write("  - { on: app, reach: { state: Main, within: 3s } }\n");
        File.WriteAllText(Path.Combine(_dir, "system.web.yaml"), Web + "  app2: { agent: a, adapter: web, like: app, launch: { url: \"http://localhost:1/\" } }\n");
        var hash = DefinitionSet.Load(_dir, system: "system.web.yaml").ModelHash;
        Assert.NotEqual(hash, DefinitionSet.Load(_dir).ModelHash);
        string Record(string? file)
        {
            var run = Path.Combine(_dir, "runs", file ?? "none"); Directory.CreateDirectory(run);
            var data = new JsonObject { ["runId"] = "r", ["system"] = "app", ["defsRoot"] = _dir, ["systemFile"] = file, ["scenarios"] = new JsonArray() };
            File.WriteAllText(Path.Combine(run, "events.jsonl"), new JsonObject { ["seq"] = 1, ["rt"] = "2026-01-01T00:00:00+00:00", ["ev"] = "run.start", ["data"] = data }.ToJsonString() + "\n");
            return run;
        }
        Assert.Contains(hash, Run("rejudge", Record("system.web.yaml")).Out);
        Assert.DoesNotContain(hash, Run("rejudge", Record(null)).Out);
    }

    [Fact]
    public void An_id_is_the_html_id_on_web_and_css_wins()
    {
        Assert.Equal("[id=\"act-go\"]", new ElementDef { Id = "act-go" }.WebSelector);
        Assert.Equal("[id=\"a\\\"b\\\\c\"]", new ElementDef { Id = "a\"b\\c" }.WebSelector);
        Assert.Equal("#x", new ElementDef { Id = "a", Css = "#x" }.WebSelector);
        Assert.Null(new ElementDef().WebSelector);
        Assert.DoesNotContain("webSelector", Yaml.Serialize(new ElementDef { Id = "a" }), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Expand_works_on_web_but_not_on_cells_and_addSelect_stays_uia()
    {
        Write("""
              - { on: app, do: { collapse: c }, wait: 0s }
              - { on: app, do: { addSelect: { go: x } }, wait: 0s }

            """, "{ go: { css: \"#go\" }, c: { css: \"#t\", cell: { row: 0, column: \"1\" } } }");
        var errors = DefinitionSet.Load(_dir, system: "system.web.yaml").Validate();
        Assert.Contains(errors, e => e.Contains("table cell ('c')"));
        Assert.Contains(errors, e => e.Contains("addSelect works only on uia"));
    }

    [Fact]
    public void LaunchWith_is_not_for_a_browser_but_another_system_file_may_have_one()
    {
        Write("  - { on: app, reach: { state: Main, within: 3s } }\n");
        var f = Path.Combine(_dir, "scenarios", "s.yaml");
        File.WriteAllText(f, File.ReadAllText(f).Replace("launch: [app] }", "launch: [app], launchWith: { app: { args: demo } } }"));
        Assert.Empty(DefinitionSet.Load(_dir).Validate());
        Assert.Empty(DefinitionSet.Load(_dir, system: "system.web.yaml").Validate());
        File.WriteAllText(Path.Combine(_dir, "system.yaml"), Web);
        Assert.Contains(DefinitionSet.Load(_dir).Validate(), e => e.Contains("can be overridden (adapter web)"));
    }

    static CheckDef Http(string name, string path) => new() { Http = new HttpCheckDef { Url = "http://x/" }, Capture = new() { [name] = path } };

    [Fact]
    public void A_check_value_is_captured_or_the_check_is_undecided()
    {
        const string body = """{"number":"A0007","n":3,"ok":true,"list":[1],"none":null}""";
        Assert.Equal("A0007", CheckRule.Capture(Http("num", "number"), null, body).Values["num"]);
        Assert.Equal("3", CheckRule.Capture(Http("num", "n"), null, body).Values["num"]);
        Assert.Contains("not in the response", CheckRule.Capture(Http("num", "nope"), null, body).Error);
        Assert.Contains("not in the response", CheckRule.Capture(Http("num", "none"), null, body).Error);
        Assert.Contains("not a single value", CheckRule.Capture(Http("num", "list"), null, body).Error);
        Assert.Contains("not JSON", CheckRule.Capture(Http("num", "number"), null, "<html>").Error);
        var cmd = new CheckDef { Command = "c", Capture = new() { ["v"] = "last" } };
        var line = new string('x', 300);
        Assert.Equal(line, CheckRule.Capture(cmd, "first\n" + line + "\n\n", null).Values["v"]);   // 記録の 200 字で切らない
        Assert.Contains("longer than", CheckRule.Capture(cmd, new string('x', 1001), null).Error);
        Assert.Contains("longer than", CheckRule.Capture(Http("num", "a"), null, "{\"a\":\"" + new string('x', 1001) + "\"}").Error);
        Assert.Contains("printed nothing", CheckRule.Capture(cmd, " \n", null).Error);
    }

    [Fact]
    public void Capture_mistakes_are_reported_by_validate()
    {
        Write("""
              - check: { command: ok, capture: { "1x": last } }
              - check: { command: ok, capture: { v: first } }
              - check: { command: ok, pass: "true", capture: { v: last } }
              - check: { http: { url: "http://localhost:1/", method: HEAD }, capture: { v: a } }

            """);
        File.WriteAllText(Path.Combine(_dir, "system.yaml"), Web + "commands: { ok: { run: 'echo 1' } }\n");
        var errors = DefinitionSet.Load(_dir).Validate();
        Assert.Contains(errors, e => e.Contains("'1x' is not a variable name"));
        Assert.Contains(errors, e => e.Contains("write last"));
        Assert.Contains(errors, e => e.Contains("always True"));
        Assert.Contains(errors, e => e.Contains("HEAD returns no body"));
        Assert.Equal(4, errors.Count);
    }
}
