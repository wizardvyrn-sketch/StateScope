using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Nodes;
using StateScope.Core.Definitions;
using StateScope.Core.Symbols;

namespace StateScope.Core.Judging;

/// <summary>
/// 1.64A: ステップの確認の http(04 §4.4、[仮案-97])の規則(純粋)。送るのはホスト(Runner)、判定は記録から(Judge)。
/// </summary>
public static class HttpCheckRule
{
    public static readonly string[] Methods = ["GET", "HEAD", "POST", "PUT", "PATCH", "DELETE"];

    /// <summary>応答の本文を読む上限。超えたら決められない。</summary>
    public const int MaxBody = 5 * 1024 * 1024;

    public static string MethodOf(HttpCheckDef h) => (h.Method ?? "GET").ToUpperInvariant();

    /// <summary>何度送っても対象が変わらない要求か(within でやり直してよいのはこれだけ)。</summary>
    public static bool IsRepeatable(HttpCheckDef h) => MethodOf(h) is "GET" or "HEAD";

    /// <summary>
    /// 送ってよい先(スキームとホストとポート): 対象のシステムとして system.yaml に書いてある URL(端末の launch.url・http.url、commands の http)と、
    /// checkOrigins に書いたもの。シナリオから任意の先へ要求を送れないようにする(実行してよいコマンドを commands に限るのと同じ、2.7-5)。
    /// </summary>
    public static SortedSet<string> AllowedOrigins(SystemDef system)
    {
        var set = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var t in system.Terminals.Values) { Add(t.Launch?.Url); Add(t.Http?.Url); }
        foreach (var c in system.Commands.Values) { Add(UrlOf(c.Http)); Add(UrlOf(c.Attached?.Http)); }
        foreach (var o in system.CheckOrigins) Add(o);
        return set;
        void Add(string? url) { if (OriginOf(url) is { } o) set.Add(o); }
        static string? UrlOf(string? http) => http?.Split(' ', 2, StringSplitOptions.TrimEntries) is [_, var u] ? u : null;
    }

    /// <summary>http / https の URL の先。読めなければ null。変数(<c>${</c>)より前だけで決まるもの(先を変数にはできない)。</summary>
    public static string? OriginOf(string? url)
    {
        if (url is null) return null;
        int v = url.IndexOf("${", StringComparison.Ordinal);
        if (v >= 0)
        {
            // 先の部分が閉じている(パス・問い合わせに入っている)ときだけ
            int s = url.IndexOf("://", StringComparison.Ordinal);
            int p = s < 0 ? -1 : url.IndexOfAny(['/', '?', '#'], s + 3);
            if (p < 0 || p > v) return null;
            url = url[..v];
        }
        return Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme is "http" or "https" && u.UserInfo.Length == 0
            ? u.GetLeftPart(UriPartial.Authority).ToLowerInvariant() : null;
    }

    /// <summary>
    /// 1 回の応答を分ける。<paramref name="status"/> が null なら応答が無かった(<paramref name="error"/> に理由)= 決められない。
    /// 状態コード → 本文の文字(text)→ JSON の値(expect)の順に見て、外れたものをすべて理由に並べる。
    /// </summary>
    public static CheckTry Classify(HttpCheckDef h, int? status, string? body, string? error)
    {
        if (status is not int code) return new("error", null, null, error ?? "no response");
        var seen = new List<string> { $"status {code}" };
        CheckTry Result(string r, string reason) => new(r, null, Cut(string.Join(", ", seen), 200), reason);
        bool statusOk = h.Status is { } es ? es.Matches(JsonValue.Create(code)) : code is >= 200 and <= 299;
        // 状態コードが違えば本文は比べない(誤りの応答は形が違うのがふつうで、値の外れを並べても役に立たない)
        if (!statusOk) return Result("fail", $"status was {code} (expected {(h.Status is null ? "200-299" : h.Status.ToString())})");
        if (error is not null) return Result("error", error);
        var wrong = new List<string>();
        if (h.Text is { } tx && !tx.Matches(JsonValue.Create(body ?? ""))) wrong.Add($"body was {Evaluator.Show(JsonValue.Create(body ?? ""))} (expected {tx})");
        if (h.Expect is { Count: > 0 })
        {
            JsonNode? json;
            try { json = JsonNode.Parse(body ?? ""); }
            catch (JsonException) { return Result("error", $"the response is not JSON (status {code}, {(body ?? "").Length} characters)"); }
            foreach (var (path, ev) in h.Expect)
            {
                var v = HttpValues.Extract(json, new HttpValueDef { Path = path });
                seen.Add($"{path}={Evaluator.Show(v)}");
                if (!ev.Matches(v)) wrong.Add($"{(path.Length == 0 ? "the response" : path)} was {Evaluator.Show(v)} (expected {ev})");
            }
        }
        return wrong.Count == 0 ? Result("pass", "the response matched") : Result("fail", string.Join("; ", wrong));
    }

    /// <summary>本文の変数の埋め方: JSON なら文字列の中身として逃がす(値の引用符で本文が崩れない)。ほかの形はそのまま。</summary>
    public static string EscapeForBody(string value, string? contentType) =>
        IsJson(contentType) ? JsonEncodedText.Encode(value, System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping).ToString() : value;

    public static bool IsJson(string? contentType) =>
        contentType is null || (MediaTypeHeaderValue.TryParse(contentType, out var m) && m.MediaType is { } t && (t.EndsWith("/json", StringComparison.OrdinalIgnoreCase) || t.EndsWith("+json", StringComparison.OrdinalIgnoreCase)));

    /// <summary>記録とレポートに出す名前(秘密は URL に書けないので、変数を置き換えた後の URL をそのまま出す)。</summary>
    public static string NameOf(HttpCheckDef h, string? url = null) => $"{MethodOf(h)} {url ?? h.Url}";

    private static string Cut(string s, int max) => s.Length <= max ? s : s[..max] + "…";
}
