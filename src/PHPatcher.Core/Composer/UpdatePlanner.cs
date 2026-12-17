using System.Text.RegularExpressions;
using PHPatcher.Core.Versioning;

namespace PHPatcher.Core.Composer;

/// <summary>A declared constraint raised before resolving a Major update (RF-03).</summary>
public sealed record ConstraintRewrite(string Name, string From, string To, bool IsDev);

/// <summary>A change the level does not allow (RF-03 barrier after the resolution).</summary>
public sealed record PolicyViolation(PackageChange Change, string Reason);

/// <summary>The arguments of "composer update" for each level and the checks around it.</summary>
public static partial class UpdatePlanner
{
    /// <summary>Composer's package name rule (vendor/package in lower case).</summary>
    [GeneratedRegex(@"^[a-z0-9]([_.-]?[a-z0-9]+)*/[a-z0-9](([_.]|-{1,2})?[a-z0-9]+)*$", RegexOptions.CultureInvariant, 1000)]
    private static partial Regex PackageName();

    public static bool IsValidPackageName(string name) => PackageName().IsMatch(name);

    /// <summary>
    /// The packages to pass to "composer update" for Patch and Minor: every package of the lock with a numeric
    /// version, each one with its temporary range ("vendor/pkg:&gt;=1.2.3,&lt;1.3.0"). Packages on a branch (dev-*)
    /// are left out and stay frozen. An empty list means "nothing to update": never call "composer update" with an
    /// empty list, because that updates everything.
    /// </summary>
    public static IReadOnlyList<string> RestrictedPackages(UpdateLevel level, LockFile lockFile, out IReadOnlyList<string> frozen)
    {
        ArgumentNullException.ThrowIfNull(lockFile);
        if (level is not (UpdateLevel.Patch or UpdateLevel.Minor))
        {
            throw new ArgumentOutOfRangeException(nameof(level), "Only Patch and Minor use restricted packages.");
        }
        var args = new List<string>();
        var kept = new List<string>();
        foreach (var p in lockFile.Packages.Values.OrderBy(p => p.Name, StringComparer.Ordinal))
        {
            var range = p.Version is null ? null : Ranges.For(level, p.Version);
            var name = p.Name.ToLowerInvariant();
            if (range is null || !IsValidPackageName(name))
            {
                kept.Add(p.Name + " " + p.VersionText);
                continue;
            }
            args.Add(name + ":" + range);
        }
        frozen = kept;
        return args;
    }

    /// <summary>
    /// Major: the direct dependencies whose newest version does not fit the declared constraint get "^X.Y" of that
    /// version (Composer's own default). Platform packages and branches are never touched.
    /// </summary>
    public static IReadOnlyList<ConstraintRewrite> MajorRewrites(ComposerJson json, IEnumerable<OutdatedPackage> outdated)
    {
        ArgumentNullException.ThrowIfNull(json);
        ArgumentNullException.ThrowIfNull(outdated);
        var result = new List<ConstraintRewrite>();
        foreach (var o in outdated.OrderBy(o => o.Name, StringComparer.Ordinal))
        {
            if (!o.NeedsConstraintChange || ComposerJson.IsPlatform(o.Name) || json.Declared(o.Name) is not { } declared)
            {
                continue;
            }
            if (!PackageVersion.TryParse(o.Latest, out var latest) || latest.IsBranch || !IsValidPackageName(o.Name.ToLowerInvariant()))
            {
                continue;
            }
            if (PackageVersion.TryParse(o.Current, out var current) && !current.IsBranch && latest <= current)
            {
                continue;
            }
            result.Add(new ConstraintRewrite(o.Name, declared.Constraint, Inv.F("^{0}.{1}", latest.Major, latest.Minor), declared.Dev));
        }
        return result;
    }

    /// <summary>RF-03: the changes the level does not allow.</summary>
    public static IReadOnlyList<PolicyViolation> Violations(UpdateLevel level, IEnumerable<PackageChange> changes) =>
        [.. changes.Select(c => (c, LevelPolicy.Violation(level, c.Kind))).Where(x => x.Item2 is not null).Select(x => new PolicyViolation(x.c, x.Item2!))];
}
