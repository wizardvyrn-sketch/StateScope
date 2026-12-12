using StateScope.Core.Definitions;
using StateScope.Core.Judging;
using StateScope.Core.Protocol;

namespace StateScope.Core.Tests;

/// <summary>
/// 1.44A: モーダルの下を押さない(D-0)・隠れた主ウィンドウを見失わない(D-3)。エージェントの Win32 / UIA の部分は S-11 の対象で確かめる。
/// ここは Core の規則(隠れた主ウィンドウを保つか、window.state の値、検証)だけ。
/// </summary>
public class HiddenMainTests
{
    [Fact]
    public void A_hidden_main_window_is_kept_while_nothing_else_or_only_a_named_dialog_can_be_the_main_window()
    {
        Assert.True(ScreenResolver.KeepHiddenMain(alive: true, candidate: false, candidateIsNamedDialog: false));  // 隠れただけ(トレイに入れた)
        Assert.True(ScreenResolver.KeepHiddenMain(alive: true, candidate: true, candidateIsNamedDialog: true));    // ログインの窓(S-11 の M-3)
        Assert.False(ScreenResolver.KeepHiddenMain(alive: true, candidate: true, candidateIsNamedDialog: false));  // 隠して残すスプラッシュから本当の主ウィンドウへ
        Assert.False(ScreenResolver.KeepHiddenMain(alive: false, candidate: false, candidateIsNamedDialog: false)); // 窓が破棄された
        Assert.False(ScreenResolver.KeepHiddenMain(alive: false, candidate: true, candidateIsNamedDialog: true));
    }

    [Fact]
    public void Window_state_prefers_hidden_then_minimized_then_maximized()
    {
        Assert.Equal("normal", WindowKinds.State(visible: true, minimized: false, maximized: false));
        Assert.Equal("minimized", WindowKinds.State(visible: true, minimized: true, maximized: false));
        Assert.Equal("maximized", WindowKinds.State(visible: true, minimized: false, maximized: true));
        Assert.Equal("hidden", WindowKinds.State(visible: false, minimized: true, maximized: false));
        Assert.All(new[] { "normal", "minimized", "maximized", "hidden" }, s => Assert.Contains(s, WindowKinds.States));
    }

    [Fact]
    public void Window_state_is_validated_on_uia_terminals_only_with_known_values()
    {
        var d = DefinitionSet.Load(CliTests.SampleDefs());
        d.Model.Terminals["reception"].States["Home"].Expect["window.state"] = ExpectValue.Exactly("normal");
        var errors = d.Validate();
        Assert.DoesNotContain(errors, e => e.Contains("window"));

        d.Model.Terminals["reception"].States["Home"].Expect["window.state"] = ExpectValue.Exactly("iconic");
        d.Model.Terminals["reception"].Forbidden.Add(new ForbiddenDef { Expect = new() { ["window.title"] = ExpectValue.Exactly("x") } });
        d.Model.Terminals["admin"].States["Ready"].Expect["window.state"] = ExpectValue.Exactly("normal");
        errors = d.Validate();
        Assert.Contains(errors, e => e.Contains("model: reception.Home: window.state: 'iconic' is not a window state (normal / minimized / maximized / hidden)"));
        Assert.Contains(errors, e => e.Contains("model: reception: forbidden: window.title: window has only the attribute state"));
        Assert.Contains(errors, e => e.Contains("model: admin.Ready: window.state: window.state is read only on uia terminals ('admin' is web)"));
    }

    [Fact]
    public void Element_names_read_by_the_agent_itself_are_reserved()
    {
        var d = DefinitionSet.Load(CliTests.SampleDefs());
        d.Screens["reception"].Elements["window"] = new ElementDef { Id = "mainWindow" };
        d.Screens["reception"].Elements["ui"] = new ElementDef { Id = "ui" };
        var errors = d.Validate();
        Assert.Contains(errors, e => e == "screens/reception: element name 'window' is reserved (window.* is read by the agent)");
        Assert.Contains(errors, e => e == "screens/reception: element name 'ui' is reserved (ui.* is read by the agent)");
    }

    [Fact]
    public void Window_and_ui_values_do_not_make_the_agent_expect_a_probe()
    {
        var c = new TerminalConfig { Name = "t", Adapter = "uia", Screens = new ScreensDef { Terminal = "t" }, Watch = ["window.state", "ui.blocked"] };
        Assert.False(ProbeHint.Expected(c, new Dictionary<string, System.Text.Json.Nodes.JsonNode?>()));
    }
}
