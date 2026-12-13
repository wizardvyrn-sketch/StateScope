// S-15: X11 の上の対象の窓を libxcb(MIT)の P/Invoke で写す。対象の PID(とその子孫)の窓を _NET_WM_PID で見分け、
// 窓そのもの(get_image(window))とルートの同じ範囲(get_image(root))の両方を PNG にする。使い方: S15 <pid> <出力フォルダ> [ラベル]
using System.Diagnostics;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;

unsafe
{
    int pid = int.Parse(args[0]);
    string outDir = args[1]; string label = args.Length > 2 ? args[2] : "shot";
    Directory.CreateDirectory(outDir);
    var sw = Stopwatch.StartNew();
    IntPtr c = X.xcb_connect(null, out int screenNum);
    if (X.xcb_connection_has_error(c) != 0) { Console.WriteLine("connect failed"); return 1; }
    byte* setup = X.xcb_get_setup(c);
    byte byteOrder = setup[30];
    var it = X.xcb_setup_roots_iterator(setup);
    for (int i = 0; i < screenNum; i++) X.xcb_screen_next(ref it);
    byte* scr = it.data;
    uint root = *(uint*)scr; ushort sw_ = *(ushort*)(scr + 20), sh = *(ushort*)(scr + 22); uint rootVisual = *(uint*)(scr + 32); byte rootDepth = scr[38];
    // ピクスマップの形(深さ → bpp)
    int nf = setup[29]; byte* fmts = X.xcb_setup_pixmap_formats(setup);
    var bppOf = new Dictionary<int, int>();
    for (int i = 0; i < nf; i++) bppOf[fmts[i * 8]] = fmts[i * 8 + 1];
    // 視覚の色のマスク
    var masks = new Dictionary<uint, (uint r, uint g, uint b)>();
    var di = X.xcb_screen_allowed_depths_iterator(scr);
    while (di.rem > 0)
    {
        byte* vis = X.xcb_depth_visuals(di.data); int nv = X.xcb_depth_visuals_length(di.data);
        for (int v = 0; v < nv; v++) { byte* p = vis + v * 24; masks[*(uint*)p] = (*(uint*)(p + 8), *(uint*)(p + 12), *(uint*)(p + 16)); }
        X.xcb_depth_next(ref di);
    }
    Console.WriteLine($"screen {sw_}x{sh} depth {rootDepth} bpp {bppOf.GetValueOrDefault(rootDepth)} byteOrder {(byteOrder == 0 ? "LSB" : "MSB")} rootMask {masks.GetValueOrDefault(rootVisual):X}");

    uint pidAtom = Atom(c, "_NET_WM_PID"), netName = Atom(c, "_NET_WM_NAME"), utf8 = Atom(c, "UTF8_STRING");
    var pids = Descendants(pid);
    var found = new List<(uint w, string title, int x, int y, int wd, int ht, uint visual, bool ovr)>();
    void Walk(uint w, int depth)
    {
        var tr = X.xcb_query_tree_reply(c, X.xcb_query_tree(c, w), IntPtr.Zero);
        if (tr == null) return;
        uint* kids = X.xcb_query_tree_children(tr); int n = X.xcb_query_tree_children_length(tr);
        var list = new uint[n]; for (int i = 0; i < n; i++) list[i] = kids[i];
        X.free(tr);
        foreach (var k in list.Reverse())   // query_tree は下から上の順。上(手前)から
        {
            var at = X.xcb_get_window_attributes_reply(c, X.xcb_get_window_attributes(c, k), IntPtr.Zero);
            if (at == null) continue;
            byte mapState = at[26]; bool ovr = at[27] != 0; uint visual = *(uint*)(at + 8); X.free(at);
            int? wp = Card(c, k, pidAtom);
            if (mapState == 2 && wp is int p && pids.Contains(p))
            {
                var g = X.xcb_get_geometry_reply(c, X.xcb_get_geometry(c, k), IntPtr.Zero);
                int wd = *(ushort*)(g + 16), ht = *(ushort*)(g + 18); X.free(g);
                var t = X.xcb_translate_coordinates_reply(c, X.xcb_translate_coordinates(c, k, root, 0, 0), IntPtr.Zero);
                int ax = *(short*)(t + 12), ay = *(short*)(t + 14); X.free(t);
                string title = Str(c, k, netName, utf8) ?? Str(c, k, 39 /* WM_NAME */, 31 /* STRING */) ?? "";
                found.Add((k, title, ax, ay, wd, ht, visual, ovr));
            }
            else if (depth < 3) Walk(k, depth + 1);
        }
    }
    Walk(root, 0);
    Console.WriteLine($"found {found.Count} window(s) for pid {pid} (+{pids.Count - 1} descendants) in {sw.ElapsedMilliseconds} ms");
    int idx = 0;
    foreach (var f in found)
    {
        idx++;
        var m = masks.GetValueOrDefault(f.visual);
        Console.WriteLine($"  0x{f.w:x} \"{f.title}\" at {f.x},{f.y} {f.wd}x{f.ht} override={f.ovr} mask={m.r:X}/{m.g:X}/{m.b:X}");
        foreach (var (src, from, x, y) in new[] { ("window", f.w, 0, 0), ("root", root, f.x, f.y) })
        {
            var t0 = Stopwatch.StartNew();
            int cx = Math.Max(0, x), cy = Math.Max(0, y);
            int w = src == "root" ? Math.Min(f.wd, sw_ - cx) : f.wd, h = src == "root" ? Math.Min(f.ht, sh - cy) : f.ht;
            var r = X.xcb_get_image_reply(c, X.xcb_get_image(c, 2, from, (short)cx, (short)cy, (ushort)w, (ushort)h, 0xFFFFFFFF), IntPtr.Zero);
            if (r == null) { Console.WriteLine($"    {src}: no image"); continue; }
            byte depth = r[1]; byte* data = X.xcb_get_image_data(r); int len = X.xcb_get_image_data_length(r);
            int bpp = bppOf.GetValueOrDefault(depth); int stride = len / h;
            var rgb = new byte[w * h * 3];
            var mk = src == "root" ? masks.GetValueOrDefault(rootVisual) : m;
            for (int yy = 0; yy < h; yy++)
                for (int xx = 0; xx < w; xx++)
                {
                    uint px = bpp == 32 ? *(uint*)(data + yy * stride + xx * 4) : 0;   // LSB を前提(試作)
                    int o = (yy * w + xx) * 3;
                    rgb[o] = Ch(px, mk.r); rgb[o + 1] = Ch(px, mk.g); rgb[o + 2] = Ch(px, mk.b);
                }
            X.free(r);
            var png = Png.Encode(w, h, rgb);
            string file = Path.Combine(outDir, $"{label}-{idx}-{src}.png");
            File.WriteAllBytes(file, png);
            // 真ん中・右下 1/4 の点の色(重なりの見分け)
            string Px(int px, int py) { int o = (py * w + px) * 3; return $"#{rgb[o]:x2}{rgb[o + 1]:x2}{rgb[o + 2]:x2}"; }
            Console.WriteLine($"    {src}: depth {depth} bpp {bpp} {w}x{h} {len} bytes -> {Path.GetFileName(file)} ({png.Length} bytes, {t0.ElapsedMilliseconds} ms) center {Px(w / 2, h / 2)} lower-right {Px(w * 7 / 8, h * 7 / 8)} top-left {Px(w / 8, h / 8)}");
        }
    }
    X.xcb_disconnect(c);
    return 0;
}

