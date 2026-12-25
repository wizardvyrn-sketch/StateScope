using System.Text.Json.Nodes;
using StateScope.Core.Accessibility;
using StateScope.Core.Android;
using StateScope.Core.Definitions;
using Xunit;

namespace StateScope.Core.Tests;

/// <summary>1.62A(adapter: android、spec 03 §3.1.6): 照合・窓の見分け・死に方・読み取りの計画・流れ(偽の adb と橋渡し)。</summary>
public class AndroidTests
{
    private const string Pkg = "com.example.reception";
    private const int On = BridgeNode.VisibleToUser | BridgeNode.Enabled;

    private static BridgeNode N(string? id, string cls, string? text = null, int st = On, int win = 1, IReadOnlyList<string>? anc = null, params BridgeNode[] kids) =>
        new("w" + win + "/" + (id ?? cls), id is null ? null : Pkg + ":id/" + id, cls, text, null, null, st, kids, win, anc);

    private static BridgeWindow W(int id, int type, string? pkg, string? title, int w, int h, BridgeNode? root, int layer = 0) =>
        new(id, type, layer, true, true, title, pkg, w, h, root);

    private static BridgeWindow SystemUi => W(9, BridgeWindow.TypeSystem, "com.android.systemui", null, 1080, 63, N(null, "android.widget.FrameLayout", win: 9), layer: 1);
    private static BridgeWindow AppMain => W(1, BridgeWindow.TypeApplication, Pkg, "Reception", 1080, 2274, N("root", "android.widget.FrameLayout"));
    private static BridgeWindow Dialog(string title = "Confirm") =>
        W(2, BridgeWindow.TypeApplication, Pkg, title, 900, 600, N(null, "android.widget.FrameLayout", win: 2, kids: N("message", "android.widget.TextView", "Register this ticket?", win: 2)));

    private static BridgeSnapshot Snap(string? activity = ".MainActivity", long seq = 0, params BridgeWindow[] wins) => new(wins, 1080, 2400, activity, seq);

    // ------------------------------------------------------------ 照合

    [Fact]
    public void Nodes_map_to_ax_with_short_ids_and_ancestor_paths()
    {
        Assert.Equal("btnOk", AndroidAx.ShortId(Pkg + ":id/btnOk"));
        Assert.Equal("submitTag", AndroidAx.ShortId("submitTag"));   // Compose の testTag は接頭なし
        Assert.Equal("", AndroidAx.ShortId(null));

        var ok = N("btnOk", "android.widget.Button", "OK", st: On | BridgeNode.Clickable, anc: ["root", "form"]);
        var ax = AndroidAx.ToAx(ok);
        Assert.Equal("root.form.btnOk", ax.Id);
        Assert.Equal("btnOk", ax.Key);
        Assert.Equal(AxRole.PushButton, ax.Role);
        Assert.Equal("OK", Ax.Read(ax, "text")!.GetValue<string>());
        Assert.True((bool)Ax.Read(ax, "enabled")!);

        Assert.Single(AndroidAx.Match([ok], "btnOk", null));
        Assert.Single(AndroidAx.Match([ok], "ok", new ElementDef { Id = Pkg + ":id/btnOk" }));          // 完全な資源の id でも
        Assert.Single(AndroidAx.Match([ok], "ok", new ElementDef { Id = "btnOk", Path = ["form"] }));
        Assert.Empty(AndroidAx.Match([ok], "ok", new ElementDef { Id = "btnOk", Path = ["other"] }));
        Assert.Single(AndroidAx.Match([ok], "ok", new ElementDef { Name = "OK" }));
        Assert.Empty(AndroidAx.Match([ok with { Flags = BridgeNode.Enabled }], "btnOk", null));       // 見えていない
    }

    [Fact]
    public void Roles_and_attributes_follow_the_class_and_flags()
    {
        var pw = N("pw", "android.widget.EditText", "secret", st: On | BridgeNode.Editable | BridgeNode.Password);
        var pax = AndroidAx.ToAx(pw);
        Assert.Equal(AxRole.PasswordText, pax.Role);
        Assert.Null(Ax.Read(pax, "text"));                    // パスワードの文字は読まない
        Assert.True((bool)Ax.Read(pax, "filled")!);

        var name = AndroidAx.ToAx(N("name", "android.widget.EditText", "Sato", st: On | BridgeNode.Editable));
        Assert.Equal("Sato", Ax.Read(name, "text")!.GetValue<string>());

        var check = AndroidAx.ToAx(N("agree", "android.widget.CheckBox", "Agree", st: On | BridgeNode.Checkable | BridgeNode.Checked));
        Assert.True((bool)Ax.Read(check, "checked")!);

        var list = AndroidAx.ToAx(N("list", "androidx.recyclerview.widget.RecyclerView", kids: [
            N(null, "android.widget.LinearLayout", st: On | BridgeNode.Clickable, kids: N("label", "android.widget.TextView", "A0001")),
            N(null, "android.widget.LinearLayout", st: On | BridgeNode.Clickable | BridgeNode.Selected)]));
        Assert.Equal(AxRole.List, list.Role);
        Assert.Equal(2, Ax.Read(list, "count")!.GetValue<int>());

        var spec = AndroidAx.Spec("list", null, ["count"]);
        Assert.True(spec.Deep);
        Assert.Equal("list", spec.Id);
        var byName = AndroidAx.Spec("ok", new ElementDef { Name = "OK" }, ["exists"]);
        Assert.Null(byName.Id);
        Assert.Equal("OK", byName.Name);
    }

