using System.Diagnostics;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using StateScope.Core.Android;
using StateScope.Core.Definitions;

namespace StateScope.Agent;

/// <summary>
/// 1.62A(adapter: android、spec 03 §3.1.6): adb の呼び出し。adb は利用者が入れる(Android SDK の platform-tools、同梱しない)。
/// 場所: 環境変数 STATESCOPE_ADB → ANDROID_HOME / ANDROID_SDK_ROOT の platform-tools → PATH の adb。
/// ログには命令の種類・終了コード・時間だけ(引数の文字・画面の値は書かない、09)。
/// </summary>
sealed class Adb : IAdb
{
    private readonly string? _serial;
    public Adb(string? serial) => _serial = serial;

    public static string Tool(string name, string envVar, string sdkSub)
    {
        if (Environment.GetEnvironmentVariable(envVar) is { Length: > 0 } p) return p;
        string exe = OperatingSystem.IsWindows() ? name + ".exe" : name;
        foreach (var root in new[] { Environment.GetEnvironmentVariable("ANDROID_HOME"), Environment.GetEnvironmentVariable("ANDROID_SDK_ROOT") })
            if (root is { Length: > 0 } && File.Exists(Path.Combine(root, sdkSub, exe))) return Path.Combine(root, sdkSub, exe);
        return name;
    }

    public static string AdbPath => Tool("adb", "STATESCOPE_ADB", "platform-tools");

    private ProcessStartInfo Info(IReadOnlyList<string> args)
    {
        var psi = new ProcessStartInfo(AdbPath) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        if (_serial is not null) { psi.ArgumentList.Add("-s"); psi.ArgumentList.Add(_serial); }
        foreach (var a in args) psi.ArgumentList.Add(a);
        return psi;
    }

    private Process Start(IReadOnlyList<string> args)
    {
        try { return Process.Start(Info(args)) ?? throw new InvalidOperationException("adb did not start"); }
        catch (System.ComponentModel.Win32Exception)
        {
            throw new InvalidOperationException($"adb not found (install Android SDK platform-tools; set ANDROID_HOME or STATESCOPE_ADB)");
        }
    }

    public async Task<AdbResult> RunAsync(IReadOnlyList<string> args, TimeSpan timeout)
    {
        using var p = Start(args);
        var outTask = p.StandardOutput.ReadToEndAsync();
        var errTask = p.StandardError.ReadToEndAsync();
        using var cts = new CancellationTokenSource(timeout);
        try { await p.WaitForExitAsync(cts.Token); }
        catch (OperationCanceledException)
        {
            try { p.Kill(true); } catch (InvalidOperationException) { }
            AgentLog.Warn($"adb {Kind(args)} timed out after {timeout.TotalSeconds:0}s");
            throw new TimeoutException($"adb {Kind(args)} timed out");
        }
        var r = new AdbResult(p.ExitCode, await outTask, await errTask);
        if (r.ExitCode != 0) AgentLog.Info($"adb {Kind(args)} exit {r.ExitCode}");
        if (r.Stderr.Contains("device", StringComparison.Ordinal) && r.Stderr.Contains("not found", StringComparison.Ordinal))
            throw new InvalidOperationException($"no device {_serial ?? "(default)"} (is the emulator running? adb devices)");
        return r;
    }

    /// <summary>標準出力をバイトのまま(画面の画像)。</summary>
    public async Task<byte[]> BytesAsync(IReadOnlyList<string> args, TimeSpan timeout)
    {
        using var p = Start(args);
        using var ms = new MemoryStream();
        using var cts = new CancellationTokenSource(timeout);
        try
        {
            await p.StandardOutput.BaseStream.CopyToAsync(ms, cts.Token);
            await p.WaitForExitAsync(cts.Token);
        }
        catch (OperationCanceledException)
        {
            try { p.Kill(true); } catch (InvalidOperationException) { }
            throw new TimeoutException($"adb {Kind(args)} timed out");
        }
        return ms.ToArray();
    }

    /// <summary>続けて動かす adb(橋渡しの instrumentation)。</summary>
    public Process StartLong(IReadOnlyList<string> args) => Start(args);

