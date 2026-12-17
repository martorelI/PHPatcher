using System.Diagnostics;
using System.IO.Compression;
using PHPatcher.Core;
using PHPatcher.Core.Localization;
using PHPatcher.Core.Php;
using PHPatcher.Core.Runs;
using PHPatcher.Core.Settings;
using PHPatcher.Core.Versioning;
using PHPatcher.Operations.Net;
using PHPatcher.Operations.Processes;

namespace PHPatcher.Operations.Php;

public sealed record PhpUpdateOptions(UpdateLevel Level, BackupPolicy Backup, bool StopProcesses, Initiator Initiator);

/// <summary>Runs the new php with its php.ini to confirm it starts and reports the expected version.</summary>
public interface IPhpVerifier
{
    (bool Started, PackageVersion? Version, string Output) Check(string executable, CancellationToken ct);
}

public sealed class PhpVerifier(IProcessRunner runner) : IPhpVerifier
{
    public (bool Started, PackageVersion? Version, string Output) Check(string executable, CancellationToken ct)
    {
        var res = runner.Run(new CommandSpec(executable, ["-r", "echo 'PHPATCHER:' . PHP_VERSION;"], Path.GetDirectoryName(executable)!, TimeSpan.FromSeconds(30)), null, ct);
        var line = res.StdOut.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.StartsWith("PHPATCHER:", StringComparison.Ordinal));
        var version = line is not null && PackageVersion.TryParse(line["PHPATCHER:".Length..], out var v) ? v : null;
        return (res.Ok && version is not null, version, res.Output);
    }
}

/// <summary>
/// RNF-05: updates a PHP folder in place with the official zip of windows.php.net (SHA-256 checked), keeping its
/// configuration, with a zip backup (default) or without one (security), and verifies the result; if the new
/// PHP does not start, the previous folder is put back. Also removes an installation "at all costs".
/// </summary>
public sealed class PhpUpdater(DataPaths paths, OperationLog log, IDownloader downloader, IPhpVerifier verifier, IProcessInspector processes, string releasesUrl, Func<DateTimeOffset>? clock = null)
{
    private readonly Func<DateTimeOffset> now = clock ?? (() => DateTimeOffset.Now);
    private PhpReleaseCatalog? catalog;

    /// <summary>The zips are Windows builds: elsewhere only the tests replace folders.</summary>
    internal bool AllowAnyOs { get; init; }

    private Translator T => log.T;

    private string BaseUrl => releasesUrl[..(releasesUrl.LastIndexOf('/') + 1)];

    public PhpReleaseCatalog Catalog(CancellationToken ct)
    {
        if (catalog is null)
        {
            var json = downloader.GetText(releasesUrl, TimeSpan.FromMinutes(1), ct);
            try
            {
                catalog = PhpReleaseCatalog.Parse(json);
            }
            catch (System.Text.Json.JsonException ex)
            {
                throw new StepFailedException(T.F("The PHP release list could not be read ({0}): {1}", releasesUrl, ex.Message));
            }
        }
        return catalog;
    }

    /// <summary>What a level would do to an installation, for the list: target version or the reason why none.</summary>
    public (PhpTarget? Target, string Text) Preview(PhpInstallation install, UpdateLevel level, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(install);
        if (install.Version is null || install.Build is null)
        {
            return (null, T.T("version unknown"));
        }
        var (target, reason) = Catalog(ct).Pick(install.Version, install.Build, level);
        return target is null ? (null, T.F(reason!, install.Version.Branch, install.Build)) : (target, target.Version.Text);
    }

    private PhpRun Start(string action, PhpInstallation install, UpdateLevel level, BackupPolicy backup, Initiator initiator)
    {
        var started = now();
        var r = new PhpRun
        {
            Id = Inv.F("PHP{0}_{1}_{2}", action.ToUpperInvariant(), Inv.SafeName(Path.GetFileName(install.Folder.TrimEnd('\\', '/'))), Inv.Stamp(started)),
            Action = action,
            Folder = install.Folder,
            Level = level,
            From = install.Version?.Text ?? "?",
            Backup = backup,
            Initiator = initiator,
            Started = started,
        };
        r.EvidenceFolder = Path.Combine(paths.PhpUpdates, r.Id);
        log.OpenFile(Path.Combine(r.EvidenceFolder, "log.txt"));
        log.Info("{0} {1} - {2}", AppInfo.Name, AppInfo.Version, r.Id);
        log.Info("Folder: {0} (PHP {1}, {2})", install.Folder, r.From, install.Build?.ToString() ?? "?");
        log.Info("Triggered by: {0}", initiator);
        return r;
    }

