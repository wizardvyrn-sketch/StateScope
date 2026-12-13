using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Threading;

namespace StateScope.Probe;

/// <summary>
/// 対象アプリから、外から読めない画面 ID や内部状態をエージェントへ申告する(concept §5.4)。
/// <code>
/// StateProbe.Screen("OrderEdit");
/// StateProbe.Report("cart.count", cart.Count);
/// StateProbe.Event("order.saved", ("id", order.Id));
/// </code>
/// 約束: 対象アプリの動きを変えない。例外を投げず、待たせない。エージェントがいなければ何もしない(U-4)。
/// 送信は背景のスレッドが行う。同じマシンのエージェントへ名前付きパイプ <c>statescope-probe</c> で、1行1件の JSON を送る
/// (環境変数 <c>STATESCOPE_PROBE_PIPE</c> があればその名前。エージェントが起動したアプリには、エージェントが自分のパイプの名前を入れる。1.12A)。
/// つながったら、それまでに申告した最新の画面と値をまとめて送り直す(エージェントが後から起動しても届く)。
/// <para>
/// 有効になる条件(1.34A、U-1。Python・Node のプローブと同じ規則): 環境変数 <c>STATESCOPE_PROBE</c> が
/// <c>0</c> なら無効、<c>1</c> なら有効(手で起動したアプリを <c>run --attach</c> / <c>check --attach</c> で使うとき)、
/// <c>auto</c> か未設定なら <c>STATESCOPE_PROBE_PIPE</c> があるとき(エージェントが起動したとき)だけ有効。
/// ふだんの起動ではどのパイプにもつながない。値を作るのに手間がかかるときは <see cref="Enabled"/> で省ける。
/// 終わるとき(ProcessExit・未処理の例外)は、つながっていて送り残しがあれば最大 0.5 秒だけ送り切りを待つ。
/// </para>
/// </summary>
public static class StateProbe
{
    public const string PipeName = "statescope-probe";

    /// <summary>有効か(1.34A)。起動時に環境変数と OS で決まり、動作中は変わらない。</summary>
    public static readonly bool Enabled = ReadEnabled();

    /// <summary>エージェントのパイプにつながっているか(参考。申告はつながりを待たない)。</summary>
    public static bool Connected => Enabled && _connected;

    private static volatile bool _connected;
    private static bool _busy; // 書き出し中(Lock で守る)
    private static readonly TimeSpan ExitFlush = TimeSpan.FromMilliseconds(500);

    /// <summary>STATESCOPE_PROBE の値 → "off" / "on" / "auto"(それ以外の値と未設定は auto)。</summary>
    internal static string Mode(string? value)
    {
        var v = (value ?? "").Trim();
        return v == "0" ? "off" : v == "1" ? "on" : "auto";
    }

    /// <param name="supported">Windows か Linux か(1.53A: Linux でも名前付きパイプ = Unix ソケットでつなぐ。3 つのプローブで同じ規則)。</param>
    internal static bool Decide(string mode, string? pipeEnv, bool supported) =>
        supported && (mode == "on" || (mode == "auto" && !string.IsNullOrWhiteSpace(pipeEnv)));

