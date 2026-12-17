using CliRunner = PHPatcher.Cli.Cli;
using PHPatcher.Cli;

namespace PHPatcher.Tests.Unit;

public class CliTests
{
    private static (ExitCode Code, string Out, string Err) Run(string baseFolder, Func<string, string?>? env = null, params string[] args)
    {
        var o = new StringWriter();
        var e = new StringWriter();
        var code = new CliRunner(o, e, env ?? (_ => null), baseFolder, interactive: false).Run(args, CancellationToken.None);
        return (code, o.ToString(), e.ToString());
    }

    [Fact]
    public void Parses_flags_and_values()
    {
        var a = CliArgs.Parse(["deps", "--project", "/p", "--level=minor", "--dry-run", "--php", "a", "--php", "b"]);
        Assert.Equal(["deps"], a.Words);
        Assert.Equal("/p", a.Value("project"));
        Assert.Equal("minor", a.Value("level"));
        Assert.True(a.Flag("dry-run"));
        Assert.Equal("b", a.Value("php"));
        Assert.Equal(["a", "b"], a.Values("php"));
        Assert.Empty(a.Errors);
    }

    [Theory]
    [InlineData("Unknown option: --levle", "deps", "--levle", "major")]
    [InlineData("--project needs a value", "deps", "--project")]
    [InlineData("--yes takes no value", "deps", "--yes=1")]
    [InlineData("Unexpected argument: extra", "deps", "--dry-run", "extra")]
    public void Reports_invalid_arguments(string error, params string[] args) => Assert.Contains(error, CliArgs.Parse(args).Errors);

    [Fact]
    public void Exit_codes_for_usage()
    {
        var dir = RepoPaths.NewTemp("cli");
        Assert.Equal(ExitCode.Ok, Run(dir, null, "--version").Code);
        Assert.Equal(ExitCode.Ok, Run(dir, null, "--help").Code);
        Assert.Equal(ExitCode.Usage, Run(dir).Code);
        Assert.Equal(ExitCode.Usage, Run(dir, null, "deps", "--levle", "major").Code);
        Assert.Equal(ExitCode.Usage, Run(dir, null, "frobnicate").Code);
        Assert.Equal(ExitCode.Usage, Run(dir, null, "deps").Code);
        Assert.Equal(ExitCode.Usage, Run(dir, null, "deps", "--project", dir, "--level", "huge").Code);
        Assert.Equal(ExitCode.Usage, Run(dir, null, "deps", "--project", dir, "--audit-fail-on", "sometimes").Code);
        Assert.Equal(ExitCode.Usage, Run(dir, null, "deps", "--project", dir, "--commit", "main").Code);
        Assert.Equal(ExitCode.Usage, Run(dir, null, "deps", "--project", dir, "--pr").Code);
        Assert.Equal(ExitCode.Usage, Run(dir, null, "deps", "--project", dir, "--test-timeout", "0").Code);
        Directory.Delete(dir, true);
    }

    [Fact]
    public void Applying_without_a_console_needs_yes()
    {
        var dir = RepoPaths.NewTemp("cli");
        var (code, _, err) = Run(dir, null, "deps", "--project", dir);
        Assert.Equal(ExitCode.Usage, code);
        Assert.Contains("--yes", err, StringComparison.Ordinal);
        Directory.Delete(dir, true);
    }

    // RNF-01: a scheduled run that asks for Major is refused (exit code 3) and leaves a record.
    [Fact]
    public void Scheduled_major_is_refused()
    {
        var dir = RepoPaths.NewTemp("cli");
        var data = Path.Combine(dir, "data");
        var env = new Dictionary<string, string> { ["GITHUB_ACTIONS"] = "true", ["GITHUB_EVENT_NAME"] = "schedule" };
        var (code, output, _) = Run(dir, n => env.GetValueOrDefault(n), "deps", "--project", dir, "--level", "major", "--data", data, "--lang", "es");
        Assert.Equal(ExitCode.Refused, code);
        Assert.Contains("RECHAZADO", output, StringComparison.Ordinal);
        Assert.Contains("::notice", output, StringComparison.Ordinal);
        Assert.Single(Directory.GetDirectories(Path.Combine(data, "Runs")));
        Directory.Delete(dir, true);
    }

    [Fact]
    public void Github_step_summary_gets_the_markdown_report()
    {
        var dir = RepoPaths.NewTemp("cli");
        var summary = Path.Combine(dir, "summary.md");
        var env = new Dictionary<string, string> { ["GITHUB_STEP_SUMMARY"] = summary };
        var (code, _, _) = Run(dir, n => env.GetValueOrDefault(n), "deps", "--project", Path.Combine(dir, "missing"), "--dry-run", "--data", Path.Combine(dir, "data"));
        Assert.Equal(ExitCode.Failed, code);
        Assert.Contains("PHPatcher", File.ReadAllText(summary), StringComparison.Ordinal);
        Directory.Delete(dir, true);
    }

    [Theory]
    [InlineData("y", true)]
    [InlineData("Yes", true)]
    [InlineData("si", true)]
    [InlineData("sí", true)]
    [InlineData("", false)]
    [InlineData("n", false)]
    [InlineData(null, false)]
    public void Confirmation_answers(string? answer, bool yes) => Assert.Equal(yes, CliRunner.IsYes(answer));
}
