using System.Globalization;
using System.Net;
using System.Text;
using StateScope.Core.Exploring;
using StateScope.Core.Judging;

namespace StateScope.Host;

/// <summary>
/// report.html の図(1.21A、ロードマップ E-1 / E-2)。外部のライブラリを使わない SVG。
/// 時系列: 端末ごとの帯(状態の移り変わり)、ログ・プローブ・操作の点、ステップの区切り、指摘(クリックで表の行へ)、
/// 守られなかった制約(きっかけ → 期限)と一致しなかった規則(A → B)の矢印。
/// 網羅の地図: 端末ごとの状態遷移の図に、通った回数と指摘の数を重ねる。
/// </summary>
public static class ReportDiagrams
{
    private static string E(string? s) => WebUtility.HtmlEncode(s ?? "");
    private static string N(double v) => v.ToString("0.#", CultureInfo.InvariantCulture);

    /// <summary>指摘の行の ID(表と図で同じもの)。</summary>
    public static string FindingId(string scenario, int step, int number) => $"f-{scenario}-{step}-{number}";

    /// <summary>ラベルから決まる淡い色(同じ状態は同じ色)。</summary>
    public static string Color(string label)
    {
        uint h = 2166136261;
        foreach (var ch in label) { h ^= ch; h *= 16777619; }
        return $"hsl({h % 360},55%,82%)";
    }