    private static bool ReadEnabled()
    {
        try
        {
            return Decide(Mode(Environment.GetEnvironmentVariable("STATESCOPE_PROBE")), Environment.GetEnvironmentVariable("STATESCOPE_PROBE_PIPE"),
                System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(System.Runtime.InteropServices.OSPlatform.Windows)
                || System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(System.Runtime.InteropServices.OSPlatform.Linux));
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// 待ち行列の行がパイプに書き込まれるまで待つ(1.34A)。書けたら true。無効・未接続・時間切れなら false
    /// (未接続ならすぐ false: 値はつながったときに送り直し、出来事は捨てる決まりなので、待っても届かない)。
    /// </summary>
    public static bool Flush(TimeSpan timeout)
    {
        try
        {
            if (!Enabled || !_connected) return false;
            Signal.Set();
            var end = DateTime.UtcNow + timeout;
            lock (Lock)
            {
                while (_connected && (Pending.Count > 0 || _busy))
                {
                    var left = end - DateTime.UtcNow;
                    if (left <= TimeSpan.Zero) return false;
                    Monitor.Wait(Lock, left);
                }
                return _connected;
            }
        }
        catch
        {
            return false;
        }
    }

    private static void FlushAtExit()
    {
        try
        {
            bool busy;
            lock (Lock) busy = _connected && (Pending.Count > 0 || _busy);
            if (busy) Flush(ExitFlush);
        }
        catch
        {
        }
    }

    /// <summary>実際につなぐパイプの名前: 環境変数 STATESCOPE_PROBE_PIPE、無ければ <see cref="PipeName"/>(1.12A)。</summary>
    public static readonly string ActivePipeName = ReadPipeName();

    private static string ReadPipeName()
    {
        try
        {
            var v = Environment.GetEnvironmentVariable("STATESCOPE_PROBE_PIPE");
            return string.IsNullOrWhiteSpace(v) ? PipeName : v.Trim();
        }
        catch
        {
            return PipeName; // 約束: 例外を投げない
        }
    }
    private const int MaxQueue = 1000;

    private static readonly object Lock = new object();
    private static readonly Queue<string> Pending = new Queue<string>();
    private static readonly Dictionary<string, string> Latest = new Dictionary<string, string>(StringComparer.Ordinal);
    private static readonly AutoResetEvent Signal = new AutoResetEvent(false);
    private static string? _screenLine;
    private static Thread? _thread;

    /// <summary>今の画面 ID を申告する。画面判定ルールより優先される。null で申告を取り消す。</summary>
    public static void Screen(string? screenId)
    {
        try
        {
            string line = "{\"screen\":" + Json(screenId) + "}";
            lock (Lock) _screenLine = line;
            Enqueue(line);
        }
        catch
        {
            // 申告の失敗は対象アプリに影響させない
        }
    }

    /// <summary>内部状態の値を申告する。キーはモデルの expect と同じ形(例: "cart.count")。値は真偽、数、文字列、null。</summary>
    public static void Report(string key, object? value)
    {
        try
        {
            if (string.IsNullOrEmpty(key)) return;
            string line = "{\"key\":" + Json(key) + ",\"value\":" + Value(value) + "}";
            lock (Lock) Latest[key] = line;
            Enqueue(line);
        }
        catch
        {
        }
    }

    /// <summary>
    /// 起きたこと(出来事)を値つきで申告する(1.5A)。例: <c>StateProbe.Event("ticket.issued", ("number", n))</c>。
    /// 値は真偽、数、文字列、null。モデルの events に書いた名前だけがエージェントから記録に送られる。
    /// 値と違い、つながったときに送り直さない(エージェントがいない間の出来事は残らない)。
    /// </summary>
    public static void Event(string name, params (string Key, object? Value)[] fields)
    {
        try
        {
            if (string.IsNullOrEmpty(name)) return;
            var sb = new StringBuilder("{\"event\":").Append(Json(name)).Append(",\"data\":{");
            for (int i = 0; i < (fields?.Length ?? 0); i++)
            {
                if (i > 0) sb.Append(',');
                sb.Append(Json(fields![i].Key ?? "")).Append(':').Append(Value(fields[i].Value));
            }
            Enqueue(sb.Append("}}").ToString());
        }
        catch
        {
        }
    }

    private static Action<string>? _onCommand;
    private static Thread? _commandThread;

    /// <summary>
    /// エージェントからの命令の受け口を登録する(1.31A)。シナリオの <c>do: { probe: "key return" }</c> の文が、背景のスレッドから渡される。
    /// 登録したときだけ命令用のパイプ(<c>&lt;パイプ名&gt;.cmd</c>)につなぐ。受け口では画面を直接いじらず、
    /// 対象の入力の経路(UI のスレッドへの投函 <c>Dispatcher.BeginInvoke</c> など)に積むだけにする。知らない命令は無視する。
    /// 受け口の例外は握りつぶす(約束: 対象アプリに影響させない)。null で外す。
    /// </summary>
    public static void OnCommand(Action<string>? handler)
    {
        try
        {
            if (!Enabled) return;
            lock (Lock)
            {
                _onCommand = handler;
                if (handler != null && _commandThread == null)
                {
                    _commandThread = new Thread(CommandLoop) { IsBackground = true, Name = "StateScope.Probe.Commands" };
                    _commandThread.Start();
                }
            }
        }
        catch
        {
        }
    }

    private static void CommandLoop()
    {
        while (true)
        {
            try
            {
                if (_onCommand == null) { Thread.Sleep(2000); continue; }
                using var pipe = new NamedPipeClientStream(".", ActivePipeName + ".cmd", PipeDirection.In);
                try
                {
                    pipe.Connect(100);
                }
                catch
                {
                    Thread.Sleep(2000);
                    continue;
                }
                using var reader = new StreamReader(pipe, new UTF8Encoding(false));
                string? line;
                while ((line = reader.ReadLine()) != null)
                {
                    var cmd = CommandText(line);
                    var handler = _onCommand;
                    if (cmd == null || handler == null) continue;
                    try { handler(cmd); } catch { }
                }
            }
            catch
            {
            }
            Thread.Sleep(1000);
        }
    }

    /// <summary>命令の行 <c>{"cmd":"…","id":12}</c> から cmd の文字列を取り出す(依存を増やさないための小さな読み取り)。読めなければ null。</summary>
    internal static string? CommandText(string line)
    {
        int i = line.IndexOf("\"cmd\"", StringComparison.Ordinal);
        if (i < 0) return null;
        i = line.IndexOf(':', i + 5);
        if (i < 0) return null;
        while (++i < line.Length && char.IsWhiteSpace(line[i])) { }
        if (i >= line.Length || line[i] != '"') return null;
        var sb = new StringBuilder();
        for (i++; i < line.Length; i++)
        {
            char c = line[i];
            if (c == '"') return sb.ToString();
            if (c != '\\') { sb.Append(c); continue; }
            if (++i >= line.Length) return null;
            switch (line[i])
            {
                case 'n': sb.Append('\n'); break;
                case 'r': sb.Append('\r'); break;
                case 't': sb.Append('\t'); break;
                case 'b': sb.Append('\b'); break;
                case 'f': sb.Append('\f'); break;
                case 'u':
                    if (i + 4 >= line.Length) return null;
                    sb.Append((char)Convert.ToInt32(line.Substring(i + 1, 4), 16));
                    i += 4;
                    break;
                default: sb.Append(line[i]); break; // \" \\ \/
            }
        }
        return null;
    }

    private static void Enqueue(string line)
    {
        if (!Enabled) return;
        lock (Lock)
        {
            if (Pending.Count >= MaxQueue) Pending.Dequeue(); // あふれたら古いものから捨てる(最新はつながったときに送り直す)
            Pending.Enqueue(line);
            if (_thread == null)
            {
                _thread = new Thread(Loop) { IsBackground = true, Name = "StateScope.Probe" };
                _thread.Start();
                // 1.34A: 終わるときに送り残しを最大 0.5 秒だけ送る(つながっているときだけ)
                AppDomain.CurrentDomain.ProcessExit += (_, _) => FlushAtExit();
                AppDomain.CurrentDomain.UnhandledException += (_, _) => FlushAtExit();
            }
        }
        Signal.Set();
    }

    private static void Loop()
    {
        NamedPipeClientStream? pipe = null;
        StreamWriter? writer = null;
        while (true)
        {
            try
            {
                Signal.WaitOne(2000);
                if (pipe == null || !pipe.IsConnected)
                {
                    _connected = false;
                    writer = null;
                    pipe?.Dispose();
                    pipe = new NamedPipeClientStream(".", ActivePipeName, PipeDirection.Out, PipeOptions.Asynchronous);
                    try
                    {
                        pipe.Connect(100);
                    }
                    catch
                    {
                        pipe.Dispose();
                        pipe = null;
                        Thread.Sleep(2000);
                        continue;
                    }
                    writer = new StreamWriter(pipe, new UTF8Encoding(false)) { AutoFlush = false, NewLine = "\n" };
                    List<string> resend;
                    lock (Lock)
                    {
                        Pending.Clear();
                        resend = new List<string>(Latest.Values);
                        if (_screenLine != null) resend.Insert(0, _screenLine);
                    }
                    foreach (var l in resend) writer.WriteLine(l);
                    writer.Flush();
                    _connected = true;
                }

                while (true)
                {
                    string line;
                    lock (Lock)
                    {
                        if (Pending.Count == 0) break;
                        line = Pending.Dequeue();
                        _busy = true;
                    }
                    writer!.WriteLine(line);
                }
                writer!.Flush();
                lock (Lock)
                {
                    _busy = false;
                    Monitor.PulseAll(Lock); // Flush の待ちを起こす
                }
            }
            catch
            {
                try { pipe?.Dispose(); } catch { }
                pipe = null;
                writer = null;
                lock (Lock)
                {
                    _connected = false;
                    _busy = false;
                    Monitor.PulseAll(Lock);
                }
                Thread.Sleep(1000);
            }
        }
    }

    private static string Value(object? v)
    {
        switch (v)
        {
            case null: return "null";
            case bool b: return b ? "true" : "false";
            case string s: return Json(s);
            case byte or sbyte or short or ushort or int or uint or long or ulong:
                return Convert.ToString(v, CultureInfo.InvariantCulture)!;
            case float or double or decimal:
                return Convert.ToDouble(v, CultureInfo.InvariantCulture).ToString("R", CultureInfo.InvariantCulture);
            case Enum e: return Json(e.ToString());
            default: return Json(Convert.ToString(v, CultureInfo.InvariantCulture));
        }
    }

    private static string Json(string? s)
    {
        if (s == null) return "null";
        var sb = new StringBuilder(s.Length + 2).Append('"');
        foreach (char c in s)
        {
            switch (c)
            {
                case '"': sb.Append("\\\""); break;
                case '\\': sb.Append("\\\\"); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\t': sb.Append("\\t"); break;
                default:
                    if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4"));
                    else sb.Append(c);
                    break;
            }
        }
        return sb.Append('"').ToString();
    }
}