static byte Ch(uint px, uint mask)
{
    if (mask == 0) return 0;
    int shift = System.Numerics.BitOperations.TrailingZeroCount(mask);
    uint v = (px & mask) >> shift, max = mask >> shift;
    return (byte)(v * 255 / max);
}

static unsafe uint Atom(IntPtr c, string name)
{
    var b = Encoding.ASCII.GetBytes(name);
    fixed (byte* p = b)
    {
        var r = X.xcb_intern_atom_reply(c, X.xcb_intern_atom(c, 0, (ushort)b.Length, p), IntPtr.Zero);
        uint a = *(uint*)(r + 8); X.free(r); return a;
    }
}

static unsafe int? Card(IntPtr c, uint w, uint atom)
{
    var r = X.xcb_get_property_reply(c, X.xcb_get_property(c, 0, w, atom, 6 /* CARDINAL */, 0, 1), IntPtr.Zero);
    if (r == null) return null;
    int? v = X.xcb_get_property_value_length(r) >= 4 ? *(int*)X.xcb_get_property_value(r) : null;
    X.free(r); return v;
}

static unsafe string? Str(IntPtr c, uint w, uint atom, uint type)
{
    var r = X.xcb_get_property_reply(c, X.xcb_get_property(c, 0, w, atom, type, 0, 256), IntPtr.Zero);
    if (r == null) return null;
    int n = X.xcb_get_property_value_length(r);
    string? s = n > 0 ? Encoding.UTF8.GetString((byte*)X.xcb_get_property_value(r), n) : null;
    X.free(r); return s;
}

static HashSet<int> Descendants(int pid)
{
    var set = new HashSet<int> { pid };
    bool grew = true;
    while (grew)
    {
        grew = false;
        foreach (var d in Directory.GetDirectories("/proc"))
        {
            if (!int.TryParse(Path.GetFileName(d), out int p) || set.Contains(p)) continue;
            try
            {
                var stat = File.ReadAllText(Path.Combine(d, "stat"));
                var rest = stat[(stat.LastIndexOf(')') + 2)..].Split(' ');
                if (set.Contains(int.Parse(rest[1]))) { set.Add(p); grew = true; }
            }
            catch (IOException) { }
        }
    }
    return set;
}

[StructLayout(LayoutKind.Sequential)] unsafe struct Iter { public byte* data; public int rem; public int index; }
[StructLayout(LayoutKind.Sequential)] struct Cookie { public uint seq; }