    // ------------------------------------------------------------ 窓

    [Fact]
    public void Windows_are_split_into_main_dialogs_and_built_in_system_dialogs()
    {
        var normal = AndroidWindows.Classify(Snap(wins: [SystemUi, AppMain]), Pkg, null, []);
        Assert.Equal(1, normal.Main!.Id);
        Assert.Empty(normal.Dialogs);                       // システム UI は数えない

        // アプリのダイアログ: 下の窓は一覧から消える(S-17)
        var dlg = AndroidWindows.Classify(Snap(wins: [SystemUi, Dialog()]), Pkg, null, []);
        Assert.Null(dlg.Main);
        Assert.Equal("Confirm", dlg.Dialogs.Single().Id);
        var named = AndroidWindows.Classify(Snap(wins: [SystemUi, Dialog()]), Pkg, null, [new DialogRule { Id = "ConfirmTicket", Text = "Register" }]);
        Assert.Equal("ConfirmTicket", named.Dialogs.Single().Id);

        var perm = AndroidWindows.Classify(Snap(wins: [SystemUi, W(3, BridgeWindow.TypeApplication, "com.google.android.permissioncontroller", "Allow Reception to…", 1080, 900, N(null, "android.widget.FrameLayout", win: 3))]), Pkg, null, []);
        Assert.Equal(AndroidWindows.Permission, perm.Dialogs.Single().Id);

        var anr = AndroidWindows.Classify(Snap(wins: [SystemUi, AppMain, W(4, BridgeWindow.TypeSystem, null, "Reception isn't responding", 900, 500, null, 2)]), Pkg, null, []);
        Assert.Equal(AndroidWindows.Anr, anr.Dialogs.Single().Id);   // ルートが読めない(S-17)
        var anrRoot = new BridgeNode("w4/r", null, "android.widget.FrameLayout", null, null, null, On,
            [new BridgeNode("w4/w", "android:id/aerr_wait", "android.widget.Button", "Wait", null, null, On | BridgeNode.Clickable, [], 4),
             new BridgeNode("w4/c", "android:id/aerr_close", "android.widget.Button", "Close app", null, null, On | BridgeNode.Clickable, [], 4)], 4);
        var anrRead = AndroidWindows.Classify(Snap(wins: [SystemUi, W(4, BridgeWindow.TypeSystem, "android", "Reception isn't responding", 900, 500, anrRoot, 2)]), Pkg, null, []);
        Assert.Equal(AndroidWindows.Anr, anrRead.Dialogs.Single().Id);   // 木が読める ANR(A-1 の測定 9/9): aerr_wait があれば crash でなく anr

        var crashRoot = new BridgeNode("w5/r", null, "android.widget.FrameLayout", null, null, null, On,
            [new BridgeNode("w5/c", "android:id/aerr_close", "android.widget.Button", "Close app", null, null, On, [], 5)], 5);
        var crash = AndroidWindows.Classify(Snap(wins: [SystemUi, W(5, BridgeWindow.TypeSystem, "android", "Reception keeps stopping", 900, 500, crashRoot, 2)]), Pkg, null, []);
        Assert.Equal(AndroidWindows.Crash, crash.Dialogs.Single().Id);

        var popup = AndroidWindows.Classify(Snap(wins: [SystemUi, AppMain, W(6, BridgeWindow.TypeApplication, Pkg, null, 400, 300, N(null, "android.widget.ListView", win: 6), 1)]), Pkg, null, []);
        Assert.Equal(1, popup.Main!.Id);
        Assert.Empty(popup.Dialogs);
        Assert.Single(popup.Popups);                         // 題の無い小さな窓は Spinner の一覧など

        var other = AndroidWindows.Classify(Snap(wins: [SystemUi, W(7, BridgeWindow.TypeApplication, "com.android.launcher3", "Home", 1080, 2274, N(null, "x", win: 7))]), Pkg, null, []);
        Assert.Null(other.Main);
        Assert.Empty(other.Dialogs);

        // 窓の数が同じでも印は変わる(ダイアログが開いても窓は 2 つのまま、S-17)
        Assert.NotEqual(AndroidWindows.Signature(Snap(wins: [SystemUi, AppMain])), AndroidWindows.Signature(Snap(wins: [SystemUi, Dialog()])));
    }

    // ------------------------------------------------------------ 死に方

    [Fact]
    public void Death_is_classified_from_the_event_log()
    {
        string[] crash = ["12-19 10:00:00.000  500  520 I am_crash: [4321,0,com.example.reception,948485700,java.lang.RuntimeException,boom,MainActivity.java,42]",
                          "12-19 10:00:00.100  500  520 I am_proc_died: [0,4321,com.example.reception,900,19]"];
        Assert.Equal(("crashed", "crash"), AndroidDeath.Classify(crash, 4321, closedByUs: false));
        string[] stop = ["12-19 10:00:00.000  500  520 I am_kill : [0,4321,com.example.reception,0,stop com.example.reception]"];
        Assert.Equal("closed", AndroidDeath.Classify(stop, 4321, closedByUs: true).State);
        Assert.Equal("exited", AndroidDeath.Classify(stop, 4321, closedByUs: false).State);
        string[] died = ["12-19 10:00:00.000  500  520 I am_proc_died: [0,4321,com.example.reception,900,19]"];
        Assert.Equal(("crashed", "died without crash record"), AndroidDeath.Classify(died, 4321, false));
        Assert.Equal((null, null), AndroidDeath.Classify(died, 9999, false));   // 別のプロセスの行は見ない
        string[] anrClose = ["12-19 10:00:00.000  500  520 I am_anr  : [0,4321,com.example.reception,0,Input dispatching timed out]",
                             "12-19 10:00:06.000  500  520 I am_kill : [0,4321,com.example.reception,0,user request after error]"];
        Assert.Equal("crashed", AndroidDeath.Classify(anrClose, 4321, closedByUs: false).State);   // ANR のダイアログで閉じた(A-1 の測定)
        Assert.Contains("error dialog", AndroidDeath.Classify(anrClose, 4321, closedByUs: true).Reason);
        Assert.Equal((null, null), AndroidDeath.Classify([], 4321, false));
    }

