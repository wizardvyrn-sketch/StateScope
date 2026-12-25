namespace StateScope.Core.Records;

/// <summary>前の実行から変わった環境 1 つ。</summary>
public sealed record EnvironmentChange(string Name, string From, string To);

/// <summary>
/// 1.69A([仮案-104]): 実行の環境(StateScope の版・エージェントの PC の OS・ブラウザーや端末の版)。記録から読む。
/// 履歴の比較の鍵には入れない(版が上がるたびに履歴が切れてしまう)。代わりに、直前の実行から変わったものを比較の結果に添える
/// (新しい指摘が、対象の変更によるものか、環境の版によるものかを見分ける手がかり)。分けて比べたい環境は labels か --system で分ける。
/// </summary>
public static class RunEnvironment
{
    public static SortedDictionary<string, string> Of(IEnumerable<RunEvent> events)
    {
        var env = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var e in events)
        {
            string? Str(string key) => e.Data?[key] is System.Text.Json.Nodes.JsonValue v && v.TryGetValue<string>(out var s) && s.Length > 0 ? s : null;
            switch (e.Ev)
            {
                case "run.start" when Str("version") is { } version: env["statescope"] = version; break;
                case "preflight" when Str("agent") is { } agent && e.Data!["status"] is System.Text.Json.Nodes.JsonObject st
                    && (string?)st["osVersion"] is { } os: env[$"agent {agent}"] = os; break;
                case "launch" when e.Terminal is { } term && (Str("browser") ?? Str("device")) is { } on: env[term] = on; break;
            }
        }
        return env;
    }

    /// <summary>版が変わったもの(名前の順)。片方の実行にだけあるものは数えない(流したシナリオの違いや、古い記録でも起きるため)。</summary>
    public static List<EnvironmentChange> Compare(IReadOnlyDictionary<string, string> before, IReadOnlyDictionary<string, string> now) =>
        [.. now.Where(p => before.TryGetValue(p.Key, out var was) && was != p.Value).OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => new EnvironmentChange(p.Key, before[p.Key], p.Value))];

    public static string Show(IReadOnlyDictionary<string, string> env) => string.Join(", ", env.Select(p => $"{p.Key}: {p.Value}"));
}
