using System.Diagnostics;
using System.Text.Json;
using PHPatcher.Core;
using PHPatcher.Core.Composer;
using PHPatcher.Core.Localization;
using PHPatcher.Core.Reports;
using PHPatcher.Core.Runs;
using PHPatcher.Core.Settings;
using PHPatcher.Core.Versioning;
using PHPatcher.Operations.Processes;

namespace PHPatcher.Operations.Composer;

/// <summary>
/// The controlled update of a project's Composer dependencies:
/// preflight -> isolated copy -> consistency and audit before -> available versions (RF-02) -> constraints raised
/// (Major) -> restricted resolution (RF-03) -> level policy -> confirmation -> install, consistency, platform,
/// audit and tests in the copy (RF-04) -> apply to the project -> install in the project -> Git (RF-06).
/// Any failure before "apply" leaves the project as it was; a failure after it restores the files of this run
/// (RF-05). Every run leaves its evidence folder in Runs.
/// </summary>
public sealed class DependencyUpdate(DataPaths paths, OperationLog log, IProcessRunner runner, IDependencyUi ui, Func<DateTimeOffset>? clock = null)
{
    private static readonly TimeSpan Short = TimeSpan.FromMinutes(2);
    private readonly Func<DateTimeOffset> now = clock ?? (() => DateTimeOffset.Now);
    private DependencyRun r = new();
    private string evidence = string.Empty;
    private int commands;
    private IExecutionHost host = null!;

    private Translator T => log.T;

    private sealed class StepState
    {
        public StepStatus Status { get; set; } = StepStatus.Ok;
        public string Detail { get; set; } = string.Empty;
    }

