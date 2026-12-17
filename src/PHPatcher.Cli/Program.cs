using System.Text;
using PHPatcher.Core;
using PHPatcher.Core.Composer;
using PHPatcher.Core.Localization;
using PHPatcher.Core.Php;
using PHPatcher.Core.Reports;
using PHPatcher.Core.Runs;
using PHPatcher.Core.Settings;
using PHPatcher.Core.Versioning;
using PHPatcher.Operations;
using PHPatcher.Operations.Composer;
using PHPatcher.Operations.Net;
using PHPatcher.Operations.Php;
using PHPatcher.Operations.Processes;

namespace PHPatcher.Cli;

/// <summary>Exit codes, so a pipeline can tell a failed validation from a typo.</summary>
internal enum ExitCode
{
    Ok = 0,
    Failed = 1,
    Usage = 2,
    Refused = 3,
    Cancelled = 4,
}

internal static class Program
{
    private static int Main(string[] args)
    {
        Console.OutputEncoding = new UTF8Encoding(false);
        using var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            cts.Cancel();
        };
        return (int)new Cli(Console.Out, Console.Error, Environment.GetEnvironmentVariable, AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar), !Console.IsInputRedirected).Run(args, cts.Token);
    }
}

/// <summary>The commands. Writes to the given streams so the tests can read them.</summary>
internal sealed class Cli(TextWriter output, TextWriter error, Func<string, string?> env, string baseFolder, bool interactive)
{
    private bool verbose;
    private bool github;
    private bool inGroup;
    private Translator t = Translator.English;

    public static string Usage => """
        PHPatcher CLI - controlled updates of PHP dependencies (Composer) and of PHP itself.

        Usage:
          phpatcher-cli deps --project <folder> [options]
          phpatcher-cli php list [--folder <dir>]... [--check --level patch|minor|major]
          phpatcher-cli php update --folder <dir> [--level patch|minor|major] [--no-backup] [--stop-processes] [--yes]
          phpatcher-cli php remove --folder <dir> [--no-backup] [--stop-processes] [--yes]
          phpatcher-cli download-composer
          phpatcher-cli --version | --help

        deps options:
          --level none|patch|minor|major  Scope of the update (default: DefaultLevel of settings.json, patch).
          --dry-run                       Only show what would change (current -> target); apply nothing.
          --scheduled                     Unattended scheduled run: limited to patch (also detected from the
                                          schedule trigger of GitHub Actions, GitLab CI and Azure Pipelines).
          --yes                           Apply without asking (needed when there is no console to ask).
          --tests auto|skip|"<command>"   Test suite: detect it (default; fails if there is none), skip it
                                          (not recommended) or the command to run.
          --audit-fail-on critical|high|medium|low|none   Security audit threshold (default: high).
          --docker [--docker-image img]   Resolve, install and test inside a container (default composer:2).
          --keep-cache                    Use the usual Composer cache instead of a new empty one.
          --no-install                    Do not run composer install in the project after applying.
          --commit current|branch         Commit composer.json and composer.lock (current branch or a new one).
          --push, --pr                    Push the commit; open a pull request with the GitHub CLI (with branch).
          --resolve-timeout <min>         Time limit of each Composer command (default 15).
          --test-timeout <min>            Time limit of the test suite (default 30).
          --php <path>, --composer <path> Programs to use (default: settings.json, then the PATH).
          --triggered-by <name>           Who started it, for the record (default: user or pipeline actor).
          --data <folder>                 Where Runs and the other data folders go (default: next to the program).
          --keep-workspace                Keep the isolated copy for inspection.
          --lang en|es, --verbose         Language of the output; show the output of every command.

        Exit codes: 0 OK (applied, up to date or review), 1 failed (changes discarded), 2 invalid arguments,
                    3 refused by the policy, 4 cancelled.
        """;

