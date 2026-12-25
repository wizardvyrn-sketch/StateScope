using StateScope.Core.Definitions;

namespace StateScope.Core.Judging;

/// <summary>1.65A([仮案-98]): 端末をまたぐ禁止(モデルの never)の、記録に依らない部分。</summary>
public static class NeverRules
{
    /// <summary>端末が 2 つ以上のときの既定の長さ。値は端末ごとに別々に届くので、入れ替わりの一瞬を違反にしない。</summary>
    public static readonly TimeSpan DefaultFor = TimeSpan.FromMilliseconds(500);

    /// <summary>規則が見る端末(書いた順、重複なし)。</summary>
    public static List<string> Terminals(NeverDef r) =>
        [.. (r.When?.Keys.Select(TermOf) ?? []).Concat(r.States?.Keys ?? Enumerable.Empty<string>()).Concat(r.Event is null ? [] : [TermOf(r.Event)]).Distinct(StringComparer.Ordinal)];

    public static TimeSpan ForOf(NeverDef r) => Duration.Parse(r.For, Terminals(r).Count > 1 ? DefaultFor : TimeSpan.Zero);

    /// <summary>この規則が効いているか: ステップ &gt; シナリオの setup &gt; 規則の off(既定は効く)。</summary>
    public static bool Enabled(NeverDef r, ScenarioDef? scenario, StepDef? step) =>
        Switch(step?.Never?.GetValueOrDefault(r.Name)) ?? Switch(scenario?.Setup.Never?.GetValueOrDefault(r.Name)) ?? !r.Off;

    /// <summary>on / off(true / false でもよい)。ほかは null。</summary>
    public static bool? Switch(string? text) => text?.ToLowerInvariant() switch { "on" or "true" => true, "off" or "false" => false, _ => null };

    public static string TermOf(string reference) { int i = reference.IndexOf('.'); return i < 0 ? reference : reference[..i]; }
    public static string KeyOf(string reference) { int i = reference.IndexOf('.'); return i < 0 ? "" : reference[(i + 1)..]; }
}