    public PhpRun Update(PhpInstallation install, PhpUpdateOptions o, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(install);
        ArgumentNullException.ThrowIfNull(o);
        var r = Start("update", install, o.Level, o.Backup, o.Initiator);
        var folder = Path.GetFullPath(install.Folder).TrimEnd(Path.DirectorySeparatorChar);
        var exeName = Path.GetFileName(install.Executable);
        var newDir = folder + ".phpatcher-new";
        var oldDir = folder + ".phpatcher-old";
        var swapped = false;
        var verified = false;
        var iisStopped = false;
        try
        {
            if (!OperatingSystem.IsWindows() && !AllowAnyOs)
            {
                throw Fail("PHP is updated from windows.php.net only on Windows: on this system use its package manager.");
            }
            PhpTarget target = null!;
            Step(r, "Target version", ct, s =>
            {
                if (install.Version is null || install.Build is null)
                {
                    throw Fail("The version or the build of this PHP is unknown: it cannot be updated safely.");
                }
                var (t, reason) = Catalog(ct).Pick(install.Version, install.Build, o.Level);
                if (t is null)
                {
                    throw new NothingToDoException(T.F(reason!, install.Version.Branch, install.Build));
                }
                target = t;
                r.To = t.Version.Text;
                r.Package = t.Package.ZipFile;
                r.Sha256 = t.Package.Sha256;
                s.Detail = Inv.F("{0} -> {1} ({2})", install.Version.Text, t.Version.Text, t.Package.Key);
                if (t.CompilerChanged)
                {
                    Warn(r, s, "The new version is built with {0} (the current one with {1}): install the latest Microsoft Visual C++ Redistributable ({2}) before using it.", t.Package.Compiler, install.Build.Compiler, t.Package.Architecture);
                }
                if (t.BranchChanged)
                {
                    Warn(r, s, "The branch changes ({0} -> {1}): review php.ini and the extensions; the applications must support PHP {1}.", install.Version.Branch, t.Version.Branch);
                }
                if (PhpLocations.ManagerWarning(install.Manager) is { } mw)
                {
                    Warn(r, s, mw);
                }
                if (install.FolderNameHasVersion)
                {
                    Warn(r, s, "The folder name contains the old version ({0}): it is kept so the paths that use it keep working.", install.Version.Text);
                }
            });

            CheckUsers(r, folder, o.StopProcesses, ct);

            Step(r, "Write access", ct, s =>
            {
                RequireWrite(folder);
                RequireWrite(Path.GetDirectoryName(folder)!);
                s.Detail = T.T("the folder and its parent can be changed");
            });

            var zip = Path.Combine(paths.Downloads, target.Package.ZipFile);
            Step(r, "Download", ct, s =>
            {
                if (File.Exists(zip) && HttpDownloader.Sha256Of(zip).Equals(target.Package.Sha256, StringComparison.OrdinalIgnoreCase))
                {
                    s.Detail = T.F("already downloaded, SHA-256 verified: {0}", zip);
                    return;
                }
                try
                {
                    downloader.DownloadFile(BaseUrl + target.Package.ZipFile, zip, target.Package.Sha256, TimeSpan.FromMinutes(15), ct);
                }
                catch (StepFailedException first) when (!first.Message.Contains("SHA-256", StringComparison.Ordinal))
                {
                    log.Warn("Not in releases, trying the archive: {0}", first.Message);
                    downloader.DownloadFile(BaseUrl + "archives/" + target.Package.ZipFile, zip, target.Package.Sha256, TimeSpan.FromMinutes(15), ct);
                }
                s.Detail = T.F("{0}, SHA-256 verified", target.Package.ZipFile);
            });

            Step(r, "Extract", ct, s =>
            {
                DeleteQuietly(newDir);
                ZipFile.ExtractToDirectory(zip, newDir);
                if (!File.Exists(Path.Combine(newDir, exeName)))
                {
                    throw Fail("The package does not contain {0}.", exeName);
                }
                s.Detail = newDir;
            });

            Step(r, "Carry the configuration", ct, s =>
            {
                var plan = FolderMerge.Plan(RelativeFiles(folder), RelativeFiles(newDir), sameBranch: !target.BranchChanged);
                foreach (var rel in plan.Carry)
                {
                    var dst = Path.Combine(newDir, rel);
                    Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
                    File.Copy(Path.Combine(folder, rel), dst, overwrite: false);
                }
                foreach (var ext in plan.ThirdPartyExtensions)
                {
                    Warn(r, s, "Third-party extension not carried (built for PHP {0}): {1}. Install its build for PHP {2}.", install.Version!.Branch, ext, target.Version.Branch);
                }
                s.Detail = T.F("{0} files carried (php.ini and others the package does not bring)", plan.Carry.Count);
            });

            Backup(r, folder, ct);

            if (o.StopProcesses)
            {
                iisStopped = PauseIis(r, install, ct);
                StopUsers(r, folder, ct);
            }

            Step(r, "Replace", ct, s =>
            {
                DeleteQuietly(oldDir);
                // File by file: the folder itself is never renamed (IIS, a service or a console may hold it open),
                // and a running php-cgi.exe or a loaded DLL can still be moved aside on the same volume.
                if (SwapFiles(folder, newDir, oldDir) is { } error)
                {
                    throw Fail("The new version could not be put in place ({0}): the previous one stays.", error);
                }
                swapped = true;
                s.Detail = T.T("new files in place; the previous ones are kept until the check passes");
            });

            Step(r, "Verify", ct, s =>
            {
                var (started, version, output) = verifier.Check(Path.Combine(folder, exeName), ct);
                File.WriteAllText(Path.Combine(r.EvidenceFolder, "verify.txt"), output);
                if (!started || version is null || version != target.Version)
                {
                    log.Block(output);
                    swapped = false;
                    if (!RollBack(r, folder, oldDir))
                    {
                        throw Fail("The new PHP did not start or reports another version ({0}) and the previous version could not be put back: it is in {1}.", version?.Text ?? "?", oldDir);
                    }
                    throw Fail("The new PHP did not start or reports another version ({0}): the previous version was put back.", version?.Text ?? "?");
                }
                verified = true;
                if (output.Contains("Warning", StringComparison.OrdinalIgnoreCase) || output.Contains("Startup", StringComparison.OrdinalIgnoreCase))
                {
                    log.Block(output);
                    Warn(r, s, "PHP {0} starts with warnings (see verify.txt): review php.ini and the extensions.", version.Text);
                }
                s.Detail = T.F("php reports {0}", version.Text);
            });

            Step(r, "Remove the previous version", ct, s =>
            {
                var left = DeleteForGood(oldDir, schedule: o.Backup == BackupPolicy.NoBackup, r);
                if (left.Count > 0 && o.Backup == BackupPolicy.Backup)
                {
                    Warn(r, s, "The previous version remains in {0} ({1} files in use): delete it when nothing uses it.", oldDir, left.Count);
                }
                s.Detail = o.Backup == BackupPolicy.Backup ? T.F("deleted; the backup is {0}", r.BackupFile) : T.T("deleted for good, no backup (operator's decision)");
            });
            r.Status = RunStatus.Succeeded;
        }
        catch (NothingToDoException ex)
        {
            r.Status = ex.Message == T.T("Already the newest version for this level.") ? RunStatus.UpToDate : RunStatus.Failed;
            r.Error = r.Status == RunStatus.Failed ? ex.Message : null;
            log.Text(r.Status == RunStatus.UpToDate ? LogKind.Ok : LogKind.Error, ex.Message);
        }
        catch (StepFailedException ex)
        {
            r.Status = RunStatus.Failed;
            r.Error = ex.Message;
            log.Text(LogKind.Error, ex.Message);
        }
        catch (OperationCanceledException)
        {
            r.Status = RunStatus.Cancelled;
            r.Error = T.T("Operation stopped by the operator.");
            log.Warn("Operation stopped by the operator.");
        }
        finally
        {
            if (swapped && !verified)
            {
                RollBack(r, folder, oldDir);
            }
            if (iisStopped)
            {
                ResumeIis(r);
            }
            DeleteQuietly(newDir);
            Finish(r);
        }
        return r;
    }

