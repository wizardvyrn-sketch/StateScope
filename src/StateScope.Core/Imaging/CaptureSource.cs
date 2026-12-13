namespace StateScope.Core.Imaging;

/// <summary>画面の上の窓(上=手前から順)。Ours は対象のプロセス(とその子孫)の窓。</summary>
public sealed record StackedWindow(int X, int Y, int Width, int Height, bool Ours);

/// <summary>
/// 1.56A(試作 S-15): X11 の窓をどこから撮るか。窓そのもの(get_image(window))からは隠れた部分が黒になり、
/// ルートの同じ範囲からは見えているとおり(上に重なった窓も)写る。
/// 基本はルート。ただし対象でない窓が上に重なっていれば、その窓は窓そのものから撮る(ほかのアプリの中身を証拠に写さない)。
/// </summary>
public static class CaptureSource
{
    /// <summary>stack の index 番目の窓をルートから撮ってよいか(上の窓のうち、対象でないものが重ならない)。</summary>
    public static bool FromRoot(IReadOnlyList<StackedWindow> stack, int index)
    {
        var w = stack[index];
        for (int i = 0; i < index; i++)
            if (!stack[i].Ours && Overlaps(stack[i], w)) return false;
        return true;
    }

    /// <summary>窓の範囲を画面(0,0 から width×height)の中に切り詰めたもの。画面の外なら null。</summary>
    public static (int X, int Y, int Width, int Height)? ClipToScreen(int x, int y, int width, int height, int screenWidth, int screenHeight)
    {
        int x0 = Math.Max(0, x), y0 = Math.Max(0, y);
        int x1 = Math.Min(screenWidth, x + width), y1 = Math.Min(screenHeight, y + height);
        return x1 > x0 && y1 > y0 ? (x0, y0, x1 - x0, y1 - y0) : null;
    }

    private static bool Overlaps(StackedWindow a, StackedWindow b) =>
        a.X < b.X + b.Width && b.X < a.X + a.Width && a.Y < b.Y + b.Height && b.Y < a.Y + a.Height;
}