    // ------------------------------------------------------------ 読み取りの計画

    [Fact]
    public void Read_plan_rereads_on_window_change_event_interval_or_failure()
    {
        var plan = new AndroidReadPlan();
        var a = Snap(wins: [SystemUi, AppMain]);
        var t = TimeSpan.FromSeconds(10);
        Assert.True(plan.ShouldRead(a, t));                                   // 初回
        plan.Read(a, t, ok: true);
        Assert.False(plan.ShouldRead(a, t + TimeSpan.FromMilliseconds(500)));  // 変化なし・1 秒未満
        Assert.True(plan.ShouldRead(Snap(wins: [SystemUi, Dialog()]), t + TimeSpan.FromMilliseconds(100)));   // 窓が変わった
        Assert.True(plan.ShouldRead(Snap(seq: 3, wins: [SystemUi, AppMain]), t + TimeSpan.FromMilliseconds(100)));   // 変化のイベント
        Assert.True(plan.ShouldRead(a, t + TimeSpan.FromSeconds(1)));          // 安全のための 1 秒
        plan.Read(a, t, ok: false);
        Assert.True(plan.ShouldRead(a, t + TimeSpan.FromMilliseconds(100)));   // 前の読みが失敗
    }

    [Fact]
    public void Bridge_setup_refuses_with_a_reason_when_it_cannot_install()
    {
        Assert.Equal(AndroidBridgeSetup.Step.Ready, AndroidBridgeSetup.Decide("auto", true, AndroidBridgeSetup.Protocol, false, "x.apk"));
        Assert.Equal(AndroidBridgeSetup.Step.Install, AndroidBridgeSetup.Decide("auto", false, null, true, "x.apk"));
        Assert.Equal(AndroidBridgeSetup.Step.Reinstall, AndroidBridgeSetup.Decide("auto", true, 0, true, "x.apk"));
        Assert.Contains("bridge not installed", Assert.Throws<InvalidOperationException>(() => AndroidBridgeSetup.Decide("off", false, null, true, "x.apk")).Message);
        Assert.Contains("version mismatch", Assert.Throws<InvalidOperationException>(() => AndroidBridgeSetup.Decide("off", true, 0, true, "x.apk")).Message);
        Assert.Contains("bridge APK not found", Assert.Throws<InvalidOperationException>(() => AndroidBridgeSetup.Decide("auto", false, null, false, "x.apk")).Message);
    }

    // ------------------------------------------------------------ 定義

    [Fact]
    public void Android_terminals_validate()
    {
        var d = DefinitionSet.Load(Path.Combine(Path.GetDirectoryName(CliTests.SampleDefs())!, "statescope-linux"));
        d.System.Terminals["phone"] = new TerminalDef { Agent = "local", Adapter = "android", Android = new AndroidDef { Serial = "emulator-5554", Package = Pkg } };
        d.Screens["phone"] = new ScreensDef
        {
            Terminal = "phone",
            Screens = [new ScreenRule { Id = "Top", Activity = @"\.MainActivity$" }],
            Dialogs = [new DialogRule { Id = "Confirm", Text = "Register" }],
            Elements = { ["ok"] = new ElementDef { Id = "ok", In = "Confirm" }, ["deny"] = new ElementDef { Id = "permission_deny_button", In = AndroidWindows.Permission },
                         ["row"] = new ElementDef { Name = "A0001", Exact = true } },
        };
        Assert.Empty(d.Validate());

        var t = d.System.Terminals["phone"];
        t.Android = new AndroidDef { Package = Pkg };
        Assert.Contains(d.Validate(), e => e.Contains("android needs serial (a running emulator) or avd"));
        t.Android = new AndroidDef { Avd = "Pixel_6", Package = "", Bridge = "maybe" };
        Assert.Contains(d.Validate(), e => e.Contains("android.package is required"));
        Assert.Contains(d.Validate(), e => e.Contains("android.bridge must be auto or off"));
        t.Android = null;
        Assert.Contains(d.Validate(), e => e.Contains("android terminal needs android"));
        t.Android = new AndroidDef { Serial = "emulator-5554", Package = Pkg };
        t.Launch = new LaunchDef { Path = "x" };
        Assert.Contains(d.Validate(), e => e.Contains("start the app from android.package (remove launch)"));
        t.Launch = null;

        d.Screens["phone"].Dialogs.Add(new DialogRule { Id = "system.mine", Title = "x" });
        Assert.Contains(d.Validate(), e => e.Contains("ids starting with 'system.' are built in"));
        d.Screens["phone"].Dialogs.RemoveAt(1);

        // activity と exact は android だけ、android: は android の端末だけ
        var web = d.System.Terminals.First(p => p.Value.Adapter == "web").Key;
        d.System.Terminals[web].Android = new AndroidDef { Serial = "s", Package = Pkg };
        d.Screens[web].Screens.Add(new ScreenRule { Id = "X", Activity = "y" });
        d.Screens[web].Elements["z"] = new ElementDef { Css = "#z", Exact = true };
        var errors = d.Validate();
        Assert.Contains(errors, e => e.Contains($"terminal '{web}': android is for android terminals"));
        Assert.Contains(errors, e => e.Contains($"screens/{web}: screen 'X': activity works with android terminals"));
        Assert.Contains(errors, e => e.Contains($"screens/{web}: element 'z': exact works with android terminals"));
    }

