using System.Runtime.InteropServices;

namespace StateScope.Agent;

/// <summary>
/// 画面の維持(1.28A、spec 02 §2.3、[仮案-54])。<c>--keep-awake</c> のとき、エージェントが動いている間ずっと
/// OS の電源の要求(ディスプレイが要る・システムが要る)を出し、無操作によるディスプレイの電源オフとスリープ、
/// それに続く画面のロックを止める。疑似の入力は使わない(対象アプリに入って判定を変えうる。組織のポリシーの
/// 無操作のロックを回避しない)。要求を出せなくても例外は投げず、ログに警告を出すだけ(試験は続けられる)。
/// </summary>
sealed class KeepAwake : IDisposable
{
    public const string Reason = "StateScope agent: keeping the display on for UI Automation tests";

    private IntPtr _request;

    private KeepAwake(IntPtr request) => _request = request;

    /// <summary>要求を出す。出せなければ null(ログに警告)。</summary>
    public static KeepAwake? Start()
    {
        try
        {
            var context = new ReasonContext { Version = PowerRequestContextVersion, Flags = PowerRequestContextSimpleString, SimpleReasonString = Reason };
            IntPtr request = PowerCreateRequest(ref context);
            if (request == IntPtr.Zero || request == InvalidHandle)
            {
                AgentLog.Warn($"keep-awake: cannot create a power request (error {Marshal.GetLastWin32Error()}); the display may turn off or lock");
                return null;
            }
            if (!PowerSetRequest(request, PowerRequestType.DisplayRequired) || !PowerSetRequest(request, PowerRequestType.SystemRequired))
            {
                AgentLog.Warn($"keep-awake: cannot set the power request (error {Marshal.GetLastWin32Error()}); the display may turn off or lock");
                CloseHandle(request);
                return null;
            }
            AgentLog.Info("keep-awake on: display and system kept on while the agent runs (no synthetic input; a lock enforced by policy still applies)");
            return new KeepAwake(request);
        }
        catch (Exception e)
        {
            AgentLog.Warn($"keep-awake: {e.GetType().Name}: {e.Message}");
            return null;
        }
    }

    public void Dispose()
    {
        if (_request == IntPtr.Zero) return;
        try
        {
            PowerClearRequest(_request, PowerRequestType.DisplayRequired);
            PowerClearRequest(_request, PowerRequestType.SystemRequired);
            CloseHandle(_request);
            AgentLog.Info("keep-awake off");
        }
        catch { }
        _request = IntPtr.Zero;
    }

    // --- Win32 (kernel32) ---
    private const uint PowerRequestContextVersion = 0;
    private const uint PowerRequestContextSimpleString = 0x1;
    private static readonly IntPtr InvalidHandle = new(-1);

    private enum PowerRequestType { DisplayRequired = 0, SystemRequired = 1 }

    /// <summary>REASON_CONTEXT(POWER_REQUEST_CONTEXT_SIMPLE_STRING のときは、共用体の先頭の文字列だけを読む)。</summary>
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ReasonContext
    {
        public uint Version;
        public uint Flags;
        [MarshalAs(UnmanagedType.LPWStr)] public string SimpleReasonString;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr PowerCreateRequest(ref ReasonContext context);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PowerSetRequest(IntPtr request, PowerRequestType requestType);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PowerClearRequest(IntPtr request, PowerRequestType requestType);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);
}
