namespace StateScope.Core;

public static class AppInfo
{
    /// <summary>docs/Version.md の最新の行と一致させる。</summary>
    public const string Version = "1.36A";

    /// <summary>
    /// 定義ファイル(system.yaml, screens/, model/, scenarios/)の形式の版。各ファイルに <c>schema: 1</c> と書く(concept §6, U-2)。
    /// 互換性のない変更をしたら上げる。
    /// </summary>
    public const int DefinitionSchema = 1;
}
