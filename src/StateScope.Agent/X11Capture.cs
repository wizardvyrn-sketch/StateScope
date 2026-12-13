using System.Runtime.InteropServices;
using System.Text;
using StateScope.Core.Imaging;

namespace StateScope.Agent;

/// <summary>
/// 1.56A(Linux の証拠の画像、試作 S-15): X11 の上の対象のプロセス(とその子孫)の窓を、libxcb(MIT/X11 のライセンス、OS のもの。同梱しない)の
/// P/Invoke で PNG に撮る。合成の入力は使わない(読むだけの X の要求)。窓は _NET_WM_PID で見分け、
/// どこから撮るか(ルート / 窓そのもの)は Core の <see cref="CaptureSource"/>、画素の変換と PNG は Core の <see cref="Pixels"/> / <see cref="Png"/>。
/// DISPLAY が無い・つながらない・libxcb が無い・扱えない画素の形のときは画像なし(理由を 1 回だけエージェントのログに)。
/// Wayland のそのままの窓は X11 に出ないので写らない(Linux の検討 L-4)。
/// </summary>
static class X11Capture
{
    private static readonly HashSet<string> Warned = new(StringComparer.Ordinal);

    public sealed record Shot(string Title, byte[] Png);

    /// <param name="owns">窓の _NET_WM_PID が対象のものか(対象のプロセスか、その子孫)。</param>
    public static List<Shot> Capture(Func<int, bool> owns)
    {
        var shots = new List<Shot>();
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY")))
        {
            WarnOnce("screenshot: no X11 display (DISPLAY is not set); evidence images are not taken on this terminal");
            return shots;
        }
        IntPtr c;
        try { c = X.xcb_connect(null, out _); }
        catch (DllNotFoundException)
        {
            WarnOnce("screenshot: libxcb.so.1 not found; evidence images are not taken on this terminal");
            return shots;
        }
        try
        {
            if (X.xcb_connection_has_error(c) != 0)
            {
                WarnOnce("screenshot: cannot connect to the X11 display; evidence images are not taken on this terminal");
                return shots;
            }
            Take(c, owns, shots);
        }
        finally { X.xcb_disconnect(c); }
        return shots;
    }

