using System.Text.Json;
using PHPatcher.Core.Versioning;

namespace PHPatcher.Core.Php;

/// <summary>One build of a release in windows.php.net (a zip with its SHA-256).</summary>
public sealed record PhpPackage(string Key, bool ThreadSafe, string Compiler, string Architecture, string ZipFile, string Sha256, string Size);

/// <summary>The newest release of a branch, with its builds.</summary>
public sealed record PhpBranchRelease(string Branch, PackageVersion Version, IReadOnlyList<PhpPackage> Packages);

/// <summary>What an installation would get at a level.</summary>
public sealed record PhpTarget(PackageVersion Version, PhpPackage Package, bool CompilerChanged, bool BranchChanged);

/// <summary>
/// The catalog of windows.php.net (downloads/releases/releases.json): the newest version of each branch and the
/// SHA-256 of every zip. Patch stays in the branch, Minor stays in the major, Major takes the newest branch.
/// </summary>
public sealed class PhpReleaseCatalog
{
    public IReadOnlyList<PhpBranchRelease> Branches { get; private init; } = [];

    public static PhpReleaseCatalog Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var list = new List<PhpBranchRelease>();
        foreach (var branch in doc.RootElement.EnumerateObject())
        {
            if (branch.Value.ValueKind != JsonValueKind.Object || !branch.Value.TryGetProperty("version", out var ver) || !PackageVersion.TryParse(ver.GetString(), out var version))
            {
                continue;
            }
            var packages = new List<PhpPackage>();
            foreach (var p in branch.Value.EnumerateObject())
            {
                var parts = p.Name.Split('-');
                if (parts.Length != 3 || parts[0] is not ("ts" or "nts") || p.Value.ValueKind != JsonValueKind.Object || !p.Value.TryGetProperty("zip", out var zip) || zip.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }
                string Str(string n) => zip.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? string.Empty : string.Empty;
                var file = Str("path");
                var sha = Str("sha256");
                if (file.Length == 0 || sha.Length != 64 || file.Contains('/', StringComparison.Ordinal) || file.Contains('\\', StringComparison.Ordinal) || file.Contains("..", StringComparison.Ordinal))
                {
                    continue;
                }
                packages.Add(new PhpPackage(p.Name, parts[0] == "ts", parts[1], parts[2], file, sha.ToLowerInvariant(), Str("size")));
            }
            list.Add(new PhpBranchRelease(branch.Name, version, packages));
        }
        return new PhpReleaseCatalog { Branches = [.. list.OrderBy(b => b.Version)] };
    }

    /// <summary>The release a level leads to, or null with the reason (English template) when there is none.</summary>
    public (PhpTarget? Target, string? Reason) Pick(PackageVersion current, PhpBuild build, UpdateLevel level)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(build);
        if (level == UpdateLevel.None)
        {
            return (null, "Level None: nothing is changed.");
        }
        var candidates = level switch
        {
            UpdateLevel.Patch => Branches.Where(b => b.Version.Major == current.Major && b.Version.Minor == current.Minor),
            UpdateLevel.Minor => Branches.Where(b => b.Version.Major == current.Major),
            _ => Branches,
        };
        var release = candidates.Where(b => b.Packages.Any(p => p.ThreadSafe == build.ThreadSafe && Inv.Eq(p.Architecture, build.Architecture))).MaxBy(b => b.Version);
        if (release is null)
        {
            return (null, level == UpdateLevel.Patch ? "windows.php.net does not publish the branch {0} any more: use Minor to move to a supported branch." : "No release for this build ({1}).");
        }
        if (release.Version <= current)
        {
            return (null, "Already the newest version for this level.");
        }
        var matching = release.Packages.Where(p => p.ThreadSafe == build.ThreadSafe && Inv.Eq(p.Architecture, build.Architecture)).ToList();
        var same = matching.FirstOrDefault(p => build.Compiler is not null && Inv.Eq(p.Compiler, build.Compiler));
        var package = same ?? matching.OrderByDescending(p => p.Compiler, StringComparer.Ordinal).First();
        return (new PhpTarget(release.Version, package, build.Compiler is not null && same is null, release.Branch != current.Branch), null);
    }
}
