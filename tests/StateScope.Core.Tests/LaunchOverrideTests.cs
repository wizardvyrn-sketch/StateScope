using StateScope.Core.Definitions;

namespace StateScope.Core.Tests;

/// <summary>1.30A(運用試行の改善案 T-3): シナリオごとの起動の上書き setup.launchWith。</summary>
public class LaunchOverrideTests
{
    [Fact]
    public void LaunchWith_is_read_from_a_scenario()
    {
        var s = Yaml.Parse<ScenarioDef>("""
            schema: 1
            scenario: practice
            setup:
              launch: [game]
              launchWith:
                game:
                  args: "--autopilot ${defs}/autopilot/practice.txt --silent"
                  env: { GAME_SEED: "3" }
            steps: []
            """, "scenarios/practice.yaml");
        var ov = s.Setup.LaunchWith!["game"];
        Assert.Equal("--autopilot ${defs}/autopilot/practice.txt --silent", ov.Args);
        Assert.Equal("3", ov.Env!["GAME_SEED"]);
    }

    [Fact]
    public void Args_replace_and_env_overlays_after_expansion()
    {
        var system = new LaunchDef { Path = "game.exe", Args = "--fullscreen", Env = new() { ["A"] = "1", ["B"] = "2" } };
        string Expand(string t) => t.Replace("${defs}", "C:/defs").Replace("${env:SEED}", "7");

        var (args, env) = LaunchOverrides.Apply(system, new LaunchOverrideDef { Args = "--auto ${defs}/a.txt", Env = new() { ["B"] = "x", ["C"] = "${env:SEED}" } }, Expand);
        Assert.Equal("--auto C:/defs/a.txt", args);
        Assert.Equal(new Dictionary<string, string> { ["A"] = "1", ["B"] = "x", ["C"] = "7" }, env);

        var (keep, env2) = LaunchOverrides.Apply(system, new LaunchOverrideDef { Env = new() { ["C"] = "3" } }, Expand);
        Assert.Equal("--fullscreen", keep); // args を書かなければ system.yaml のまま
        Assert.Equal(3, env2.Count);
        Assert.Equal(2, system.Env.Count); // 元の設定は変えない
    }

    [Fact]
    public void The_record_keeps_args_as_written_and_only_env_names()
    {
        var o = LaunchOverrides.ForRecord(new LaunchOverrideDef { Args = "--key ${env:TOKEN}", Env = new() { ["Z_SECRET"] = "${env:TOKEN}", ["A"] = "1" } });
        Assert.Equal("--key ${env:TOKEN}", o["args"]!.GetValue<string>());
        Assert.Equal(["A", "Z_SECRET"], o["env"]!.AsArray().Select(x => x!.GetValue<string>()));
        Assert.DoesNotContain("1", o["env"]!.ToJsonString());
    }

    [Fact]
    public void With_copies_every_other_launch_setting_without_changing_the_original()
    {
        var c = new LaunchDef { Path = "a.exe", Args = "x", WorkDir = "w", Env = new() { ["A"] = "1" }, Url = "http://localhost:1/", Ready = "10s", Locale = "en-US", Headless = true };
        var w = c.With("y", new() { ["B"] = "2" });
        Assert.Equal(("a.exe", "y", "w", "http://localhost:1/", "10s", "en-US", true), (w.Path, w.Args, w.WorkDir, w.Url, w.Ready, w.Locale, w.Headless));
        Assert.Equal("2", w.Env["B"]);
        Assert.Equal("x", c.Args);
        Assert.False(c.Env.ContainsKey("B"));
    }

    [Fact]
    public void Placeholders_use_the_environment_given_at_load()
    {
        var d = DefinitionSet.Load(CliTests.SampleDefs(), name => name == "SEED" ? "42" : null);
        Assert.Equal("--seed 42 --defs " + d.Root.Replace(Path.DirectorySeparatorChar, '/'), d.ExpandPlaceholders("--seed ${env:SEED} --defs ${defs}"));
        Assert.Equal("--x ", d.ExpandPlaceholders("--x ${env:NOT_SET}"));
    }

    [Fact]
    public void LaunchWith_is_validated()
    {
        var d = DefinitionSet.Load(CliTests.SampleDefs());
        var s = d.Scenarios.First(x => x.Setup.Launch.Contains("reception") && x.Setup.Launch.Contains("admin") && !x.Setup.Launch.Contains("reception2"));
        s.Setup.LaunchWith = new()
        {
            ["reception"] = new() { Env = new() { ["X"] = "1" } },   // 正しい
            ["server"] = new() { Args = "--urls http://localhost:5080" }, // log の端末: 正しい
            ["admin"] = new() { Args = "x" },                         // web
            ["reception2"] = new() { Args = "x" },                    // setup.launch に無い
            ["nobody"] = new() { Args = "x" },                        // 端末が無い
            ["display"] = new(),                                      // 中身が無い
        };
        var errors = d.Validate().Where(e => e.Contains("launchWith")).ToList();
        var where = $"scenarios/{s.Scenario}: setup.launchWith.";
        Assert.Contains($"{where}admin: only uia / atspi / log terminals with launch.path can be overridden (adapter web)", errors);
        Assert.Contains($"{where}reception2: the terminal is not in setup.launch", errors);
        Assert.Contains($"{where}nobody: unknown terminal 'nobody'", errors);
        Assert.Contains($"{where}display: write args or env", errors);
        Assert.DoesNotContain(errors, e => e.Contains("launchWith.reception:") || e.Contains("launchWith.server:"));
    }
}