    // ------------------------------------------------------------ 流れ(偽の adb・橋渡し)

    private sealed class FakeAdb : IAdb
    {
        public readonly List<string> Calls = [];
        public int? Pid = 4321;
        public string EventLog = "", Release = "16\n";
        public string StartOut = "Status: ok\nLaunchState: COLD\n";
        public Action? OnStart;
        public Task<AdbResult> RunAsync(IReadOnlyList<string> args, TimeSpan timeout)
        {
            string line = string.Join(' ', args);
            Calls.Add(line);
            if (line.EndsWith("version.release")) return Ok(Release);
            if (line.EndsWith("version.sdk")) return Ok("36\n");
            if (line.Contains("resolve-activity")) return Ok($"priority=0\n{Pkg}/.MainActivity\n");
            if (line.Contains("am start")) { OnStart?.Invoke(); return Ok(StartOut); }
            if (line.Contains("pidof")) return Ok(Pid?.ToString() ?? "");
            if (line.StartsWith("logcat")) return Ok(EventLog);
            return Ok("");
        }
        private static Task<AdbResult> Ok(string s) => Task.FromResult(new AdbResult(0, s, ""));
    }

    private sealed class FakeBridge : IBridge
    {
        public BridgeSnapshot Windows = Snap(wins: [SystemUi, AppMain]);
        public Func<IReadOnlyList<BridgeFindSpec>, Dictionary<string, List<BridgeNode>>> Hits = _ => [];
        public BridgeActResult NextAct = new(true, null, null);
        public readonly List<(string Ref, string Action, string? Text, int MaxUp)> Acts = [];
        public int FindCalls, WindowsCalls;
        public bool Timeout;
        public Task<BridgeSnapshot> WindowsAsync(TimeSpan t) { WindowsCalls++; return Timeout ? throw new TimeoutException() : Task.FromResult(Windows); }
        public Func<IReadOnlyList<BridgeFindSpec>, JsonObject> Request = BridgeJson.FindRequest;
        public Task<Dictionary<string, List<BridgeNode>>> FindAsync(IReadOnlyList<BridgeFindSpec> specs, TimeSpan t)
        {
            if (Timeout) throw new TimeoutException();
            FindCalls++;
            // 1.63C: 本物と同じく、要求の JSON を作り、橋渡し(Java の org.json)の読み方で読み、橋渡しの当て方で候補を絞る
            // (1.63B までは型のままの探し方を受け取り、"id": null の不具合をすり抜けた)
            var wire = JsonNode.Parse(Request(specs).ToJsonString())!["specs"]!.AsArray().Select(n => n!.AsObject()).ToList();
            var candidates = Hits(specs);
            var result = new Dictionary<string, List<BridgeNode>>();
            foreach (var w in wire)
            {
                string key = OrgJson.OptString(w, "key", "")!;
                string? id = OrgJson.OptString(w, "id", null), name = OrgJson.OptString(w, "name", null);
                result[key] = candidates.GetValueOrDefault(key, []).Where(n => id is not null
                    ? AndroidAx.ShortId(n.ResId ?? "") == id
                    : name is not null && (string.Equals(name, n.Text, StringComparison.OrdinalIgnoreCase) || string.Equals(name, n.Desc, StringComparison.OrdinalIgnoreCase))).ToList();
            }
            return Task.FromResult(result);
        }
        public Task<BridgeSnapshot> TreeAsync(TimeSpan t) => Task.FromResult(Windows);
        public Task<BridgeActResult> ActAsync(string r, string a, string? text, int maxUp, TimeSpan t) { Acts.Add((r, a, text, maxUp)); return Task.FromResult(NextAct); }
        public Task<bool> BackAsync(TimeSpan t) => Task.FromResult(true);
    }

    private static (AndroidSession S, FakeAdb Adb, FakeBridge Bridge, Func<TimeSpan, TimeSpan> Advance) Session(ScreensDef? screens = null, string[]? watch = null)
    {
        var adb = new FakeAdb();
        var bridge = new FakeBridge();
        var now = TimeSpan.Zero;
        screens ??= new ScreensDef
        {
            Terminal = "phone",
            Screens = [new ScreenRule { Id = "Top", Activity = @"\.MainActivity$" }],
            Elements = { ["row"] = new ElementDef { Name = "A0001" }, ["exactRow"] = new ElementDef { Name = "A0001", Exact = true } },
        };
        var s = new AndroidSession(new AndroidDef { Serial = "emulator-5554", Package = Pkg }, screens, watch ?? ["number.text", "btnOk.enabled"], adb, () => bridge, () => now);
        bridge.Hits = specs => specs.ToDictionary(x => x.Key, x => x.Key switch
        {
            "number" => new List<BridgeNode> { N("number", "android.widget.TextView", "A0001", anc: ["root"]) },
            "btnOk" => new List<BridgeNode> { N("btnOk", "android.widget.Button", "OK", st: On | BridgeNode.Clickable, anc: ["root"]) },
            "row" or "exactRow" => new List<BridgeNode> { N("label", "android.widget.TextView", "A0001", anc: ["root", "list"]) },
            _ => new List<BridgeNode>(),
        });
        return (s, adb, bridge, d => now += d);
    }

