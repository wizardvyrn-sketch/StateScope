namespace StateScope.Core.Protocol;

/// <summary>
/// Web の端末の goto の行き先(1.23A、機能案 P-6)。純粋関数。行き先は今のページの URL から解決し(パスなら同じサイトの中)、
/// <c>launch.url</c> と同じオリジン(スキーム・ホスト・ポート)だけを許す [仮案-50]。エージェントがこれで確かめてから移動する。
/// </summary>
public static class WebNavigation
{
    /// <summary>行き先を解決する。許さないときは Url が null で Error に理由。</summary>
    public static (Uri? Url, string? Error) Resolve(string? currentUrl, string launchUrl, string target)
    {
        if (string.IsNullOrWhiteSpace(target)) return (null, "goto needs a URL or a path");
        if (!Uri.TryCreate(launchUrl, UriKind.Absolute, out var launch)) return (null, $"launch.url is not an absolute URL: {launchUrl}");
        // 今のページが http(s) でなければ(about:blank など)、launch.url から解決する
        var basis = Uri.TryCreate(currentUrl, UriKind.Absolute, out var cur) && cur.Scheme is "http" or "https" ? cur : launch;
        if (!Uri.TryCreate(basis, target.Trim(), out var url) || url.Scheme is not ("http" or "https"))
            return (null, $"goto: not an http(s) URL or path: {target}");
        if (Origin(url) != Origin(launch))
            return (null, $"goto refused: {Origin(url)} is not the origin of launch.url ({Origin(launch)})");
        return (url, null);
    }

    public static string Origin(Uri u) => u.GetLeftPart(UriPartial.Authority).ToLowerInvariant();
}
