using System.Text.RegularExpressions;

namespace StateScope.Core.Definitions;

/// <summary>
/// 秘密の値(1.16A、G-11): シナリオの入力に <c>${secret:名前}</c> と書くと、定義フォルダの <c>secrets/名前</c> のファイルの中身
/// (前後の空白と改行を除く)に置き換えて対象に送る。記録・レポート・AI に渡すものには置き換える前の <c>${secret:名前}</c> のまま残す。
/// secrets/ は Git の対象外(.gitignore)。
/// </summary>
public static partial class Secrets
{
    [GeneratedRegex(@"\$\{secret:([A-Za-z0-9_][A-Za-z0-9_.-]*)\}")]
    private static partial Regex Pattern();

    /// <summary>文に出てくる秘密の名前(出てくる順、重複なし)。</summary>
    public static List<string> Names(string? text) =>
        text is null ? new() : Pattern().Matches(text).Select(m => m.Groups[1].Value).Distinct(StringComparer.Ordinal).ToList();

    /// <summary>秘密のファイルの場所(定義フォルダからの相対)。</summary>
    public static string RelativePath(string name) => Path.Combine("secrets", name);

    /// <summary>
    /// 秘密を置き換える。<paramref name="read"/> は名前から値(無ければ null)。無い秘密があれば例外(メッセージに値は出さない)。
    /// </summary>
    public static string Expand(string text, Func<string, string?> read) =>
        Pattern().Replace(text, m =>
        {
            var name = m.Groups[1].Value;
            return read(name) ?? throw new DefinitionException($"secret '{name}' not found (secrets/{name})");
        });

    /// <summary>定義フォルダから秘密を読む(前後の空白と改行を除く)。無ければ null。</summary>
    public static string? ReadFrom(string defsRoot, string name)
    {
        var path = Path.Combine(defsRoot, RelativePath(name));
        return File.Exists(path) ? File.ReadAllText(path).Trim() : null;
    }
}
