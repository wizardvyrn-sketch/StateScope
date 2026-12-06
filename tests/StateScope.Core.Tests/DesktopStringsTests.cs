using System.Text.Json;
using System.Text.RegularExpressions;

namespace StateScope.Core.Tests;

/// <summary>
/// デスクトップ画面の文言表(Strings/ja.json, en.json)の点検。画面は Windows 専用なのでビルドせず、ファイルだけを読む。
/// - 日本語と英語でキーが同じ
/// - XAML / C# で使っているキーが全部ある
/// - XAML に日本語を直書きしていない(コメントは除く。文言は表に置く)
/// </summary>
public partial class DesktopStringsTests
{
    private static string DesktopDir()
    {
        var root = Path.GetDirectoryName(Path.GetDirectoryName(CliTests.SampleDefs()))!;
        return Path.Combine(root, "src", "StateScope.Desktop");
    }

    private static Dictionary<string, string> Table(string lang) =>
        JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(Path.Combine(DesktopDir(), "Strings", $"{lang}.json")))!;

    private static IEnumerable<string> Sources(string pattern) =>
        Directory.EnumerateFiles(DesktopDir(), pattern, SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"));

    [GeneratedRegex(@"loc:T ([A-Za-z0-9.]+)|Loc\.[TF]\(""([A-Za-z0-9.]+)""")]
    private static partial Regex KeyUse();

    [GeneratedRegex(@"<!--.*?-->", RegexOptions.Singleline)]
    private static partial Regex XmlComment();

    [GeneratedRegex(@"[぀-ヿ一-鿿]")]
    private static partial Regex Japanese();

    [Fact]
    public void Japanese_and_English_tables_have_the_same_keys()
    {
        var ja = Table("ja").Keys.ToHashSet();
        var en = Table("en").Keys.ToHashSet();
        Assert.Empty(ja.Except(en));
        Assert.Empty(en.Except(ja));
    }

    [Fact]
    public void Every_key_used_in_the_desktop_app_exists()
    {
        var keys = Table("ja").Keys.ToHashSet();
        var used = Sources("*.xaml").Concat(Sources("*.cs"))
            .SelectMany(f => KeyUse().Matches(File.ReadAllText(f)).Select(m => m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value))
            .ToHashSet();
        Assert.NotEmpty(used);
        Assert.Empty(used.Except(keys));
    }

    [Fact]
    public void Xaml_has_no_hard_coded_Japanese_text()
    {
        foreach (var f in Sources("*.xaml"))
        {
            var text = XmlComment().Replace(File.ReadAllText(f), "");
            Assert.False(Japanese().IsMatch(text), $"{Path.GetFileName(f)} has Japanese text outside comments; put it in Strings/*.json");
        }
    }
}
