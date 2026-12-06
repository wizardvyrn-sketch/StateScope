using System.Text.Json.Nodes;
using StateScope.Core.Definitions;

namespace StateScope.Core.Symbols;

/// <summary>
/// データ源(adapter: http、1.6A)の JSON の応答から値を取り出す(純粋関数。エージェントが使い、テストで確かめる)。
/// </summary>
public static class HttpValues
{
    public static Dictionary<string, JsonNode?> Extract(JsonNode? response, IReadOnlyDictionary<string, HttpValueDef> defs)
    {
        var values = new Dictionary<string, JsonNode?>(StringComparer.Ordinal);
        foreach (var (key, def) in defs) values[key] = Extract(response, def);
        return values;
    }

    public static JsonNode? Extract(JsonNode? response, HttpValueDef def)
    {
        var node = Walk(response, def.Path);
        if (node is JsonArray arr)
        {
            var items = arr.Where(x => def.Where is null || def.Where.All(w => ExpectValue.Text(Walk(x, w.Key)) == w.Value)).ToList();
            if (def.Count) return items.Count;
            var picked = items.Select(x => def.Select is null ? x : Walk(x, def.Select)).ToList();
            if (def.First) return picked.FirstOrDefault()?.DeepClone();
            if (def.Last) return picked.LastOrDefault()?.DeepClone();
            return new JsonArray(picked.Select(x => x?.DeepClone()).ToArray());
        }
        if (def.Count) return node is null ? 0 : 1;
        var v = def.Select is null ? node : Walk(node, def.Select);
        return v?.DeepClone();
    }

    /// <summary>"a.b.c" をたどる。配列は添字(-1 は最後)。途中で無ければ null。</summary>
    private static JsonNode? Walk(JsonNode? node, string? path)
    {
        if (string.IsNullOrEmpty(path)) return node;
        foreach (var part in path.Split('.'))
        {
            if (node is JsonObject o && o.TryGetPropertyValue(part, out var next)) node = next;
            else if (node is JsonArray a && int.TryParse(part, out int i) && (i < 0 ? i + a.Count : i) is var k && k >= 0 && k < a.Count) node = a[k]; // 1.18A: 負は後ろから
            else return null;
        }
        return node;
    }
}