    /// <summary>ログに書く命令の種類(最初の 2 語まで。値は書かない)。</summary>
    private static string Kind(IReadOnlyList<string> args) =>
        string.Join(' ', args.Take(args.Count > 1 && args[0] == "shell" ? 2 : 1));
}

/// <summary>
/// 1.62A: エミュレータの中の橋渡し(テスト用 APK、UiAutomation)への接続(検討 §3.3・§9.5)。導入・起動(am instrument)・adb forward・合言葉。
/// 1 行 1 件の JSON。応答は 1 回で書かれる(S-17: 2 回に分けると遅延 ACK で遅くなる)、こちらも TCP_NODELAY。
/// 時限を超えた呼び出しの後は接続を捨てる(遅れて来た応答で次の要求と取り違えないため)。次の呼び出しでつなぎ直す。
/// </summary>
sealed class BridgeClient : IBridge, IDisposable
{
    private const int DevicePort = 7720;
    private readonly Adb _adb;
    private readonly AndroidDef _def;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private Process? _instrument;
    private TcpClient? _tcp;
    private StreamReader? _reader;
    private StreamWriter? _writer;
    private int _localPort;
    private bool _checked;

    public BridgeClient(Adb adb, AndroidDef def) { _adb = adb; _def = def; }

    public static string ApkPath => Environment.GetEnvironmentVariable("STATESCOPE_BRIDGE_APK") is { Length: > 0 } p ? p
        : Path.Combine(AppContext.BaseDirectory, "tools", "android", "statescope-bridge.apk");

    private async Task<bool> InstalledAsync()
    {
        var r = await _adb.RunAsync(["shell", "pm", "list", "packages", AndroidBridgeSetup.Package], TimeSpan.FromSeconds(20));
        return r.Stdout.Split('\n').Any(l => l.Trim() == "package:" + AndroidBridgeSetup.Package);
    }

    private async Task InstallAsync()
    {
        AgentLog.Info("android: installing the bridge");
        var r = await _adb.RunAsync(["install", "-r", "-t", ApkPath], TimeSpan.FromSeconds(120));
        if ((r.Stdout + r.Stderr).Contains("INSTALL_FAILED_UPDATE_INCOMPATIBLE", StringComparison.Ordinal))
        {
            // 別の鍵で作った橋渡しが入っている(橋渡しは PC ごとの鍵で作る): 消してから入れる。対象のアプリには触れない
            AgentLog.Info("android: the installed bridge was signed with another key; reinstalling it");
            await _adb.RunAsync(["uninstall", AndroidBridgeSetup.Package], TimeSpan.FromSeconds(60));
            r = await _adb.RunAsync(["install", "-t", ApkPath], TimeSpan.FromSeconds(120));
        }
        if (r.ExitCode != 0 || !r.Stdout.Contains("Success", StringComparison.Ordinal))
            throw new InvalidOperationException("bridge install failed: " + (r.Stdout + r.Stderr).Trim().Split('\n').LastOrDefault());
    }

