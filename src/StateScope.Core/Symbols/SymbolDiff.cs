using System.Text.Json.Nodes;

namespace StateScope.Core.Symbols;

/// <summary>参照要素の値の、前回との差分を求める(純粋関数)。エージェントが送る前に使う。</summary>
public static class SymbolDiff
{
    /// <summary>
    /// <paramref name="previous"/> から <paramref name="current"/> へ変わったキーだけを返す。
    /// [仮案-03] 前回にあって今回に無いキー(要素が消えた)は、値を null にして返す。
    /// </summary>
    public static Dictionary<string, JsonNode?> Compute(
        IReadOnlyDictionary<string, JsonNode?> previous,
        IReadOnlyDictionary<string, JsonNode?> current)
    {
        var diff = new Dictionary<string, JsonNode?>(StringComparer.Ordinal);

        foreach (var (key, value) in current)
        {
            if (!previous.TryGetValue(key, out var old) || !JsonNode.DeepEquals(old, value))
                diff[key] = value?.DeepClone();
        }

        foreach (var key in previous.Keys)
        {
            if (!current.ContainsKey(key) && previous[key] is not null)
                diff[key] = null;
        }

        return diff;
    }
}
