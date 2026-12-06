using StateScope.Core.Definitions;
using StateScope.Core.Judging;
using StateScope.Core.Protocol;

namespace StateScope.Core.Tests;

/// <summary>1.23A(機能案 P-6): Web の端末の goto / reload と、ブラウザーの言語・時間帯。</summary>
public class NavigationTests
{
    private static DefinitionSet Sample() => DefinitionSet.Load(CliTests.SampleDefs());

    [Theory]
    [InlineData("http://localhost:5080/admin/list", "/api/tickets", "http://localhost:5080/api/tickets")]
    [InlineData("http://localhost:5080/admin/list", "detail?id=3", "http://localhost:5080/admin/detail?id=3")]
    [InlineData("about:blank", "/dashboard/1", "http://localhost:5080/dashboard/1")]                 // まだページが無ければ launch.url から
    [InlineData(null, "http://LOCALHOST:5080/x", "http://localhost:5080/x")]                          // 大文字小文字は同じオリジン
    public void Goto_resolves_inside_the_launch_origin(string? current, string target, string expected)
    {
        var (url, error) = WebNavigation.Resolve(current, "http://localhost:5080/", target);
        Assert.Null(error);
        Assert.Equal(expected, url!.AbsoluteUri);
    }

    [Theory]
    [InlineData("https://example.com/", "refused")]                // ほかのサイト
    [InlineData("http://localhost:5081/", "refused")]              // ポートが違う
    [InlineData("https://localhost:5080/", "refused")]             // スキームが違う
    [InlineData("file:///C:/Windows/win.ini", "not an http(s)")]
    [InlineData("javascript:alert(1)", "not an http(s)")]
    [InlineData("  ", "needs a URL")]
    public void Goto_refuses_other_origins_and_schemes(string target, string message)
    {
        var (url, error) = WebNavigation.Resolve("http://localhost:5080/", "http://localhost:5080/", target);
        Assert.Null(url);
        Assert.Contains(message, error);
    }

    [Fact]
    public void Goto_and_reload_are_validated()
    {
        var d = Sample();
        d.Scenarios.Add(new ScenarioDef
        {
            Schema = 1,
            Scenario = "nav",
            Steps =
            [
                new StepDef { On = "admin", Do = new ActionDef { Goto = "/api/tickets" } },                       // よい
                new StepDef { On = "admin", Do = new ActionDef { Reload = true } },                               // よい
                new StepDef { On = "admin", Do = new ActionDef { Goto = "/x", Click = "btnCallNext" } },
                new StepDef { On = "reception", Do = new ActionDef { Reload = true } },
                new StepDef { On = "admin", Do = new ActionDef { Goto = "/login?pw=${secret:admin-pass}" } },
                new StepDef { On = "admin", Do = new ActionDef { Goto = "/x", Reload = true } },
            ],
        });
        d.System.Terminals["reception"].Launch!.Locale = "en-US";
        var errors = d.Validate();
        Assert.DoesNotContain(errors, e => e.Contains("step 1:") || e.Contains("step 2:"));
        Assert.Contains(errors, e => e.Contains("step 3: write goto or reload alone"));
        Assert.Contains(errors, e => e.Contains("step 4: goto and reload work only on web terminals ('reception' is uia)"));
        Assert.Contains(errors, e => e.Contains("step 5: goto cannot use ${secret:}"));
        Assert.Contains(errors, e => e.Contains("step 6: write goto or reload alone"));
        Assert.Contains(errors, e => e.Contains("'reception': launch.locale and launch.timezone are for web terminals"));
        Assert.DoesNotContain(errors, e => e.Contains("secret 'admin-pass' not found")); // goto の秘密はファイルを探す前に断る
    }

    [Fact]
    public void Locale_and_timezone_are_read_and_steps_are_labelled()
    {
        var sys = Yaml.Parse<SystemDef>("""
            schema: 1
            name: x
            agents: { local: { address: "127.0.0.1:7700" } }
            terminals:
              web: { agent: local, adapter: web, launch: { url: "http://localhost:1/", locale: en-US, timezone: Asia/Tokyo } }
            """, "system.yaml");
        Assert.Equal(("en-US", "Asia/Tokyo"), (sys.Terminals["web"].Launch!.Locale, sys.Terminals["web"].Launch!.Timezone));

        Assert.Equal("admin: goto /api/tickets", Judge.Label(new StepDef { On = "admin", Do = new ActionDef { Goto = "/api/tickets" } }));
        Assert.Equal("admin: reload", Judge.Label(new StepDef { On = "admin", Do = new ActionDef { Reload = true } }));
    }
}