    private async Task ConnectAsync(bool afterReinstall = false)
    {
        Drop();
        if (!_checked)
        {
            bool installed = await InstalledAsync();
            var step = AndroidBridgeSetup.Decide(_def.Bridge, installed, installed ? AndroidBridgeSetup.Protocol : null, File.Exists(ApkPath), ApkPath);
            if (step != AndroidBridgeSetup.Step.Ready) await InstallAsync();
            _checked = true;
        }
        string token = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        if (_instrument is null || _instrument.HasExited)
        {
            _instrument?.Dispose();
            _instrument = _adb.StartLong(["shell", "am", "instrument", "-w", "-e", "port", DevicePort.ToString(), "-e", "token", token,
                AndroidBridgeSetup.Package + "/.Bridge"]);
            _instrument.OutputDataReceived += (_, e) => { if (e.Data?.Contains("UiAutomation", StringComparison.Ordinal) == true) AgentLog.Warn("android: bridge: UiAutomation is used by another client (stop uiautomator / Appium)"); };
            _instrument.BeginOutputReadLine();
            _instrument.BeginErrorReadLine();
            _token = token;
            await Task.Delay(500);
        }
        var fwd = await _adb.RunAsync(["forward", "tcp:0", "tcp:" + DevicePort], TimeSpan.FromSeconds(10));
        if (!int.TryParse(fwd.Stdout.Trim(), out _localPort)) throw new InvalidOperationException("adb forward failed: " + fwd.Stderr.Trim());
        var sw = Stopwatch.StartNew();
        while (true)
        {
            try
            {
                _tcp = new TcpClient { NoDelay = true };
                await _tcp.ConnectAsync("127.0.0.1", _localPort);
                var s = _tcp.GetStream();
                _reader = new StreamReader(s, new UTF8Encoding(false));
                _writer = new StreamWriter(s, new UTF8Encoding(false)) { AutoFlush = false, NewLine = "\n" };
                var hello = await SendRawAsync(new JsonObject { ["op"] = "hello", ["token"] = _token }, TimeSpan.FromSeconds(5));
                int? protocol = hello["protocol"]?.GetValue<int>();
                if (protocol != AndroidBridgeSetup.Protocol)
                {
                    var step = AndroidBridgeSetup.Decide(_def.Bridge, true, protocol, File.Exists(ApkPath), ApkPath);
                    if (step != AndroidBridgeSetup.Step.Reinstall || afterReinstall)
                        throw new InvalidOperationException($"bridge protocol mismatch (bridge {protocol?.ToString() ?? "?"}, agent {AndroidBridgeSetup.Protocol}" + (afterReinstall ? "; still wrong after reinstall)" : "; reinstall the bridge)"));
                    // Reinstall once, then connect again in the same call (1.63B: the first run after a reinstall no longer aborts).
                    AgentLog.Warn($"android: bridge protocol {protocol?.ToString() ?? "?"} != {AndroidBridgeSetup.Protocol}; reinstalling and reconnecting");
                    Drop(); StopInstrument(); await InstallAsync();
                    await ConnectAsync(afterReinstall: true);
                    return;
                }
                AgentLog.Info($"android: bridge connected (port {_localPort})");
                return;
            }
            catch (Exception e) when (e is SocketException or IOException or TimeoutException)
            {
                Drop();
                if (sw.Elapsed > TimeSpan.FromSeconds(15) || _instrument?.HasExited == true)
                    throw new InvalidOperationException($"bridge did not answer ({e.GetType().Name}; is the bridge installed? is another UiAutomation client running?)");
                await Task.Delay(300);
            }
        }
    }

    private string? _token;

    private async Task<JsonNode> SendRawAsync(JsonObject req, TimeSpan timeout)
    {
        using var cts = new CancellationTokenSource(timeout);
        try
        {
            await _writer!.WriteLineAsync(req.ToJsonString().AsMemory(), cts.Token);
            await _writer.FlushAsync(cts.Token);
            var line = await _reader!.ReadLineAsync(cts.Token) ?? throw new IOException("bridge closed the connection");
            var reply = JsonNode.Parse(line) ?? throw new IOException("bridge sent an empty reply");
            if (reply["ok"]?.GetValue<bool>() != true) throw new InvalidOperationException("bridge: " + (reply["error"]?.GetValue<string>() ?? "error"));
            return reply;
        }
        catch (OperationCanceledException)
        {
            Drop();
            throw new TimeoutException($"bridge {req["op"]} timed out after {timeout.TotalSeconds:0}s");
        }
    }

    private async Task<JsonNode> CallAsync(JsonObject req, TimeSpan timeout)
    {
        await _gate.WaitAsync();
        try
        {
            if (_tcp is not { Connected: true }) await ConnectAsync();
            try { return await SendRawAsync(req, timeout); }
            catch (IOException) { Drop(); await ConnectAsync(); return await SendRawAsync(req, timeout); }   // つなぎ直して 1 回だけやり直す
        }
        finally { _gate.Release(); }
    }

    public async Task<BridgeSnapshot> WindowsAsync(TimeSpan timeout) => BridgeJson.Snapshot(await CallAsync(new JsonObject { ["op"] = "windows", ["pkg"] = _def.Package }, timeout));
    public async Task<BridgeSnapshot> TreeAsync(TimeSpan timeout) => BridgeJson.Snapshot(await CallAsync(new JsonObject { ["op"] = "tree", ["pkg"] = _def.Package }, timeout));

