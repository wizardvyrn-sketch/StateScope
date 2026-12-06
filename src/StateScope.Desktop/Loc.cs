using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Data;
using System.Windows.Markup;
using System.Windows.Media;

namespace StateScope.Desktop;

/// <summary>
/// 画面の文言(spec 10 §10.4)。Strings/ja.json と en.json(埋め込み)をキーで引く。言語を替えると <see cref="Changed"/> が出て、
/// XAML の <c>{loc:T キー}</c> はその場で替わる(画面を作り直さない)。画面に日本語を直接書かない。
/// </summary>
public static class Loc
{
    public const string Ja = "ja";
    public const string En = "en";

    private static readonly Dictionary<string, Dictionary<string, string>> Tables = new()
    {
        [Ja] = LoadTable(Ja),
        [En] = LoadTable(En),
    };

    public static string Language { get; private set; } = Ja;

    public static event Action? Changed;

    public static void Set(string language)
    {
        if (!Tables.ContainsKey(language) || language == Language) return;
        Language = language;
        ApplyFont();
        Changed?.Invoke();
    }

    /// <summary>キーの文言。無ければ ⟦キー⟧(抜けがすぐ分かるように)。</summary>
    public static string T(string key) =>
        Tables[Language].TryGetValue(key, out var s) ? s : Tables[En].TryGetValue(key, out var e) ? e : $"⟦{key}⟧";

    /// <summary>{0} などを埋める文言。</summary>
    public static string F(string key, params object?[] args) => string.Format(CultureInfo.CurrentCulture, T(key), args);

    /// <summary>本文の書体を言語に合わせる(英語は Segoe UI 系、日本語は BIZ UDPゴシック)。</summary>
    public static void ApplyFont()
    {
        if (Application.Current is { } app)
            app.Resources["UiFont"] = new FontFamily(Language == En
                ? "Segoe UI Variable Text, Segoe UI, BIZ UDPGothic, Yu Gothic UI"
                : "BIZ UDPGothic, Yu Gothic UI, Meiryo UI");
    }

    private static Dictionary<string, string> LoadTable(string lang)
    {
        using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream($"StateScope.Desktop.Strings.{lang}.json")
            ?? throw new InvalidOperationException($"missing string table: {lang}");
        return JsonSerializer.Deserialize<Dictionary<string, string>>(s) ?? new();
    }
}

/// <summary>XAML の束縛元。言語が替わると「Item[]」の変更を知らせる。</summary>
public sealed class LocSource : INotifyPropertyChanged
{
    public static LocSource Instance { get; } = new();

    private LocSource() => Loc.Changed += () => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item[]"));

    public string this[string key] => Loc.T(key);

    public event PropertyChangedEventHandler? PropertyChanged;
}

/// <summary>XAML の文言: <c>Text="{loc:T run.start}"</c>。</summary>
[MarkupExtensionReturnType(typeof(string))]
public sealed class TExtension : MarkupExtension
{
    public TExtension(string key) => Key = key;

    public string Key { get; set; }

    public override object ProvideValue(IServiceProvider serviceProvider) =>
        new Binding { Source = LocSource.Instance, Path = new PropertyPath($"[{Key}]"), Mode = BindingMode.OneWay }.ProvideValue(serviceProvider);
}

/// <summary>デスクトップの設定(%LOCALAPPDATA%\StateScope\desktop.json)。定義の中身は持たない。</summary>
public sealed class DesktopSettings
{
    public string? DefsPath { get; set; }
    public string Language { get; set; } = Loc.Ja;
    public bool Advanced { get; set; }
    public string AiCommand { get; set; } = "claude";
    public int MaxTokens { get; set; } = 50000;
    /// <summary>
    /// 実行時の環境変数(KEY=VALUE の行)。この PC の利用者の設定ファイルに平文で置く(暗号化しない、[仮案-29])。
    /// 定義ファイルには書かない。パスワードなどの秘密は置かず、ホストの環境変数で渡す。
    /// </summary>
    public string RunEnv { get; set; } = "";

    /// <summary>実行で借りる端末(カンマ区切り、run --attach と同じ)。空なら全部エージェントが起動する。</summary>
    public string RunAttach { get; set; } = "";

    /// <summary>設定ファイルの場所。既定は %LOCALAPPDATA%\StateScope\desktop.json。起動引数 --settings で差し替える(検証用)。</summary>
    public static string FilePath { get; set; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "StateScope", "desktop.json");

    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    public static DesktopSettings Load()
    {
        try
        {
            return File.Exists(FilePath) ? JsonSerializer.Deserialize<DesktopSettings>(File.ReadAllText(FilePath)) ?? new() : new();
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            return new();
        }
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, Options));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // 設定が保存できなくても操作は続ける
        }
    }
}
