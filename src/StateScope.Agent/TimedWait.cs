using System.Diagnostics;

namespace StateScope.Agent;

/// <summary>
/// 1.43A(N-3): 決めた時刻まで待つ。Task.Delay で 20 ms 手前まで待ち、残りは Stopwatch を見ながら回す
/// (スパイク S-10: Task.Delay だけでは −1〜+7 ms ずれ、この方法では 0.01 ms 以下。回すのは最後の 20 ms だけ)。
/// </summary>
static class TimedWait
{
    private static readonly TimeSpan SpinMargin = TimeSpan.FromMilliseconds(20);

    public static async Task UntilAsync(TimeSpan remaining)
    {
        if (remaining <= TimeSpan.Zero) return;
        var sw = Stopwatch.StartNew();
        if (remaining > SpinMargin) await Task.Delay(remaining - SpinMargin);
        while (sw.Elapsed < remaining) Thread.SpinWait(20);
    }
}
