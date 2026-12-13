using System.IO.Compression;
using StateScope.Core.Imaging;
using Xunit;

namespace StateScope.Core.Tests;

/// <summary>1.56A(Linux の証拠の画像、試作 S-15): PNG・X11 の画素の変換・どこから撮るか。</summary>
public class ImagingTests
{
    [Fact]
    public void Png_has_valid_chunks_and_the_pixels_round_trip()
    {
        byte[] rgb = [255, 0, 0, 0, 255, 0, 0, 0, 255, 10, 20, 30, 40, 50, 60, 70, 80, 90];   // 3x2
        var png = Png.Encode(3, 2, rgb);
        Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47, 13, 10, 26, 10 }, png[..8]);
        var chunks = new List<(string Type, byte[] Data)>();
        for (int o = 8; o < png.Length;)
        {
            int len = (png[o] << 24) | (png[o + 1] << 16) | (png[o + 2] << 8) | png[o + 3];
            var typed = png.AsSpan(o + 4, 4 + len);
            uint crc = (uint)((png[o + 8 + len] << 24) | (png[o + 9 + len] << 16) | (png[o + 10 + len] << 8) | png[o + 11 + len]);
            Assert.Equal(Png.Crc32(typed), crc);
            chunks.Add((System.Text.Encoding.ASCII.GetString(typed[..4]), typed[4..].ToArray()));
            o += 12 + len;
        }
        Assert.Equal(["IHDR", "IDAT", "IEND"], chunks.Select(c => c.Type));
        Assert.Equal(new byte[] { 0, 0, 0, 3, 0, 0, 0, 2, 8, 2, 0, 0, 0 }, chunks[0].Data);
        using var z = new ZLibStream(new MemoryStream(chunks[1].Data), CompressionMode.Decompress);
        using var raw = new MemoryStream();
        z.CopyTo(raw);
        Assert.Equal(new byte[] { 0 }.Concat(rgb[..9]).Concat(new byte[] { 0 }).Concat(rgb[9..]), raw.ToArray());
        Assert.Equal(0xCBF43926u, Png.Crc32("123456789"u8));   // CRC-32 の検査値
    }

    [Fact]
    public void Png_rejects_wrong_sizes()
    {
        Assert.Throws<ArgumentException>(() => Png.Encode(2, 2, new byte[11]));
        Assert.Throws<ArgumentOutOfRangeException>(() => Png.Encode(0, 2, []));
    }

    [Fact]
    public void ZPixmap_32_bit_lsb_and_msb_with_masks()
    {
        var f = new PixelFormat(32, false, 0xFF0000, 0x00FF00, 0x0000FF);   // Xvfb の形(BGRX)
        byte[] lsb = [0x30, 0x20, 0x10, 0x00, 0xFF, 0x00, 0x00, 0x00];      // 2x1: #102030, 青
        Assert.Equal(new byte[] { 0x10, 0x20, 0x30, 0, 0, 0xFF }, Pixels.ZPixmapToRgb(lsb, 2, 1, f));
        byte[] msb = [0x00, 0x10, 0x20, 0x30];
        Assert.Equal(new byte[] { 0x10, 0x20, 0x30 }, Pixels.ZPixmapToRgb(msb, 1, 1, f with { MsbFirst = true }));
        // 10 ビットの色(深さ 30): 最大値は 255 に伸ばす
        var deep = new PixelFormat(32, false, 0x3FF00000, 0x000FFC00, 0x000003FF);
        uint px = (0x3FFu << 20) | (0x200u << 10) | 0u;
        Assert.Equal(new byte[] { 255, 127, 0 }, Pixels.ZPixmapToRgb(BitConverter.GetBytes(px), 1, 1, deep));
    }

    [Fact]
    public void ZPixmap_24_bit_rows_with_padding()
    {
        var f = new PixelFormat(24, false, 0xFF0000, 0x00FF00, 0x0000FF);
        // 1x2、行は 4 バイトに詰める(3 バイト + 詰め物 1)
        byte[] data = [0x03, 0x02, 0x01, 0xEE, 0x06, 0x05, 0x04, 0xEE];
        Assert.Equal(new byte[] { 1, 2, 3, 4, 5, 6 }, Pixels.ZPixmapToRgb(data, 1, 2, f));
        Assert.Throws<ArgumentException>(() => Pixels.ZPixmapToRgb(new byte[5], 1, 2, f));
    }

    [Fact]
    public void Unsupported_formats_are_named()
    {
        Assert.Contains("16 bits per pixel", Pixels.Unsupported(new PixelFormat(16, false, 0xF800, 0x7E0, 0x1F)));
        Assert.Contains("no colour masks", Pixels.Unsupported(new PixelFormat(32, false, 0, 0, 0)));
        Assert.Null(Pixels.Unsupported(new PixelFormat(24, true, 0xFF0000, 0xFF00, 0xFF)));
        Assert.Throws<NotSupportedException>(() => Pixels.ZPixmapToRgb(new byte[4], 1, 1, new PixelFormat(8, false, 1, 1, 1)));
    }

    [Fact]
    public void Capture_from_root_unless_a_foreign_window_lies_above()
    {
        // 上(手前)から: お知らせ(対象)・別のアプリ・窓 B(対象)・窓 A(対象)
        var stack = new List<StackedWindow>
        {
            new(96, 30, 150, 100, true),
            new(600, 400, 200, 200, false),
            new(200, 120, 360, 240, true),
            new(0, 0, 360, 240, true),
        };
        Assert.True(CaptureSource.FromRoot(stack, 0));
        Assert.True(CaptureSource.FromRoot(stack, 3));   // 上の窓はどれも対象のもの(重なりはそのまま写す)
        Assert.True(CaptureSource.FromRoot(stack, 2));   // 別のアプリは B と重ならない(接するだけ: 560 < 600)
        stack[1] = new(500, 300, 200, 200, false);
        Assert.False(CaptureSource.FromRoot(stack, 2));  // 別のアプリが B に重なる → 窓そのものから
        Assert.True(CaptureSource.FromRoot(stack, 3));   // A とは重ならない
        stack[1] = new(360, 0, 10, 10, false);
        Assert.True(CaptureSource.FromRoot(stack, 3));   // 辺が接するだけは重なりでない
    }

    [Fact]
    public void Clip_to_screen()
    {
        Assert.Equal((0, 0, 100, 50), CaptureSource.ClipToScreen(-20, -10, 120, 60, 1280, 800));
        Assert.Equal((1200, 700, 80, 100), CaptureSource.ClipToScreen(1200, 700, 200, 200, 1280, 800));
        Assert.Null(CaptureSource.ClipToScreen(1300, 0, 10, 10, 1280, 800));
    }
}
