using System.Text;

namespace StateScope.Core.Logs;

/// <summary>
/// ログのファイルを追いかけて、増えた行を返す(1.67A で <c>LogAdapter</c> から分けた。ファイルだけに依るので単体テストで確かめる)。
/// <list type="bullet">
/// <item>文字コードは 1 ファイルにつき 1 つの読み手で続けて読む(1 回に読んだ区切りが文字の途中でも化けない)。</item>
/// <item>ファイル名に <c>*</c>・<c>?</c> を書くと、当てはまるファイルをすべて追う(日付ごとに替わるログ)。始めた時点にあったものは末尾から、後からできたものは先頭から。</item>
/// <item>短くなったファイルは作り直されたとみなし先頭から。名前を変えて替わるログ(app.log → app.log.1)は、両方が当てはまる書き方なら続きから読む。</item>
/// </list>
/// </summary>
public sealed class LogTail
{
    private sealed class Track(Encoding enc)
    {
        public long Position;
        public Decoder Decoder = enc.GetDecoder();
        public string Partial = "";
        public void Restart(Encoding e) { Position = 0; Decoder = e.GetDecoder(); Partial = ""; }
    }

    private readonly string _path;
    private readonly bool _many;
    private readonly Encoding _enc;
    private readonly Dictionary<string, Track> _tracks = new(StringComparer.Ordinal);

    /// <summary>今までに読めなかった文字(U+FFFD に置き換わったもの)があったか。文字コードの指定の誤りの目安。</summary>
    public bool SawBadCharacters { get; private set; }

    public LogTail(string path, Encoding encoding)
    {
        _path = path;
        _enc = encoding;
        _many = IsPattern(path);
        foreach (var f in Files()) _tracks[f] = new Track(encoding) { Position = Length(f) };
    }

    /// <summary>ファイル名の部分に * か ? があるか(フォルダの部分には書けない)。</summary>
    public static bool IsPattern(string path) => Path.GetFileName(path).IndexOfAny(['*', '?']) >= 0;

    private List<string> Files()
    {
        if (!_many) return File.Exists(_path) ? [_path] : [];
        try { return [.. Directory.EnumerateFiles(Path.GetDirectoryName(_path) is { Length: > 0 } d ? d : ".", Path.GetFileName(_path)).Order(StringComparer.Ordinal)]; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    private static long Length(string f) { try { return new FileInfo(f).Length; } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return 0; } }

    /// <summary>前に呼んでから増えた、改行まで書かれた行(空の行は除く)。ファイルは名前の順。</summary>
    public List<string> Read()
    {
        var lines = new List<string>();
        var files = Files();
        var fresh = files.Where(f => !_tracks.ContainsKey(f)).ToList();
        if (fresh.Count > 0)
            // 名前を変えて替わった: 知っているファイルが無くなったか短くなり、同時に、読んだところより長い新しい名前ができた
            foreach (var (old, t) in _tracks.Where(p => p.Value.Position > 0 && (!files.Contains(p.Key) || Length(p.Key) < p.Value.Position)).ToList())
                if (fresh.FirstOrDefault(f => Length(f) >= t.Position && Path.GetFileName(f).StartsWith(Path.GetFileName(old), StringComparison.Ordinal)) is { } renamed)
                {
                    _tracks[renamed] = t; fresh.Remove(renamed);
                    _tracks[old] = new Track(_enc);
                }
        foreach (var f in fresh) _tracks[f] = new Track(_enc);
        // 無くなったファイルは忘れる(同じ名前でまたできたら先頭から)
        foreach (var gone in _tracks.Keys.Except(files, StringComparer.Ordinal).ToList()) _tracks.Remove(gone);
        foreach (var f in files) ReadOne(f, _tracks[f], lines);
        return lines;
    }

    private void ReadOne(string file, Track t, List<string> lines)
    {
        try
        {
            using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (fs.Length < t.Position) t.Restart(_enc);
            if (fs.Length == t.Position) return;
            fs.Seek(t.Position, SeekOrigin.Begin);
            var buf = new byte[(int)Math.Min(fs.Length - t.Position, 4 * 1024 * 1024)]; // 残りは次の回
            int n = fs.Read(buf, 0, buf.Length);
            bool head = t.Position == 0;
            t.Position += n;
            var chars = new char[t.Decoder.GetCharCount(buf, 0, n, flush: false)];
            int c = t.Decoder.GetChars(buf, 0, n, chars, 0, flush: false);
            var text = new string(chars, 0, c);
            if (head) text = text.TrimStart('\uFEFF');
            if (text.Contains('\uFFFD')) SawBadCharacters = true;
            var parts = (t.Partial + text).Split('\n');
            t.Partial = parts[^1];
            lines.AddRange(parts[..^1].Select(l => l.TrimEnd('\r')).Where(l => l.Length > 0));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
