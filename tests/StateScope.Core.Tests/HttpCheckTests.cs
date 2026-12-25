using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using StateScope.Core.Definitions;
using StateScope.Core.Judging;
using StateScope.Host;

namespace StateScope.Core.Tests;

/// <summary>1.64A [仮案-97]: ネットワーク応答の確認(check の http)。本物の要求を、このテストの中の小さなサーバーへ送る。</summary>
public class HttpCheckTests
{
    /// <summary>空いているポートの小さなサーバー。受けた要求を残し、パスで応答を決める。</summary>
    sealed class Server : IDisposable
    {
        readonly HttpListener _l = new();
        public string Origin { get; }
        public List<(string Method, string Path, string? Token, string Type, string Body)> Seen { get; } = [];
        int _polls;

        public Server()
        {
            var probe = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0); probe.Start();
            int port = ((IPEndPoint)probe.LocalEndpoint).Port; probe.Stop();
            Origin = $"http://localhost:{port}";
            _l.Prefixes.Add(Origin + "/"); _l.Start();
            _ = Task.Run(async () =>
            {
                while (_l.IsListening)
                {
                    HttpListenerContext c;
                    try { c = await _l.GetContextAsync(); } catch (Exception e) when (e is HttpListenerException or ObjectDisposedException) { return; }
                    _ = Task.Run(() => Answer(c));
                }
            });
        }

        void Answer(HttpListenerContext c)
        {
            using var r = new StreamReader(c.Request.InputStream);
            lock (Seen) Seen.Add((c.Request.HttpMethod, c.Request.RawUrl!, c.Request.Headers["X-Token"], c.Request.ContentType ?? "", r.ReadToEnd()));
            var (code, body) = c.Request.Url!.AbsolutePath switch
            {
                "/ticket" => (200, """{"data":{"items":[{"no":"A1","status":"waiting"},{"no":"A2","status":"done"}],"open":true}}"""),
                "/slow-ready" => (200, Interlocked.Increment(ref _polls) < 3 ? """{"ready":false}""" : """{"ready":true}"""),
                "/created" => (201, "{}"),
                "/text" => (200, "OK 受付 3 件"),
                "/moved" => (302, ""),
                "/hang" => (0, ""),
                "/big" => (200, new string('x', HttpCheckRule.MaxBody + 10)),
                _ => (404, "<html>not found</html>"),
            };
            if (code == 0) { Thread.Sleep(3000); code = 200; }
            try
            {
                if (code == 302) c.Response.RedirectLocation = Origin + "/ticket";
                c.Response.StatusCode = code;
                var b = Encoding.UTF8.GetBytes(body);
                c.Response.OutputStream.Write(b); c.Response.Close();
            }
            catch (Exception e) when (e is HttpListenerException or ObjectDisposedException or IOException) { }
        }