    /// <summary>Removes an installation for good ("at all costs"): stops what uses it (if allowed), optional backup, deletes, and what is locked is deleted at the next restart.</summary>
    public PhpRun Remove(PhpInstallation install, BackupPolicy backup, bool stopProcesses, Initiator initiator, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(install);
        var r = Start("remove", install, UpdateLevel.None, backup, initiator);
        var folder = Path.GetFullPath(install.Folder).TrimEnd(Path.DirectorySeparatorChar);
        var iisStopped = false;
        try
        {
            if (!Directory.Exists(folder))
            {
                throw Fail("The folder does not exist: {0}", folder);
            }
            CheckUsers(r, folder, stopProcesses, ct);
            Backup(r, folder, ct);
            if (stopProcesses)
            {
                iisStopped = PauseIis(r, install, ct);
                StopUsers(r, folder, ct);
            }
            Step(r, "Delete", ct, s =>
            {
                var left = DeleteForGood(folder, schedule: true, r);
                if (left.Count > 0 && r.PendingDeletes.Count < left.Count)
                {
                    throw Fail("{0} files could not be deleted nor scheduled for deletion (run PHPatcher as administrator): {1}", left.Count, string.Join(", ", left.Take(5)));
                }
                s.Detail = left.Count == 0 ? T.T("folder deleted") : T.F("deleted; {0} files in use will be deleted at the next restart", left.Count);
                if (left.Count > 0)
                {
                    s.Status = StepStatus.Warning;
                }
            });
            var path = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
            if (path.Split(Path.PathSeparator).Any(p => Inv.Eq(p.Trim().TrimEnd('\\', '/'), folder)))
            {
                r.Warnings.Add(T.F("PATH still contains {0}: remove it from the environment variables.", folder));
            }
            if ((install.FoundBy & FoundBy.Iis) != 0)
            {
                r.Warnings.Add(T.F("IIS still has a FastCGI application that uses {0}: remove it in IIS Manager.", folder));
            }
            foreach (var w in r.Warnings)
            {
                log.Text(LogKind.Warn, w);
            }
            r.Status = RunStatus.Succeeded;
        }
        catch (StepFailedException ex)
        {
            r.Status = RunStatus.Failed;
            r.Error = ex.Message;
            log.Text(LogKind.Error, ex.Message);
        }
        catch (OperationCanceledException)
        {
            r.Status = RunStatus.Cancelled;
            r.Error = T.T("Operation stopped by the operator.");
            log.Warn("Operation stopped by the operator.");
        }
        finally
        {
            if (iisStopped)
            {
                ResumeIis(r);
            }
            Finish(r);
        }
        return r;
    }