    [Fact]
    public async Task Launch_observe_and_reread_only_when_needed()
    {
        var (s, adb, bridge, advance) = Session();
        var r = await s.LaunchAsync();
        Assert.Equal("running", s.State);
        Assert.Equal(4321, r["pid"]!.GetValue<int>());
        Assert.Equal("Android 16 (API 36)", (string?)r["device"]);   // 1.69A
        var (s2, adb2, _, _) = Session();
        adb2.Release = "";
        Assert.Null((await s2.LaunchAsync())["device"]);
        Assert.Contains(adb.Calls, c => c == $"shell am start -W -n {Pkg}/.MainActivity");
        Assert.True(adb.Calls.IndexOf($"shell am force-stop {Pkg}") < adb.Calls.FindIndex(c => c.Contains("am start")));   // 前の起動を止めてから

        var o = s.Observe();
        Assert.Equal("Top", o.Screen);
        Assert.Equal("A0001", o.Values["number.text"]!.GetValue<string>());
        Assert.True((bool)o.Values["btnOk.enabled"]!);
        Assert.Equal(1, bridge.FindCalls);

        advance(TimeSpan.FromMilliseconds(100));
        s.Observe();
        Assert.Equal(1, bridge.FindCalls);                  // 窓もイベントも変わらず 1 秒未満: 参照要素は読み直さない
        bridge.Windows = bridge.Windows with { EventSeq = 1 };
        s.Observe();
        Assert.Equal(2, bridge.FindCalls);                  // 変化のイベント
        advance(TimeSpan.FromSeconds(1));
        s.Observe();
        Assert.Equal(3, bridge.FindCalls);                  // 安全のための 1 秒
    }

    [Fact]
    public async Task A_dialog_hides_the_main_window_values_and_screen_are_kept()
    {
        var (s, _, bridge, _) = Session();
        await s.LaunchAsync();
        s.Observe();
        bridge.Windows = Snap(wins: [SystemUi, Dialog()]);
        bridge.Hits = specs => specs.ToDictionary(x => x.Key, _ => new List<BridgeNode>());   // 下の窓の要素は見つからない
        var o = s.Observe();
        Assert.Equal("Confirm", o.Dialog);
        Assert.Equal("Top", o.Screen);
        Assert.Equal("A0001", o.Values["number.text"]!.GetValue<string>());   // 消えたのでなく読めないだけ
        Assert.Null(o.Values["ui.blocked"]);

        // 主ウィンドウの要素の操作は「ダイアログが開いている」で待ち、上限で理由つきの誤り
        var e = await Assert.ThrowsAsync<InvalidOperationException>(() => s.ActAsync("click", "btnOk", null, TimeSpan.FromMilliseconds(250)));
        Assert.Contains("dialog 'Confirm' is open", e.Message);
        Assert.Empty(bridge.Acts);
    }

    [Fact]
    public async Task Clicks_report_the_ancestor_and_exact_does_not_climb()
    {
        var (s, _, bridge, _) = Session();
        await s.LaunchAsync();
        bridge.NextAct = new BridgeActResult(true, 2, null);
        var r = await s.ActAsync("click", "row", null, TimeSpan.FromSeconds(1));
        Assert.Equal(2, r.ViaAncestor);
        Assert.Equal(AndroidSession.MaxAncestors, bridge.Acts[^1].MaxUp);

        bridge.NextAct = new BridgeActResult(false, null, null);
        var e = await Assert.ThrowsAsync<InvalidOperationException>(() => s.ActAsync("click", "exactRow", null, TimeSpan.FromSeconds(1)));
        Assert.Contains("element does not accept click", e.Message);   // 座標のタップに替えない
        Assert.Equal(0, bridge.Acts[^1].MaxUp);

        e = await Assert.ThrowsAsync<InvalidOperationException>(() => s.ActAsync("type", "number", "x", TimeSpan.FromSeconds(1)));
        Assert.Contains("does not accept text", e.Message);
        e = await Assert.ThrowsAsync<InvalidOperationException>(() => s.ActAsync("swipe", "row", null, TimeSpan.FromSeconds(1)));
        Assert.Contains("not supported on android terminals", e.Message);
        e = await Assert.ThrowsAsync<InvalidOperationException>(() => s.ActAsync("click", "missing", null, TimeSpan.FromMilliseconds(200)));
        Assert.Contains("element missing not found", e.Message);
    }

