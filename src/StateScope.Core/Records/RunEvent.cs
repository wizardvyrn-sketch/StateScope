using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using StateScope.Core.Symbols;

namespace StateScope.Core.Records;

/// <summary>
/// 実行の記録(runs/&lt;実行ID&gt;/events.jsonl)の1行。判定エンジンはこの記録だけから判定する(再判定の前提、2.8-3)。
/// <c>ev</c> の値:
/// run.start / clock / scenario.start / command / launch / step.start / action / capture / symbol / log / probe.event / mark(試験者の印、1.7A)/ interim(途中の判定の統計、1.7A)/ cpu /
/// evidence / step.end / agent.lost / scenario.end / run.end
/// </summary>
public sealed record RunEvent
{
    [JsonPropertyName("ev")] public required string Ev { get; init; }

    /// <summary>ホストが受け取った(書いた)時刻。判定の時間はこれで測る([仮案-10])。</summary>
    [JsonPropertyName("rt")] public required DateTimeOffset Rt { get; init; }

    [JsonPropertyName("scenario")] public string? Scenario { get; init; }

    /// <summary>ステップ番号(1 から)。</summary>
    [JsonPropertyName("step")] public int? Step { get; init; }

    [JsonPropertyName("term")] public string? Terminal { get; init; }

    [JsonPropertyName("symbol")] public StateSymbol? Symbol { get; init; }

    [JsonPropertyName("op")] public string? Op { get; init; }

    [JsonPropertyName("ok")] public bool? Ok { get; init; }

    [JsonPropertyName("error")] public string? Error { get; init; }

    [JsonPropertyName("level")] public string? Level { get; init; }

    [JsonPropertyName("msg")] public string? Message { get; init; }

    /// <summary>その他の項目(シナリオやステップの定義、時計のずれ、証拠のパスなど)。</summary>
    [JsonPropertyName("data")] public JsonObject? Data { get; init; }
}

public static class RecordJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static string Serialize(RunEvent e) => JsonSerializer.Serialize(e, Options);

    public static RunEvent Deserialize(string line) =>
        JsonSerializer.Deserialize<RunEvent>(line, Options) ?? throw new JsonException("event is null");

    public static List<RunEvent> ReadFile(string path) =>
        File.ReadLines(path).Where(l => !string.IsNullOrWhiteSpace(l)).Select(Deserialize).ToList();

    public static JsonObject ToObject<T>(T value) =>
        JsonSerializer.SerializeToNode(value, Options)?.AsObject() ?? new JsonObject();

    public static T? FromNode<T>(JsonNode? node) => node is null ? default : node.Deserialize<T>(Options);
}

/// <summary>events.jsonl への追記。1行ずつ書いてすぐ流す(途中で落ちても記録が残る)。</summary>
public sealed class RecordWriter : IDisposable
{
    private readonly StreamWriter _w;
    private readonly object _lock = new();
    private readonly List<RunEvent> _events = new();

    public RecordWriter(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        _w = new StreamWriter(path, append: false, new System.Text.UTF8Encoding(false)) { AutoFlush = true };
    }

    public void Write(RunEvent e)
    {
        lock (_lock)
        {
            _w.WriteLine(RecordJson.Serialize(e));
            _events.Add(e);
        }
    }

    /// <summary>これまでに書いた記録の写し。</summary>
    public List<RunEvent> Snapshot()
    {
        lock (_lock) return new List<RunEvent>(_events);
    }

    public void Dispose()
    {
        lock (_lock) _w.Dispose();
    }
}