    public ExitCode Run(IReadOnlyList<string> argv, CancellationToken ct)
    {
        var a = CliArgs.Parse(argv);
        if (a.Flag("version"))
        {
            output.WriteLine(Inv.F("{0} {1}", AppInfo.Name, AppInfo.Version));
            return ExitCode.Ok;
        }
        if (a.Flag("help") || a.Words.Count == 0)
        {
            output.WriteLine(Usage);
            return a.Words.Count == 0 && !a.Flag("help") ? ExitCode.Usage : ExitCode.Ok;
        }
        if (a.Errors.Count > 0)
        {
            foreach (var e in a.Errors)
            {
                error.WriteLine(e);
            }
            error.WriteLine("phpatcher-cli --help");
            return ExitCode.Usage;
        }
        var settingsPath = AppSettings.PathFor(baseFolder);
        var settings = AppSettings.Read(settingsPath);
        t = Translator.For(a.Value("lang") ?? settings.Language);
        foreach (var (template, args) in settings.Warnings)
        {
            error.WriteLine("settings.json: " + t.F(template, args));
        }
        var paths = a.Value("data") is { } data ? DataPaths.ForData(baseFolder, Path.GetFullPath(data)) : DataPaths.From(baseFolder, settings);
        verbose = a.Flag("verbose");
        github = Inv.Eq(env("GITHUB_ACTIONS"), "true");
        try
        {
            return string.Join(' ', a.Words) switch
            {
                "deps" => Deps(a, settings, paths, ct),
                "php list" => PhpList(a, settings, ct),
                "php update" => PhpChange(a, settings, paths, remove: false, ct),
                "php remove" => PhpChange(a, settings, paths, remove: true, ct),
                "download-composer" => DownloadComposer(settings, paths, ct),
                _ => UsageError(t.F("Unknown command: {0}", string.Join(' ', a.Words))),
            };
        }
        finally
        {
            EndGroup();
        }
    }

    private ExitCode UsageError(string text)
    {
        error.WriteLine(text);
        error.WriteLine("phpatcher-cli --help");
        return ExitCode.Usage;
    }

    private void Sink(LogKind kind, string line)
    {
        if (kind == LogKind.Detail && !verbose)
        {
            return;
        }
        if (kind == LogKind.Step && github)
        {
            EndGroup();
            output.WriteLine("::group::" + line.Trim('=', ' '));
            inGroup = true;
            return;
        }
        if (kind == LogKind.Error && github)
        {
            output.WriteLine("::error::" + line.Replace("[ERROR] ", string.Empty, StringComparison.Ordinal));
        }
        (kind == LogKind.Error ? error : output).WriteLine(line);
    }

    private void EndGroup()
    {
        if (inGroup)
        {
            output.WriteLine("::endgroup::");
            inGroup = false;
        }
    }

    private Initiator Who(CliArgs a) => Initiator.Detect(env, "CLI", a.Value("triggered-by"), a.Flag("scheduled"));

