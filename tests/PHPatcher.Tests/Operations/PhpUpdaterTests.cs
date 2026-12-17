using System.IO.Compression;
using PHPatcher.Core.Localization;
using PHPatcher.Core.Php;
using PHPatcher.Core.Runs;
using PHPatcher.Core.Settings;
using PHPatcher.Core.Versioning;
using PHPatcher.Operations;
using PHPatcher.Operations.Net;
using PHPatcher.Operations.Php;

namespace PHPatcher.Tests.Operations;

/// <summary>RNF-05: updating and removing a PHP folder, with fakes for the download, the check and the processes.</summary>
public sealed class PhpUpdaterTests : IDisposable
{
    private readonly string root = RepoPaths.NewTemp("phpupdate");
    private readonly FakeDownloader downloader = new();
    private readonly FakeVerifier verifier = new();
    private readonly FakeProcesses processes = new();

    public void Dispose()
    {
        try
        {
            Directory.Delete(root, true);
        }
        catch (IOException)
        {
        }
    }

    private DataPaths Paths => DataPaths.ForData(root, Path.Combine(root, "data"));

    private string Folder => Path.Combine(root, "php");

    private static readonly Initiator Who = new("tester", "PHPatcher tests", null, false);

    private PhpInstallation Install(string version = "8.3.4", string compiler = "vs16", FoundBy foundBy = FoundBy.Path)
    {
        Directory.CreateDirectory(Path.Combine(Folder, "ext"));
        File.WriteAllText(Path.Combine(Folder, "php.exe"), "old " + version);
        File.WriteAllText(Path.Combine(Folder, "php.ini"), "memory_limit=512M");
        File.WriteAllText(Path.Combine(Folder, "ext", "php_curl.dll"), "old curl");
        File.WriteAllText(Path.Combine(Folder, "ext", "php_xdebug.dll"), "third party");
        return new PhpInstallation(Folder, Path.Combine(Folder, "php.exe"), PackageVersion.Parse(version), new PhpBuild(false, "x64", compiler), PhpManager.Standalone, foundBy, null);
    }

    private PhpUpdater Updater(OperationLog log) =>
        new(Paths, log, downloader, verifier, processes, "https://windows.php.net/downloads/releases/releases.json", () => new DateTimeOffset(2026, 12, 17, 10, 0, 0, TimeSpan.Zero)) { AllowAnyOs = true };

    private PhpRun Update(PhpInstallation install, UpdateLevel level, BackupPolicy backup = BackupPolicy.Backup, bool stop = false)
    {
        using var log = new OperationLog(Translator.English);
        return Updater(log).Update(install, new PhpUpdateOptions(level, backup, stop, Who), CancellationToken.None);
    }

    private string Read(params string[] parts) => File.ReadAllText(Path.Combine([Folder, .. parts]));

    private void NoLeftovers()
    {
        Assert.False(Directory.Exists(Folder + ".phpatcher-new"));
        Assert.False(Directory.Exists(Folder + ".phpatcher-old"));
    }

    [Fact]
    public void Patch_with_backup_keeps_the_configuration()
    {
        var r = Update(Install(), UpdateLevel.Patch);
        Assert.Equal(RunStatus.Succeeded, r.Status);
        Assert.Equal("8.3.38", r.To);
        Assert.Equal("new 8.3.38", Read("php.exe"));
        Assert.Equal("new curl", Read("ext", "php_curl.dll"));
        Assert.Equal("memory_limit=512M", Read("php.ini"));
        Assert.Equal("third party", Read("ext", "php_xdebug.dll"));
        Assert.True(File.Exists(Path.Combine(Folder, "php.ini-production")));
        Assert.EndsWith("php-8.3.38-nts-Win32-vs16-x64.zip", downloader.Downloaded.Single(), StringComparison.Ordinal);
        using (var zip = ZipFile.OpenRead(r.BackupFile!))
        {
            Assert.Contains(zip.Entries, e => e.FullName.Replace('\\', '/') == "php/php.ini");
            Assert.Contains(zip.Entries, e => e.FullName.Replace('\\', '/') == "php/php.exe");
        }
        Assert.Empty(r.Warnings);
        Assert.True(File.Exists(Path.Combine(r.EvidenceFolder, "summary.json")));
        Assert.True(File.Exists(Path.Combine(r.EvidenceFolder, "report.html")));
        Assert.True(File.Exists(Path.Combine(r.EvidenceFolder, "log.txt")));
        NoLeftovers();
    }

