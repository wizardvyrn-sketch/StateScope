using StateScope.Core.Definitions;

namespace StateScope.Core.Judging;

/// <summary>
/// モデルに照らして、端末の状態がどの状態か、どの禁止状態に当たるかを決める(純粋関数)。
/// 実行中の到達待ち(ホスト)と、記録からの判定(判定エンジン)の両方がこれを使う。
/// </summary>
public static class Evaluator
{
    /// <summary>当てはまる最初の状態の名前。無ければ null。</summary>
    public static string? MatchState(TerminalModel model, TermState s)
    {
        foreach (var (name, def) in model.States)
            if (Matches(def, s)) return name;
        return null;
    }

    public static bool Matches(StateDef def, TermState s, IReadOnlyDictionary<string, ExpectValue>? extra = null)
    {
        if (def.Screen is not null && def.Screen != s.Screen) return false;
        if (def.Dialog is null) { if (s.Dialog is not null) return false; }
        else if (def.Dialog != "*" && def.Dialog != s.Dialog) return false;
        foreach (var (key, ev) in def.Expect)
            if (!ev.Matches(s.Get(key))) return false;
        if (extra is not null)
            foreach (var (key, ev) in extra)
                if (!ev.Matches(s.Get(key))) return false;
        return true;
    }

    /// <summary>
    /// 状態に合わない条件(1.29A、T-1): 画面・ダイアログ・期待値・追加の条件(ステップの expect)のうち外れたもの。
    /// 空なら <see cref="Matches"/> と同じく当てはまる。`check` の状態ごとの理由と、判定の到達の時間切れの理由が使う。
    /// </summary>
    public static List<Mismatch> Mismatches(StateDef def, TermState s, IReadOnlyDictionary<string, ExpectValue>? extra = null)
    {
        var list = new List<Mismatch>();
        if (def.Screen is not null && def.Screen != s.Screen) list.Add(new Mismatch("screen", null, s.Screen, def.Screen));
        if (def.Dialog is null) { if (s.Dialog is not null) list.Add(new Mismatch("dialog", null, s.Dialog, null)); }
        else if (def.Dialog != "*" && def.Dialog != s.Dialog) list.Add(new Mismatch("dialog", null, s.Dialog, def.Dialog));
        foreach (var (key, ev) in def.Expect)
            if (!ev.Matches(s.Get(key))) list.Add(new Mismatch("value", key, Show(s.Get(key)), ev.ToString()));
        if (extra is not null)
            foreach (var (key, ev) in extra)
                if (!ev.Matches(s.Get(key)))
                {
                    // 状態の expect とステップの expect が同じキーで外れたら1つにまとめる(期待を並べる)
                    int i = list.FindIndex(m => m.Kind == "value" && m.Key == key);
                    if (i >= 0) list[i] = list[i] with { Expected = $"{list[i].Expected}, {ev}" };
                    else list.Add(new Mismatch("value", key, Show(s.Get(key)), ev.ToString()));
                }
        return list;
    }

