using System.Threading.Channels;
using StateScope.Core;
using StateScope.Core.Definitions;
using StateScope.Core.Judging;

namespace StateScope.Host;

/// <summary>
/// 開発中の確認(1.4A、run --watch): 選んだシナリオを流し、定義ファイルを保存するたびに(または Enter で)流し直す。
/// 毎回、普通の実行と同じ <see cref="Runner"/> を使い、記録も普通の実行と同じように残す(画面専用・監視専用の経路を作らない)。
/// 前の回と判定が変わったシナリオを強調して出す。
/// </summary>
public static class Watch
{
    private static readonly TimeSpan Debounce = TimeSpan.FromMilliseconds(400);

    public static int Run(string defsPath, string? system, Func<DefinitionSet, RunOptions> options, TextWriter stdout, TextWriter stderr, CancellationToken ct)
    {
        var root = Path.GetFullPath(defsPath);
        var triggers = Channel.CreateUnbounded<string>();
        using var watcher = new FileSystemWatcher(root) { IncludeSubdirectories = true, NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size };
        FileSystemEventHandler onChange = (_, e) =>
        {
            if (!IsDefinitionFile(root, e.FullPath)) return;
            triggers.Writer.TryWrite(Path.GetRelativePath(root, e.FullPath));
        };
        watcher.Changed += onChange;
        watcher.Created += onChange;
        watcher.Renamed += (_, e) => onChange(null!, e);
        watcher.EnableRaisingEvents = true;
        _ = Task.Run(async () =>
        {
            try
            {
                while (!ct.IsCancellationRequested && await Console.In.ReadLineAsync(ct) is not null)
                    triggers.Writer.TryWrite("(Enter)");
            }
            catch (Exception e) when (e is OperationCanceledException or IOException or ObjectDisposedException) { }
        }, ct);

        Dictionary<string, Verdict>? previous = null;
        int lastExit = Cli.ExitOk;
        int round = 0;
        while (!ct.IsCancellationRequested)
        {
            round++;
            DefinitionSet? d = null;
            try
            {
                d = DefinitionSet.Load(root, system: system);
                var errors = d.Validate();
                foreach (var e in errors) stderr.WriteLine(e);
                if (errors.Count > 0) { d = null; lastExit = Cli.ExitUsage; }
            }
            catch (DefinitionException e)
            {
                stderr.WriteLine(e.Message);
                lastExit = Cli.ExitUsage;
            }

            if (d is not null)
            {
                var runner = new Runner(options(d), stdout);
                try
                {
                    var j = runner.RunAsync(ct).GetAwaiter().GetResult();
                    var now = j.Scenarios.ToDictionary(s => s.Id, s => s.Verdict);
                    if (previous is not null)
                    {
                        var changed = now.Where(p => !previous.TryGetValue(p.Key, out var v) || v != p.Value).ToList();
                        stdout.WriteLine(changed.Count == 0
                            ? "  no change from the previous round"
                            : "  changed: " + string.Join(", ", changed.Select(p => $"{p.Key} {Name(previous.GetValueOrDefault(p.Key))} -> {Name(p.Value)}")));
                    }
                    previous = now;
                    lastExit = j.Verdict == Verdict.Pass ? Cli.ExitOk : Cli.ExitFailed;
                }
                catch (DefinitionException e)
                {
                    stderr.WriteLine(e.Message);
                    lastExit = Cli.ExitUsage;
                }
                finally
                {
                    runner.DisposeAsync().AsTask().GetAwaiter().GetResult();
                }
            }
            if (ct.IsCancellationRequested) break;

            stdout.WriteLine($"watching {root} (round {round} done; save a definition file or press Enter to run again, Ctrl+C to stop)");
            var why = WaitForTrigger(triggers.Reader, ct);
            if (why is null) break;
            stdout.WriteLine($"-- changed: {why}");
        }
        return lastExit;
    }

    /// <summary>次のきっかけを待つ。続けて来た変更は 0.4 秒まとめる(エディタは保存で何度も書く)。</summary>
    private static string? WaitForTrigger(ChannelReader<string> reader, CancellationToken ct)
    {
        try
        {
            var first = reader.ReadAsync(ct).AsTask().GetAwaiter().GetResult();
            var all = new SortedSet<string>(StringComparer.Ordinal) { first };
            while (true)
            {
                using var t = CancellationTokenSource.CreateLinkedTokenSource(ct);
                t.CancelAfter(Debounce);
                try { all.Add(reader.ReadAsync(t.Token).AsTask().GetAwaiter().GetResult()); }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested) { break; }
            }
            return string.Join(", ", all);
        }
        catch (OperationCanceledException)
        {
            return null;
        }
    }

    /// <summary>定義ファイル(YAML)だけを見る。実行の記録(runs/)や秘密(secrets/)は除く。</summary>
    public static bool IsDefinitionFile(string root, string path)
    {
        if (!(path.EndsWith(".yaml", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".yml", StringComparison.OrdinalIgnoreCase))) return false;
        var rel = Path.GetRelativePath(root, path).Replace('\\', '/');
        return !(rel.StartsWith("runs/", StringComparison.OrdinalIgnoreCase) || rel.StartsWith("secrets/", StringComparison.OrdinalIgnoreCase) || rel.StartsWith(".."));
    }

    private static string Name(Verdict v) => v.ToString().ToLowerInvariant();
}
