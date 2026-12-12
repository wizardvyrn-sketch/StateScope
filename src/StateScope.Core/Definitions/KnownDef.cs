namespace StateScope.Core.Definitions;

/// <summary>
/// known.yaml(1.47A、spec 04 §4.1.1、[仮案-81]): 既知の不具合の一覧。当てはまった指摘に「既知」と印を付けるだけで、判定は変えない。
/// モデルのハッシュには含めない。
/// </summary>
public sealed class KnownDef
{
    public int Schema { get; set; }
    public List<KnownIssueDef> Known { get; set; } = new();
}

public sealed class KnownIssueDef
{
    /// <summary>理由(必須。要約に出る。例: 課題の番号)。</summary>
    public string Reason { get; set; } = "";

    /// <summary>シナリオ ID(完全一致、任意)。</summary>
    public string? Scenario { get; set; }

    /// <summary>指摘の種類(完全一致、任意)。</summary>
    public string? Kind { get; set; }

    /// <summary>端末(完全一致、任意)。</summary>
    public string? Terminal { get; set; }

    /// <summary>指摘の文に含む文字列。</summary>
    public string? Contains { get; set; }

    /// <summary>指摘の文の正規表現。</summary>
    public string? Pattern { get; set; }

    /// <summary>この日(yyyy-MM-dd、その日を含む)より後は当てはめない。</summary>
    public string? Until { get; set; }
}
