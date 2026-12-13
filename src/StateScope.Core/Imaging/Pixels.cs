using System.Numerics;

namespace StateScope.Core.Imaging;

/// <summary>X11 の ZPixmap の画素の形(画面の設定と視覚の型から)。</summary>
/// <param name="BitsPerPixel">32 か 24 だけ扱う。</param>
/// <param name="MsbFirst">画像のバイトの並び(xcb の setup の image_byte_order が 1)。</param>
public sealed record PixelFormat(int BitsPerPixel, bool MsbFirst, uint RedMask, uint GreenMask, uint BlueMask);

/// <summary>1.56A(試作 S-15): X11 の ZPixmap の画素 → RGB 8 ビット。</summary>
public static class Pixels
{
    /// <summary>扱えない形(16 ビット/画素など、マスクが 0)なら null と理由。</summary>
    public static string? Unsupported(PixelFormat f) =>
        f.BitsPerPixel is not (32 or 24) ? $"unsupported pixel format: {f.BitsPerPixel} bits per pixel"
        : f.RedMask == 0 || f.GreenMask == 0 || f.BlueMask == 0 ? "unsupported visual: no colour masks"
        : null;

    /// <param name="data">get_image の応答の画素(行の長さは data の長さ ÷ height。行の詰め物を含みうる)。</param>
    public static byte[] ZPixmapToRgb(ReadOnlySpan<byte> data, int width, int height, PixelFormat f)
    {
        if (Unsupported(f) is { } why) throw new NotSupportedException(why);
        if (height <= 0 || width <= 0) throw new ArgumentOutOfRangeException(nameof(width));
        int bytes = f.BitsPerPixel / 8;
        int stride = data.Length / height;
        if (stride < width * bytes) throw new ArgumentException($"image data too short: {data.Length} bytes for {width}x{height}", nameof(data));
        var rgb = new byte[width * height * 3];
        var (rs, rm) = Shift(f.RedMask);
        var (gs, gm) = Shift(f.GreenMask);
        var (bs, bm) = Shift(f.BlueMask);
        for (int y = 0; y < height; y++)
        {
            var row = data.Slice(y * stride, width * bytes);
            for (int x = 0; x < width; x++)
            {
                var p = row.Slice(x * bytes, bytes);
                uint px = 0;
                if (f.MsbFirst) for (int i = 0; i < bytes; i++) px = (px << 8) | p[i];
                else for (int i = bytes - 1; i >= 0; i--) px = (px << 8) | p[i];
                int o = (y * width + x) * 3;
                rgb[o] = Scale(px, f.RedMask, rs, rm);
                rgb[o + 1] = Scale(px, f.GreenMask, gs, gm);
                rgb[o + 2] = Scale(px, f.BlueMask, bs, bm);
            }
        }
        return rgb;
    }

    private static (int Shift, uint Max) Shift(uint mask)
    {
        int s = BitOperations.TrailingZeroCount(mask);
        return (s, mask >> s);
    }

    private static byte Scale(uint px, uint mask, int shift, uint max) => (byte)(((px & mask) >> shift) * 255 / max);
}
