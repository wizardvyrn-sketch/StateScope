using System.Text.Json.Nodes;
using StateScope.Core.Symbols;

namespace StateScope.Core.Judging;

/// <summary>
/// ある時点の、1つの論理端末の状態(状態記号を順に重ねたもの)。
/// プロセスの状態は値の "process.state"(running / closed / exited / crashed / notStarted)。
/// </summary>
public sealed class TermState
{
    public string? Screen { get; private set; }
    public string? Dialog { get; private set; }
    public Dictionary<string, JsonNode?> Values { get; } = new(StringComparer.Ordinal);

    public string? Process => ExpectText("process.state");

    public void Apply(StateSymbol s)
    {
        if (s.Kind == SymbolKind.Full) Values.Clear();
        Screen = s.Screen;
        Dialog = s.Dialog;
        foreach (var (k, v) in s.Values)
        {
            if (v is null && s.Kind == SymbolKind.Diff) Values.Remove(k);
            else Values[k] = v?.DeepClone();
        }
    }

    public JsonNode? Get(string key) => Values.TryGetValue(key, out var v) ? v : null;

    private string? ExpectText(string key) => Definitions.ExpectValue.Text(Get(key));

    public TermState Clone()
    {
        var c = new TermState { Screen = Screen, Dialog = Dialog };
        foreach (var (k, v) in Values) c.Values[k] = v?.DeepClone();
        return c;
    }

    /// <summary>記録やレポートに出す形。</summary>
    public JsonObject ToJson()
    {
        var o = new JsonObject { ["screen"] = Screen, ["dialog"] = Dialog };
        var values = new JsonObject();
        foreach (var (k, v) in Values.OrderBy(p => p.Key, StringComparer.Ordinal)) values[k] = v?.DeepClone();
        o["values"] = values;
        return o;
    }
}