    private ExitCode Deps(CliArgs a, AppSettings settings, DataPaths paths, CancellationToken ct)
    {
        if (a.Value("project") is not { Length: > 0 } project)
        {
            return UsageError(t.T("--project is required."));
        }
        var level = settings.DefaultLevel;
        if (a.Value("level") is { } lv && !UpdateLevels.TryParse(lv, out level))
        {
            return UsageError(t.F("Unknown level: {0} (none, patch, minor, major).", lv));
        }
        var audit = settings.AuditFailOn;
        if (a.Value("audit-fail-on") is { } af && !AuditThresholds.TryParse(af, out audit))
        {
            return UsageError(t.F("Unknown audit threshold: {0} (critical, high, medium, low, none).", af));
        }
        var tests = TestMode.Auto;
        string? testCommand = null;
        switch (a.Value("tests"))
        {
            case null or "auto":
                break;
            case "skip":
                tests = TestMode.Skip;
                break;
            case { } cmd:
                tests = TestMode.Custom;
                testCommand = cmd;
                break;
        }
        var git = GitMode.None;
        switch (a.Value("commit"))
        {
            case null:
                break;
            case "current":
                git = GitMode.CurrentBranch;
                break;
            case "branch":
                git = GitMode.NewBranch;
                break;
            default:
                return UsageError(t.T("--commit must be current or branch."));
        }
        if (a.Flag("pr") && git != GitMode.NewBranch)
        {
            return UsageError(t.T("--pr needs --commit branch and --push."));
        }
        if (!TryMinutes(a, "resolve-timeout", settings.ResolveTimeoutMinutes, out var resolve) || !TryMinutes(a, "test-timeout", settings.TestTimeoutMinutes, out var testLimit))
        {
            return UsageError(t.T("The time limits are whole minutes from 1 to 720."));
        }
        var who = Who(a);
        var dry = a.Flag("dry-run");
        var unattended = a.Flag("yes") || who.Scheduled;
        if (!dry && !unattended && !interactive)
        {
            return UsageError(t.T("There is no console to confirm the plan: add --yes to apply it, or --dry-run to only review it."));
        }
        var options = new DependencyOptions
        {
            Project = project,
            Initiator = who,
            Level = level,
            DryRun = dry,
            Tests = tests,
            TestCommandLine = testCommand,
            AuditFailOn = audit,
            CleanCache = !a.Flag("keep-cache") && settings.CleanComposerCache,
            UseDocker = a.Flag("docker"),
            DockerImage = a.Value("docker-image") ?? settings.DockerImage,
            InstallInProject = !a.Flag("no-install"),
            Git = git,
            Push = a.Flag("push"),
            PullRequest = a.Flag("pr"),
            ResolveTimeout = resolve,
            TestTimeout = testLimit,
            PhpPath = a.Value("php") ?? settings.PhpPath,
            ComposerPath = a.Value("composer") ?? settings.ComposerPath,
            ExcludedFolders = settings.ExcludedFolders,
            KeepWorkspace = a.Flag("keep-workspace") || settings.KeepWorkspace,
        };
        using var log = new OperationLog(t, Sink);
        IDependencyUi ui = unattended ? new AcceptPlan() : new ConsoleConfirm(output, t);
        var r = new DependencyUpdate(paths, log, new ProcessRunner(), ui).Run(options, ct);
        EndGroup();
        if (env("GITHUB_STEP_SUMMARY") is { Length: > 0 } summary)
        {
            try
            {
                File.AppendAllText(summary, RunReports.Markdown(t, r) + "\n");
            }
            catch (IOException)
            {
            }
        }
        if (github)
        {
            output.WriteLine(Inv.F("::notice title={0}::{1}", AppInfo.Name, RunReports.StatusText(t, r.Status) + " - " + t.F("Changes: {0}", r.Changes.Count)));
        }
        return r.Status switch
        {
            RunStatus.Succeeded or RunStatus.UpToDate or RunStatus.DryRun => ExitCode.Ok,
            RunStatus.Refused => ExitCode.Refused,
            RunStatus.Cancelled => ExitCode.Cancelled,
            _ => ExitCode.Failed,
        };
    }

    private static bool TryMinutes(CliArgs a, string name, int fallback, out TimeSpan value)
    {
        value = TimeSpan.FromMinutes(fallback);
        if (a.Value(name) is not { } s)
        {
            return true;
        }
        if (int.TryParse(s, System.Globalization.NumberStyles.None, Inv.Culture, out var m) && m is >= 1 and <= 720)
        {
            value = TimeSpan.FromMinutes(m);
            return true;
        }
        return false;
    }

    private ExitCode PhpList(CliArgs a, AppSettings settings, CancellationToken ct)
    {
        var level = UpdateLevel.Patch;
        if (a.Value("level") is { } lv && !UpdateLevels.TryParse(lv, out level))
        {
            return UsageError(t.F("Unknown level: {0} (none, patch, minor, major).", lv));
        }
        var found = new PhpScanner(new ProcessRunner()).Scan(settings.PhpSearchFolders.Concat(a.Values("folder")), ct);
        PhpUpdater? updater = null;
        if (a.Flag("check"))
        {
            using var quiet = new OperationLog(t);
            updater = new PhpUpdater(DataPaths.ForData(baseFolder, Path.GetTempPath()), quiet, new HttpDownloader(), new PhpVerifier(new ProcessRunner()), new ProcessInspector(), settings.PhpReleasesUrl);
        }
        var today = DateOnly.FromDateTime(DateTime.Today);
        var rows = found.Select(p =>
        {
            var support = p.Version is null ? "?" : t.T(PhpSupport.Code(PhpSupport.For(p.Version.Branch, today).Status));
            var target = updater is null ? string.Empty : updater.Preview(p, level, ct).Text;
            IReadOnlyList<string> row = [p.Folder, p.Version?.Text ?? "?", p.Build?.ToString() ?? "?", support, p.Manager.ToString(), p.FoundBy.ToString(), p.Problem ?? string.Empty];
            return updater is null ? row : [.. row, target];
        }).ToList();
        if (rows.Count == 0)
        {
            output.WriteLine(t.T("No PHP installation was found."));
            return ExitCode.Ok;
        }
        IReadOnlyList<string> headers = [t.T("Folder"), t.T("Version"), t.T("Build"), t.T("Support"), t.T("Installed by"), t.T("Found by"), t.T("Problem")];
        output.WriteLine(TextTable.Render(updater is null ? headers : [.. headers, t.F("Target ({0})", level.Title())], rows));
        return ExitCode.Ok;
    }

