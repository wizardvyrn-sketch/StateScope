using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using StateScope.Core.Definitions;
using StateScope.Core.Symbols;

namespace StateScope.Core.Protocol;

/// <summary>
/// ホストとエージェントの間の WebSocket のメッセージ(JSON のテキスト1件)。
/// type: hello(最初に双方から) / req(ホスト → エージェント) / res(応答) / symbol / log / event / cpu / action / operation(エージェント → ホスト)
/// </summary>
public sealed record WireMessage
{
    [JsonPropertyName("type")] public required string Type { get; init; }
    [JsonPropertyName("id")] public long? Id { get; init; }
    [JsonPropertyName("op")] public string? Op { get; init; }
    [JsonPropertyName("args")] public JsonObject? Args { get; init; }
    [JsonPropertyName("ok")] public bool? Ok { get; init; }
    [JsonPropertyName("error")] public string? Error { get; init; }
    [JsonPropertyName("data")] public JsonNode? Data { get; init; }
    [JsonPropertyName("symbol")] public StateSymbol? Symbol { get; init; }
    [JsonPropertyName("log")] public LogLine? Log { get; init; }
    [JsonPropertyName("event")] public ProbeEventLine? Event { get; init; }
    [JsonPropertyName("operation")] public OperationLine? Operation { get; init; }
    [JsonPropertyName("token")] public string? Token { get; init; }
    [JsonPropertyName("version")] public string? Version { get; init; }
}

/// <summary>ログ転送の1行(U-9)。</summary>
public sealed record LogLine
{
    [JsonPropertyName("term")] public required string Terminal { get; init; }
    [JsonPropertyName("t")] public required DateTimeOffset Time { get; init; }
    [JsonPropertyName("level")] public string? Level { get; init; }
    [JsonPropertyName("msg")] public required string Message { get; init; }
}

/// <summary>プローブの出来事(1.5A、<c>StateProbe.Event</c>)。type "event" で送る。</summary>
public sealed record ProbeEventLine
{
    [JsonPropertyName("term")] public required string Terminal { get; init; }
    [JsonPropertyName("t")] public required DateTimeOffset Time { get; init; }
    [JsonPropertyName("name")] public required string Name { get; init; }
    [JsonPropertyName("data")] public JsonObject? Data { get; init; }
}

/// <summary>
/// 人の操作のイベント(1.48A、observe --draft、spec 03 §3.2・06 §6.8)。type "operation" で送る。
/// Kind は UIA の invoked / selected / value / toggle / isSelected / expand か、WinEvents の we:state / we:value / we:selection / we:name / we:focus / we:dialogStart / we:dialogEnd。
/// </summary>
public sealed record OperationLine
{
    [JsonPropertyName("term")] public required string Terminal { get; init; }
    [JsonPropertyName("t")] public required DateTimeOffset Time { get; init; }
    [JsonPropertyName("kind")] public required string Kind { get; init; }

    /// <summary>要素の AutomationId(WinEvents の子の項目は空)。</summary>
    [JsonPropertyName("el")] public string Element { get; init; } = "";

    /// <summary>コントロールの種類(UIA の名前か WinEvents の "role N")。</summary>
    [JsonPropertyName("ctrl")] public string Control { get; init; } = "";
    [JsonPropertyName("name")] public string Name { get; init; } = "";

    /// <summary>値。WinEvents の状態は "state=0x…"。パスワード欄は filled / empty。</summary>
    [JsonPropertyName("value")] public string Value { get; init; } = "";

    /// <summary>持ち主の AutomationId(AutomationId が無いか数字だけの要素から親へたどった最初のもの)。</summary>
    [JsonPropertyName("owner")] public string Owner { get; init; } = "";
}

/// <summary>エージェントに渡す、論理端末1つの設定(configure 要求)。パスはホストで絶対パスにしてから送る([仮案-11])。</summary>
public sealed record TerminalConfig
{
    public required string Name { get; init; }
    public required string Adapter { get; init; }
    public LaunchDef? Launch { get; init; }
    public LogSourceDef? Log { get; init; }

    /// <summary>データ源(adapter: http、1.6A)。</summary>
    public HttpSourceDef? Http { get; init; }

    /// <summary>1.62A(adapter: android)。</summary>
    public AndroidDef? Android { get; init; }
    public required ScreensDef Screens { get; init; }

    /// <summary>読む「要素.属性」のキー。</summary>
    public required List<string> Watch { get; init; }