    /// <summary>Early check (before downloading): in use and not allowed to stop them => nothing is done.</summary>
    private void CheckUsers(PhpRun r, string folder, bool allowed, CancellationToken ct)
    {
        Step(r, "Processes using it", ct, s =>
        {
            var users = processes.Using(folder);
            if (users.Count == 0)
            {
                s.Detail = T.T("none");
                return;
            }
            var names = string.Join(", ", users.Select(u => Inv.F("{0} (pid {1})", u.Name, u.Id)));
            if (!allowed)
            {
                throw Fail("In use by: {0}. Stop them (Apache, IIS, PHP-FPM...) or allow PHPatcher to stop them.", names);
            }
            s.Status = StepStatus.Warning;
            s.Detail = T.F("in use by {0}: they are stopped right before the files are replaced", names);
        });
    }

    /// <summary>
    /// Right before the files change: stops what runs from the folder. A web server can start new php-cgi
    /// processes at any moment (that is why IIS is paused first), so it is checked again a few times.
    /// </summary>
    private void StopUsers(PhpRun r, string folder, CancellationToken ct)
    {
        Step(r, "Stop the processes", ct, s =>
        {
            for (var round = 0; round < 5; round++)
            {
                var users = processes.Using(folder);
                if (users.Count == 0)
                {
                    break;
                }
                foreach (var u in users)
                {
                    processes.Stop(u);
                    r.StoppedProcesses.Add(Inv.F("{0} (pid {1})", u.Name, u.Id));
                }
                ct.WaitHandle.WaitOne(TimeSpan.FromSeconds(1));
            }
            var left = processes.Using(folder);
            if (left.Count > 0)
            {
                s.Status = StepStatus.Warning;
                log.Warn("Still in use by: {0}", string.Join(", ", left.Select(u => Inv.F("{0} (pid {1})", u.Name, u.Id))));
            }
            s.Detail = r.StoppedProcesses.Count == 0 ? T.T("none") : T.F("stopped: {0}", string.Join(", ", r.StoppedProcesses));
        });
    }

