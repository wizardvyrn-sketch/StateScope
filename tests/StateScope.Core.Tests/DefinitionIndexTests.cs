using StateScope.Core.Definitions;
using StateScope.Host;

namespace StateScope.Core.Tests;

/// <summary>1.50A: 定義の索引(statescope export --index、spec 04 §4.5.1)。</summary>
public class DefinitionIndexTests
{
    private static IndexDoc Sample() => DefinitionIndex.Build(DefinitionSet.Load(CliTests.SampleDefs()));

    [Fact]
    public void The_index_lists_every_terminal_with_its_states_and_resolved_like_copies()
    {
        var doc = Sample();
        Assert.Equal(DefinitionIndex.Format, doc.Format);
        Assert.Equal(AppInfo.Version, doc.Tool);
        var reception = doc.Terminals.Single(t => t.Name == "reception");
        var reception2 = doc.Terminals.Single(t => t.Name == "reception2");
        Assert.Equal("reception", reception2.Like);
        Assert.Equal(reception.States.Select(s => s.Name), reception2.States.Select(s => s.Name));   // like: で写したモデル
        var sent = reception.States.Single(s => s.Name == "Sent");
        Assert.Equal(["lblNumber.value"], sent.ExpectKeys);
        Assert.Equal(["lblNumber"], sent.Elements);
        var editing = reception.States.Single(s => s.Name == "Editing");
        Assert.Contains(editing.Actions!, a => a.Ops.Any(o => o.Kind == "click" && o.Element == "btnSubmit"));
        Assert.Contains(reception.Events, e => e.Name == "issued" && e.Probe == "ticket.issued");
        Assert.Contains(reception.Dialogs, h => h.Name == "Notice" && h.Kind == "do" && h.Ops!.Single().Element == "noticeLater");
        var db = doc.Terminals.Single(t => t.Name == "db");
        Assert.Equal("/api/tickets", db.Http!.UrlPath);          // データ源の API のパス(ホストは書かない)
        Assert.Contains("waiting.items", db.Data!);
    }

    [Fact]
    public void Elements_without_a_selector_are_marked_implicit_and_uia_ones_use_the_key_as_automation_id()
    {
        var reception = Sample().Terminals.Single(t => t.Name == "reception");
        var submit = reception.Elements.Single(e => e.Key == "btnSubmit");
        Assert.True(submit.Implicit == true || submit.Id is not null);
        Assert.All(reception.Elements.Where(e => e.Implicit == true), e => Assert.Equal(e.Key, e.Id));
        Assert.DoesNotContain(reception.Elements, e => e.Key is "window" or "ui" or "process");
    }

    [Fact]
    public void Scenario_steps_keep_their_order_parallel_paths_and_sync()
    {
        var steps = Sample().Scenarios.Single(s => s.Id == "concurrent-register").Steps;
        var par = steps.Where(s => s.Path.Contains('.')).ToList();
        Assert.Equal(2, par.Count);
        Assert.All(par, s => Assert.True(s.Sync));
        Assert.All(par, s => Assert.Equal("btnSubmit", s.Ops!.Single().Element));
        Assert.Equal(["reception", "reception2"], par.Select(s => s.On!));
        var last = steps.Last(s => s.Reach is not null);
        Assert.Equal("display", last.Reach!.Terminal);
        Assert.Equal(["lstWaiting.count"], last.Reach.ExpectKeys);
    }

    [Fact]
    public void Reaches_say_when_they_give_up_early_and_scenarios_their_stop_on_failure()
    {
        // 1.60A: ほかの道具(追跡の台帳の道具の照合)が「この機能を使うシナリオ」を選べるように
        var idx = Sample();
        var restart = idx.Scenarios.Single(s => s.Id == "server-restart");
        Assert.Contains(restart.Steps, st => st.Reach?.GiveUpAfter == "12s");
        Assert.All(idx.Scenarios.Where(s => s.Id != "server-restart").SelectMany(s => s.Steps), st => Assert.Null(st.Reach?.GiveUpAfter));
        Assert.All(idx.Scenarios, s => Assert.Null(s.StopOnFailure));   // サンプルはどれも書いていない(既定の true)
        var json = DefinitionIndex.ToJson(idx);
        Assert.Contains("\"giveUpAfter\": \"12s\"", json);
        Assert.DoesNotContain("stopOnFailure", json);                  // 書いていなければ出さない
    }

    [Fact]
    public void Constraints_name_the_terminal_elements_they_read()
    {
        var c = Sample().Constraints.First(c => c.When.Enters == "Sent" && c.When.Terminal == "reception" && c.Then.Terminal == "display");
        Assert.Contains("reception.lblNumber", c.Refs);
        Assert.Contains("display.lstWaiting", c.Refs);
    }

    [Fact]
    public void The_index_holds_no_input_values_launch_arguments_or_absolute_paths_and_is_stable()
    {
        string json = DefinitionIndex.ToJson(Sample());
        Assert.DoesNotContain("テスト 太郎", json);           // register の type の値
        Assert.DoesNotContain("同時 一郎", json);
        Assert.DoesNotContain("--urls", json);              // 起動の引数
        Assert.DoesNotContain("token", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(CliTests.SampleDefs().Replace('\\', '/'), json.Replace("\\\\", "/"));
        Assert.DoesNotContain("localhost", json);           // URL はパスだけ
        Assert.Equal(json, DefinitionIndex.ToJson(Sample()));   // 時刻を含まない: 同じ定義なら同じ内容
    }

    [Fact]
    public void Export_needs_the_index_flag_and_writes_the_file()
    {
        var o = new StringWriter();
        var e = new StringWriter();
        Assert.Equal(Cli.ExitUsage, Cli.Run(["export", CliTests.SampleDefs()], o, e));
        Assert.Contains("--index", e.ToString());

        string file = Path.Combine(Path.GetTempPath(), $"statescope-index-{Guid.NewGuid():N}.json");
        try
        {
            o = new StringWriter();
            Assert.Equal(Cli.ExitOk, Cli.Run(["export", CliTests.SampleDefs(), "--index", "--out", file], o, new StringWriter()));
            Assert.StartsWith("index: ", o.ToString());
            Assert.Contains("\"format\": \"statescope-index/1\"", File.ReadAllText(file));
        }
        finally { File.Delete(file); }
    }
}

/// <summary>1.51A(Linux 対応 L-1): 画面の要る端末だけが、エージェントの「画面が操作できるか」の事前診断を要る。</summary>
public class LinuxPreflightTests
{
    [Fact]
    public void Only_terminals_that_read_a_screen_need_an_interactive_desktop()
    {
        var sample = DefinitionSet.Load(CliTests.SampleDefs());
        Assert.True(Runner.NeedsDesktop(sample.System, "local"));     // uia の受付・表示がある

        string linux = Path.Combine(Path.GetDirectoryName(CliTests.SampleDefs())!, "statescope-linux");
        var d = DefinitionSet.Load(linux);
        Assert.Empty(d.Validate());
        Assert.False(Runner.NeedsDesktop(d.System, "local"));         // ログ・データ源・headless の web だけ
        d.System.Terminals["admin"].Launch!.Headless = false;
        Assert.True(Runner.NeedsDesktop(d.System, "local"));          // 画面を出す web は要る
    }
}