/// <summary>1.23A: デスクトップの設定の画面で保存しても、画面で編集しない項目が消えない。</summary>
public class SetupKeepTests
{
    [Fact]
    public void Fields_the_setup_screen_does_not_edit_survive_a_save()
    {
        var sys = Yaml.Parse<SystemDef>("""
            schema: 1
            name: x
            agents: { local: { address: "127.0.0.1:7700" } }
            terminals:
              web:  { agent: local, adapter: web, launch: { url: "http://localhost:1/", locale: en-US, timezone: Asia/Tokyo } }
              web2: { agent: local, adapter: web, like: web, launch: { url: "http://localhost:1/" } }
              srv:  { agent: local, adapter: log, faults: [restart, kill], log: { stdout: true, format: json, messageField: message } }
            """, "system.yaml");
        // 画面が作り直したもの(画面の欄だけ): like / faults / locale / stdout は無い
        var web = TerminalDef.KeepUnedited(new TerminalDef { Agent = "local", Adapter = "web", Launch = new LaunchDef { Url = "http://localhost:1/" } }, sys.Terminals["web"]);
        var web2 = TerminalDef.KeepUnedited(new TerminalDef { Agent = "local", Adapter = "web", Launch = new LaunchDef { Url = "http://localhost:1/" } }, sys.Terminals["web2"]);
        var srv = TerminalDef.KeepUnedited(new TerminalDef { Agent = "local", Adapter = "log" }, sys.Terminals["srv"]);

        Assert.Equal(("en-US", "Asia/Tokyo"), (web.Launch!.Locale, web.Launch.Timezone));
        Assert.Equal("web", web2.Like);
        Assert.Equal(["restart", "kill"], srv.Faults);
        Assert.True(srv.Log!.Stdout);
        Assert.Equal("message", srv.Log.MessageField);
        // 画面でファイルの場所を書いたら、そちらを使う
        var edited = TerminalDef.KeepUnedited(new TerminalDef { Agent = "local", Adapter = "log", Log = new LogSourceDef { Path = "a.jsonl" } }, sys.Terminals["srv"]);
        Assert.False(edited.Log!.Stdout);
        Assert.Equal("a.jsonl", edited.Log.Path);
    }
}

/// <summary>1.24A(P-6 の残り): 探索の操作の goto / reload と、check --goto。</summary>
public class ExploreNavigationTests
{
    private static DefinitionSet Sample() => DefinitionSet.Load(CliTests.SampleDefs());

    [Fact]
    public void Explore_actions_can_go_to_a_page_or_reload()
    {
        var d = Sample();
        var m = d.Model;
        // 管理画面(Web)のすべての状態の操作を goto / reload だけにする
        foreach (var st in m.Terminals["admin"].States.Values)
            st.Actions = [new ExploreActionDef { Goto = "/" }, new ExploreActionDef { Reload = true }];
        Assert.Empty(d.Validate());
        Assert.Contains("admin.Ready:goto /", StateScope.Core.Exploring.Explorer.AllKeys(m));
        Assert.Contains("admin.Ready:reload", StateScope.Core.Exploring.Explorer.AllKeys(m));

        var e = new StateScope.Core.Exploring.Explorer(m, new ExploreDef { Terminals = ["admin"] }, 7);
        var live = new Dictionary<string, TermState>
        {
            ["admin"] = Live("Admin", ("lblLastAction.text", ""), ("lstWaiting.items", new System.Text.Json.Nodes.JsonArray())),
        };
        var seen = Enumerable.Range(0, 10).Select(_ => e.Next(live)!.Step.Do!).ToList();
        Assert.Contains(seen, a => a.Goto == "/" && !a.Reload && a.Click is null);
        Assert.Contains(seen, a => a.Reload && a.Goto is null);
    }

    [Fact]
    public void Explore_navigation_actions_are_validated()
    {
        var d = Sample();
        d.Model.Terminals["reception"].States["Home"].Actions.Add(new ExploreActionDef { Goto = "/x" });                    // UIA の端末
        d.Model.Terminals["admin"].States["Ready"].Actions.Add(new ExploreActionDef { Goto = "/x", Click = "btnCallNext" });
        d.Model.Terminals["admin"].States["Ready"].Actions.Add(new ExploreActionDef { Goto = "/?t=${secret:x}" });
        var errors = d.Validate();
        Assert.Contains(errors, e => e.Contains("reception.Home.actions: goto and reload work only on web terminals"));
        Assert.Contains(errors, e => e.Contains("admin.Ready.actions: write goto or reload alone"));
        Assert.Contains(errors, e => e.Contains("admin.Ready.actions: goto cannot use ${secret:}"));
    }

    [Fact]
    public void Check_goto_needs_a_target()
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var code = StateScope.Host.Cli.Run(["check", CliTests.SampleDefs(), "--goto", " "], stdout, stderr);
        Assert.Equal(StateScope.Host.Cli.ExitUsage, code);
        Assert.Contains("--goto needs a URL or a path", stderr.ToString());
    }

    [Fact]
    public void Check_goto_needs_a_web_terminal()
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var code = StateScope.Host.Cli.Run(["check", CliTests.SampleDefs(), "--terminal", "reception,server", "--goto", "/"], stdout, stderr);
        Assert.Equal(StateScope.Host.Cli.ExitUsage, code);
        Assert.Contains("--goto needs a web terminal", stderr.ToString());
    }

    private static TermState Live(string screen, params (string K, System.Text.Json.Nodes.JsonNode? V)[] values)
    {
        var s = new TermState();
        var dict = values.ToDictionary(v => v.K, v => v.V);
        dict["process.state"] = "running";
        s.Apply(new StateScope.Core.Symbols.StateSymbol { Kind = StateScope.Core.Symbols.SymbolKind.Full, Time = DateTimeOffset.UnixEpoch, Terminal = "admin", Seq = 1, Screen = screen, Values = dict });
        return s;
    }
}
