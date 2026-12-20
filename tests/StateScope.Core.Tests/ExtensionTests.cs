using StateScope.Core.Definitions;

namespace StateScope.Core.Tests;

/// <summary>1.13A 以降の拡張(Uptime Kuma の評価の案 G-n など)の定義と判定。架空の定義だけを使う。</summary>
public class ExtensionTests
{
    private static DefinitionSet Sample() => DefinitionSet.Load(CliTests.SampleDefs());

    // ---------------------------------------------------------------- 1.13A G-7: 標準出力のログ

    [Fact]
    public void Stdout_log_is_valid_without_a_path_when_the_agent_launches_the_process()
    {
        var d = Sample();
        d.System.Terminals["server"].Log = new LogSourceDef { Stdout = true, Format = "json" };
        Assert.Empty(d.Validate());
    }

    [Fact]
    public void Stdout_log_rules_are_validated()
    {
        var d = Sample();
        d.System.Terminals["server"].Log = new LogSourceDef { Stdout = true, Path = "runs/server.jsonl" };
        d.System.Terminals["db"].Adapter = "log";
        d.System.Terminals["db"].Log = new LogSourceDef { Stdout = true };          // launch.path が無い
        d.System.Terminals["admin"].Log = new LogSourceDef { Format = "xml", Path = "x.log" };
        var errors = d.Validate();
        Assert.Contains(errors, e => e.Contains("'server': log: write path or stdout: true, not both"));
        Assert.Contains(errors, e => e.Contains("'db': log: stdout: true needs launch.path"));
        Assert.Contains(errors, e => e.Contains("'admin': log.format must be json or text"));
    }

    [Fact]
    public void Log_without_path_or_stdout_is_an_error()
    {
        var d = Sample();
        d.System.Terminals["server"].Log = new LogSourceDef { Format = "json" };
        Assert.Contains(d.Validate(), e => e.Contains("'server': log needs path (or stdout: true"));
    }

    [Fact]
    public void Stdout_log_is_read_from_yaml()
    {
        var t = Yaml.Parse<SystemDef>("""
            schema: 1
            name: x
            agents: { a: { address: "127.0.0.1:7700" } }
            terminals:
              api:
                agent: a
                adapter: log
                launch: { path: node.exe, args: server.js }
                log: { stdout: true, format: text, pattern: '^(?<level>[A-Z]+) (?<msg>.*)$' }
            """, "system.yaml").Terminals["api"];
        Assert.True(t.Log!.Stdout);
        Assert.Equal("", t.Log.Path);
    }

    // ---------------------------------------------------------------- 1.14A G-2: 同じ種類の端末(like)

    [Fact]
    public void Like_terminal_gets_the_screens_and_model_of_the_original()
    {
        var d = Sample(); // サンプルの reception2 は like: reception(自分のファイルを持たない)
        Assert.Empty(d.Validate());
        Assert.Equal("reception2", d.ScreensFor("reception2").Terminal);
        Assert.Equal(d.ScreensFor("reception").Screens.Select(s => s.Id), d.ScreensFor("reception2").Screens.Select(s => s.Id));
        Assert.Equal(d.Model.Terminals["reception"].States.Keys, d.Model.Terminals["reception2"].States.Keys);
        Assert.Contains("lblNumber.value", d.WatchKeys("reception2"));
        // 写しは別のもの(片方を変えても、もう片方は変わらない)
        d.Model.Terminals["reception2"].States.Remove("Home");
        Assert.True(d.Model.Terminals["reception"].States.ContainsKey("Home"));
    }