    /// <summary>値の短い表示(JSON の形、70 字まで)。</summary>
    public static string Show(System.Text.Json.Nodes.JsonNode? v)
    {
        if (v is null) return "null";
        var s = v.ToJsonString(new System.Text.Json.JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        return s.Length > 70 ? s[..67] + "..." : s;
    }

    /// <summary>当たっている禁止状態(ログの規則は除く)。名前の一覧。</summary>
    /// <param name="state">状態ごとの禁止(in、1.17A)を決める状態: 今当てはまった状態、無ければ直前に当てはまった状態。</param>
    public static List<string> Forbidden(TerminalModel model, TermState s, string? state = null)
    {
        var hits = new List<string>();
        foreach (var f in model.Forbidden)
        {
            if (f.In is not null && (state is null || !f.In.Contains(state))) continue;
            bool hit =
                (f.Dialog is not null && f.Dialog == s.Dialog) ||
                (f.Process is not null && f.Process == s.Process) ||
                (f.Screen is not null && f.Screen == s.Screen) ||
                (f.Expect is not null && f.Expect.All(p => p.Value.Matches(s.Get(p.Key))));
            if (hit) hits.Add(Name(f));
        }
        return hits;
    }

    /// <summary>
    /// 禁止状態の「中身」(1.6A): 値の組み合わせの禁止状態で、当たっている値。重複を禁じるキーは重複した項目ごと、
    /// ほかのキーは値。続いている禁止状態の中身に新しいものが加わったら、新しい指摘にするために使う。
    /// </summary>
    public static HashSet<string> ForbiddenSignature(TerminalModel model, string name, TermState s)
    {
        var sig = new HashSet<string>(StringComparer.Ordinal);
        foreach (var f in model.Forbidden.Where(f => f.Expect is not null && Name(f) == name))
            foreach (var (key, ev) in f.Expect!)
            {
                var v = s.Get(key);
                if (ev.Duplicates == true)
                    foreach (var g in ExpectValue.Items(v).GroupBy(x => x).Where(g => g.Count() > 1)) sig.Add($"{key}={g.Key}");
                else sig.Add($"{key}={ExpectValue.Text(v)}");
            }
        return sig;
    }

    public static bool LogForbidden(ForbiddenDef f, string? level, string message)
    {
        if (f.Log is null) return false;
        if (f.Log.Level is not null && LogLevels.Rank(level) < LogLevels.Rank(f.Log.Level)) return false;
        if (f.Log.Pattern is not null && !System.Text.RegularExpressions.Regex.IsMatch(message, f.Log.Pattern)) return false;
        return true;
    }

    public static string Name(ForbiddenDef f) => f.Name ?? (
        f.Dialog is not null ? $"dialog {f.Dialog}" :
        f.Process is not null ? $"process {f.Process}" :
        f.Screen is not null ? $"screen {f.Screen}" :
        f.Log is not null ? $"log {f.Log.Level ?? ""} {f.Log.Pattern ?? ""}".Trim() :
        f.Event is not null ? $"event {f.Event}" :
        "values " + string.Join(", ", f.Expect!.Select(p => $"{p.Key} {p.Value}")));

    /// <summary>
    /// 未定義の状態として扱わない状態か: 起動前・起動中(ウィンドウがまだ無い)・閉じた後・プロセスが落ちた後
    /// (落ちたことは禁止状態で拾う)。
    /// </summary>
    public static bool IsInactive(TermState s) =>
        s.Process is "notStarted" or "starting" or "closed" or "exited" or "crashed";
}

/// <summary>
/// 状態に合わない条件1つ(1.29A)。Kind: screen / dialog / value。
/// Actual: 今の画面・ダイアログ(無ければ null)、値は <see cref="Evaluator.Show"/> の形。Expected: 状態が求めるもの(ダイアログが無いことを求めるなら null)。
/// </summary>
public sealed record Mismatch(string Kind, string? Key, string? Actual, string? Expected)
{
    /// <summary>今の画面の文(statescope check)。</summary>
    public string Present() => Kind switch
    {
        "screen" => $"screen is {Actual ?? "(none)"}, the state needs {Expected}",
        "dialog" when Expected is null => $"dialog {Actual} is open, the state needs no dialog",
        "dialog" => $"dialog is {Actual ?? "(none)"}, the state needs {Expected}",
        _ => $"{Key} is {Actual}, expected {Expected}",
    };

    /// <summary>過去の時点の文(判定の到達の時間切れ)。</summary>
    public string Past() => Kind switch
    {
        "screen" => $"screen was {Actual ?? "(none)"} (expected {Expected})",
        "dialog" when Expected is null => $"dialog {Actual} was open (expected none)",
        "dialog" => $"dialog was {Actual ?? "(none)"} (expected {Expected})",
        _ => $"{Key} was {Actual} (expected {Expected})",
    };

    public System.Text.Json.Nodes.JsonObject ToJson() => new() { ["kind"] = Kind, ["key"] = Key, ["actual"] = Actual, ["expected"] = Expected };
}
