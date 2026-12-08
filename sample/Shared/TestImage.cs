using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;

namespace Sample;

/// <summary>
/// 切り出しの題材の画像(作り物の画素。著作物を使わない)。どの画素も (画像の名前, x, y) から計算できるので、
/// サーバーは受け取った切り出しが「依頼した範囲の画素」と一致するかを確かめられる。
/// PNG の書き出しと、検査に要る範囲の読み込み(8 ビット RGB / RGBA、インターレースなし)だけを持つ。
/// </summary>
public static class TestImage
{
    /// <summary>名前 → (幅, 高さ)。photo-b は下位の色に乱数を混ぜた大きい画像(圧縮が効かず、転送に時間がかかる)。</summary>
    public static readonly IReadOnlyDictionary<string, (int W, int H)> Catalog = new Dictionary<string, (int, int)>
    {
        ["photo-a"] = (640, 480),
        ["photo-b"] = (1600, 1200),
    };

    public static (byte R, byte G, byte B) Pixel(string name, int x, int y)
    {
        if (name == "photo-b")
        {
            uint h = (uint)(x * 73856093) ^ (uint)(y * 19349663);
            h ^= h >> 13; h *= 0x5bd1e995; h ^= h >> 15;
            return ((byte)(x * 3), (byte)(y * 5), (byte)h);
        }
        return ((byte)x, (byte)y, (byte)(((x >> 8) * 64 + (y >> 8) * 128) & 0xFF));
    }

    public static byte[] Png(string name)
    {
        var (w, h) = Catalog[name];
        var raw = new byte[(w * 3 + 1) * h];
        for (int y = 0, o = 0; y < h; y++)
        {
            raw[o++] = 0; // filter: none
            for (int x = 0; x < w; x++)
            {
                var (r, g, b) = Pixel(name, x, y);
                raw[o++] = r; raw[o++] = g; raw[o++] = b;
            }
        }
        using var ms = new MemoryStream();
        ms.Write(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 });
        var ihdr = new byte[13];
        BE(ihdr, 0, w); BE(ihdr, 4, h);
        ihdr[8] = 8; ihdr[9] = 2; // 8 ビット RGB
        Chunk(ms, "IHDR", ihdr);
        using (var z = new MemoryStream())
        {
            using (var zs = new ZLibStream(z, CompressionLevel.Fastest, leaveOpen: true)) zs.Write(raw);
            Chunk(ms, "IDAT", z.ToArray());
        }
        Chunk(ms, "IEND", Array.Empty<byte>());
        return ms.ToArray();
    }

    /// <summary>PNG を読み、幅・高さと画素(RGB、行ごと)を返す。対応しない形は例外。</summary>
    public static (int W, int H, byte[] Rgb) Decode(byte[] png)
    {
        if (png.Length < 8 || png[0] != 137 || png[1] != 80) throw new InvalidDataException("not a PNG");
        int w = 0, h = 0, colorType = -1;
        var idat = new MemoryStream();
        for (int p = 8; p + 8 <= png.Length;)
        {
            int len = (png[p] << 24) | (png[p + 1] << 16) | (png[p + 2] << 8) | png[p + 3];
            string type = System.Text.Encoding.ASCII.GetString(png, p + 4, 4);
            int data = p + 8;
            if (type == "IHDR")
            {
                w = (png[data] << 24) | (png[data + 1] << 16) | (png[data + 2] << 8) | png[data + 3];
                h = (png[data + 4] << 24) | (png[data + 5] << 16) | (png[data + 6] << 8) | png[data + 7];
                if (png[data + 8] != 8 || png[data + 12] != 0) throw new InvalidDataException("only 8-bit, non-interlaced PNG");
                colorType = png[data + 9];
            }
            else if (type == "IDAT") idat.Write(png, data, len);
            else if (type == "IEND") break;
            p = data + len + 4;
        }
        int bpp = colorType switch { 2 => 3, 6 => 4, _ => throw new InvalidDataException($"PNG color type {colorType} is not supported") };
        idat.Position = 0;
        var raw = new MemoryStream();
        using (var zs = new ZLibStream(idat, CompressionMode.Decompress)) zs.CopyTo(raw);
        var src = raw.ToArray();
        int stride = w * bpp;
        if (src.Length < (stride + 1) * h) throw new InvalidDataException("PNG data is too short");
        var cur = new byte[stride];
        var prev = new byte[stride];
        var rgb = new byte[w * h * 3];
        for (int y = 0; y < h; y++)
        {
            int f = src[y * (stride + 1)];
            Array.Copy(src, y * (stride + 1) + 1, cur, 0, stride);
            for (int i = 0; i < stride; i++)
            {
                int a = i >= bpp ? cur[i - bpp] : 0, b = prev[i], c = i >= bpp ? prev[i - bpp] : 0;
                cur[i] = (byte)(cur[i] + f switch
                {
                    0 => 0, 1 => a, 2 => b, 3 => (a + b) / 2,
                    4 => Paeth(a, b, c),
                    _ => throw new InvalidDataException($"PNG filter {f}"),
                });
            }
            for (int x = 0; x < w; x++)
            {
                rgb[(y * w + x) * 3] = cur[x * bpp];
                rgb[(y * w + x) * 3 + 1] = cur[x * bpp + 1];
                rgb[(y * w + x) * 3 + 2] = cur[x * bpp + 2];
            }
            (prev, cur) = (cur, prev);
        }
        return (w, h, rgb);
    }

    /// <summary>切り出し(RGB)が、画像 name の (x, y) から始まる範囲と画素まで一致するか。</summary>
    public static bool Matches(string name, int x, int y, int w, int h, byte[] rgb)
    {
        if (rgb.Length != w * h * 3) return false;
        for (int j = 0; j < h; j++)
            for (int i = 0; i < w; i++)
            {
                var (r, g, b) = Pixel(name, x + i, y + j);
                int o = (j * w + i) * 3;
                if (rgb[o] != r || rgb[o + 1] != g || rgb[o + 2] != b) return false;
            }
        return true;
    }

    private static int Paeth(int a, int b, int c)
    {
        int p = a + b - c, pa = Math.Abs(p - a), pb = Math.Abs(p - b), pc = Math.Abs(p - c);
        return pa <= pb && pa <= pc ? a : pb <= pc ? b : c;
    }

    private static void BE(byte[] b, int o, int v) { b[o] = (byte)(v >> 24); b[o + 1] = (byte)(v >> 16); b[o + 2] = (byte)(v >> 8); b[o + 3] = (byte)v; }

    private static void Chunk(Stream s, string type, byte[] data)
    {
        var len = new byte[4]; BE(len, 0, data.Length);
        var t = System.Text.Encoding.ASCII.GetBytes(type);
        s.Write(len); s.Write(t); s.Write(data);
        uint crc = Crc(Crc(0xFFFFFFFF, t), data) ^ 0xFFFFFFFF;
        var c = new byte[4]; BE(c, 0, (int)crc);
        s.Write(c);
    }

    private static readonly uint[] CrcTable = MakeCrcTable();

    private static uint[] MakeCrcTable()
    {
        var t = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            uint c = n;
            for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
            t[n] = c;
        }
        return t;
    }

    private static uint Crc(uint crc, byte[] data)
    {
        foreach (var b in data) crc = CrcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);
        return crc;
    }
}
