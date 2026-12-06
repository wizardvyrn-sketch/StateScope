namespace StateScope.Core.Definitions;

/// <summary>
/// シナリオの起動の上書き(1.30A、運用試行の改善案 T-3)の計算。純粋関数。
/// args は system.yaml の args を置き換え、env は system.yaml の env に重ねる(同じ名前はシナリオが勝つ)。
/// ${defs} / ${env:NAME} は渡された関数で置き換える(起動するときに。記録の定義には書いたままの形が残る)。
/// </summary>
public static class LaunchOverrides
{
    /// <summary>エージェントに送る、この起動だけの args と env(置き換え済み)。</summary>
    public static (string? Args, Dictionary<string, string> Env) Apply(LaunchDef system, LaunchOverrideDef ov, Func<string, string> expand)
    {
        var env = new Dictionary<string, string>(system.Env, StringComparer.Ordinal);
        foreach (var (k, v) in ov.Env ?? new()) env[k] = expand(v);
        return (ov.Args is null ? system.Args : expand(ov.Args), env);
    }

    /// <summary>記録に残す形: args は書いたまま、env は名前だけ(値に秘密を入れる対象があるため)。</summary>
    public static System.Text.Json.Nodes.JsonObject ForRecord(LaunchOverrideDef ov)
    {
        var o = new System.Text.Json.Nodes.JsonObject();
        if (ov.Args is not null) o["args"] = ov.Args;
        if (ov.Env is { Count: > 0 } env) o["env"] = new System.Text.Json.Nodes.JsonArray(env.Keys.Order(StringComparer.Ordinal).Select(k => (System.Text.Json.Nodes.JsonNode?)k).ToArray());
        return o;
    }
}