static unsafe class X
{
    const string L = "libxcb.so.1";
    [DllImport(L)] public static extern IntPtr xcb_connect(string? display, out int screen);
    [DllImport(L)] public static extern void xcb_disconnect(IntPtr c);
    [DllImport(L)] public static extern int xcb_connection_has_error(IntPtr c);
    [DllImport(L)] public static extern byte* xcb_get_setup(IntPtr c);
    [DllImport(L)] public static extern Iter xcb_setup_roots_iterator(byte* setup);
    [DllImport(L)] public static extern void xcb_screen_next(ref Iter i);
    [DllImport(L)] public static extern byte* xcb_setup_pixmap_formats(byte* setup);
    [DllImport(L)] public static extern Iter xcb_screen_allowed_depths_iterator(byte* screen);
    [DllImport(L)] public static extern void xcb_depth_next(ref Iter i);
    [DllImport(L)] public static extern byte* xcb_depth_visuals(byte* depth);
    [DllImport(L)] public static extern int xcb_depth_visuals_length(byte* depth);
    [DllImport(L)] public static extern Cookie xcb_intern_atom(IntPtr c, byte onlyIfExists, ushort len, byte* name);
    [DllImport(L)] public static extern byte* xcb_intern_atom_reply(IntPtr c, Cookie k, IntPtr e);
    [DllImport(L)] public static extern Cookie xcb_query_tree(IntPtr c, uint w);
    [DllImport(L)] public static extern byte* xcb_query_tree_reply(IntPtr c, Cookie k, IntPtr e);
    [DllImport(L)] public static extern uint* xcb_query_tree_children(byte* r);
    [DllImport(L)] public static extern int xcb_query_tree_children_length(byte* r);
    [DllImport(L)] public static extern Cookie xcb_get_window_attributes(IntPtr c, uint w);
    [DllImport(L)] public static extern byte* xcb_get_window_attributes_reply(IntPtr c, Cookie k, IntPtr e);
    [DllImport(L)] public static extern Cookie xcb_get_geometry(IntPtr c, uint w);
    [DllImport(L)] public static extern byte* xcb_get_geometry_reply(IntPtr c, Cookie k, IntPtr e);
    [DllImport(L)] public static extern Cookie xcb_translate_coordinates(IntPtr c, uint src, uint dst, short x, short y);
    [DllImport(L)] public static extern byte* xcb_translate_coordinates_reply(IntPtr c, Cookie k, IntPtr e);
    [DllImport(L)] public static extern Cookie xcb_get_property(IntPtr c, byte del, uint w, uint prop, uint type, uint off, uint len);
    [DllImport(L)] public static extern byte* xcb_get_property_reply(IntPtr c, Cookie k, IntPtr e);
    [DllImport(L)] public static extern void* xcb_get_property_value(byte* r);
    [DllImport(L)] public static extern int xcb_get_property_value_length(byte* r);
    [DllImport(L)] public static extern Cookie xcb_get_image(IntPtr c, byte format, uint drawable, short x, short y, ushort w, ushort h, uint planes);
    [DllImport(L)] public static extern byte* xcb_get_image_reply(IntPtr c, Cookie k, IntPtr e);
    [DllImport(L)] public static extern byte* xcb_get_image_data(byte* r);
    [DllImport(L)] public static extern int xcb_get_image_data_length(byte* r);
    [DllImport("libc")] public static extern void free(void* p);
}

static class Png
{
    static readonly uint[] Crc = Enumerable.Range(0, 256).Select(n => { uint c = (uint)n; for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1; return c; }).ToArray();
    public static byte[] Encode(int w, int h, byte[] rgb)
    {
        using var ms = new MemoryStream();
        ms.Write([0x89, (byte)'P', (byte)'N', (byte)'G', 13, 10, 26, 10]);
        var ihdr = new byte[13]; BE(ihdr, 0, (uint)w); BE(ihdr, 4, (uint)h); ihdr[8] = 8; ihdr[9] = 2;
        Chunk(ms, "IHDR", ihdr);
        using var z = new MemoryStream();
        using (var zs = new ZLibStream(z, CompressionLevel.Fastest, true))
            for (int y = 0; y < h; y++) { zs.WriteByte(0); zs.Write(rgb, y * w * 3, w * 3); }
        Chunk(ms, "IDAT", z.ToArray());
        Chunk(ms, "IEND", []);
        return ms.ToArray();
    }
    static void BE(byte[] b, int o, uint v) { b[o] = (byte)(v >> 24); b[o + 1] = (byte)(v >> 16); b[o + 2] = (byte)(v >> 8); b[o + 3] = (byte)v; }
    static void Chunk(Stream s, string type, byte[] data)
    {
        var len = new byte[4]; BE(len, 0, (uint)data.Length); s.Write(len);
        var td = Encoding.ASCII.GetBytes(type).Concat(data).ToArray(); s.Write(td);
        uint c = 0xFFFFFFFF; foreach (var b in td) c = Crc[(c ^ b) & 0xFF] ^ (c >> 8);
        var cb = new byte[4]; BE(cb, 0, ~c); s.Write(cb);
    }
}