    [Fact]
    public void Minor_warns_about_branch_compiler_and_third_party_extensions()
    {
        var r = Update(Install(), UpdateLevel.Minor);
        Assert.Equal(RunStatus.Succeeded, r.Status);
        Assert.Equal("8.6.1", r.To);
        Assert.False(File.Exists(Path.Combine(Folder, "ext", "php_xdebug.dll")));
        Assert.Contains(r.Warnings, w => w.Contains("vs18", StringComparison.Ordinal));
        Assert.Contains(r.Warnings, w => w.Contains("8.3 -> 8.6", StringComparison.Ordinal));
        Assert.Contains(r.Warnings, w => w.Contains("php_xdebug.dll", StringComparison.Ordinal));
        Assert.Equal("memory_limit=512M", Read("php.ini"));
    }

    [Fact]
    public void A_php_that_does_not_start_is_rolled_back()
    {
        verifier.Fails = true;
        var r = Update(Install(), UpdateLevel.Patch);
        Assert.Equal(RunStatus.Failed, r.Status);
        Assert.Contains("previous version was put back", r.Error, StringComparison.Ordinal);
        Assert.Equal("old 8.3.4", Read("php.exe"));
        Assert.Equal("old curl", Read("ext", "php_curl.dll"));
        Assert.Equal("third party", Read("ext", "php_xdebug.dll"));
        NoLeftovers();
    }

    // Security: the operator can choose to keep no copy of the vulnerable version.
    [Fact]
    public void No_backup_deletes_the_previous_version_for_good()
    {
        var r = Update(Install(), UpdateLevel.Patch, BackupPolicy.NoBackup);
        Assert.Equal(RunStatus.Succeeded, r.Status);
        Assert.Null(r.BackupFile);
        Assert.False(Directory.Exists(Paths.PhpBackups) && Directory.EnumerateFiles(Paths.PhpBackups).Any());
        Assert.Contains(r.Steps, s => s.Name == "Backup" && s.Status == StepStatus.Skipped);
        Assert.Equal("new 8.3.38", Read("php.exe"));
        NoLeftovers();
    }

    [Fact]
    public void Processes_in_use_stop_the_update_unless_allowed()
    {
        processes.Running.Add(new RunningProcess(4242, "php-cgi", Path.Combine(Folder, "php-cgi.exe")));
        var refused = Update(Install(), UpdateLevel.Patch);
        Assert.Equal(RunStatus.Failed, refused.Status);
        Assert.Contains("php-cgi (pid 4242)", refused.Error, StringComparison.Ordinal);
        Assert.Equal("old 8.3.4", Read("php.exe"));
        Assert.Empty(downloader.Downloaded);

        var allowed = Update(Install(), UpdateLevel.Patch, stop: true);
        Assert.Equal(RunStatus.Succeeded, allowed.Status);
        Assert.Equal(["php-cgi (pid 4242)"], allowed.StoppedProcesses);
        Assert.Equal([4242], processes.Stopped);
    }

    [Fact]
    public void Already_newest_is_up_to_date()
    {
        var r = Update(Install("8.3.38"), UpdateLevel.Patch);
        Assert.Equal(RunStatus.UpToDate, r.Status);
        Assert.Null(r.Error);
        Assert.Equal("old 8.3.38", Read("php.exe"));
        Assert.Empty(downloader.Downloaded);
    }

