namespace StateScope.Desktop;

/// <summary>
/// 画面に出すパスの表記。ユーザーのホームフォルダは %USERPROFILE% と書く(画面写真を共有したときに Windows のユーザー名が写らないように)。
/// 表示だけの置き換えで、ファイルの読み書きには元のパスを使う。
/// </summary>
public static class DisplayPaths
{
    private static readonly string Home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile).TrimEnd('\\');

    public static string Of(string? text) =>
        string.IsNullOrEmpty(text) || Home.Length < 4 ? text ?? "" : text.Replace(Home, "%USERPROFILE%", StringComparison.OrdinalIgnoreCase);
}