    [Fact]
    public void Like_is_part_of_the_model_hash()
    {
        var dir = Path.Combine(Path.GetTempPath(), "statescope-like-" + Guid.NewGuid().ToString("N"));
        try
        {
            CopyDir(CliTests.SampleDefs(), dir);
            var with = DefinitionSet.Load(dir).ModelHash;
            var sys = Path.Combine(dir, "system.yaml");
            File.WriteAllText(sys, File.ReadAllText(sys).Replace("    like: reception", "    # like: reception"));
            Assert.NotEqual(with, DefinitionSet.Load(dir).ModelHash);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Like_rules_are_validated()
    {
        var d = Sample();
        d.System.Terminals["display"].Like = "display";
        d.System.Terminals["admin"].Like = "reception";       // adapter が違う
        d.System.Terminals["db"].Like = "nope";
        d.System.Terminals["server"].Like = "reception2";     // reception2 自身が like
        var errors = d.Validate();
        Assert.Contains(errors, e => e.Contains("'display': like must name another terminal"));
        Assert.Contains(errors, e => e.Contains("'admin': like: 'reception' uses adapter uia, this terminal web"));
        Assert.Contains(errors, e => e.Contains("'db': like: unknown terminal 'nope'"));
        Assert.Contains(errors, e => e.Contains("'server': like: 'reception2' is itself 'like reception'"));
    }

    [Fact]
    public void Like_copies_keep_the_same_matching()
    {
        // 写しは YAML に書いて読み直して作る。期待値(パターン・真偽)が同じに当てはまること
        var d = Sample();
        var st = new StateScope.Core.Judging.TermState();
        st.Apply(new StateScope.Core.Symbols.StateSymbol
        {
            Kind = StateScope.Core.Symbols.SymbolKind.Full, Time = DateTimeOffset.UnixEpoch, Terminal = "x", Seq = 1, Screen = "Done",
            Values = new Dictionary<string, System.Text.Json.Nodes.JsonNode?> { ["lblNumber.value"] = "A0001", ["process.state"] = "running" },
        });
        Assert.Equal("Sent", StateScope.Core.Judging.Evaluator.MatchState(d.Model.Terminals["reception"], st));
        Assert.Equal("Sent", StateScope.Core.Judging.Evaluator.MatchState(d.Model.Terminals["reception2"], st));
    }

    // ---------------------------------------------------------------- 1.15A G-9: 期待値のリスト

    [Fact]
    public void A_list_as_expected_value_matches_items_and_order_exactly()
    {
        var m = Yaml.Parse<ModelDef>("""
            schema: 1
            terminals:
              display:
                states:
                  Two:   { screen: Board, expect: { lstWaiting.items: [A0001, A0002] } }
                  None:  { screen: Board, expect: { lstWaiting.items: [] } }
                  Named: { screen: Board, expect: { lstWaiting.items: { list: [A0003], duplicates: false } } }
            """, "model.yaml");
        var two = m.Terminals["display"].States["Two"].Expect!["lstWaiting.items"];
        Assert.True(two.Matches(new System.Text.Json.Nodes.JsonArray("A0001", "A0002")));
        Assert.False(two.Matches(new System.Text.Json.Nodes.JsonArray("A0002", "A0001")));     // 順序も見る
        Assert.False(two.Matches(new System.Text.Json.Nodes.JsonArray("A0001", "A0002", "A0003")));
        Assert.Equal("= [A0001, A0002]", two.ToString());
        var none = m.Terminals["display"].States["None"].Expect!["lstWaiting.items"];
        Assert.True(none.Matches(new System.Text.Json.Nodes.JsonArray()));
        Assert.True(none.Matches(null));
        Assert.False(none.Matches(new System.Text.Json.Nodes.JsonArray("A0001")));
        Assert.True(m.Terminals["display"].States["Named"].Expect!["lstWaiting.items"].Matches(new System.Text.Json.Nodes.JsonArray("A0003")));
    }

    [Fact]
    public void A_list_inside_an_expect_field_gets_a_readable_message()
    {
        var ex = Assert.Throws<DefinitionException>(() => Yaml.Parse<ModelDef>("""
            schema: 1
            terminals:
              display:
                states:
                  X: { screen: Board, expect: { lstWaiting.items: { contains: [A0001, A0002] } } }
            """, "model/display.yaml"));
        Assert.Contains("model/display.yaml", ex.Message);
        Assert.Contains("must be a single value", ex.Message);
    }

    // ---------------------------------------------------------------- 1.16A G-11: ${secret:名前}

    [Fact]
    public void Secrets_are_expanded_only_for_sending_and_missing_ones_fail_without_the_value()
    {
        Assert.Equal(["admin-pass", "token.2"], Secrets.Names("${secret:admin-pass}/${secret:token.2}/${secret:admin-pass}/${num}"));
        Assert.Empty(Secrets.Names("${secret:../x}"));          // 先頭の . は名前にできない(フォルダの外を指させない)
        var read = (string n) => n == "admin-pass" ? "s3cret-fictitious" : null;
        Assert.Equal("user s3cret-fictitious", Secrets.Expand("user ${secret:admin-pass}", read));
        var ex = Assert.Throws<DefinitionException>(() => Secrets.Expand("${secret:nope}", read));
        Assert.Equal("secret 'nope' not found (secrets/nope)", ex.Message);
    }

    [Fact]
    public void Validate_reports_missing_secret_files()
    {
        var d = Sample();
        d.Scenarios[0].Steps.Add(new StepDef { On = "reception", Do = new ActionDef { Type = new() { ["txtName"] = "${secret:not-there-fictitious}" } } });
        Assert.Contains(d.Validate(), e => e.Contains("secret 'not-there-fictitious' not found (secrets/not-there-fictitious"));
    }

    // ---------------------------------------------------------------- 1.18A G-8: データ源の最後の項目

    [Fact]
    public void Http_values_can_take_the_last_item_and_negative_indexes()
    {
        // 監視ごとの心拍の履歴(古い順)。Uptime Kuma の公開 API と同じ形(架空の値)
        var json = System.Text.Json.Nodes.JsonNode.Parse("""
            { "heartbeatList": { "1": [ { "status": 1, "time": "t1" }, { "status": 0, "time": "t2" } ], "2": [] } }
            """);
        Assert.Equal("0", Symbols.HttpValues.Extract(json, new HttpValueDef { Path = "heartbeatList.1", Select = "status", Last = true })!.ToJsonString());
        Assert.Equal("1", Symbols.HttpValues.Extract(json, new HttpValueDef { Path = "heartbeatList.1", Select = "status", First = true })!.ToJsonString());
        Assert.Equal("\"t2\"", Symbols.HttpValues.Extract(json, new HttpValueDef { Path = "heartbeatList.1.-1.time" })!.ToJsonString());
        Assert.Null(Symbols.HttpValues.Extract(json, new HttpValueDef { Path = "heartbeatList.2", Select = "status", Last = true }));
        Assert.Null(Symbols.HttpValues.Extract(json, new HttpValueDef { Path = "heartbeatList.1.-3" }));
        Assert.Equal("0", Symbols.HttpValues.Extract(json, new HttpValueDef { Path = "heartbeatList.1", Where = new() { ["time"] = "t2" }, Select = "status", Last = true })!.ToJsonString());
    }

    [Fact]
    public void Http_value_takes_only_one_of_count_first_last()
    {
        var d = Sample();
        d.System.Terminals["db"].Http!.Values["calling.text"].Last = true; // first: true と一緒
        Assert.Contains(d.Validate(), e => e.Contains("http value 'calling.text': write only one of count, first, last"));
    }

    // ---------------------------------------------------------------- 1.19A G-1: 当たったすべての要素(web)

    [Fact]
    public void All_elements_on_a_web_terminal_need_a_css_selector()
    {
        var d = Sample();
        d.Screens["admin"].Elements["waitingNames"] = new ElementDef { Css = "ul.waiting li", All = true };
        Assert.Empty(d.Validate());
        d.Screens["admin"].Elements["noCss"] = new ElementDef { Id = "lstWaiting", All = true };
        Assert.Contains(d.Validate(), e => e.Contains("screens/admin: element 'noCss': all: true on a web terminal needs css"));
    }

    // ---------------------------------------------------------------- 1.26A G-1 の残り: 当たったすべての要素(uia)

    [Fact]
    public void All_elements_are_valid_on_uia_terminals_by_id_name_or_path()
    {
        var d = Sample();
        d.Screens["reception"].Elements["rowNames"] = new ElementDef { Id = "rowName", Path = ["lstRows"], All = true };
        d.Screens["reception"].Elements["okButtons"] = new ElementDef { Name = "OK", All = true };
        d.Screens["reception"].Elements["byKey"] = new ElementDef { All = true };
        Assert.Empty(d.Validate());
    }

    [Fact]
    public void All_elements_are_refused_on_terminals_without_screens()
    {
        var d = Sample();
        d.Screens["server"] = new ScreensDef { Schema = 1, Terminal = "server", Elements = { ["lines"] = new ElementDef { Id = "x", All = true } } };
        Assert.Contains(d.Validate(), e => e.Contains("screens/server: element 'lines': all: true works with web, uia, atspi and android elements"));
    }

    [Fact]
    public void All_is_read_from_screens_yaml()
    {
        var s = Yaml.Parse<ScreensDef>("""
            schema: 1
            terminal: ops1
            elements:
              downNames: { css: '.monitor-list a.item:has(.badge.bg-danger) .name', all: true }
            """, "screens/ops1.yaml");
        Assert.True(s.Elements["downNames"].All);
    }

    internal static void CopyDir(string from, string to)
    {
        foreach (var f in Directory.EnumerateFiles(from, "*.yaml", SearchOption.AllDirectories))
        {
            if (f.Contains($"{Path.DirectorySeparatorChar}runs{Path.DirectorySeparatorChar}")) continue;
            var dest = Path.Combine(to, Path.GetRelativePath(from, f));
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            File.Copy(f, dest);
        }
    }
}