    /// <summary>1.42A(N-2): 操作する要素のキー(読まない)。エージェントは参照要素と一緒に先に探し、操作に使い回す([仮案-74]、03 §3.1.3)。</summary>
    public List<string> Targets { get; init; } = new();

    public int PollMs { get; init; } = 100;

    /// <summary>送るプローブの出来事の名前(モデルの events に書いたものだけ。1.5A)。</summary>
    public List<string> ProbeEvents { get; init; } = new();

    /// <summary>許可した故障の注入(system.yaml の faults。1.8A)。エージェントは kill をこれに kill があるときだけ受ける。</summary>
    public List<string> Faults { get; init; } = new();

    /// <summary>1.37A(X-10): 標準のダイアログのボタンを Win32 の WM_COMMAND で押してよい(system.yaml の win32Dialogs)。</summary>
    public bool Win32Dialogs { get; init; }

    /// <summary>1.48A(G-1): 人の操作を聞いて送る(observe --draft、uia の端末だけ。06 §6.8)。</summary>
    public bool RecordOperations { get; init; }
}

/// <summary>要求の名前(op)。</summary>
public static class Ops
{
    public const string Ping = "ping";            // → { time }
    public const string Configure = "configure";  // args: { terminals: TerminalConfig[] }
    public const string Launch = "launch";        // args: { term } → { pid?, browser? }
    public const string Close = "close";          // args: { term }
    public const string Act = "act";              // args: { term, action: click|type|select|goto|reload, key, text? }
    public const string Prepare = "prepare";      // 1.43A(N-3): args は act と同じ(要素への操作だけ)→ { findMs, waitedMs, reused?, readMs? }。探して押せると確かめ、呼ばずに保持する
    public const string Fire = "fire";            // 1.43A(N-3): args: { term, at }(at はエージェントの時計)→ act の応答 + { lateMs }。準備した操作を時刻 at に呼ぶ
    public const string Full = "full";            // args: { term } → 全体の状態記号を送らせる
    public const string Screenshot = "screenshot"; // args: { term } → { png: base64 }
    public const string Tree = "tree";            // args: { term } → 要素ツリー
    public const string Status = "status";        // → { interactive, terminals }
    public const string Attach = "attach";        // args: { term } → { pid }。起動済みの同じ実行ファイルのプロセスを借りる(1.4A、エージェントの --allow-attach が要る)
    public const string Kill = "kill";            // args: { term }。対象アプリを強制終了する(故障の注入、1.8A。設定の faults に kill があるときだけ)
    public const string Inspect = "inspect";      // args: InspectRequest → InspectResult(1.4A、statescope check)
}

/// <summary>
/// 要素の指定を今の画面で確かめる要求(1.4A、statescope check)。エージェントの設定ではなく、ここで渡す定義で探す
/// (定義を直しながら確かめるため。エージェントを設定し直さなくてよい)。
/// </summary>
public sealed record InspectRequest
{
    public required string Term { get; init; }

    /// <summary>探す要素(名前 → 探し方)。screens に書いていない要素は空の探し方(既定の探し方)で渡す。</summary>
    public required Dictionary<string, ElementDef> Elements { get; init; }

    /// <summary>読む「要素.属性」のキー。</summary>
    public required List<string> Keys { get; init; }
}

/// <summary>inspect の結果。値はマスクをかけたもの。</summary>
public sealed record InspectResult
{
    public string? Process { get; init; }
    public string? Title { get; init; }
    public string? Url { get; init; }
    public string? Dialog { get; init; }

    /// <summary>プローブが申告した画面(あれば)。</summary>
    public string? ProbeScreen { get; init; }

    public Dictionary<string, JsonNode?> Values { get; init; } = new(StringComparer.Ordinal);

    /// <summary>要素ごとの、当たった数と誤り(CSS の書き方の誤りなど)。</summary>
    public Dictionary<string, ElementMatch> Matches { get; init; } = new(StringComparer.Ordinal);

    /// <summary>プローブが値を申告している要素の名前(1.32A、T-6)。エージェントはこれらを画面で探さない。</summary>
    public List<string> ProbeElements { get; init; } = [];
}

public sealed record ElementMatch
{
    public int Count { get; init; }
    public string? Error { get; init; }
}

public static class WireJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static string Serialize(WireMessage m) => JsonSerializer.Serialize(m, Options);

    public static WireMessage Deserialize(string text) =>
        JsonSerializer.Deserialize<WireMessage>(text, Options) ?? throw new JsonException("message is null");
}