    [Fact]
    public async Task A_blocked_main_window_and_list_rows()
    {
        var (s, _, bridge, _) = Session(watch: ["number.text", "list.count"]);
        await s.LaunchAsync();
        bridge.Hits = specs => specs.ToDictionary(x => x.Key, x => x.Key switch
        {
            "number" => new List<BridgeNode> { N("number", "android.widget.TextView", "A0001") },
            "list" => new List<BridgeNode> { N("list", "androidx.recyclerview.widget.RecyclerView", kids: [N(null, "android.widget.TextView", "Row 0")]) with { Rows = 300 } },
            _ => new List<BridgeNode>(),
        });
        var o = s.Observe();
        Assert.Equal(300, o.Values["list.count"]!.GetValue<int>());   // 見えている 1 行でなく collectionInfo の行数
        int finds = bridge.FindCalls;
        bridge.Windows = Snap(wins: [SystemUi, AppMain with { Root = null, Blocked = true }]);
        o = s.Observe();
        Assert.True((bool)o.Values["ui.blocked"]!);                     // 主スレッドが止まったアプリ: 要素を読まない
        Assert.Equal(finds, bridge.FindCalls);
        Assert.Equal("A0001", o.Values["number.text"]!.GetValue<string>());
    }

    [Fact]
    public async Task A_read_timeout_marks_the_ui_blocked_and_keeps_values()
    {
        var (s, _, bridge, _) = Session();
        await s.LaunchAsync();
        s.Observe();
        bridge.Timeout = true;
        var o = s.Observe();
        Assert.True((bool)o.Values["ui.blocked"]!);
        Assert.Equal("A0001", o.Values["number.text"]!.GetValue<string>());
        Assert.Equal("Top", o.Screen);
        bridge.Timeout = false;
        Assert.Null(s.Observe().Values["ui.blocked"]);
    }

    [Fact]
    public async Task Process_end_is_classified_and_close_is_closed()
    {
        var (s, adb, _, advance) = Session();
        await s.LaunchAsync();
        adb.Pid = null;
        adb.EventLog = "12-19 10:00:00.000  500  520 I am_crash: [4321,0,com.example.reception,0,java.lang.RuntimeException,boom,A.java,1]\n";
        advance(TimeSpan.FromSeconds(2));
        Assert.Equal("crashed", s.Observe().Values["process.state"]!.GetValue<string>());

        adb.Pid = 5555;
        await s.LaunchAsync();
        await s.CloseAsync();
        Assert.Equal("closed", s.State);
        Assert.Equal("closed", s.Observe().Values["process.state"]!.GetValue<string>());
        await s.CloseAsync();                                 // 2 回目は何もしない
        Assert.Equal("closed", s.State);

        await s.LaunchAsync();
        await s.KillAsync();
        Assert.Equal("crashed", s.State);                     // 故障の注入
    }

    [Fact]
    public async Task Launch_fails_with_a_reason()
    {
        var (_, adb, bridge, _) = Session();
        adb.Pid = null;
        var s = new AndroidSession(new AndroidDef { Serial = "s", Package = Pkg, Ready = "300ms" }, new ScreensDef { Terminal = "phone" }, [], adb, () => bridge);
        var e = await Assert.ThrowsAsync<TimeoutException>(() => s.LaunchAsync());
        Assert.Contains("the process did not start", e.Message);
        Assert.Equal("notStarted", s.State);
        Assert.Equal($"shell am force-stop {Pkg}", adb.Calls[^1]);          // 途中まで起きたアプリを残さない

        adb.Pid = 4321;
        bridge.Windows = Snap(wins: [SystemUi]);                              // 主ウィンドウが出ない
        await Assert.ThrowsAsync<TimeoutException>(() => s.LaunchAsync());
        Assert.Equal("notStarted", s.State);
        Assert.Equal("notStarted", s.Observe().Values["process.state"]!.GetValue<string>());
    }

    // ------------------------------------------------------------ 1.63B(手元確認の直し)

    [Fact]
    public async Task Bridge_is_connected_before_launch_and_the_launched_activity_fills_the_gap()
    {
        var (s, adb, bridge, _) = Session();
        int callsAtStart = -1;
        adb.OnStart = () => callsAtStart = bridge.WindowsCalls;
        adb.StartOut = $"Status: ok\nLaunchState: COLD\nActivity: {Pkg}/.MainActivity\nTotalTime: 812\n";
        bridge.Windows = Snap(activity: null, wins: [SystemUi, AppMain]);   // 起動直後: 橋渡しはまだ Activity を知らない
        await s.LaunchAsync();
        Assert.True(callsAtStart >= 1);   // am start より前に橋渡しへつないだ
        Assert.Equal("Top", s.Observe().Screen);   // am start -W の Activity で画面が決まる

        // 橋渡しが知れば、そちらが勝つ(別の Activity へ移ったあとに古い起動 Activity を使わない)
        bridge.Windows = Snap(activity: $"{Pkg}.DetailActivity", seq: 1, wins: [SystemUi, AppMain]);
        Assert.Null(s.Observe().Screen);
    }

    [Theory]
    [InlineData("Status: ok\nActivity: com.example.reception/.MainActivity\n", "com.example.reception.MainActivity")]
    [InlineData("Activity: com.example.reception/com.example.ui.Main\r\n", "com.example.ui.Main")]
    [InlineData("Status: ok\nLaunchState: COLD\n", null)]
    [InlineData("Activity: broken/\n", null)]
    public void Launched_activity_is_read_from_am_start(string output, string? want) =>
        Assert.Equal(want, AndroidAx.LaunchedActivity(output));

