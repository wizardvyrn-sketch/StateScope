namespace StateScope.Core.Symbols;

/// <summary>受け取った状態記号の連番を確かめた結果。</summary>
public enum SequenceCheck
{
    /// <summary>そのまま取り込む。</summary>
    Ok,

    /// <summary>既に受け取った連番。捨てる。</summary>
    Duplicate,

    /// <summary>連番が飛んだ、または土台になる全体をまだ受け取っていない。取り込まず、その端末に全体を要求する(U-3)。</summary>
    NeedFull,
}

/// <summary>ホスト側で、端末ごとの連番の飛びを見つける。</summary>
public sealed class SequenceTracker
{
    private readonly Dictionary<string, long> _last = new(StringComparer.Ordinal);

    public SequenceCheck Accept(string terminal, long seq, SymbolKind kind)
    {
        if (kind == SymbolKind.Full)
        {
            _last[terminal] = seq;
            return SequenceCheck.Ok;
        }

        if (!_last.TryGetValue(terminal, out var last))
            return SequenceCheck.NeedFull;

        if (seq <= last)
            return SequenceCheck.Duplicate;

        if (seq != last + 1)
            return SequenceCheck.NeedFull;

        _last[terminal] = seq;
        return SequenceCheck.Ok;
    }
}