    public async Task<Dictionary<string, List<BridgeNode>>> FindAsync(IReadOnlyList<BridgeFindSpec> specs, TimeSpan timeout)
    {
        var arr = new JsonArray(specs.Select(s => (JsonNode?)new JsonObject { ["key"] = s.Key, ["id"] = s.Id, ["name"] = s.Name, ["deep"] = s.Deep }).ToArray());
        return BridgeJson.Hits(await CallAsync(new JsonObject { ["op"] = "find", ["specs"] = arr }, timeout));
    }

    public async Task<BridgeActResult> ActAsync(string nodeRef, string action, string? text, int maxUp, TimeSpan timeout) =>
        BridgeJson.Act(await CallAsync(new JsonObject { ["op"] = "act", ["ref"] = nodeRef, ["action"] = action, ["value"] = text, ["max_up"] = maxUp }, timeout));

    public async Task<bool> BackAsync(TimeSpan timeout) =>
        (await CallAsync(new JsonObject { ["op"] = "back" }, timeout))["performed"]?.GetValue<bool>() ?? false;

    private void Drop()
    {
        _reader?.Dispose(); _writer?.Dispose(); _tcp?.Dispose();
        _reader = null; _writer = null; _tcp = null;
    }

    private void StopInstrument()
    {
        try { if (_instrument is { HasExited: false }) _instrument.Kill(true); } catch (InvalidOperationException) { }
        _instrument?.Dispose();
        _instrument = null;
    }

    public void Dispose()
    {
        Drop();
        StopInstrument();
        if (_localPort > 0) try { _adb.RunAsync(["forward", "--remove", "tcp:" + _localPort], TimeSpan.FromSeconds(5)).Wait(5000); } catch (Exception) { }
    }
}

/// <summary>1.62A: avd を書いた端末のエミュレータ(窓なし)。起動したものだけ止める。</summary>
sealed class EmulatorHost : IDisposable
{
    private Process? _emulator;

    public static async Task<string> StartAsync(string avd, EmulatorHost owner)
    {
        var before = await DevicesAsync();
        string emu = Adb.Tool("emulator", "STATESCOPE_EMULATOR", "emulator");
        var psi = new ProcessStartInfo(emu) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in new[] { "-avd", avd, "-no-window", "-no-audio", "-no-boot-anim", "-no-snapshot-save" }) psi.ArgumentList.Add(a);
        try { owner._emulator = Process.Start(psi); }
        catch (System.ComponentModel.Win32Exception) { throw new InvalidOperationException("emulator not found (install Android SDK emulator; set ANDROID_HOME or STATESCOPE_EMULATOR)"); }
        owner._emulator?.BeginOutputReadLine();
        owner._emulator?.BeginErrorReadLine();
        AgentLog.Info("android: emulator starting");
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed < TimeSpan.FromSeconds(180))
        {
            if (owner._emulator?.HasExited == true) throw new InvalidOperationException($"emulator exited during start (code {owner._emulator.ExitCode}; does AVD '{avd}' exist?)");
            foreach (var serial in (await DevicesAsync()).Except(before))
            {
                var boot = await new Adb(serial).RunAsync(["shell", "getprop", "sys.boot_completed"], TimeSpan.FromSeconds(10));
                if (boot.Stdout.Trim() == "1") { AgentLog.Info($"android: emulator ready ({serial}, {sw.Elapsed.TotalSeconds:0}s)"); return serial; }
            }
            await Task.Delay(1000);
        }
        throw new TimeoutException($"emulator did not boot within 180s (AVD '{avd}')");
    }

    private static async Task<List<string>> DevicesAsync()
    {
        var r = await new Adb(null).RunAsync(["devices"], TimeSpan.FromSeconds(10));
        return r.Stdout.Split('\n').Skip(1).Select(l => l.Split('\t')).Where(p => p.Length == 2 && p[1].Trim() == "device").Select(p => p[0].Trim()).ToList();
    }

    public void Dispose()
    {
        try { if (_emulator is { HasExited: false }) _emulator.Kill(true); } catch (InvalidOperationException) { }
        _emulator?.Dispose();
    }
}