    /// <summary>IIS starts php-cgi again on the next request: while the files change it is stopped (iisreset /stop).</summary>
    private bool PauseIis(PhpRun r, PhpInstallation install, CancellationToken ct)
    {
        if ((install.FoundBy & FoundBy.Iis) == 0 || !OperatingSystem.IsWindows() && !AllowAnyOs)
        {
            return false;
        }
        var stopped = false;
        Step(r, "Pause IIS", ct, s =>
        {
            var (ok, output) = processes.StopIis();
            if (!ok)
            {
                throw Fail("IIS could not be stopped (iisreset /stop): {0}", output);
            }
            stopped = true;
            s.Status = StepStatus.Warning;
            s.Detail = T.T("IIS stopped while the files change; it is started again at the end");
        });
        return stopped;
    }

    private void ResumeIis(PhpRun r)
    {
        var (ok, output) = processes.StartIis();
        if (ok)
        {
            log.Ok("IIS started again.");
            r.Steps.Add(new StepRecord("Start IIS", StepStatus.Ok, 0, output));
        }
        else
        {
            var text = T.F("IIS could not be started again: run \"iisreset /start\" as administrator ({0}).", output);
            r.Warnings.Add(text);
            r.Steps.Add(new StepRecord("Start IIS", StepStatus.Failed, 0, output));
            log.Text(LogKind.Error, text);
        }
    }

    private void Backup(PhpRun r, string folder, CancellationToken ct)
    {
        if (r.Backup == BackupPolicy.NoBackup)
        {
            r.Steps.Add(new StepRecord("Backup", StepStatus.Skipped, 0, T.T("no backup, by the operator's decision (security)")));
            log.Step("Backup");
            log.Info("No backup, by the operator's decision (security): the current version is deleted for good.");
            return;
        }
        Step(r, "Backup", ct, s =>
        {
            Directory.CreateDirectory(paths.PhpBackups);
            var zip = Path.Combine(paths.PhpBackups, Inv.F("PHP_{0}_{1}_{2}.zip", Inv.SafeName(Path.GetFileName(folder)), Inv.SafeName(r.From), Inv.Stamp(now())));
            ZipFile.CreateFromDirectory(folder, zip, CompressionLevel.Optimal, includeBaseDirectory: true);
            var files = RelativeFiles(folder).Count;
            using (var check = ZipFile.OpenRead(zip))
            {
                var entries = check.Entries.Count(e => e.Name.Length > 0);
                if (entries < files)
                {
                    throw Fail("The backup is incomplete ({0} of {1} files): nothing was changed.", entries, files);
                }
            }
            r.BackupFile = zip;
            s.Detail = T.F("{0} ({1} files)", zip, files);
        });
    }

    private void Step(PhpRun r, string name, CancellationToken ct, Action<StepScope> body)
    {
        ct.ThrowIfCancellationRequested();
        log.Step(name);
        var s = new StepScope();
        var watch = Stopwatch.StartNew();
        try
        {
            body(s);
        }
        catch (NothingToDoException ex)
        {
            r.Steps.Add(new StepRecord(name, StepStatus.Skipped, watch.Elapsed.TotalSeconds, ex.Message));
            throw;
        }
        catch (StepFailedException ex)
        {
            r.Steps.Add(new StepRecord(name, StepStatus.Failed, watch.Elapsed.TotalSeconds, ex.Message));
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            r.Steps.Add(new StepRecord(name, StepStatus.Failed, watch.Elapsed.TotalSeconds, ex.Message));
            throw new StepFailedException(T.F("{0}: {1}", T.T(name), ex.Message));
        }
        r.Steps.Add(new StepRecord(name, s.Status, watch.Elapsed.TotalSeconds, s.Detail));
        log.Text(s.Status == StepStatus.Ok ? LogKind.Ok : LogKind.Warn, T.T(name) + (s.Detail.Length > 0 ? ": " + s.Detail : string.Empty));
    }

    private sealed class StepScope
    {
        public StepStatus Status { get; set; } = StepStatus.Ok;
        public string Detail { get; set; } = string.Empty;
    }

    private sealed class NothingToDoException(string message) : Exception(message);

    private void Warn(PhpRun r, StepScope s, string en, params object?[] args)
    {
        var text = T.F(en, args);
        r.Warnings.Add(text);
        s.Status = StepStatus.Warning;
        log.Text(LogKind.Warn, text);
    }

    private StepFailedException Fail(string en, params object?[] args) => new(T.F(en, args));

    private void Finish(PhpRun r)
    {
        r.Finished = now();
        log.Text(r.Status is RunStatus.Succeeded or RunStatus.UpToDate ? LogKind.Ok : LogKind.Error, T.F("Result: {0}", Core.Reports.RunReports.StatusText(T, r.Status)));
        Evidence.Write(r, T);
        log.Info("Record: {0}", Path.Combine(r.EvidenceFolder, "report.html"));
    }