    private static void Take(IntPtr c, Func<int, bool> owns, List<Shot> shots)
    {
        IntPtr setup = X.xcb_get_setup(c);
        bool msbFirst = Marshal.ReadByte(setup, 30) == 1;
        int nFormats = Marshal.ReadByte(setup, 29);
        IntPtr formats = X.xcb_setup_pixmap_formats(setup);
        var bppOf = new Dictionary<int, int>();
        for (int i = 0; i < nFormats; i++) bppOf[Marshal.ReadByte(formats, i * 8)] = Marshal.ReadByte(formats, i * 8 + 1);

        var screen = X.xcb_setup_roots_iterator(setup).Data;   // 最初の画面(DISPLAY の画面の番号は 0 だけ扱う)
        uint root = (uint)Marshal.ReadInt32(screen, 0);
        int screenW = (ushort)Marshal.ReadInt16(screen, 20), screenH = (ushort)Marshal.ReadInt16(screen, 22);
        uint rootVisual = (uint)Marshal.ReadInt32(screen, 32);
        var masks = new Dictionary<uint, (uint R, uint G, uint B)>();
        var di = X.xcb_screen_allowed_depths_iterator(screen);
        while (di.Rem > 0)
        {
            IntPtr vis = X.xcb_depth_visuals(di.Data);
            int nv = X.xcb_depth_visuals_length(di.Data);
            for (int v = 0; v < nv; v++)
            {
                IntPtr p = vis + v * 24;
                masks[(uint)Marshal.ReadInt32(p, 0)] = ((uint)Marshal.ReadInt32(p, 8), (uint)Marshal.ReadInt32(p, 12), (uint)Marshal.ReadInt32(p, 16));
            }
            X.xcb_depth_next(ref di);
        }

        uint pidAtom = Atom(c, "_NET_WM_PID"), netName = Atom(c, "_NET_WM_NAME"), utf8 = Atom(c, "UTF8_STRING");
        // ルートの直下(ウィンドウマネージャーがあればその枠)を上(手前)から。対象かは深さ 3 までの子の _NET_WM_PID で
        var stack = new List<(uint Win, StackedWindow Rect, int Border, string Title, uint Visual)>();
        foreach (uint top in Children(c, root).AsEnumerable().Reverse())
        {
            var attrs = Reply(c, X.xcb_get_window_attributes_reply, X.xcb_get_window_attributes(c, top));
            if (attrs == IntPtr.Zero) continue;
            bool viewable = Marshal.ReadByte(attrs, 26) == 2;
            uint visual = (uint)Marshal.ReadInt32(attrs, 8);
            X.free(attrs);
            if (!viewable) continue;
            var geo = Reply(c, X.xcb_get_geometry_reply, X.xcb_get_geometry(c, top));
            if (geo == IntPtr.Zero) continue;
            int x = Marshal.ReadInt16(geo, 12), y = Marshal.ReadInt16(geo, 14);
            int w = (ushort)Marshal.ReadInt16(geo, 16), h = (ushort)Marshal.ReadInt16(geo, 18), border = (ushort)Marshal.ReadInt16(geo, 20);
            X.free(geo);
            var client = FindClient(c, top, pidAtom, 0);
            bool ours = client is { Pid: int pid } && owns(pid);
            string title = ours ? (Text(c, client!.Value.Win, netName, utf8) ?? Text(c, client.Value.Win, 39 /* WM_NAME */, 31 /* STRING */) ?? "") : "";
            stack.Add((top, new StackedWindow(x, y, w + 2 * border, h + 2 * border, ours), border, title, visual));
        }

        var rects = stack.Select(s => s.Rect).ToList();
        if (!rects.Any(r => r.Ours))
            WarnOnce("screenshot: no X11 window of the target process on the display (a Wayland-only window is not captured)");
        for (int i = 0; i < stack.Count; i++)
        {
            var (win, r, border, title, visual) = stack[i];
            if (!r.Ours) continue;
            bool fromRoot = CaptureSource.FromRoot(rects, i);
            // 画面の中の範囲(外枠ごと)。窓そのものから撮るときは窓の原点(枠の内側)からの位置にする(X11 の get_image は窓の外枠の中で画面に収まる範囲だけ)
            if (CaptureSource.ClipToScreen(r.X, r.Y, r.Width, r.Height, screenW, screenH) is not { } clip) continue;
            var (x, y, w, h) = clip;
            if (!fromRoot) { x -= r.X + border; y -= r.Y + border; }
            var img = Reply(c, X.xcb_get_image_reply, X.xcb_get_image(c, 2 /* ZPixmap */, fromRoot ? root : win, (short)x, (short)y, (ushort)w, (ushort)h, 0xFFFFFFFF));
            if (img == IntPtr.Zero) continue;   // 撮る間に閉じた
            try
            {
                int depth = Marshal.ReadByte(img, 1);
                var m = masks.GetValueOrDefault(fromRoot ? rootVisual : visual);
                var format = new PixelFormat(bppOf.GetValueOrDefault(depth), msbFirst, m.R, m.G, m.B);
                if (Pixels.Unsupported(format) is { } why) { WarnOnce($"screenshot: {why}"); continue; }
                int len = X.xcb_get_image_data_length(img);
                var data = new byte[len];
                Marshal.Copy(X.xcb_get_image_data(img), data, 0, len);
                shots.Add(new Shot(title, Png.Encode(w, h, Pixels.ZPixmapToRgb(data, w, h, format))));
            }
            finally { X.free(img); }
        }
    }

    /// <summary>窓とその子(深さ 3 まで)で、_NET_WM_PID のある最初の窓。</summary>
    private static (uint Win, int Pid)? FindClient(IntPtr c, uint win, uint pidAtom, int depth)
    {
        if (Cardinal(c, win, pidAtom) is int pid) return (win, pid);
        if (depth >= 3) return null;
        foreach (uint k in Children(c, win))
            if (FindClient(c, k, pidAtom, depth + 1) is { } found) return found;
        return null;
    }

    private static uint[] Children(IntPtr c, uint win)
    {
        var r = Reply(c, X.xcb_query_tree_reply, X.xcb_query_tree(c, win));
        if (r == IntPtr.Zero) return [];
        try
        {
            int n = X.xcb_query_tree_children_length(r);
            var kids = new int[n];
            if (n > 0) Marshal.Copy(X.xcb_query_tree_children(r), kids, 0, n);
            return kids.Select(k => (uint)k).ToArray();   // 下(奥)から上(手前)の順
        }
        finally { X.free(r); }
    }

    private static uint Atom(IntPtr c, string name)
    {
        var bytes = Encoding.ASCII.GetBytes(name);
        var r = Reply(c, X.xcb_intern_atom_reply, X.xcb_intern_atom(c, 0, (ushort)bytes.Length, bytes));
        if (r == IntPtr.Zero) return 0;
        try { return (uint)Marshal.ReadInt32(r, 8); }
        finally { X.free(r); }
    }

    private static int? Cardinal(IntPtr c, uint win, uint atom)
    {
        var r = Reply(c, X.xcb_get_property_reply, X.xcb_get_property(c, 0, win, atom, 6 /* CARDINAL */, 0, 1));
        if (r == IntPtr.Zero) return null;
        try { return X.xcb_get_property_value_length(r) >= 4 ? Marshal.ReadInt32(X.xcb_get_property_value(r)) : null; }
        finally { X.free(r); }
    }