        public void Dispose() => _l.Close();
    }

    static string NewDefs(string origins, params (string Name, string Yaml)[] scenarios)
    {
        var dir = Directory.CreateTempSubdirectory("statescope-http-").FullName;
        foreach (var d in new[] { "scenarios", "model", "secrets" }) Directory.CreateDirectory(Path.Combine(dir, d));
        File.WriteAllText(Path.Combine(dir, "secrets", "agent.token"), "test-token-not-secret");
        File.WriteAllText(Path.Combine(dir, "secrets", "api"), "s\"ecret-value\n");
        File.WriteAllText(Path.Combine(dir, "system.yaml"), $"schema: 1\nname: http\nagents: {{}}\nterminals: {{}}\ncommands: {{ reset: {{ http: 'POST http://known:1/reset' }} }}\n{origins}\n");
        File.WriteAllText(Path.Combine(dir, "model", "m.yaml"), "schema: 1\n");
        foreach (var (name, yaml) in scenarios) File.WriteAllText(Path.Combine(dir, "scenarios", name + ".yaml"), "schema: 1\nsteps:\n" + yaml);
        return dir;
    }

    [Fact]
    public void The_answer_decides_pass_fail_or_undecided_and_rejudging_sends_nothing()
    {
        using var srv = new Server();
        string U(string path, string rest = "") => $"  - check: {{ http: {{ url: '{srv.Origin}{path}'{(rest == "" ? "" : ", " + rest)} }} }}\n";
        (string Name, string Yaml, string Verdict, string? Text)[] cases =
        [
            ("ok", U("/ticket", "expect: { data.items.-1.status: done, data.items: { min: 2 }, data.open: true }") + U("/created") + U("/none", "status: 404") + U("/text", "text: { pattern: '受付 \\d+ 件' }"), "pass", null),
            ("value", U("/ticket", "expect: { data.items.0.status: done, data.none: x }"), "fail", "data.items.0.status was \"waiting\" (expected = done); data.none was null (expected = x)"),
            ("status", U("/none", "expect: { a: 1 }"), "fail", "status was 404 (expected 200-299)"),
            ("not-json", U("/text", "expect: { a: 1 }"), "aborted", "the response is not JSON"),
            ("redirect", U("/moved"), "fail", "status was 302"),                 // 転送は追わない
            ("timeout", U("/hang", "timeout: 300ms"), "aborted", "no response within 0.3s"),
            ("big", U("/big"), "aborted", "larger than 5 MB"),
            ("retry", $"  - check: {{ http: {{ url: '{srv.Origin}/slow-ready', expect: {{ ready: true }} }}, within: 5s, every: 200ms }}\n", "pass", null),
            ("post", $"  - check: {{ http: {{ url: '{srv.Origin}/created?q=1', method: post, headers: {{ X-Token: '${{secret:api}}' }}, body: '{{\"key\":\"${{secret:api}}\"}}' }} }}\n", "pass", null),
            // 1.69A: 確認の値を次の確認で使う。無い値を取ろうとしたら決められない
            ("capture", $"  - check: {{ http: {{ url: '{srv.Origin}/ticket' }}, capture: {{ no: data.items.0.no }} }}\n" + U("/created?no=${no}"), "pass", null),
            ("capture-none", $"  - check: {{ http: {{ url: '{srv.Origin}/ticket' }}, capture: {{ no: data.items.0.nope }} }}\n" + U("/created?never=1"), "aborted", "capture no: 'data.items.0.nope' is not in the response"),
        ];
        var dir = NewDefs($"checkOrigins: ['{srv.Origin.ToUpperInvariant().Replace("HTTP", "http")}/']", [.. cases.Select(c => (c.Name, c.Yaml))]);
        try
        {
            Assert.Empty(DefinitionSet.Load(dir).Validate());
            var o = new StringWriter();
            Assert.Equal(Cli.ExitFailed, Cli.Run(["run", dir, "--out", Path.Combine(dir, "runs")], o, new StringWriter()));
            var run = Directory.GetDirectories(Path.Combine(dir, "runs")).Single();
            var verdicts = JsonNode.Parse(File.ReadAllText(Path.Combine(run, "verdicts.json")))!["scenarios"]!.AsArray().ToDictionary(s => (string)s!["id"]!, s => (string)s!["verdict"]!);
            foreach (var (name, _, verdict, text) in cases)
            {
                Assert.True(verdicts[name] == verdict, $"{name}: {verdicts[name]}\n{o}");
                if (text is not null) Assert.Contains(text, o.ToString());
            }
            var post = srv.Seen.Single(x => x.Method == "POST");
            Assert.Equal(("s\"ecret-value", """{"key":"s\"ecret-value"}"""), (post.Token, post.Body));   // 本文では値の引用符を逃がす
            Assert.StartsWith("application/json", post.Type);
            // 記録に、秘密・ヘッダーの値・送った本文・応答の全体を残さない
            var events = File.ReadAllText(Path.Combine(run, "events.jsonl"));
            Assert.DoesNotContain("ecret-value", events);
            var checks = events.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => JsonNode.Parse(l)!).Where(n => (string?)n["ev"] == "check").ToList();
            Assert.Equal(["status 200, data.items.-1.status=\"done\"", "status 201", "status 404", "status 200"],
                checks.Where(c => (string?)c["scenario"] == "ok").Select(c => ((string)c["data"]!["last"]!).Split(", data.items=")[0]));   // 条件に書いた値だけ
            Assert.Equal(3, (int)checks.Single(c => (string?)c["scenario"] == "retry")["data"]!["tries"]!);
            Assert.Equal(["X-Token"], checks.Single(c => (string?)c["scenario"] == "post")["data"]!["headers"]!.AsArray().Select(h => (string)h!));

            Assert.Contains(srv.Seen, x => x.Path == "/created?no=A1");
            Assert.DoesNotContain(srv.Seen, x => x.Path.Contains("never"));
            Assert.Equal("A1", (string?)checks.First(c => (string?)c["scenario"] == "capture")["data"]!["captured"]!["no"]);

            int sent = srv.Seen.Count;
            var ro = new StringWriter();
            Assert.Equal(Cli.ExitOk, Cli.Run(["rejudge", run], ro, new StringWriter()));
            foreach (var (name, _, verdict, _) in cases) Assert.Contains($"{name}: {verdict} → {verdict}", ro.ToString());
            Assert.Equal(sent, srv.Seen.Count);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Validation_keeps_requests_to_the_known_servers_and_refuses_what_cannot_work()
    {
        var dir = NewDefs("checkOrigins: ['http://api:8080']", ("s", """
              - check: { http: { url: 'http://known:1/x?n=${num}' } }
              - check: { http: { url: 'http://api:8080/x' } }
              - check: { http: { url: 'http://other/x' } }
              - check: { http: { url: 'http://${host}/x' } }
              - check: { http: { url: 'http://api:8080${path}' } }
              - check: { http: { url: 'http://known:1@evil/x' } }
              - check: { http: { url: 'http://api:8080/${secret:api}' } }
              - check: { http: { url: 'http://api:8080/', method: POST }, within: 5s }
              - check: { http: { url: 'http://api:8080/', body: x } }
              - check: { http: { url: 'http://api:8080/', method: HEAD, expect: { a: 1 } } }
              - check: { http: { url: 'http://api:8080/', method: FETCH, status: [200, 201], timeout: 0s, headers: { A: '${secret:missing}' } } }
              - check: { command: x, http: { url: 'http://api:8080/' } }
              - check: { within: 1s }
            """.Replace("\r", "")));
        try
        {
            var e = DefinitionSet.Load(dir).Validate();
            void Has(int step, string text) => Assert.Contains(e, x => x.Contains($"step {step}:", StringComparison.Ordinal) && x.Contains(text, StringComparison.Ordinal));
            Assert.DoesNotContain(e, x => x.Contains("step 1:", StringComparison.Ordinal) || x.Contains("step 2:", StringComparison.Ordinal));
            Has(3, "http://other is not in system.yaml");
            foreach (var i in new[] { 4, 5, 6 }) Has(i, "must be an http(s) URL whose host is written out");
            Has(7, "a secret in the URL would be recorded");
            Has(8, "only for GET and HEAD");
            Has(9, "GET has no body");
            Has(10, "HEAD returns no body");
            Has(11, "must be one of"); Has(11, "write one code or a range"); Has(11, "must be a positive duration"); Has(11, "secret 'missing' not found");
            Has(12, "write http alone");
            Has(13, "write command or http");
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void The_index_names_the_method_and_path_but_not_the_host()
    {
        var dir = NewDefs("checkOrigins: ['http://api:8080']", ("s", "  - check: { http: { url: 'http://api:8080/tickets?key=1', method: POST, body: 'zzz', expect: { b: 1, a: 2 } } }\n"));
        try
        {
            var json = DefinitionIndex.ToJson(DefinitionIndex.Build(DefinitionSet.Load(dir)));
            var c = JsonNode.Parse(json)!["scenarios"]![0]!["steps"]![0]!["check"]!;
            Assert.Null(c["command"]);
            Assert.Equal(("POST", "/tickets"), ((string?)c["http"]!["method"], (string?)c["http"]!["urlPath"]));
            Assert.Equal(["a", "b"], c["http"]!["expectPaths"]!.AsArray().Select(x => (string)x!));
            foreach (var s in new[] { "8080", "zzz", "key=1" }) Assert.DoesNotContain(s, json);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Theory]
    [InlineData(null, "a\"b", "a\\\"b")]
    [InlineData("application/problem+json; charset=utf-8", "a\\b", "a\\\\b")]
    [InlineData("text/plain", "a\"b", "a\"b")]
    public void Values_are_escaped_only_in_json_bodies(string? type, string value, string expected) => Assert.Equal(expected, HttpCheckRule.EscapeForBody(value, type));
}
