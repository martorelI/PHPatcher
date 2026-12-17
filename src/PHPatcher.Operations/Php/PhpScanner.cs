using System.Diagnostics;
using System.Runtime.Versioning;
using Microsoft.Win32;
using PHPatcher.Core;
using PHPatcher.Core.Php;
using PHPatcher.Core.Versioning;
using PHPatcher.Operations.Processes;

namespace PHPatcher.Operations.Php;

/// <summary>
/// RNF-05: finds every PHP of the machine (PATH, the usual folders of each stack, the registry, the FastCGI
/// applications of IIS and the folders the operator adds) and asks each php.exe what it is.
/// </summary>
public sealed class PhpScanner(IProcessRunner runner)
{
    private static readonly TimeSpan ProbeLimit = TimeSpan.FromSeconds(20);

    private static string ExeName => OperatingSystem.IsWindows() ? "php.exe" : "php";

    public IReadOnlyList<PhpInstallation> Scan(IEnumerable<string> extraFolders, CancellationToken ct)
    {
        var found = new Dictionary<string, FoundBy>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        void Add(string exe, FoundBy by)
        {
            try
            {
                if (!File.Exists(exe))
                {
                    return;
                }
                var real = Real(exe);
                found[real] = found.GetValueOrDefault(real) | by;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
            }
        }

        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            Add(Path.Combine(dir.Trim('"'), ExeName), FoundBy.Path);
        }
        if (OperatingSystem.IsWindows())
        {
            var drives = DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady).Select(d => d.Name);
            foreach (var spot in PhpLocations.WindowsSpots(drives, Environment.GetEnvironmentVariable))
            {
                foreach (var folder in Expand(spot))
                {
                    Add(Path.Combine(folder, ExeName), spot.FoundBy);
                }
            }
            foreach (var folder in RegistryFolders())
            {
                Add(Path.Combine(folder, ExeName), FoundBy.Registry);
            }
            var iisConfig = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "inetsrv", "config", "applicationHost.config");
            if (File.Exists(iisConfig))
            {
                try
                {
                    foreach (var folder in PhpLocations.IisPhpFolders(File.ReadAllText(iisConfig)))
                    {
                        Add(Path.Combine(Environment.ExpandEnvironmentVariables(folder), ExeName), FoundBy.Iis);
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                }
            }
        }
        else
        {
            foreach (var spot in PhpLocations.UnixSpots().Where(s => Directory.Exists(s.Folder)))
            {
                foreach (var f in Directory.EnumerateFiles(spot.Folder, "php*").Where(f => System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileName(f), @"^php(\d+(\.\d+)?)?$", System.Text.RegularExpressions.RegexOptions.None, TimeSpan.FromSeconds(1))))
                {
                    Add(f, spot.FoundBy);
                }
            }
        }
        foreach (var extra in extraFolders)
        {
            var e = extra.Trim().Trim('"');
            Add(File.Exists(e) ? e : Path.Combine(e, ExeName), FoundBy.Operator);
        }

        var result = new List<PhpInstallation>();
        foreach (var (exe, by) in found.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
        {
            ct.ThrowIfCancellationRequested();
            result.Add(Inspect(exe, by, ct));
        }
        return result;
    }

    /// <summary>Asks php.exe its version and build; if it does not start, reads what it can from the files.</summary>
    public PhpInstallation Inspect(string exe, FoundBy by, CancellationToken ct)
    {
        var folder = Path.GetDirectoryName(exe)!;
        string? problem = null;
        PackageVersion? version = null;
        PhpBuild? build = null;
        try
        {
            var probe = runner.Run(new CommandSpec(exe, ["-n", "-r", PhpProbe.Script], folder, ProbeLimit), null, ct);
            if (probe.Ok && PhpProbe.ParseProbe(probe.StdOut) is { } p)
            {
                version = p.Version;
                var v = runner.Run(new CommandSpec(exe, ["-n", "-v"], folder, ProbeLimit), null, ct);
                build = new PhpBuild(p.ThreadSafe, p.Architecture, PhpProbe.CompilerFromVersionLine(v.StdOut));
            }
            else
            {
                problem = Inv.F("php did not answer (exit code {0}){1}", probe.ExitCode, probe.TimedOut ? ", time limit" : string.Empty);
            }
        }
        catch (StepFailedException ex)
        {
            problem = ex.Message;
        }
        if (version is null)
        {
            version = FileVersion(exe) ?? PhpProbe.VersionFromFolderName(folder);
            var ts = Directory.EnumerateFiles(folder, "php*ts.dll").Any();
            build = new PhpBuild(ts, Architecture(exe) ?? "x64", null);
        }
        var manager = PhpLocations.ManagerOf(folder);
        return new PhpInstallation(folder, exe, version, build, manager, by, problem);
    }

    private static PackageVersion? FileVersion(string exe)
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }
        var info = FileVersionInfo.GetVersionInfo(exe);
        return PackageVersion.TryParse(info.ProductVersion?.Split(' ')[0], out var v) ? v : null;
    }

    private static string? Architecture(string exe)
    {
        try
        {
            using var s = File.OpenRead(exe);
            var buffer = new byte[4096];
            var n = s.Read(buffer, 0, buffer.Length);
            return PhpProbe.PeArchitecture(buffer.AsSpan(0, n));
        }
        catch (IOException)
        {
            return null;
        }
    }

    private static string Real(string exe)
    {
        var target = new FileInfo(exe).ResolveLinkTarget(true);
        var file = target?.FullName ?? Path.GetFullPath(exe);
        var dir = new DirectoryInfo(Path.GetDirectoryName(file)!);
        var realDir = dir.ResolveLinkTarget(true)?.FullName ?? dir.FullName;
        return Path.Combine(realDir, Path.GetFileName(file));
    }

    /// <summary>The folders a spot stands for: itself, or its subfolders matching "php*" (or "php*\*").</summary>
    internal static IEnumerable<string> Expand(SearchSpot spot)
    {
        IEnumerable<string> current = [spot.Folder];
        if (spot.SubfolderPattern is not null)
        {
            foreach (var part in spot.SubfolderPattern.Split('\\', '/'))
            {
                current = current.SelectMany(c =>
                {
                    try
                    {
                        return Directory.Exists(c) ? Directory.EnumerateDirectories(c, part).ToList() : [];
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        return [];
                    }
                });
            }
        }
        return current.Where(Directory.Exists);
    }

    [SupportedOSPlatform("windows")]
    private static IEnumerable<string> RegistryFolders()
    {
        var list = new List<string>();
        foreach (var path in new[] { @"SOFTWARE\PHP", @"SOFTWARE\WOW6432Node\PHP" })
        {
            try
            {
                using var key = Registry.LocalMachine.OpenSubKey(path);
                if (key is null)
                {
                    continue;
                }
                if (key.GetValue("InstallDir") is string d)
                {
                    list.Add(d);
                }
                foreach (var sub in key.GetSubKeyNames())
                {
                    using var sk = key.OpenSubKey(sub);
                    if (sk?.GetValue("InstallDir") is string sd)
                    {
                        list.Add(sd);
                    }
                }
            }
            catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
            {
            }
        }
        return list;
    }
}