    private ExitCode PhpChange(CliArgs a, AppSettings settings, DataPaths paths, bool remove, CancellationToken ct)
    {
        if (a.Value("folder") is not { Length: > 0 } folder)
        {
            return UsageError(t.T("--folder is required."));
        }
        var level = UpdateLevel.Patch;
        if (a.Value("level") is { } lv && (!UpdateLevels.TryParse(lv, out level) || level == UpdateLevel.None))
        {
            return UsageError(t.F("Unknown level: {0} (patch, minor, major).", lv));
        }
        var who = Who(a);
        if (!remove && UpdateLevels.RefuseForScheduled(level, who.Scheduled) is { } why)
        {
            error.WriteLine(t.F(why, level.Title()));
            return ExitCode.Refused;
        }
        var exe = Path.Combine(Path.GetFullPath(folder.Trim('"')), OperatingSystem.IsWindows() ? "php.exe" : "php");
        if (!File.Exists(exe))
        {
            return UsageError(t.F("There is no PHP in {0}.", folder));
        }
        var install = new PhpScanner(new ProcessRunner()).Inspect(exe, FoundBy.Operator, ct);
        var backup = a.Flag("no-backup") ? BackupPolicy.NoBackup : BackupPolicy.Backup;
        output.WriteLine(Inv.F("{0}: PHP {1} ({2})", install.Folder, install.Version?.Text ?? "?", install.Build?.ToString() ?? "?"));
        if (!a.Flag("yes"))
        {
            if (!interactive)
            {
                return UsageError(t.T("There is no console to confirm: add --yes."));
            }
            output.Write((remove ? t.T("Remove this PHP for good?") : t.F("Update this PHP at the level {0}?", level.Title())) + (backup == BackupPolicy.NoBackup ? " " + t.T("(no backup)") : string.Empty) + " [y/N] ");
            if (!IsYes(Console.ReadLine()))
            {
                return ExitCode.Cancelled;
            }
        }
        using var log = new OperationLog(t, Sink);
        var updater = new PhpUpdater(paths, log, new HttpDownloader(), new PhpVerifier(new ProcessRunner()), new ProcessInspector(), settings.PhpReleasesUrl);
        var r = remove
            ? updater.Remove(install, backup, a.Flag("stop-processes"), who, ct)
            : updater.Update(install, new PhpUpdateOptions(level, backup, a.Flag("stop-processes"), who), ct);
        return r.Status switch
        {
            RunStatus.Succeeded or RunStatus.UpToDate => ExitCode.Ok,
            RunStatus.Cancelled => ExitCode.Cancelled,
            _ => ExitCode.Failed,
        };
    }

    private ExitCode DownloadComposer(AppSettings settings, DataPaths paths, CancellationToken ct)
    {
        try
        {
            var file = ComposerDownload.Run(new HttpDownloader(), settings.ComposerDownloadUrl, paths.Tools, ct);
            output.WriteLine(t.F("composer.phar downloaded and verified: {0}", file));
            return ExitCode.Ok;
        }
        catch (StepFailedException ex)
        {
            error.WriteLine(ex.Message);
            return ExitCode.Failed;
        }
    }

    internal static bool IsYes(string? answer) => answer?.Trim().ToLowerInvariant() is "y" or "yes" or "s" or "si" or "sí";

    /// <summary>Interactive confirmation of the plan in the console.</summary>
    private sealed class ConsoleConfirm(TextWriter output, Translator t) : IDependencyUi
    {
        public bool ConfirmPlan(DependencyRun plan)
        {
            output.WriteLine();
            output.WriteLine(RunReports.ChangesTable(t, plan.Changes));
            output.Write(t.F("Validate and apply these {0} changes ({1})? [y/N] ", plan.Changes.Count, plan.Level.Title()));
            return IsYes(Console.ReadLine());
        }
    }
}
