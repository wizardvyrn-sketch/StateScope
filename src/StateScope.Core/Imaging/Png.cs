using System.IO.Compression;
using System.Text;

namespace StateScope.Core.Imaging;

/// <summary>
/// 1.56A(Linux の証拠の画像、試作 S-15): RGB 8 ビットの画素を PNG にする。依存を足さない(圧縮は ZLibStream、CRC32 は表を自前)。
/// 行ごとのフィルターは 0(なし)。証拠の画像は大きくないので圧縮の速さを優先する。
/// </summary>
public static class Png
{
    private static readonly uint[] CrcTable = MakeTable();

    /// <param name="rgb">左上から行ごとに R, G, B(長さ width × height × 3)。</param>
    public static byte[] Encode(int width, int height, ReadOnlySpan<byte> rgb)
    {
        if (width <= 0 || height <= 0) throw new ArgumentOutOfRangeException(nameof(width), "image must not be empty");
        if (rgb.Length != checked(width * height * 3)) throw new ArgumentException($"expected {width * height * 3} bytes, got {rgb.Length}", nameof(rgb));
        using var ms = new MemoryStream();
        ms.Write([0x89, (byte)'P', (byte)'N', (byte)'G', 13, 10, 26, 10]);
        var ihdr = new byte[13];
        BigEndian(ihdr, 0, (uint)width);
        BigEndian(ihdr, 4, (uint)height);
        ihdr[8] = 8;   // 8 ビット/色
        ihdr[9] = 2;   // RGB(圧縮・フィルター・インターレースは 0)
        Chunk(ms, "IHDR", ihdr);
        using (var z = new MemoryStream())
        {
            using (var zs = new ZLibStream(z, CompressionLevel.Fastest, leaveOpen: true))
                for (int y = 0; y < height; y++)
                {
                    zs.WriteByte(0);
                    zs.Write(rgb.Slice(y * width * 3, width * 3));
                }
            Chunk(ms, "IDAT", z.ToArray());
        }
        Chunk(ms, "IEND", []);
        return ms.ToArray();
    }

    /// <summary>CRC-32(PNG と同じ、ISO-HDLC)。</summary>
    public static uint Crc32(ReadOnlySpan<byte> data)
    {
        uint c = 0xFFFFFFFF;
        foreach (var b in data) c = CrcTable[(c ^ b) & 0xFF] ^ (c >> 8);
        return ~c;
    }

    private static void Chunk(Stream s, string type, byte[] data)
    {
        var len = new byte[4];
        BigEndian(len, 0, (uint)data.Length);
        s.Write(len);
        var typed = new byte[4 + data.Length];
        Encoding.ASCII.GetBytes(type, typed);
        data.CopyTo(typed, 4);
        s.Write(typed);
        var crc = new byte[4];
        BigEndian(crc, 0, Crc32(typed));
        s.Write(crc);
    }

    private static void BigEndian(byte[] b, int o, uint v)
    {
        b[o] = (byte)(v >> 24); b[o + 1] = (byte)(v >> 16); b[o + 2] = (byte)(v >> 8); b[o + 3] = (byte)v;
    }

    private static uint[] MakeTable()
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
}