    [Fact]
    public void Name_matching_ignores_case_but_ids_do_not()
    {
        // Material のボタンは textAllCaps で "GREET" を返す(1.63A の手元確認) [仮案-95]
        var greet = N("btnGreet", "android.widget.Button", "GREET", st: On | BridgeNode.Clickable);
        Assert.Single(AndroidAx.Match([greet], "greet", new ElementDef { Name = "Greet" }));
        Assert.Empty(AndroidAx.Match([greet], "x", new ElementDef { Name = "Greeting" }));
        Assert.Empty(AndroidAx.Match([greet], "x", new ElementDef { Id = "BTNGREET" }));
        Assert.Equal("GREET", AndroidAx.ToAx(greet).Name);   // 値は表示のまま
    }

    [Fact]
    public void Back_is_a_navigation_step_for_android_terminals_only()
    {
        var d = DefinitionSet.Load(Path.Combine(Path.GetDirectoryName(CliTests.SampleDefs())!, "statescope-linux"));
        d.System.Terminals["phone"] = new TerminalDef { Agent = "local", Adapter = "android", Android = new AndroidDef { Serial = "emulator-5554", Package = Pkg } };
        d.Screens["phone"] = new ScreensDef { Terminal = "phone", Screens = [new ScreenRule { Id = "Top", Activity = @"\.MainActivity$" }] };
        var web = d.System.Terminals.First(p => p.Value.Adapter == "web").Key;
        d.Scenarios.Add(new ScenarioDef { Scenario = "back-ok", Steps = [new StepDef { On = "phone", Do = new ActionDef { Back = true } }] });
        Assert.Empty(d.Validate());
        Assert.Equal("phone: back", StateScope.Core.Judging.Judge.Label(d.Scenarios[^1].Steps[0]));

        d.Scenarios.Add(new ScenarioDef { Scenario = "back-bad", Steps = [
            new StepDef { On = "phone", Do = new ActionDef { Back = true, Click = "ok" } },
            new StepDef { On = web, Do = new ActionDef { Back = true } }] });
        var errors = d.Validate();
        Assert.Contains(errors, e => e.Contains("write back alone"));
        Assert.Contains(errors, e => e.Contains($"back works only on android terminals ('{web}' is web)"));
    }

    // ------------------------------------------------------------ 1.63C(再確認の直し)

    /// <summary>Android の org.json の optString: キーが無ければ既定、JSON の null は文字 "null"(橋渡しが受け取るとおり)。</summary>
    private static class OrgJson
    {
        public static string? OptString(JsonObject o, string key, string? fallback) =>
            !o.TryGetPropertyValue(key, out var v) ? fallback : v is null ? "null" : v.ToString();
    }

    [Fact]
    public void Find_request_omits_missing_values()
    {
        var req = BridgeJson.FindRequest([new BridgeFindSpec("greet", null, "Greet", false), new BridgeFindSpec("btn", "btn_greet", null, true)]);
        var specs = req["specs"]!.AsArray();
        Assert.False(specs[0]!.AsObject().ContainsKey("id"));      // "id": null は橋渡しで id "null" になる
        Assert.False(specs[0]!.AsObject().ContainsKey("deep"));
        Assert.Equal("Greet", specs[0]!["name"]!.GetValue<string>());
        Assert.False(specs[1]!.AsObject().ContainsKey("name"));
        Assert.True(specs[1]!["deep"]!.GetValue<bool>());
        Assert.False(BridgeJson.ActRequest("w1/0", "click", null, 3).ContainsKey("value"));
        Assert.Equal("x", BridgeJson.ActRequest("w1/0", "set_text", "x", 0)["value"]!.GetValue<string>());
    }

    [Fact]
    public async Task Name_elements_are_found_through_the_wire_format()
    {
        // 1.63B の再確認の不具合: 要求に "id": null を書くと、name: の要素は橋渡しで見つからない(40/40)
        var (s, _, bridge, _) = Session(watch: ["row.exists", "number.text"]);
        await s.LaunchAsync();
        var o = s.Observe();
        Assert.True(o.Values["row.exists"]!.GetValue<bool>());
        Assert.Equal("A0001", o.Values["number.text"]!.GetValue<string>());

        // 古い書き方(null のキーを書く)では、偽の橋渡しも本物と同じく見つけない = この試験は不具合を捕まえる
        var (s2, _, bridge2, _) = Session(watch: ["row.exists"]);
        bridge2.Request = specs => new JsonObject { ["op"] = "find", ["specs"] = new JsonArray(specs.Select(x => (JsonNode?)new JsonObject { ["key"] = x.Key, ["id"] = x.Id, ["name"] = x.Name, ["deep"] = x.Deep }).ToArray()) };
        await s2.LaunchAsync();
        Assert.False(s2.Observe().Values["row.exists"]!.GetValue<bool>());
    }

