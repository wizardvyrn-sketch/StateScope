using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace StateScope.Core.Symbols;

/// <summary>状態記号の種類。</summary>
[JsonConverter(typeof(JsonStringEnumConverter<SymbolKind>))]
public enum SymbolKind
{
    /// <summary>前回から変わった値だけ。</summary>
    [JsonStringEnumMemberName("diff")] Diff,

    /// <summary>参照する要素の値すべて。接続直後、ホストの要求時、連番が飛んだときに送る。</summary>
    [JsonStringEnumMemberName("full")] Full,
}

/// <summary>
/// エージェントがホストへ送る状態記号1件(concept §5.3, U-3)。
/// 共通の外枠(種類、端末、連番、時刻)と、平らな「要素.属性 → 値」の対応からなる。
/// 値のキーはモデル(model/*.yaml)の expect と同じなので、そのまま照合できる。
/// </summary>
/// <remarks>
/// [仮案-02] JSON の項目名(kind / t / term / seq / screen / dialog / values)は P-0 の結果を見て確定する。
/// concept §2.1 の例は差分を "diff" という項目に入れているが、種類を kind で表し、差分と全体の両方を values に入れる形にした。
/// </remarks>
public sealed record StateSymbol
{
    [JsonPropertyName("kind")] public required SymbolKind Kind { get; init; }

    /// <summary>エージェントの時計での時刻。端末間の時計のずれは補正せず、別に記録する(2.4-4)。</summary>
    [JsonPropertyName("t")] public required DateTimeOffset Time { get; init; }

    /// <summary>論理端末の名前(system.yaml の端末名)。</summary>
    [JsonPropertyName("term")] public required string Terminal { get; init; }

    /// <summary>端末ごとの連番。1件ごとに1つ増える。</summary>
    [JsonPropertyName("seq")] public required long Seq { get; init; }

    /// <summary>画面 ID。どの画面判定ルールにも当てはまらなければ null。</summary>
    [JsonPropertyName("screen")] public string? Screen { get; init; }

    /// <summary>前面に出ているダイアログの ID。無ければ null。</summary>
    [JsonPropertyName("dialog")] public string? Dialog { get; init; }

    /// <summary>「要素.属性」→ 値。値は JSON のスカラー(真偽、数、文字列、null)。</summary>
    [JsonPropertyName("values")] public required IReadOnlyDictionary<string, JsonNode?> Values { get; init; }
}

/// <summary>状態記号の JSON の読み書き。</summary>
public static class SymbolJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = false,
    };

    public static string Serialize(StateSymbol symbol) => JsonSerializer.Serialize(symbol, Options);

    public static StateSymbol Deserialize(string json) =>
        JsonSerializer.Deserialize<StateSymbol>(json, Options)
        ?? throw new JsonException("state symbol is null");
}
