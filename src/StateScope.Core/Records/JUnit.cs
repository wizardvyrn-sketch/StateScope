using System.Globalization;
using System.Text;
using System.Xml;
using StateScope.Core.Judging;

namespace StateScope.Core.Records;

/// <summary>
/// 判定の結果を JUnit の XML にする(1.46A、spec 06 §6.5、次のステップの検討 F-3)。CI が読むテストの結果の形。
/// 実行 1 つ = testsuite、シナリオ 1 つ = testcase。結果の対応 [仮案-80]: 合格 → 中身なし、不合格 → failure、
/// 中断 → error、要確認 → skipped。純粋な関数(ファイルに書くのはホスト)。
/// </summary>
public static class JUnit
{
    /// <param name="known">1.47A: 既知の不具合の印。指摘がすべて既知のシナリオは skipped(known issue)にする。</param>
    public static string Build(RunJudgement j, string system, string? reportPath, KnownResult? known = null)
    {
        string suite = string.IsNullOrWhiteSpace(system) ? "statescope" : system;
        var cases = j.Scenarios;
        bool Known(ScenarioVerdict s) => known?.AllKnownScenarios.Contains(s.Id) == true;
        int failures = cases.Count(s => s.Verdict == Verdict.Fail && !Known(s));
        int errors = cases.Count(s => s.Verdict == Verdict.Aborted && !Known(s));
        int skipped = cases.Count(s => s.Verdict == Verdict.NeedsReview || Known(s));
        double total = cases.Sum(Seconds);

        var sb = new StringBuilder();
        var settings = new XmlWriterSettings { Indent = true, OmitXmlDeclaration = false, Encoding = new UTF8Encoding(false) };
        using (var sw = new Utf8StringWriter(sb))
        using (var w = XmlWriter.Create(sw, settings))
        {
            w.WriteStartDocument();
            w.WriteStartElement("testsuites");
            w.WriteAttributeString("name", "StateScope");
            Counts(w, cases.Count, failures, errors, skipped, total);
            w.WriteStartElement("testsuite");
            w.WriteAttributeString("name", suite);
            Counts(w, cases.Count, failures, errors, skipped, total);
            if (cases.Count > 0) w.WriteAttributeString("timestamp", cases[0].Start.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture));
            w.WriteStartElement("properties");
            Property(w, "runId", j.RunId);
            Property(w, "modelHash", j.ModelHash);
            Property(w, "judgedBy", j.JudgedBy);
            w.WriteEndElement();
            foreach (var s in cases)
            {
                w.WriteStartElement("testcase");
                w.WriteAttributeString("classname", $"statescope.{suite}");
                w.WriteAttributeString("name", s.Id);
                w.WriteAttributeString("time", Seconds(s).ToString("0.000", CultureInfo.InvariantCulture));
                var findings = s.Steps.SelectMany(x => x.Findings).ToList();
                string body = string.Join("\n", findings.Select(f => $"[{f.Kind}] {f.Message}"));
                var first = findings.FirstOrDefault();
                switch (s.Verdict)
                {
                    case not Verdict.Pass when Known(s):
                        w.WriteStartElement("skipped");
                        w.WriteAttributeString("message", Clean("known issue: " + string.Join("; ", findings.Select(f => known!.ReasonFor(s.Id, f)).OfType<string>().Distinct())));
                        w.WriteEndElement();
                        break;
                    case Verdict.Fail:
                        w.WriteStartElement("failure");
                        // 止めたシナリオは、止めた理由の文と種類(type と message が同じ指摘を指すように)
                        w.WriteAttributeString("type", s.StoppedBy is not null ? s.StoppedKind ?? first?.Kind ?? "fail" : first?.Kind ?? "fail");
                        w.WriteAttributeString("message", Clean(s.StoppedBy ?? first?.Message ?? "failed"));
                        w.WriteString(Clean(body));
                        w.WriteEndElement();
                        break;
                    case Verdict.Aborted:
                        w.WriteStartElement("error");
                        w.WriteAttributeString("type", first?.Kind ?? "aborted");
                        w.WriteAttributeString("message", Clean(first?.Message ?? "aborted"));
                        w.WriteString(Clean(body));
                        w.WriteEndElement();
                        break;
                    case Verdict.NeedsReview:
                        w.WriteStartElement("skipped");
                        w.WriteAttributeString("message", Clean("needs review: " + (first?.Message ?? "")));
                        w.WriteEndElement();
                        break;
                }
                w.WriteStartElement("system-out");
                var outText = new StringBuilder();
                outText.Append("verdict: ").Append(s.Verdict.ToString().ToLowerInvariant()).Append('\n');
                outText.Append("run: ").Append(j.RunId).Append('\n');
                if (reportPath is not null) outText.Append("report: ").Append(reportPath).Append('\n');
                if ((s.Verdict == Verdict.NeedsReview || Known(s)) && body.Length > 0) outText.Append(body).Append('\n');
                foreach (var t in s.Steps.SelectMany(x => x.Tolerated ?? [])) outText.Append($"tolerated [{t.Finding.Kind}] {t.Finding.Message} ({t.Reason})\n"); // 1.66A
                w.WriteString(Clean(outText.ToString()));
                w.WriteEndElement();
                w.WriteEndElement();
            }
            w.WriteEndElement();
            w.WriteEndElement();
            w.WriteEndDocument();
        }
        return sb.ToString();
    }

    private static double Seconds(ScenarioVerdict s) => s.End is { } e ? Math.Max(0, (e - s.Start).TotalSeconds) : 0;

    private static void Counts(XmlWriter w, int tests, int failures, int errors, int skipped, double time)
    {
        w.WriteAttributeString("tests", tests.ToString(CultureInfo.InvariantCulture));
        w.WriteAttributeString("failures", failures.ToString(CultureInfo.InvariantCulture));
        w.WriteAttributeString("errors", errors.ToString(CultureInfo.InvariantCulture));
        w.WriteAttributeString("skipped", skipped.ToString(CultureInfo.InvariantCulture));
        w.WriteAttributeString("time", time.ToString("0.000", CultureInfo.InvariantCulture));
    }

    private static void Property(XmlWriter w, string name, string value)
    {
        w.WriteStartElement("property");
        w.WriteAttributeString("name", name);
        w.WriteAttributeString("value", Clean(value));
        w.WriteEndElement();
    }

    /// <summary>XML 1.0 で書けない制御文字を除く(画面の値に混じりうる)。</summary>
    private static string Clean(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (char c in s)
            if (c is '\t' or '\n' or '\r' || c >= 0x20 && c != 0xFFFE && c != 0xFFFF) sb.Append(c);
        return sb.ToString();
    }

    private sealed class Utf8StringWriter(StringBuilder sb) : StringWriter(sb, CultureInfo.InvariantCulture)
    {
        public override Encoding Encoding => new UTF8Encoding(false);
    }
}
