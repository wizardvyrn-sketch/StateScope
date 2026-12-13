using System.Diagnostics;
using System.Text.Json.Nodes;

namespace StateScope.Host;

/// <summary>
/// system.yaml の commands の 1 つをホストで実行する(2.7-5: 実行するのは commands に書いたものだけ)。
/// run は定義フォルダを作業フォルダにした cmd /c(1.51A: Windows 以外は /bin/sh -c)、http は 1 回の要求。初期化(Runner)と通知(1.47A)で同じ仕組み。
/// </summary>
public static class HostCommand
{
    /// <summary>
    /// 1.51A(Linux 対応 L-1): 1 行のコマンドを OS のシェルで動かす起動の設定。Windows は <c>cmd.exe /d /s /c "…"</c>、ほかは <c>/bin/sh -c "…"</c>。
    /// 定義の commands の書き方はシェルに依る(Windows の定義は cmd の書き方、Linux の定義は sh の書き方で書く)。
    /// </summary>
    public static ProcessStartInfo Shell(string commandLine)
    {
        var psi = OperatingSystem.IsWindows()
            ? new ProcessStartInfo("cmd.exe", $"/d /s /c \"{commandLine}\"")
            : new ProcessStartInfo("/bin/sh");
        if (!OperatingSystem.IsWindows()) { psi.ArgumentList.Add("-c"); psi.ArgumentList.Add(commandLine); }
        psi.UseShellExecute = false;
        psi.CreateNoWindow = true;
        return psi;
    }

    public static async Task<(bool Ok, string? Error, JsonObject Output)> RunAsync(
        string? run, string? http, TimeSpan timeout, string workDir, IReadOnlyDictionary<string, string>? env, CancellationToken ct)
    {
        var output = new JsonObject();
        try
        {
            if (http is not null)
            {
                var parts = http.Split(' ', 2, StringSplitOptions.TrimEntries);
                using var client = new HttpClient { Timeout = timeout };
                var res = await client.SendAsync(new HttpRequestMessage(new HttpMethod(parts[0]), parts[1]), ct);
                output["status"] = (int)res.StatusCode;
                return res.IsSuccessStatusCode ? (true, null, output) : (false, $"HTTP {(int)res.StatusCode}", output);
            }
            var psi = Shell(run ?? "");
            psi.WorkingDirectory = workDir;
            psi.RedirectStandardOutput = psi.RedirectStandardError = true;
            if (env is not null) foreach (var (k, v) in env) psi.Environment[k] = v;
            using var p = Process.Start(psi)!;
            var stdout = p.StandardOutput.ReadToEndAsync(ct);
            var stderr = p.StandardError.ReadToEndAsync(ct);
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(timeout);
            try { await p.WaitForExitAsync(cts.Token); }
            catch (OperationCanceledException) { try { p.Kill(entireProcessTree: true); } catch (InvalidOperationException) { } throw; }
            string outText = (await stdout).TrimEnd(), errText = (await stderr).TrimEnd();
            output["exitCode"] = p.ExitCode;
            if (outText.Length > 0) output["stdout"] = Tail(outText);
            if (errText.Length > 0) output["stderr"] = Tail(errText);
            return p.ExitCode == 0 ? (true, null, output) : (false, $"exit code {p.ExitCode}: {errText.Trim()}", output);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or OperationCanceledException or System.ComponentModel.Win32Exception or UriFormatException)
        {
            return (false, e.Message, output);
        }
    }

    public static string Tail(string text, int max = 2000) => text.Length <= max ? text : "…" + text[^max..];
}