    [Fact]
    public void Unknown_branch_for_patch_fails_with_the_reason()
    {
        var r = Update(Install("8.2.10"), UpdateLevel.Patch);
        Assert.Equal(RunStatus.Failed, r.Status);
        Assert.Contains("8.2", r.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void A_bad_download_changes_nothing()
    {
        downloader.Broken = true;
        var r = Update(Install(), UpdateLevel.Patch);
        Assert.Equal(RunStatus.Failed, r.Status);
        Assert.Equal("old 8.3.4", Read("php.exe"));
        NoLeftovers();
    }

    [Theory]
    [InlineData(BackupPolicy.Backup)]
    [InlineData(BackupPolicy.NoBackup)]
    public void Remove_deletes_the_folder(BackupPolicy backup)
    {
        var install = Install();
        using var log = new OperationLog(Translator.English);
        var r = Updater(log).Remove(install with { FoundBy = FoundBy.Iis }, backup, false, Who, CancellationToken.None);
        Assert.Equal(RunStatus.Succeeded, r.Status);
        Assert.False(Directory.Exists(Folder));
        Assert.Equal(backup == BackupPolicy.Backup, r.BackupFile is not null && File.Exists(r.BackupFile));
        Assert.Contains(r.Warnings, w => w.Contains("FastCGI", StringComparison.Ordinal));
    }

    [Fact]
    public void Preview_tells_the_target_or_why_not()
    {
        using var log = new OperationLog(Translator.Spanish);
        var u = Updater(log);
        Assert.Equal("8.3.38", u.Preview(Install(), UpdateLevel.Patch, CancellationToken.None).Text);
        Assert.Equal("8.6.1", u.Preview(Install(), UpdateLevel.Major, CancellationToken.None).Text);
        Assert.StartsWith("windows.php.net ya no publica la rama 8.2", u.Preview(Install("8.2.1"), UpdateLevel.Patch, CancellationToken.None).Text, StringComparison.Ordinal);
    }

    // IIS starts php-cgi again on every request: with "stop processes" it is paused around the replacement.
    [Fact]
    public void Iis_is_paused_around_the_replacement_and_started_again()
    {
        processes.Running.Add(new RunningProcess(10, "php-cgi", Path.Combine(Folder, "php-cgi.exe")));
        var r = Update(Install(foundBy: FoundBy.Path | FoundBy.Iis), UpdateLevel.Patch, stop: true);
        Assert.Equal(RunStatus.Succeeded, r.Status);
        Assert.Equal(["stop", "start"], processes.Iis);
        var names = r.Steps.Select(x => x.Name).ToList();
        Assert.True(names.IndexOf("Backup") < names.IndexOf("Pause IIS"));
        Assert.True(names.IndexOf("Pause IIS") < names.IndexOf("Stop the processes"));
        Assert.True(names.IndexOf("Stop the processes") < names.IndexOf("Replace"));
        Assert.Equal("Start IIS", names[^1]);
        Assert.Equal("new 8.3.38", Read("php.exe"));
    }

    [Fact]
    public void Iis_is_started_again_when_the_new_php_fails()
    {
        verifier.Fails = true;
        var r = Update(Install(foundBy: FoundBy.Iis), UpdateLevel.Patch, stop: true);
        Assert.Equal(RunStatus.Failed, r.Status);
        Assert.Equal(["stop", "start"], processes.Iis);
        Assert.Equal("old 8.3.4", Read("php.exe"));
        NoLeftovers();
    }

    [Fact]
    public void Iis_is_left_alone_without_permission_to_stop_processes()
    {
        var r = Update(Install(foundBy: FoundBy.Iis), UpdateLevel.Patch);
        Assert.Equal(RunStatus.Succeeded, r.Status);
        Assert.Empty(processes.Iis);
    }

    [Fact]
    public void If_iis_cannot_be_stopped_nothing_changes()
    {
        processes.IisFails = true;
        var r = Update(Install(foundBy: FoundBy.Iis), UpdateLevel.Patch, stop: true);
        Assert.Equal(RunStatus.Failed, r.Status);
        Assert.Contains("iisreset", r.Error, StringComparison.Ordinal);
        Assert.Equal(["stop"], processes.Iis);
        Assert.Equal("old 8.3.4", Read("php.exe"));
        NoLeftovers();
    }

    [Fact]
    public void The_folder_itself_is_kept_and_only_its_files_are_swapped()
    {
        var install = Install();
        // An empty folder (upload_tmp_dir, sessions...) only survives if the folder itself is not renamed.
        Directory.CreateDirectory(Path.Combine(Folder, "tmp"));
        var r = Update(install, UpdateLevel.Patch);
        Assert.Equal(RunStatus.Succeeded, r.Status);
        Assert.True(Directory.Exists(Path.Combine(Folder, "tmp")));
    }

    // Windows: a file opened without sharing cannot be moved; everything moved so far goes back.
    [SkippableFact]
    public void A_locked_file_rolls_the_swap_back()
    {
        Skip.IfNot(OperatingSystem.IsWindows());
        var install = Install();
        using (new FileStream(Path.Combine(Folder, "php.ini"), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var r = Update(install, UpdateLevel.Patch);
            Assert.Equal(RunStatus.Failed, r.Status);
        }
        Assert.Equal("old 8.3.4", Read("php.exe"));
        Assert.Equal("memory_limit=512M", Read("php.ini"));
        Assert.Equal("old curl", Read("ext", "php_curl.dll"));
        NoLeftovers();
    }

    [Fact]
    public void Swap_files_moves_both_ways()
    {
        var a = Path.Combine(root, "a");
        var b = Path.Combine(root, "b");
        Directory.CreateDirectory(Path.Combine(a, "ext"));
        Directory.CreateDirectory(b);
        File.WriteAllText(Path.Combine(a, "ext", "x.dll"), "old");
        File.WriteAllText(Path.Combine(b, "y.dll"), "new");
        Assert.Null(PhpUpdater.SwapFiles(a, b, Path.Combine(root, "out")));
        Assert.True(File.Exists(Path.Combine(a, "y.dll")));
        Assert.False(File.Exists(Path.Combine(a, "ext", "x.dll")));
        Assert.Equal("old", File.ReadAllText(Path.Combine(root, "out", "ext", "x.dll")));
    }

    [SkippableFact]
    public void Outside_windows_php_folders_are_not_replaced()
    {
        Skip.If(OperatingSystem.IsWindows());
        using var log = new OperationLog(Translator.English);
        var u = new PhpUpdater(Paths, log, downloader, verifier, processes, "https://windows.php.net/downloads/releases/releases.json");
        var r = u.Update(Install(), new PhpUpdateOptions(UpdateLevel.Patch, BackupPolicy.Backup, false, Who), CancellationToken.None);
        Assert.Equal(RunStatus.Failed, r.Status);
        Assert.Equal("old 8.3.4", Read("php.exe"));
    }

    private sealed class FakeDownloader : IDownloader
    {
        public List<string> Downloaded { get; } = [];

        public bool Broken { get; set; }

        public string GetText(string url, TimeSpan timeout, CancellationToken ct) =>
            File.ReadAllText(Path.Combine(RepoPaths.Fixtures, "releases.json"));

        public void DownloadFile(string url, string destination, string? sha256, TimeSpan timeout, CancellationToken ct)
        {
            if (Broken)
            {
                throw new StepFailedException("SHA-256 mismatch for " + url);
            }
            Downloaded.Add(url);
            var version = Path.GetFileName(url).Split('-')[1];
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            using var zip = ZipFile.Open(destination, ZipArchiveMode.Create);
            void Add(string name, string text)
            {
                using var w = new StreamWriter(zip.CreateEntry(name).Open());
                w.Write(text);
            }
            Add("php.exe", "new " + version);
            Add("php.ini-production", "; production");
            Add("ext/php_curl.dll", "new curl");
        }
    }

    private sealed class FakeVerifier : IPhpVerifier
    {
        public bool Fails { get; set; }

        public (bool Started, PackageVersion? Version, string Output) Check(string executable, CancellationToken ct)
        {
            if (Fails)
            {
                return (false, null, "The application was unable to start correctly (0xc000007b).");
            }
            var text = File.ReadAllText(executable);
            var version = PackageVersion.Parse(text.Split(' ')[1]);
            return (true, version, "PHPATCHER:" + version.Text);
        }
    }

    private sealed class FakeProcesses : IProcessInspector
    {
        public List<RunningProcess> Running { get; } = [];

        public List<int> Stopped { get; } = [];

        public IReadOnlyList<RunningProcess> Using(string folder) => [.. Running.Where(p => !Stopped.Contains(p.Id))];

        public void Stop(RunningProcess process) => Stopped.Add(process.Id);

        public List<string> Iis { get; } = [];

        public bool IisFails { get; set; }

        public (bool Ok, string Output) StopIis()
        {
            Iis.Add("stop");
            return (!IisFails, IisFails ? "access denied" : "Internet services successfully stopped");
        }

        public (bool Ok, string Output) StartIis()
        {
            Iis.Add("start");
            return (true, "Internet services successfully started");
        }
    }
}