    public static string TimelineSvg(TimelineData t)
    {
        const int left = 140, right = 12, header = 20, lane = 28, axis = 22, width = 980;
        double pw = width - left - right;
        int height = header + t.Terminals.Count * lane + axis;
        double X(double s) => left + s / t.Length * pw;
        double Y(string? term) => header + Math.Max(0, t.Terminals.IndexOf(term ?? "")) * lane + lane / 2.0;

        var sb = new StringBuilder();
        sb.Append($"<svg class=\"tl\" id=\"tl-{E(t.Scenario)}\" width=\"{width}\" height=\"{height}\" viewBox=\"0 0 {width} {height}\" xmlns=\"http://www.w3.org/2000/svg\" font-family=\"Segoe UI, Yu Gothic UI, sans-serif\" font-size=\"11\">");
        sb.Append("<defs><marker id=\"ah\" viewBox=\"0 0 10 10\" refX=\"9\" refY=\"5\" markerWidth=\"7\" markerHeight=\"7\" orient=\"auto-start-reverse\"><path d=\"M0,0 L10,5 L0,10 z\" fill=\"#c62828\"/></marker>")
          .Append("<marker id=\"ah2\" viewBox=\"0 0 10 10\" refX=\"9\" refY=\"5\" markerWidth=\"7\" markerHeight=\"7\" orient=\"auto-start-reverse\"><path d=\"M0,0 L10,5 L0,10 z\" fill=\"#e08a00\"/></marker></defs>");

        // 端末の名前と帯の背景
        for (int i = 0; i < t.Terminals.Count; i++)
        {
            double y = header + i * lane;
            sb.Append($"<rect x=\"{left}\" y=\"{N(y + 3)}\" width=\"{N(pw)}\" height=\"{lane - 6}\" fill=\"#fafafa\"/>");
            sb.Append($"<text x=\"{left - 6}\" y=\"{N(y + lane / 2.0 + 4)}\" text-anchor=\"end\">{E(t.Terminals[i])}</text>");
        }
        // 状態の区間
        foreach (var s in t.Segments)
        {
            double x0 = X(s.From), x1 = Math.Max(X(s.To), x0 + 1), y = Y(s.Terminal) - lane / 2.0;
            string fill = s.Label == Timeline.Inactive ? "#f0f0f0" : s.Known ? Color(s.Label) : "#e2e2e2";
            string stroke = s.Known ? "#9a9a9a" : "#b0b0b0\" stroke-dasharray=\"3 2";
            sb.Append($"<g><title>{E(s.Terminal)}: {E(s.Label)} ({N(s.From)}s – {N(s.To)}s){(s.Known ? "" : " — not a model state")}</title>")
              .Append($"<rect x=\"{N(x0)}\" y=\"{N(y + 4)}\" width=\"{N(x1 - x0)}\" height=\"{lane - 8}\" fill=\"{fill}\" stroke=\"{stroke}\" stroke-width=\"0.6\"/>");
            int chars = (int)((x1 - x0 - 6) / 6.2);
            if (chars >= 3)
            {
                var text = s.Label.Length <= chars ? s.Label : s.Label[..Math.Max(1, chars - 1)] + "…";
                sb.Append($"<text x=\"{N(x0 + 3)}\" y=\"{N(y + lane / 2.0 + 4)}\" fill=\"#333\">{E(text)}</text>");
            }
            sb.Append("</g>");
        }
        // ステップの区切り(番号は前の番号と重なるなら省く。線の上に乗せたときの説明には出る)
        double lastLabel = double.NegativeInfinity;
        foreach (var (step, at) in t.Steps)
        {
            double x = X(at);
            sb.Append($"<g><title>step {step} starts +{N(at)}s</title><line x1=\"{N(x)}\" y1=\"{header - 4}\" x2=\"{N(x)}\" y2=\"{height - axis}\" stroke=\"#8aa4c8\" stroke-width=\"0.7\" stroke-dasharray=\"2 3\"/></g>");
            if (x - lastLabel < 7 + 6 * step.ToString(CultureInfo.InvariantCulture).Length) continue;
            sb.Append($"<text x=\"{N(x + 2)}\" y=\"12\" fill=\"#4a6a99\">{step}</text>");
            lastLabel = x;
        }
        // 出来事の点
        foreach (var p in t.Points)
        {
            double x = X(p.At), y = p.Terminal is null ? 15 : Y(p.Terminal) + lane / 2.0 - 6;
            string color = p.Kind switch
            {
                "log" when p.Text.StartsWith("[Error", StringComparison.OrdinalIgnoreCase) || p.Text.StartsWith("[Fatal", StringComparison.OrdinalIgnoreCase) => "#c62828",
                "log" => "#666",
                "probe" => "#1f6fd1",
                "action" => "#222",
                "fault" => "#8e24aa",
                "mark" => "#e08a00",
                _ => "#666",
            };
            string shape = p.Kind == "action"
                ? $"<path d=\"M{N(x - 3.5)},{N(y + 3)} L{N(x + 3.5)},{N(y + 3)} L{N(x)},{N(y - 3)} z\" fill=\"{color}\"/>"
                : $"<circle cx=\"{N(x)}\" cy=\"{N(y)}\" r=\"{(p.Kind == "mark" ? 4 : 2.6)}\" fill=\"{color}\"/>";
            sb.Append($"<g><title>+{N(p.At)}s {E(p.Terminal ?? "")} {E(p.Kind)}: {E(p.Text)}</title>{shape}</g>");
        }
        // 矢印
        foreach (var a in t.Arrows)
        {
            bool open = a.Kind == "constraint-open";
            double x0 = X(a.From), y0 = Y(a.FromTerminal), x1 = X(a.To), y1 = Y(a.ToTerminal);
            if (Math.Abs(x1 - x0) < 1 && Math.Abs(y1 - y0) < 1) continue;
            sb.Append($"<g><title>{E(a.Kind)} '{E(a.Text)}': {E(a.FromTerminal)} +{N(a.From)}s → {E(a.ToTerminal)} +{N(a.To)}s</title>")
              .Append($"<line x1=\"{N(x0)}\" y1=\"{N(y0)}\" x2=\"{N(x1)}\" y2=\"{N(y1)}\" stroke=\"{(open ? "#e08a00" : "#c62828")}\" stroke-width=\"1.4\"{(open ? " stroke-dasharray=\"4 3\"" : "")} marker-end=\"url(#{(open ? "ah2" : "ah")})\"/></g>");
        }
        // 指摘(クリックで表の行へ)
        foreach (var f in t.Findings)
        {
            double x = X(f.At), y = f.Finding.Terminal is null ? 15 : Y(f.Finding.Terminal);
            string color = f.Finding.Kind is "unknown-state" or "constraint-open" or "at-start" or "interim" ? "#e08a00" : "#c62828";
            sb.Append($"<a href=\"#{E(FindingId(t.Scenario, f.Step, f.Number))}\"><g><title>step {f.Step}: {E(f.Finding.Kind)} +{N(f.At)}s {E(f.Finding.Message)}</title>")
              .Append($"<path d=\"M{N(x)},{N(y - 6)} L{N(x + 6)},{N(y)} L{N(x)},{N(y + 6)} L{N(x - 6)},{N(y)} z\" fill=\"{color}\" stroke=\"#fff\" stroke-width=\"1\"/></g></a>");
        }
        // 時間の目盛り
        double tick = NiceStep(t.Length / 10);
        double ya = height - axis + 4;
        sb.Append($"<line x1=\"{left}\" y1=\"{N(ya)}\" x2=\"{N(left + pw)}\" y2=\"{N(ya)}\" stroke=\"#999\" stroke-width=\"0.6\"/>");
        for (double s = 0; s <= t.Length + 1e-9; s += tick)
            sb.Append($"<line x1=\"{N(X(s))}\" y1=\"{N(ya)}\" x2=\"{N(X(s))}\" y2=\"{N(ya + 4)}\" stroke=\"#999\"/><text x=\"{N(X(s))}\" y=\"{N(ya + 15)}\" text-anchor=\"middle\" fill=\"#666\">{N(s)}s</text>");
        sb.Append("</svg>");
        return sb.ToString();
    }

    private static double NiceStep(double raw)
    {
        foreach (var s in new double[] { 0.1, 0.2, 0.5, 1, 2, 5, 10, 15, 30, 60, 120, 300, 600, 1800, 3600 })
            if (s >= raw) return s;
        return 3600;
    }

    /// <summary>1つの端末の状態遷移の図(状態を円に並べる)。findings は状態 → そのときに出た指摘の数。</summary>
    public static string CoverageSvg(string terminal, TerminalCoverage cov, IReadOnlyDictionary<string, int> findings)
    {
        var states = cov.States.Keys.ToList();
        int n = states.Count;
        double r = Math.Max(70, n * 22);
        double w = 2 * r + 200, h = 2 * r + 80, cx = w / 2, cy = h / 2;
        var pos = new Dictionary<string, (double X, double Y)>(StringComparer.Ordinal);
        for (int i = 0; i < n; i++)
        {
            double a = -Math.PI / 2 + 2 * Math.PI * i / n;
            pos[states[i]] = (cx + r * Math.Cos(a), cy + r * Math.Sin(a));
        }
        var sb = new StringBuilder();
        sb.Append($"<svg class=\"cov\" width=\"{N(w)}\" height=\"{N(h)}\" viewBox=\"0 0 {N(w)} {N(h)}\" xmlns=\"http://www.w3.org/2000/svg\" font-family=\"Segoe UI, Yu Gothic UI, sans-serif\" font-size=\"11\">");
        sb.Append("<defs><marker id=\"ca\" viewBox=\"0 0 10 10\" refX=\"9\" refY=\"5\" markerWidth=\"6\" markerHeight=\"6\" orient=\"auto\"><path d=\"M0,0 L10,5 L0,10 z\" fill=\"#5a6f8f\"/></marker></defs>");
        foreach (var (key, count) in cov.Transitions)
        {
            var parts = key.Split(" -> ");
            if (parts.Length != 2 || !pos.TryGetValue(parts[0], out var p0) || !pos.TryGetValue(parts[1], out var p1)) continue;
            // 行きと帰りが重ならないよう、右に曲げる。端は箱の手前で止める
            double dx = p1.X - p0.X, dy = p1.Y - p0.Y, len = Math.Max(1, Math.Sqrt(dx * dx + dy * dy));
            double ux = dx / len, uy = dy / len, nx = -uy, ny = ux;
            double sx = p0.X + ux * 34, sy = p0.Y + uy * 14, ex = p1.X - ux * 34, ey = p1.Y - uy * 14;
            double mx = (sx + ex) / 2 + nx * 16, my = (sy + ey) / 2 + ny * 16;
            double sw = 0.8 + Math.Log2(1 + count);
            sb.Append($"<g><title>{E(terminal)}: {E(key)} × {count}</title><path d=\"M{N(sx)},{N(sy)} Q{N(mx)},{N(my)} {N(ex)},{N(ey)}\" fill=\"none\" stroke=\"#5a6f8f\" stroke-width=\"{N(sw)}\" marker-end=\"url(#ca)\"/>")
              .Append($"<text x=\"{N(mx)}\" y=\"{N(my)}\" text-anchor=\"middle\" fill=\"#3d4f6b\" font-size=\"10\">{count}</text></g>");
        }
        foreach (var s in states)
        {
            var (x, y) = pos[s];
            int visits = cov.States[s];
            double bw = Math.Max(64, s.Length * 6.6 + 14);
            string fill = visits > 0 ? Color(s) : "#fff";
            string dash = visits > 0 ? "" : " stroke-dasharray=\"4 3\"";
            sb.Append($"<g><title>{E(terminal)}.{E(s)}: visited {visits}{(findings.TryGetValue(s, out var fc0) ? $", {fc0} finding(s)" : "")}</title>")
              .Append($"<rect x=\"{N(x - bw / 2)}\" y=\"{N(y - 14)}\" width=\"{N(bw)}\" height=\"28\" rx=\"6\" fill=\"{fill}\" stroke=\"{(visits > 0 ? "#888" : "#bbb")}\"{dash}/>")
              .Append($"<text x=\"{N(x)}\" y=\"{N(y - 1)}\" text-anchor=\"middle\" fill=\"{(visits > 0 ? "#222" : "#999")}\">{E(s)}</text>")
              .Append($"<text x=\"{N(x)}\" y=\"{N(y + 10)}\" text-anchor=\"middle\" fill=\"#666\" font-size=\"9\">×{visits}</text>");
            if (findings.TryGetValue(s, out var fc) && fc > 0)
                sb.Append($"<circle cx=\"{N(x + bw / 2)}\" cy=\"{N(y - 14)}\" r=\"8\" fill=\"#c62828\"/><text x=\"{N(x + bw / 2)}\" y=\"{N(y - 10.5)}\" text-anchor=\"middle\" fill=\"#fff\" font-size=\"10\">{fc}</text>");
            sb.Append("</g>");
        }
        sb.Append("</svg>");
        return sb.ToString();
    }
}