    private static string? Text(IntPtr c, uint win, uint atom, uint type)
    {
        var r = Reply(c, X.xcb_get_property_reply, X.xcb_get_property(c, 0, win, atom, type, 0, 256));
        if (r == IntPtr.Zero) return null;
        try
        {
            int n = X.xcb_get_property_value_length(r);
            if (n <= 0) return null;
            var b = new byte[n];
            Marshal.Copy(X.xcb_get_property_value(r), b, 0, n);
            return Encoding.UTF8.GetString(b);
        }
        finally { X.free(r); }
    }

    /// <summary>応答を受け取る。誤り(窓が閉じたなど)は応答なし(誤りの構造体は解放する)。</summary>
    private static IntPtr Reply(IntPtr c, Func<IntPtr, X.Cookie, IntPtr, IntPtr> reply, X.Cookie cookie)
    {
        IntPtr err = Marshal.AllocHGlobal(IntPtr.Size);
        try
        {
            Marshal.WriteIntPtr(err, IntPtr.Zero);
            IntPtr r = reply(c, cookie, err);
            IntPtr e = Marshal.ReadIntPtr(err);
            if (e != IntPtr.Zero) X.free(e);
            return r;
        }
        finally { Marshal.FreeHGlobal(err); }
    }

    private static void WarnOnce(string message)
    {
        lock (Warned) if (!Warned.Add(message)) return;
        AgentLog.Warn(message);
    }

    private static class X
    {
        private const string Lib = "libxcb.so.1";

        [StructLayout(LayoutKind.Sequential)] public struct Cookie { public uint Sequence; }
        [StructLayout(LayoutKind.Sequential)] public struct Iterator { public IntPtr Data; public int Rem; public int Index; }

        [DllImport(Lib)] public static extern IntPtr xcb_connect(string? display, out int screen);
        [DllImport(Lib)] public static extern void xcb_disconnect(IntPtr c);
        [DllImport(Lib)] public static extern int xcb_connection_has_error(IntPtr c);
        [DllImport(Lib)] public static extern IntPtr xcb_get_setup(IntPtr c);
        [DllImport(Lib)] public static extern Iterator xcb_setup_roots_iterator(IntPtr setup);
        [DllImport(Lib)] public static extern IntPtr xcb_setup_pixmap_formats(IntPtr setup);
        [DllImport(Lib)] public static extern Iterator xcb_screen_allowed_depths_iterator(IntPtr screen);
        [DllImport(Lib)] public static extern void xcb_depth_next(ref Iterator i);
        [DllImport(Lib)] public static extern IntPtr xcb_depth_visuals(IntPtr depth);
        [DllImport(Lib)] public static extern int xcb_depth_visuals_length(IntPtr depth);
        [DllImport(Lib)] public static extern Cookie xcb_intern_atom(IntPtr c, byte onlyIfExists, ushort length, byte[] name);
        [DllImport(Lib)] public static extern IntPtr xcb_intern_atom_reply(IntPtr c, Cookie k, IntPtr e);
        [DllImport(Lib)] public static extern Cookie xcb_query_tree(IntPtr c, uint window);
        [DllImport(Lib)] public static extern IntPtr xcb_query_tree_reply(IntPtr c, Cookie k, IntPtr e);
        [DllImport(Lib)] public static extern IntPtr xcb_query_tree_children(IntPtr reply);
        [DllImport(Lib)] public static extern int xcb_query_tree_children_length(IntPtr reply);
        [DllImport(Lib)] public static extern Cookie xcb_get_window_attributes(IntPtr c, uint window);
        [DllImport(Lib)] public static extern IntPtr xcb_get_window_attributes_reply(IntPtr c, Cookie k, IntPtr e);
        [DllImport(Lib)] public static extern Cookie xcb_get_geometry(IntPtr c, uint drawable);
        [DllImport(Lib)] public static extern IntPtr xcb_get_geometry_reply(IntPtr c, Cookie k, IntPtr e);
        [DllImport(Lib)] public static extern Cookie xcb_get_property(IntPtr c, byte delete, uint window, uint property, uint type, uint offset, uint length);
        [DllImport(Lib)] public static extern IntPtr xcb_get_property_reply(IntPtr c, Cookie k, IntPtr e);
        [DllImport(Lib)] public static extern IntPtr xcb_get_property_value(IntPtr reply);
        [DllImport(Lib)] public static extern int xcb_get_property_value_length(IntPtr reply);
        [DllImport(Lib)] public static extern Cookie xcb_get_image(IntPtr c, byte format, uint drawable, short x, short y, ushort width, ushort height, uint planeMask);
        [DllImport(Lib)] public static extern IntPtr xcb_get_image_reply(IntPtr c, Cookie k, IntPtr e);
        [DllImport(Lib)] public static extern IntPtr xcb_get_image_data(IntPtr reply);
        [DllImport(Lib)] public static extern int xcb_get_image_data_length(IntPtr reply);
        [DllImport("libc")] public static extern void free(IntPtr p);
    }
}