    private void RequireWrite(string folder)
    {
        var probe = Path.Combine(folder, ".phpatcher-write-test");
        try
        {
            File.WriteAllText(probe, "x");
            File.Delete(probe);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw Fail("No write access to {0}: run PHPatcher as administrator.", folder);
        }
    }

    private static List<string> RelativeFiles(string folder) =>
        [.. Directory.EnumerateFiles(folder, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint }).Select(f => Path.GetRelativePath(folder, f))];

    /// <summary>Puts the previous files back (file by file, like the replacement). False if it could not.</summary>
    private bool RollBack(PhpRun r, string folder, string oldDir)
    {
        if (!Directory.Exists(oldDir))
        {
            return true;
        }
        var failed = folder + ".phpatcher-failed";
        DeleteQuietly(failed);
        if (SwapFiles(folder, oldDir, failed) is { } error)
        {
            var text = T.F("The previous version could not be put back ({0}): its files are in {1}.", error, oldDir);
            r.Warnings.Add(text);
            log.Text(LogKind.Error, text);
            return false;
        }
        DeleteQuietly(failed);
        DeleteQuietly(oldDir);
        log.Warn("The previous version was put back.");
        return true;
    }

    /// <summary>
    /// Moves every file of <paramref name="folder"/> to <paramref name="outgoing"/> and then every file of
    /// <paramref name="incoming"/> into <paramref name="folder"/>, keeping the relative paths. The folder itself is
    /// not renamed. If a file cannot be moved, everything moved so far goes back and the error is returned.
    /// </summary>
    internal static string? SwapFiles(string folder, string incoming, string outgoing)
    {
        var movedOut = new List<string>();
        var movedIn = new List<string>();
        try
        {
            foreach (var rel in RelativeFiles(folder))
            {
                MoveFile(Path.Combine(folder, rel), Path.Combine(outgoing, rel));
                movedOut.Add(rel);
            }
            foreach (var rel in RelativeFiles(incoming))
            {
                MoveFile(Path.Combine(incoming, rel), Path.Combine(folder, rel));
                movedIn.Add(rel);
            }
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            foreach (var rel in Enumerable.Reverse(movedIn))
            {
                TryMove(Path.Combine(folder, rel), Path.Combine(incoming, rel));
            }
            foreach (var rel in Enumerable.Reverse(movedOut))
            {
                TryMove(Path.Combine(outgoing, rel), Path.Combine(folder, rel));
            }
            return ex.Message;
        }
    }

    private static void MoveFile(string from, string to)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(to)!);
        File.Move(from, to, overwrite: false);
    }

    private static void TryMove(string from, string to)
    {
        try
        {
            MoveFile(from, to);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static void DeleteQuietly(string dir)
    {
        try
        {
            if (Directory.Exists(dir))
            {
                Composer.Workspace.ClearReadOnly(dir);
                Directory.Delete(dir, true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>
    /// Deletes a folder; files that are locked are retried one by one and, with <paramref name="schedule"/>, left
    /// to Windows to delete at the next restart. Returns the files that remain now.
    /// </summary>
    private List<string> DeleteForGood(string dir, bool schedule, PhpRun r)
    {
        if (!Directory.Exists(dir))
        {
            return [];
        }
        Composer.Workspace.ClearReadOnly(dir);
        try
        {
            Directory.Delete(dir, true);
            return [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log.Warn("Some files are in use: {0}", ex.Message);
        }
        var left = new List<string>();
        foreach (var f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).ToList())
        {
            try
            {
                File.Delete(f);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                left.Add(f);
            }
        }
        var dirs = Directory.EnumerateDirectories(dir, "*", SearchOption.AllDirectories).OrderByDescending(d => d.Length).Append(dir).ToList();
        foreach (var d in dirs)
        {
            try
            {
                if (!Directory.EnumerateFileSystemEntries(d).Any())
                {
                    Directory.Delete(d);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
        if (schedule && left.Count > 0 && OperatingSystem.IsWindows())
        {
            foreach (var path in left.Concat(dirs.Where(Directory.Exists)))
            {
                if (NativeMethods.DeleteAtRestart(path))
                {
                    r.PendingDeletes.Add(path);
                }
            }
            log.Warn("{0} files in use will be deleted at the next restart.", r.PendingDeletes.Count);
        }
        return left;
    }
}