    [Fact]
    public void Read_plan_rereads_every_poll_for_a_second_after_a_window_change()
    {
        // API 33 の back の直後: 新しい画面の要素がまだ読めない読みのあと、次のイベントか 1 秒後まで読み直さず 0.7 秒の未定義になった
        var plan = new AndroidReadPlan();
        var list = Snap(activity: ".RvActivity", seq: 5, wins: [SystemUi, AppMain]);
        var form = Snap(activity: ".ScenarioActivity", seq: 5, wins: [SystemUi, AppMain]);
        var t = TimeSpan.Zero;
        plan.Read(list, t, ok: true);
        Assert.False(plan.ShouldRead(list, t + TimeSpan.FromMilliseconds(100)));   // 変わらなければ読まない
        t += TimeSpan.FromMilliseconds(200);
        Assert.True(plan.ShouldRead(form, t));
        plan.Read(form, t, ok: true);                                                 // 移った直後の読み(要素はまだ無いかもしれない)
        Assert.True(plan.ShouldRead(form, t + TimeSpan.FromMilliseconds(100)));      // 同じ印・同じ seq でも読み直す
        plan.Read(form, t + TimeSpan.FromMilliseconds(100), ok: true);
        Assert.True(plan.ShouldRead(form, t + TimeSpan.FromMilliseconds(900)));
        plan.Read(form, t + TimeSpan.FromMilliseconds(900), ok: true);
        Assert.False(plan.ShouldRead(form, t + TimeSpan.FromMilliseconds(1100)));    // 1 秒を過ぎたら元の決まり
        plan.Reset();
        plan.Read(form, t, ok: true);
        Assert.False(plan.InFollowUp(t));                                             // 最初の読みは「変わった」に数えない
    }

    // ------------------------------------------------------------ 1.63E(画面の移り変わり)

    private static (AndroidSession S, FakeBridge Bridge, List<string> Log, Action<int> Advance) TransitionSession()
    {
        var adb = new FakeAdb();
        var bridge = new FakeBridge();
        var now = TimeSpan.Zero;
        var log = new List<string>();
        var screens = new ScreensDef
        {
            Terminal = "phone",
            Screens = [new ScreenRule { Id = "Form", Activity = @"ScenarioActivity$" }, new ScreenRule { Id = "List", Activity = @"RvActivity$" }],
        };
        var s = new AndroidSession(new AndroidDef { Serial = "emulator-5554", Package = Pkg }, screens, ["txt_confirmed.text"], adb, () => bridge, () => now, log.Add);
        bridge.Windows = Snap(activity: $"{Pkg}.ScenarioActivity", wins: [SystemUi, AppMain]);
        bridge.Hits = specs => specs.ToDictionary(x => x.Key, x => new List<BridgeNode> { N("txt_confirmed", "android.widget.TextView", "confirmed") });
        return (s, bridge, log, ms => now += TimeSpan.FromMilliseconds(ms));
    }

    private static BridgeWindow ListMain => W(3, BridgeWindow.TypeApplication, Pkg, "Reception", 1080, 2274, N("rv", "androidx.recyclerview.widget.RecyclerView", win: 3));

    [Fact]
    public async Task Screen_and_values_are_held_while_the_new_window_waits_for_its_activity()
    {
        var (s, bridge, log, advance) = TransitionSession();
        await s.LaunchAsync();
        var o = s.Observe();
        Assert.Equal("Form", o.Screen);
        Assert.Equal("confirmed", o.Values["txt_confirmed.text"]!.GetValue<string>());

        // btn_next の後: Form の窓が消え、新しい窓(id 3)が出たが、Activity の出来事はまだ = 1.63D の再確認の 0.5〜0.6 秒の未定義
        bridge.Windows = Snap(activity: $"{Pkg}.ScenarioActivity", seq: 1, wins: [SystemUi, ListMain]);
        bridge.Hits = _ => [];
        advance(150);
        o = s.Observe();
        Assert.Equal("Form", o.Screen);
        Assert.Equal("confirmed", o.Values["txt_confirmed.text"]!.GetValue<string>());   // 保つ(消えたのでなく、移っている途中)
        Assert.Contains(log, l => l.Contains("the main window changed before the activity"));
        advance(400);
        Assert.Equal("confirmed", s.Observe().Values["txt_confirmed.text"]!.GetValue<string>());

        // 新しい Activity が届けば、すぐに新しい画面を読む
        bridge.Windows = Snap(activity: $"{Pkg}.RvActivity", seq: 2, wins: [SystemUi, ListMain]);
        advance(100);
        o = s.Observe();
        Assert.Equal("List", o.Screen);
        Assert.False(o.Values.TryGetValue("txt_confirmed.text", out var v) && v is not null);   // 読み直して、無い
    }

    [Fact]
    public async Task A_recreated_window_of_the_same_activity_is_accepted_after_a_second()
    {
        var (s, bridge, log, advance) = TransitionSession();
        await s.LaunchAsync();
        s.Observe();
        // 同じ Activity が窓を作り直した(回転など)まま Activity は替わらない: 1 秒は保ち、その後は今の窓を読む(黙って保ち続けない)
        bridge.Windows = Snap(activity: $"{Pkg}.ScenarioActivity", seq: 1, wins: [SystemUi, ListMain]);
        bridge.Hits = _ => [];
        advance(100);
        Assert.Equal("confirmed", s.Observe().Values["txt_confirmed.text"]!.GetValue<string>());
        advance(1000);
        var o = s.Observe();
        Assert.Equal("Form", o.Screen);
        Assert.False(o.Values.TryGetValue("txt_confirmed.text", out var v) && v is not null);
        Assert.Contains(log, l => l.Contains("reading it as the same screen"));

        // ダイアログで主ウィンドウが隠れる間は、移り変わりに数えない(主ウィンドウが無い)
        bridge.Windows = Snap(activity: $"{Pkg}.ScenarioActivity", seq: 2, wins: [SystemUi, Dialog()]);
        advance(100);
        Assert.Equal("Form", s.Observe().Screen);
        Assert.Single(log, l => l.Contains("the main window changed before the activity"));
    }
}
