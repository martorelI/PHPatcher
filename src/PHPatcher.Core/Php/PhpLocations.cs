using System.Xml.Linq;

namespace PHPatcher.Core.Php;

/// <summary>A place to look for php.exe: a folder, or the subfolders of a folder that match a pattern.</summary>
public sealed record SearchSpot(string Folder, string? SubfolderPattern, FoundBy FoundBy);

/// <summary>Where PHP is usually installed on Windows (RNF-05) and who owns each place.</summary>
public static class PhpLocations
{
    /// <summary>
    /// The usual folders on Windows: C:\php*, C:\tools\php* (Chocolatey), Program Files, XAMPP, WampServer, Laragon,
    /// MAMP, Scoop (user and global), Laravel Herd and IIS Express, for every fixed drive given.
    /// </summary>
    public static IReadOnlyList<SearchSpot> WindowsSpots(IEnumerable<string> fixedDrives, Func<string, string?> env)
    {
        ArgumentNullException.ThrowIfNull(fixedDrives);
        ArgumentNullException.ThrowIfNull(env);
        var spots = new List<SearchSpot>();
        void Add(string folder, string? pattern = null) => spots.Add(new SearchSpot(folder, pattern, FoundBy.KnownFolder));
        foreach (var d in fixedDrives)
        {
            var root = d.TrimEnd('\\') + "\\";
            Add(root, "php*");
            Add(root + "tools", "php*");
            Add(root + "xampp\\php");
            Add(root + "xampp-lite\\php");
            Add(root + "wamp64\\bin\\php", "php*");
            Add(root + "wamp\\bin\\php", "php*");
            Add(root + "laragon\\bin\\php", "*");
            Add(root + "MAMP\\bin\\php", "php*");
        }
        foreach (var pf in new[] { env("ProgramFiles"), env("ProgramFiles(x86)"), env("ProgramW6432") }.OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase))
        {
            Add(pf + "\\PHP");
            Add(pf + "\\PHP", "*");
            Add(pf, "php*");
            Add(pf + "\\IIS Express\\PHP", "v*");
        }
        if (env("USERPROFILE") is { } home)
        {
            Add(home + "\\scoop\\apps", "php*\\*");
            Add(home + "\\.config\\herd\\bin", "php*");
        }
        if (env("ProgramData") is { } data)
        {
            Add(data + "\\scoop\\apps", "php*\\*");
        }
        return spots;
    }

    /// <summary>Linux / macOS (listing only: there PHP is updated with the system package manager).</summary>
    public static IReadOnlyList<SearchSpot> UnixSpots() =>
    [
        new("/usr/bin", null, FoundBy.KnownFolder),
        new("/usr/local/bin", null, FoundBy.KnownFolder),
        new("/opt/homebrew/bin", null, FoundBy.KnownFolder),
    ];

    /// <summary>Who owns a folder, by its path.</summary>
    public static PhpManager ManagerOf(string folder)
    {
        var f = folder.Replace('/', '\\');
        bool Has(string part) => f.Contains(part, StringComparison.OrdinalIgnoreCase);
        return Has("\\xampp") ? PhpManager.Xampp
            : Has("\\wamp") ? PhpManager.WampServer
            : Has("\\laragon\\") ? PhpManager.Laragon
            : Has("\\MAMP\\") ? PhpManager.Mamp
            : Has("\\scoop\\apps\\") ? PhpManager.Scoop
            : Has("\\chocolatey\\") || Has(":\\tools\\php") ? PhpManager.Chocolatey
            : Has("\\herd\\") ? PhpManager.Herd
            : Has("\\IIS Express\\") ? PhpManager.IisExpress
            : f.StartsWith("\\usr\\", StringComparison.Ordinal) || f.StartsWith("\\opt\\", StringComparison.Ordinal) ? PhpManager.System
            : PhpManager.Standalone;
    }

    /// <summary>The warning for a managed installation (English template, {0} = folder) or null.</summary>
    public static string? ManagerWarning(PhpManager m) => m switch
    {
        PhpManager.Scoop => "Installed with Scoop: \"scoop update php\" may put its own version back. Prefer updating it with Scoop.",
        PhpManager.Chocolatey => "Installed with Chocolatey: \"choco upgrade php\" may put its own version back. Prefer updating it with Chocolatey.",
        PhpManager.Herd => "Managed by Laravel Herd: Herd may replace the files. Prefer updating it from Herd.",
        PhpManager.WampServer or PhpManager.Laragon or PhpManager.Mamp => "The stack selects PHP by folder name: after the update the folder keeps its old name.",
        PhpManager.Xampp => "XAMPP: stop Apache before updating; the Apache module (php*apache2_4.dll) is replaced too.",
        PhpManager.System => "System PHP: update it with the operating system package manager.",
        _ => null,
    };

    /// <summary>The folders of the FastCGI applications of IIS (applicationHost.config) that run a php-cgi.exe.</summary>
    public static IReadOnlyList<string> IisPhpFolders(string applicationHostConfig)
    {
        try
        {
            var doc = XDocument.Parse(applicationHostConfig);
            return [.. doc.Descendants("fastCgi").Elements("application")
                .Select(a => (string?)a.Attribute("fullPath"))
                .OfType<string>()
                .Where(p => p.EndsWith("php-cgi.exe", StringComparison.OrdinalIgnoreCase))
                .Select(p => p.Replace('/', '\\'))
                .Select(p => p[..Math.Max(0, p.LastIndexOf('\\'))])
                .Distinct(StringComparer.OrdinalIgnoreCase)];
        }
        catch (System.Xml.XmlException)
        {
            return [];
        }
    }
}
