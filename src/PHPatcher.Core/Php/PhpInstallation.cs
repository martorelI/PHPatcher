using System.Text.RegularExpressions;
using PHPatcher.Core.Versioning;

namespace PHPatcher.Core.Php;

/// <summary>How an installation was found (several are possible).</summary>
[Flags]
public enum FoundBy
{
    None = 0,
    Path = 1,
    KnownFolder = 2,
    Registry = 4,
    Iis = 8,
    Operator = 16,
}

/// <summary>Who installed it: decides the warnings (a package manager may put its own version back).</summary>
public enum PhpManager
{
    Standalone,
    Xampp,
    WampServer,
    Laragon,
    Mamp,
    Scoop,
    Chocolatey,
    Herd,
    IisExpress,
    System,
}

/// <summary>Build of a PHP for Windows: thread safety, architecture and compiler (vs16, vs17...).</summary>
public sealed record PhpBuild(bool ThreadSafe, string Architecture, string? Compiler)
{
    /// <summary>The key of releases.json without the compiler: "nts-*-x64".</summary>
    public string Prefix => (ThreadSafe ? "ts" : "nts") + "-";

    public override string ToString() => Inv.F("{0} {1}{2}", ThreadSafe ? "TS" : "NTS", Architecture, Compiler is null ? string.Empty : " " + Compiler);
}

/// <summary>A PHP found on the machine (RNF-05).</summary>
public sealed record PhpInstallation(string Folder, string Executable, PackageVersion? Version, PhpBuild? Build, PhpManager Manager, FoundBy FoundBy, string? Problem)
{
    /// <summary>Folder names that carry a version (php8.2.12, php-8.2.12-Win32-vs16-x64) keep it after an in-place update.</summary>
    public bool FolderNameHasVersion => Version is not null && Path.GetFileName(Folder.TrimEnd('\\', '/')).Contains(Version.Normalized, StringComparison.OrdinalIgnoreCase);
}

/// <summary>Parses what php prints: the probe line and the first line of "php -v".</summary>
public static partial class PhpProbe
{
    /// <summary>
    /// The code run with "php -n -r": prints "VERSION|ZTS|BITS|OS". -n: no php.ini, so a broken configuration does
    /// not hide the version.
    /// </summary>
    public const string Script = "echo PHP_VERSION,'|',PHP_ZTS,'|',PHP_INT_SIZE*8,'|',PHP_OS_FAMILY;";

    public static (PackageVersion Version, bool ThreadSafe, string Architecture)? ParseProbe(string output)
    {
        var line = output.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Count(c => c == '|') == 3);
        if (line is null)
        {
            return null;
        }
        var p = line.Split('|');
        if (!PackageVersion.TryParse(p[0], out var v))
        {
            return null;
        }
        return (v, p[1] == "1", p[2] == "32" ? "x86" : "x64");
    }

    [GeneratedRegex(@"Visual C\+\+ (\d{4})", RegexOptions.CultureInvariant, 1000)]
    private static partial Regex VisualCpp();

    /// <summary>"PHP 8.2.12 (cli) (built: ...) (ZTS Visual C++ 2019 x64)" -> "vs16". Null if it does not say.</summary>
    public static string? CompilerFromVersionLine(string output)
    {
        var m = VisualCpp().Match(output);
        if (!m.Success)
        {
            return null;
        }
        return m.Groups[1].Value switch
        {
            "2015" => "vc14",
            "2017" => "vc15",
            "2019" => "vs16",
            "2022" => "vs17",
            "2026" => "vs18",
            _ => null,
        };
    }

    /// <summary>Reads the machine field of a PE file (php.exe): "x64", "x86", "arm64" or null.</summary>
    public static string? PeArchitecture(ReadOnlySpan<byte> header)
    {
        if (header.Length < 0x40 || header[0] != 'M' || header[1] != 'Z')
        {
            return null;
        }
        var pe = BitConverter.ToInt32(header.Slice(0x3C, 4));
        if (pe < 0 || pe + 6 > header.Length || header[pe] != 'P' || header[pe + 1] != 'E' || header[pe + 2] != 0 || header[pe + 3] != 0)
        {
            return null;
        }
        return BitConverter.ToUInt16(header.Slice(pe + 4, 2)) switch
        {
            0x8664 => "x64",
            0x014C => "x86",
            0xAA64 => "arm64",
            _ => null,
        };
    }

    [GeneratedRegex(@"(\d+\.\d+\.\d+)", RegexOptions.CultureInvariant, 1000)]
    private static partial Regex FolderVersion();

    /// <summary>A version in a folder name (php8.2.12, php-8.3.4-nts-Win32-vs16-x64), when php cannot be run.</summary>
    public static PackageVersion? VersionFromFolderName(string folder)
    {
        var m = FolderVersion().Match(Path.GetFileName(folder.TrimEnd('\\', '/')));
        return m.Success && PackageVersion.TryParse(m.Value, out var v) ? v : null;
    }
}