    public DependencyRun Run(DependencyOptions o, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(o);
        var project = Path.GetFullPath(o.Project.Trim().Trim('"'));
        var started = now();
        r = new DependencyRun
        {
            Id = Inv.F("RUN_{0}_{1}_{2}", Inv.Stamp(started), Inv.SafeName(Path.GetFileName(project.TrimEnd(Path.DirectorySeparatorChar))), o.Level.Code()),
            Project = project,
            Level = o.Level,
            DryRun = o.DryRun,
            Initiator = o.Initiator,
            Started = started,
            AuditFailOn = o.AuditFailOn,
            Tests = o.Tests switch
            {
                TestMode.Skip => T.T("skipped by the operator (not recommended)"),
                TestMode.Custom => o.TestCommandLine ?? string.Empty,
                _ => T.T("auto-detect"),
            },
            Isolation = (o.UseDocker ? Inv.F("docker {0}", o.DockerImage) : T.T("copy of the project")) + (o.CleanCache ? T.T(", clean Composer cache") : T.T(", shared Composer cache")),
        };
        evidence = Path.Combine(paths.Runs, r.Id);
        r.EvidenceFolder = evidence;
        Directory.CreateDirectory(evidence);
        log.OpenFile(Path.Combine(evidence, "log.txt"));
        log.Info("{0} {1} - run {2}", AppInfo.Name, AppInfo.Version, r.Id);
        log.Info("Project: {0}", project);
        log.Info("Level: {0} ({1}){2}", o.Level.Title(), o.Level.Pattern(), o.DryRun ? T.T(" - review only, nothing is applied") : string.Empty);
        log.Info("Triggered by: {0}", o.Initiator);

        var jsonPath = Path.Combine(project, "composer.json");
        var lockPath = Path.Combine(project, "composer.lock");
        byte[]? originalJson = null;
        byte[]? originalLock = null;
        Workspace? ws = null;
        try
        {
            if (UpdateLevels.RefuseForScheduled(o.Level, o.Initiator.Scheduled) is { } why)
            {
                r.Status = RunStatus.Refused;
                r.Error = T.F(why, o.Level.Title());
                log.Text(LogKind.Error, r.Error);
                return r;
            }

            ComposerJson json = null!;
            LockFile before = null!;
            Step("Preflight", ct, s =>
            {
                if (!Directory.Exists(project))
                {
                    throw Fail("The project folder does not exist: {0}", project);
                }
                if (!File.Exists(jsonPath))
                {
                    throw Fail("There is no composer.json in {0}.", project);
                }
                if (!File.Exists(lockPath))
                {
                    throw Fail("There is no composer.lock in {0}: the dependencies must be locked (composer update) before a controlled update.", project);
                }
                originalJson = File.ReadAllBytes(jsonPath);
                originalLock = File.ReadAllBytes(lockPath);
                Directory.CreateDirectory(Path.Combine(evidence, "before"));
                File.WriteAllBytes(Path.Combine(evidence, "before", "composer.json"), originalJson);
                File.WriteAllBytes(Path.Combine(evidence, "before", "composer.lock"), originalLock);
                try
                {
                    json = ComposerJson.Read(jsonPath);
                    before = LockFile.Read(lockPath);
                }
                catch (Exception ex) when (ex is JsonException or FormatException)
                {
                    throw Fail("composer.json or composer.lock is not valid JSON: {0}", ex.Message);
                }
                host = CreateHost(o, json);
                var php = Exec(host.Php(["-v"], project, Short), "php-version", ct);
                Require(php, "PHP did not start ({0}).", r.Php);
                r.Php = FirstLine(php.StdOut);
                var composer = Exec(host.Composer(["--version", "--no-ansi"], project, Short), "composer-version", ct);
                Require(composer, "Composer did not start.");
                r.Composer = composer.StdOut.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.StartsWith("Composer", StringComparison.Ordinal)) ?? FirstLine(composer.StdOut);
                s.Detail = Inv.F("{0}; {1}; {2}", r.Php, r.Composer, T.F("{0} locked packages", before.Packages.Count));
            });

            Step("Isolated workspace", ct, s =>
            {
                ws = Workspace.Create(project, paths.Workspaces, r.Id, json.HasRepositoryAboveProject, o.ExcludedFolders, [paths.Data, paths.Workspaces], ct);
                s.Detail = T.F("{0} files copied to {1} (not copied: {2})", ws.Files, ws.ProjectCopy, string.Join(", ", o.ExcludedFolders));
                foreach (var link in ws.SkippedLinks)
                {
                    Warn(s, "Linked folder not copied: {0}", link);
                }
            });
            var copy = ws!.ProjectCopy;
            var cacheEnv = o.CleanCache && !o.UseDocker ? new Dictionary<string, string> { ["COMPOSER_CACHE_DIR"] = ws.CacheFolder } : null;

            Step("Consistency before the update", ct, s =>
            {
                var v = Composer("validate-before", copy, Short, ct, cacheEnv, "validate", "--no-check-publish");
                Require(v, "composer.json and composer.lock are not consistent before the update (composer validate). Fix the project first: nothing was changed.");
                s.Detail = T.T("composer validate: OK");
            });

            AuditReport auditBefore = AuditReport.Empty;
            Step("Security audit before the update", ct, s =>
            {
                var a = Composer("audit-before", copy, o.ResolveTimeout, ct, cacheEnv, "audit", "--locked", "--format=json");
                try
                {
                    auditBefore = AuditReport.Parse(a.StdOut);
                    r.AdvisoriesBefore = [.. auditBefore.Advisories];
                    s.Detail = T.F("{0} advisories ({1})", auditBefore.Advisories.Count, auditBefore.Summary());
                }
                catch (Exception ex) when (ex is JsonException or FormatException)
                {
                    Warn(s, "The audit before the update could not be read: {0}", ex.Message);
                }
            });

            IReadOnlyList<OutdatedPackage> available = [];
            var availableOk = false;
            Step("Available updates", ct, s =>
            {
                var res = Composer("outdated", copy, o.ResolveTimeout, ct, cacheEnv, "outdated", "--locked", "--format=json");
                try
                {
                    available = OutdatedReport.Parse(res.StdOut);
                    availableOk = res.Ok;
                }
                catch (JsonException ex)
                {
                    Warn(s, "The list of available versions could not be read: {0}", ex.Message);
                }
                if (!res.Ok)
                {
                    Warn(s, "composer outdated failed: the list of available versions is incomplete.");
                }
                r.Available = [.. available];
                var newer = available.Where(a => a.Kind != ChangeKind.None).ToList();
                s.Detail = T.F("{0} packages have newer versions; {1} of them within the level {2}", newer.Count,
                    newer.Count(a => a.Kind != ChangeKind.Branch && Changes.RequiredLevel(a.Kind) <= o.Level && o.Level != UpdateLevel.None), o.Level.Title());
                if (newer.Count > 0)
                {
                    log.Block(RunReports.AvailableTable(T, o.Level, newer));
                }
            });

            if (o.Level == UpdateLevel.None)
            {
                Skip("Resolution", T.T("Level None: the versions of composer.lock are used as they are."));
            }
            else
            {
                Resolve(o, json, before, available, availableOk, copy, cacheEnv, ct);
            }

            File.WriteAllText(Path.Combine(evidence, "plan.txt"), Plan());
            if (o.DryRun)
            {
                r.Status = RunStatus.DryRun;
                log.Ok("Review finished: nothing was applied to the project.");
                return r;
            }
            if (r.Changes.Count > 0 && !ui.ConfirmPlan(r))
            {
                r.Status = RunStatus.Cancelled;
                r.Error = T.T("The operator did not confirm the plan: nothing was applied.");
                log.Warn("The operator did not confirm the plan: nothing was applied.");
                return r;
            }
            if (r.Changes.Count == 0 && o.Level != UpdateLevel.None)
            {
                log.Info("No changes at this level: the current state is validated.");
            }

            Validate(o, copy, cacheEnv, auditBefore, ct);

            if (r.Changes.Count > 0)
            {
                Step("Apply to the project", ct, s =>
                {
                    ReplaceFile(Path.Combine(copy, "composer.json"), jsonPath);
                    ReplaceFile(Path.Combine(copy, "composer.lock"), lockPath);
                    r.Applied = true;
                    r.ProjectUntouched = false;
                    s.Detail = T.T("composer.json and composer.lock replaced with the validated ones");
                });
            }
            if (o.InstallInProject)
            {
                Step("Install in the project", ct, s =>
                {
                    var res = Composer("install-project", project, o.ResolveTimeout, ct, cacheEnv, "install", "--no-progress");
                    if (!res.Ok && r.Applied)
                    {
                        log.Error("The installation in the project failed: the dependency files of this run are restored.");
                        Restore(jsonPath, lockPath, originalJson!, originalLock!);
                        r.Applied = false;
                        Composer("install-project-restore", project, o.ResolveTimeout, ct, cacheEnv, "install", "--no-progress");
                    }
                    Require(res, "composer install failed in the project.");
                    s.Detail = T.T("vendor matches composer.lock");
                });
            }
            else
            {
                Skip("Install in the project", T.T("Not requested: run composer install to use the new versions."));
            }
            r.Status = r.Changes.Count == 0 && o.Level != UpdateLevel.None ? RunStatus.UpToDate : RunStatus.Succeeded;
            if (r.Applied && o.Git != GitMode.None)
            {
                Step("Git", ct, s =>
                {
                    var (status, detail) = new GitPublisher(runner, log, now).Publish(project, r, o, Path.Combine(evidence, "pr-body.md"), ct);
                    s.Status = status;
                    s.Detail = detail;
                });
            }
            return r;
        }
        catch (StepFailedException ex)
        {
            r.Status = RunStatus.Failed;
            r.Error ??= ex.Message;
            log.Text(LogKind.Error, ex.Message);
            return r;
        }
        catch (OperationCanceledException)
        {
            r.Status = RunStatus.Cancelled;
            r.Error ??= T.T("Operation stopped by the operator.");
            log.Warn("Operation stopped by the operator.");
            return r;
        }
        finally
        {
            // RF-05 safety net: whatever happened, if the run did not end applied, the dependency files of the
            // project must be byte for byte the ones it had at the start.
            if (!(r.Applied && r.Status == RunStatus.Succeeded) && originalJson is not null && originalLock is not null)
            {
                var same = SameBytes(jsonPath, originalJson) && SameBytes(lockPath, originalLock);
                if (!same)
                {
                    Restore(jsonPath, lockPath, originalJson, originalLock);
                    r.Applied = false;
                    r.ProjectUntouched = false;
                    log.Warn("The dependency files of the project were restored from the backup of this run.");
                }
                else if (!r.Applied)
                {
                    r.ProjectUntouched = true;
                }
            }
            if (ws is not null)
            {
                if (o.KeepWorkspace)
                {
                    log.Info("Workspace kept: {0}", ws.ProjectCopy);
                }
                else
                {
                    foreach (var left in ws.Delete())
                    {
                        log.Warn("Could not delete the workspace {0}", left);
                    }
                }
            }
            r.Finished = now();
            log.Block(string.Empty);
            if (r.Changes.Count > 0)
            {
                log.Block(RunReports.ChangesTable(T, r.Changes));
                log.Block(string.Empty);
            }
            log.Block(RunReports.Summary(T, r));
            Evidence.Write(r, T);
            log.Info("Record: {0}", Path.Combine(evidence, "report.html"));
        }
    }

    private void Resolve(DependencyOptions o, ComposerJson json, LockFile before, IReadOnlyList<OutdatedPackage> available, bool availableOk, string copy, IReadOnlyDictionary<string, string>? cacheEnv, CancellationToken ct)
    {
        List<string> args;
        if (o.Level == UpdateLevel.Major)
        {
            Step("Raise constraints (Major)", ct, s =>
            {
                if (!availableOk)
                {
                    throw Fail("The available versions are unknown (composer outdated failed): a Major update cannot raise the constraints.");
                }
                var rewrites = UpdatePlanner.MajorRewrites(json, available);
                r.Rewrites = [.. rewrites];
                foreach (var group in rewrites.GroupBy(w => w.IsDev))
                {
                    var req = new List<string> { "require", "--no-update" };
                    if (group.Key)
                    {
                        req.Add("--dev");
                    }
                    req.AddRange(group.Select(w => w.Name.ToLowerInvariant() + ":" + w.To));
                    var res = Composer(group.Key ? "require-dev" : "require", copy, Short, ct, null, [.. req]);
                    Require(res, "The new constraints could not be written to composer.json (composer require --no-update).");
                }
                if (rewrites.Count > 0)
                {
                    log.Block(TextTable.Render([T.T("Package"), T.T("Before"), T.T("After")], rewrites.Select(w => (IReadOnlyList<string>)[w.Name + (w.IsDev ? " (dev)" : string.Empty), w.From, w.To])));
                }
                s.Detail = T.F("{0} declared constraints raised", rewrites.Count);
            });
            args = ["update", "--with-all-dependencies"];
        }
        else
        {
            var restricted = UpdatePlanner.RestrictedPackages(o.Level, before, out var frozen);
            r.Frozen = [.. frozen];
            if (frozen.Count > 0)
            {
                r.Warnings.Add(T.F("Kept frozen (branch versions, no numbers to judge): {0}", string.Join(", ", frozen)));
            }
            if (restricted.Count == 0)
            {
                Skip("Resolution", T.T("No package with a numeric version: there is nothing to update at this level."));
                return;
            }
            args = ["update", .. restricted];
        }

        Step("Resolution", ct, s =>
        {
            var res = Composer("update", copy, o.ResolveTimeout, ct, cacheEnv, [.. args, "--no-install", "--no-progress"]);
            Require(res, "The dependencies could not be resolved at the level {0} (conflict or unreachable repository). Nothing was changed.", o.Level.Title());
            var after = LockFile.Read(Path.Combine(copy, "composer.lock"));
            var afterJson = ComposerJson.Read(Path.Combine(copy, "composer.json"));
            r.Changes = [.. LockDiff.Compare(before, after, afterJson)];
            Directory.CreateDirectory(Path.Combine(evidence, "candidate"));
            File.Copy(Path.Combine(copy, "composer.json"), Path.Combine(evidence, "candidate", "composer.json"), true);
            File.Copy(Path.Combine(copy, "composer.lock"), Path.Combine(evidence, "candidate", "composer.lock"), true);
            s.Detail = T.F("{0} packages would change", r.Changes.Count);
            log.Block(r.Changes.Count > 0 ? RunReports.ChangesTable(T, r.Changes) : "  " + T.T("No package changes."));
        });

        Step("Level policy", ct, s =>
        {
            r.Violations = [.. UpdatePlanner.Violations(o.Level, r.Changes)];
            foreach (var v in r.Violations)
            {
                log.Text(LogKind.Error, Inv.F("{0} {1} -> {2}: {3}", v.Change.Name, v.Change.From ?? "-", v.Change.To ?? "-", T.F(v.Reason, o.Level.Title())));
            }
            if (r.Violations.Count > 0)
            {
                throw Fail("{0} changes are outside the level {1}: the update is discarded.", r.Violations.Count, o.Level.Title());
            }
            foreach (var c in r.Changes.Where(c => c.Kind is ChangeKind.Added or ChangeKind.Removed or ChangeKind.Downgrade))
            {
                Warn(s, "{0}: {1} ({2} -> {3})", c.Name, T.T(c.Kind.Code()), c.From ?? "-", c.To ?? "-");
            }
            s.Detail = T.F("every change is within {0} ({1})", o.Level.Title(), o.Level.Pattern());
        });
    }

    private void Validate(DependencyOptions o, string copy, IReadOnlyDictionary<string, string>? cacheEnv, AuditReport auditBefore, CancellationToken ct)
    {
        Step("Install in the workspace", ct, s =>
        {
            var res = Composer("install", copy, o.ResolveTimeout, ct, cacheEnv, "install", "--no-progress");
            Require(res, "composer install failed with the new versions.");
            s.Detail = T.T("composer install: OK");
        });

        Step("Consistency of composer.json and composer.lock", ct, s =>
        {
            var v = Composer("validate", copy, Short, ct, cacheEnv, "validate", "--no-check-publish");
            Require(v, "composer.json and composer.lock are not consistent after the update (composer validate).");
            var mismatches = InstalledMismatches(copy);
            if (mismatches.Count > 0)
            {
                throw Fail("What was installed does not match composer.lock: {0}", string.Join(", ", mismatches.Take(10)));
            }
            var platform = Composer("platform", copy, Short, ct, cacheEnv, "check-platform-reqs");
            Require(platform, "The PHP of this build does not meet the requirements of the new versions (composer check-platform-reqs).");
            s.Detail = T.T("composer validate, installed = lock and platform requirements: OK");
        });

        Step("Security audit", ct, s =>
        {
            var a = Composer("audit", copy, o.ResolveTimeout, ct, cacheEnv, "audit", "--locked", "--format=json");
            AuditReport report;
            try
            {
                report = AuditReport.Parse(a.StdOut);
            }
            catch (Exception ex) when (ex is JsonException or FormatException)
            {
                log.Block(a.Tail());
                throw Fail("The security audit could not be completed: {0}", ex.Message);
            }
            r.AdvisoriesAfter = [.. report.Advisories];
            r.Abandoned = [.. report.Abandoned.Select(kv => kv.Value.Length > 0 ? Inv.F("{0} (-> {1})", kv.Key, kv.Value) : kv.Key)];
            var beforeIds = auditBefore.Advisories.Select(x => x.Id).ToHashSet(StringComparer.Ordinal);
            var afterIds = report.Advisories.Select(x => x.Id).ToHashSet(StringComparer.Ordinal);
            var fixedCount = beforeIds.Count(id => !afterIds.Contains(id));
            var newCount = afterIds.Count(id => !beforeIds.Contains(id));
            if (report.Advisories.Count > 0)
            {
                log.Block(TextTable.Render([T.T("Severity"), T.T("Package"), T.T("Advisory")], report.Advisories.Select(x => (IReadOnlyList<string>)[x.Severity.ToString().ToLowerInvariant(), x.Package, (x.Cve ?? x.Id) + " " + x.Title])));
            }
            foreach (var ab in r.Abandoned)
            {
                Warn(s, "Abandoned package: {0}", ab);
            }
            var failing = report.Failing(o.AuditFailOn);
            s.Detail = T.F("{0} advisories ({1}); fixed by this update: {2}; new: {3}; fails on: {4}", report.Advisories.Count, report.Summary(), fixedCount, newCount, o.AuditFailOn.Code());
            if (failing.Count > 0)
            {
                throw Fail("{0} security advisories at or above \"{1}\" remain with these versions: {2}", failing.Count, o.AuditFailOn.Code(), string.Join(", ", failing.Select(f => f.Package + " " + (f.Cve ?? f.Id)).Take(10)));
            }
            if (report.Advisories.Count > 0)
            {
                s.Status = StepStatus.Warning;
            }
        });

        Step("Tests", ct, s =>
        {
            TestCommand? cmd = o.Tests switch
            {
                TestMode.Skip => null,
                TestMode.Custom when !string.IsNullOrWhiteSpace(o.TestCommandLine) => TestCommand.Custom(o.TestCommandLine!),
                TestMode.Custom => throw Fail("No test command was given."),
                _ => TestCommand.Detect(ComposerJson.Read(Path.Combine(copy, "composer.json")), rel => File.Exists(Path.Combine(copy, rel))),
            };
            if (o.Tests == TestMode.Skip)
            {
                s.Status = StepStatus.Skipped;
                s.Detail = T.T("Skipped by the operator: the update was NOT checked against the test suite.");
                r.Warnings.Add(s.Detail);
                return;
            }
            if (cmd is null)
            {
                throw Fail("No test suite was found (Composer \"test\" script, Pest, PHPUnit or Codeception). Give the test command, or skip the tests on purpose.");
            }
            r.Tests = cmd.Display;
            var env = new Dictionary<string, string> { ["PHPATCHER"] = "1" };
            var spec = cmd.Kind switch
            {
                TestCommandKind.ComposerScript => host.Composer([.. cmd.Args, "--no-interaction", "--no-ansi"], copy, o.TestTimeout, env),
                TestCommandKind.PhpScript => host.Php(cmd.Args, copy, o.TestTimeout, env),
                _ => host.Shell(cmd.Args[0], copy, o.TestTimeout, env),
            };
            var res = Exec(spec, "tests", ct);
            Require(res, "The tests failed with the new versions ({0}): the update is discarded.", cmd.Display);
            s.Detail = T.F("{0}: passed", cmd.Display);
        });
    }

    private IExecutionHost CreateHost(DependencyOptions o, ComposerJson json)
    {
        if (o.UseDocker)
        {
            var docker = ToolLocator.FindOnPath("docker") ?? throw Fail("Docker was not found on the PATH (isolation in a container).");
            if (json.HasRepositoryAboveProject)
            {
                r.Warnings.Add(T.T("composer.json uses a repository outside the project (\"../\"): it is not visible inside the container."));
            }
            return new DockerHost(docker, o.DockerImage, o.CleanCache ? Path.Combine(paths.Workspaces, r.Id, "composer-cache") : null);
        }
        var php = ToolLocator.FindPhp(o.PhpPath) ?? throw Fail("PHP was not found (PhpPath in settings.json or php on the PATH).");
        var phar = ToolLocator.FindComposerPhar(o.ComposerPath, paths.Tools) ?? throw Fail("Composer was not found (ComposerPath in settings.json, composer on the PATH, or download it from the Dependencies section).");
        return new LocalHost(php, phar, new Dictionary<string, string?>());
    }

    private void Step(string name, CancellationToken ct, Action<StepState> body)
    {
        ct.ThrowIfCancellationRequested();
        log.Step(name);
        var state = new StepState();
        var watch = Stopwatch.StartNew();
        try
        {
            body(state);
        }
        catch (StepFailedException ex)
        {
            r.Steps.Add(new StepRecord(name, StepStatus.Failed, watch.Elapsed.TotalSeconds, ex.Message));
            r.FailedStep ??= name;
            throw;
        }
        catch (OperationCanceledException)
        {
            r.Steps.Add(new StepRecord(name, StepStatus.Failed, watch.Elapsed.TotalSeconds, T.T("Operation stopped by the operator.")));
            r.FailedStep ??= name;
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            r.Steps.Add(new StepRecord(name, StepStatus.Failed, watch.Elapsed.TotalSeconds, ex.Message));
            r.FailedStep ??= name;
            throw new StepFailedException(ex.Message);
        }
        r.Steps.Add(new StepRecord(name, state.Status, watch.Elapsed.TotalSeconds, state.Detail));
        var text = T.T(name) + (state.Detail.Length > 0 ? ": " + state.Detail : string.Empty);
        log.Text(state.Status switch { StepStatus.Ok => LogKind.Ok, StepStatus.Skipped => LogKind.Info, _ => LogKind.Warn }, text);
    }

    private void Skip(string name, string reason)
    {
        log.Step(name);
        r.Steps.Add(new StepRecord(name, StepStatus.Skipped, 0, reason));
        log.Text(LogKind.Info, reason);
    }

    private void Warn(StepState s, string en, params object?[] args)
    {
        var text = T.F(en, args);
        s.Status = StepStatus.Warning;
        r.Warnings.Add(text);
        log.Text(LogKind.Warn, text);
    }

    private StepFailedException Fail(string en, params object?[] args) => new(T.F(en, args));

    private CommandResult Composer(string label, string folder, TimeSpan timeout, CancellationToken ct, IReadOnlyDictionary<string, string>? env, params string[] args) =>
        Exec(host.Composer([.. args, "--no-interaction", "--no-ansi"], folder, timeout, env), label, ct);

    private CommandResult Exec(CommandSpec spec, string label, CancellationToken ct)
    {
        commands++;
        log.Text(LogKind.Info, "$ " + spec.Display);
        var res = runner.Run(spec, log.Detail, ct);
        try
        {
            var dir = Path.Combine(evidence, "commands");
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, Inv.F("{0:00}-{1}.txt", commands, label)),
                Inv.F("$ {0}\nexit code: {1}{2}\nduration: {3}\n\n{4}", spec.Display, res.ExitCode, res.TimedOut ? " (time limit exceeded)" : string.Empty, Inv.Duration(res.Duration), res.Output));
        }
        catch (IOException)
        {
        }
        return res;
    }

    private void Require(CommandResult res, string failureEn, params object?[] args)
    {
        if (res.Ok)
        {
            return;
        }
        if (res.TimedOut)
        {
            throw new StepFailedException(T.F("Time limit exceeded ({0}): the process was stopped.", Inv.Duration(res.Duration)) + " " + T.F(failureEn, args));
        }
        log.Text(LogKind.Error, T.F("Exit code {0}. Last lines of the output:", res.ExitCode));
        log.Block(res.Tail());
        throw new StepFailedException(T.F(failureEn, args));
    }

    /// <summary>vendor/composer/installed.json against composer.lock (name and version of every package).</summary>
    private static List<string> InstalledMismatches(string copy)
    {
        var installedPath = Path.Combine(copy, "vendor", "composer", "installed.json");
        var lockFile = LockFile.Read(Path.Combine(copy, "composer.lock"));
        if (!File.Exists(installedPath))
        {
            return lockFile.Packages.Count == 0 ? [] : ["vendor/composer/installed.json"];
        }
        using var doc = JsonDocument.Parse(File.ReadAllText(installedPath));
        var list = doc.RootElement.ValueKind == JsonValueKind.Array ? doc.RootElement : doc.RootElement.GetProperty("packages");
        var installed = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in list.EnumerateArray())
        {
            installed[p.GetProperty("name").GetString() ?? string.Empty] = p.TryGetProperty("version", out var v) ? v.GetString() ?? string.Empty : string.Empty;
        }
        var bad = new List<string>();
        foreach (var p in lockFile.Packages.Values)
        {
            if (!installed.TryGetValue(p.Name, out var v) || !string.Equals(v, p.VersionText, StringComparison.Ordinal))
            {
                bad.Add(Inv.F("{0} {1} != {2}", p.Name, p.VersionText, v ?? "-"));
            }
        }
        bad.AddRange(installed.Keys.Where(k => !lockFile.Packages.ContainsKey(k)).Select(k => k + " (not in the lock)"));
        return bad;
    }

    private string Plan()
    {
        var sb = new System.Text.StringBuilder();
        sb.Append(RunReports.Summary(T, r)).Append("\n\n");
        if (r.Rewrites.Count > 0)
        {
            sb.Append(TextTable.Render([T.T("Package"), T.T("Before"), T.T("After")], r.Rewrites.Select(w => (IReadOnlyList<string>)[w.Name, w.From, w.To]))).Append("\n\n");
        }
        sb.Append(r.Changes.Count > 0 ? RunReports.ChangesTable(T, r.Changes) : T.T("No package changes.")).Append('\n');
        return sb.ToString();
    }

    private static string FirstLine(string s) => s.Replace("\r", string.Empty, StringComparison.Ordinal).Split('\n').FirstOrDefault(l => l.Trim().Length > 0)?.Trim() ?? string.Empty;

    private static bool SameBytes(string path, byte[] expected) => File.Exists(path) && File.ReadAllBytes(path).AsSpan().SequenceEqual(expected);

    /// <summary>Copy next to the target, then rename over it: the file is never left half written.</summary>
    private static void ReplaceFile(string source, string target)
    {
        var temp = target + ".phpatcher-tmp";
        File.Copy(source, temp, true);
        File.Move(temp, target, true);
    }

    private static void Restore(string jsonPath, string lockPath, byte[] json, byte[] lockBytes)
    {
        foreach (var (path, bytes) in new[] { (jsonPath, json), (lockPath, lockBytes) })
        {
            var temp = path + ".phpatcher-tmp";
            File.WriteAllBytes(temp, bytes);
            File.Move(temp, path, true);
        }
    }
}
