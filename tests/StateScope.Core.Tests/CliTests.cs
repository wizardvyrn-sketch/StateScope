using StateScope.Core;
using StateScope.Host;

namespace StateScope.Core.Tests;

public class CliTests
{
    private static (int Code, string Out, string Err) Run(params string[] args)
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var code = Cli.Run(args, stdout, stderr);
        return (code, stdout.ToString(), stderr.ToString());
    }

    /// <summary>リポジトリの sample/statescope(テストの出力フォルダから上へたどって探す)。</summary>
    public static string SampleDefs()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "StateScope.slnx"))) dir = dir.Parent;
        return Path.Combine(dir?.FullName ?? throw new DirectoryNotFoundException("repository root"), "sample", "statescope");
    }

    [Fact]
    public void Version_prints_the_app_version()
    {
        var (code, output, _) = Run("version");
        Assert.Equal(Cli.ExitOk, code);
        Assert.Contains(AppInfo.Version, output);
    }

    [Fact]
    public void No_arguments_prints_usage_with_every_command()
    {
        var (code, output, _) = Run();
        Assert.Equal(Cli.ExitOk, code);
        foreach (var name in new[] { "explore", "lint-ids", "validate", "run", "observe", "rejudge", "report", "triage", "schema", "mcp" })
            Assert.Contains(name, output);
    }

    [Fact]
    public void Unknown_command_is_a_usage_error()
    {
        var (code, _, err) = Run("frobnicate");
        Assert.Equal(Cli.ExitUsage, code);
        Assert.Contains("unknown command", err);
    }

    [Fact]
    public void Missing_argument_is_a_usage_error()
    {
        var (code, _, err) = Run("validate");
        Assert.Equal(Cli.ExitUsage, code);
        Assert.Contains("missing <defs>", err);
    }

    [Fact]
    public void Sample_definitions_are_valid()
    {
        var (code, output, err) = Run("validate", SampleDefs());
        Assert.True(code == Cli.ExitOk, err);
        Assert.Contains("12 scenarios", output);
    }

    [Fact]
    public void A_run_that_cannot_reach_its_agent_fails_instead_of_passing()
    {
        // 1.19B: 事前診断でエージェントにつながらない実行は、シナリオを流さずに「中断」・終了コード 3(以前は合格・0)
        var dir = Path.Combine(Path.GetTempPath(), "statescope-noagent-" + Guid.NewGuid().ToString("N"));
        try
        {
            ExtensionTests.CopyDir(SampleDefs(), dir);
            var sys = Path.Combine(dir, "system.yaml");
            File.WriteAllText(sys, File.ReadAllText(sys).Replace("127.0.0.1:7700", "127.0.0.1:1")); // 誰も待っていない口
            Directory.CreateDirectory(Path.Combine(dir, "secrets"));
            File.WriteAllText(Path.Combine(dir, "secrets", "agent.token"), "test-token-not-secret");

            var (code, output, _) = Run("run", dir, "--scenario", "call");

            Assert.Equal(Cli.ExitFailed, code);
            Assert.Contains("no scenario was run", output);
            Assert.Contains("result: aborted", output);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Schema_files_are_generated_from_the_types()
    {
        var dir = Path.Combine(Path.GetTempPath(), "statescope-schema-" + Guid.NewGuid().ToString("N"));
        try
        {
            var (code, _, _) = Run("schema", dir);
            Assert.Equal(Cli.ExitOk, code);
            var model = File.ReadAllText(Path.Combine(dir, "model.schema.json"));
            Assert.Contains("\"constraints\"", model);
            Assert.Contains("\"anyOf\"", model); // 期待値はスカラーでも対応でも書ける
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }
}
