using System.Text.Json;
using PHPatcher.Core.Versioning;

namespace PHPatcher.Core.Composer;

/// <summary>A package frozen in composer.lock.</summary>
public sealed record LockedPackage(string Name, string VersionText, PackageVersion? Version, string? Reference, bool IsDev);

/// <summary>What PHPatcher reads from composer.lock (the lockfile).</summary>
public sealed class LockFile
{
    public string ContentHash { get; private init; } = string.Empty;

    /// <summary>Every package (packages and packages-dev), by name (case-insensitive).</summary>
    public IReadOnlyDictionary<string, LockedPackage> Packages { get; private init; } = new Dictionary<string, LockedPackage>();

    public static LockFile Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var map = new Dictionary<string, LockedPackage>(StringComparer.OrdinalIgnoreCase);
        foreach (var (section, dev) in new[] { ("packages", false), ("packages-dev", true) })
        {
            if (!root.TryGetProperty(section, out var arr) || arr.ValueKind != JsonValueKind.Array)
            {
                continue;
            }
            foreach (var p in arr.EnumerateArray())
            {
                var name = Str(p, "name");
                if (name.Length == 0)
                {
                    continue;
                }
                var text = Str(p, "version");
                var reference = p.TryGetProperty("source", out var src) && src.ValueKind == JsonValueKind.Object ? Str(src, "reference")
                    : p.TryGetProperty("dist", out var dist) && dist.ValueKind == JsonValueKind.Object ? Str(dist, "reference") : string.Empty;
                map[name] = new LockedPackage(name, text, PackageVersion.TryParse(text, out var v) ? v : null, reference.Length == 0 ? null : reference, dev);
            }
        }
        return new LockFile { ContentHash = Str(root, "content-hash"), Packages = map };
    }

    public static LockFile Read(string path) => Parse(File.ReadAllText(path));

    private static string Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? string.Empty : string.Empty;
}

/// <summary>A package that changed between two locks.</summary>
public sealed record PackageChange(string Name, string? From, string? To, ChangeKind Kind, bool IsDev, bool IsDirect);

public static class LockDiff
{
    /// <summary>The packages that changed (Kind != None), sorted by name.</summary>
    public static IReadOnlyList<PackageChange> Compare(LockFile before, LockFile after, ComposerJson? json = null)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        var names = before.Packages.Keys.Union(after.Packages.Keys, StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase);
        var result = new List<PackageChange>();
        foreach (var name in names)
        {
            before.Packages.TryGetValue(name, out var a);
            after.Packages.TryGetValue(name, out var b);
            var kind = Kind(a, b);
            if (kind == ChangeKind.None)
            {
                continue;
            }
            result.Add(new PackageChange((b ?? a)!.Name, a?.VersionText, b?.VersionText, kind, (b ?? a)!.IsDev, json?.IsDirect(name) ?? false));
        }
        return result;
    }

    private static ChangeKind Kind(LockedPackage? a, LockedPackage? b)
    {
        if (a is null || b is null)
        {
            return Changes.Classify(a is null ? null : a.Version ?? Unparsed(a), b is null ? null : b.Version ?? Unparsed(b));
        }
        if (a.Version is null || b.Version is null)
        {
            // A version PHPatcher cannot read: equal text and reference => unchanged, anything else => branch-like.
            return string.Equals(a.VersionText, b.VersionText, StringComparison.Ordinal) && string.Equals(a.Reference, b.Reference, StringComparison.Ordinal)
                ? ChangeKind.None : ChangeKind.Branch;
        }
        return Changes.Classify(a.Version, b.Version, a.Reference, b.Reference);
    }

    private static PackageVersion Unparsed(LockedPackage p) => PackageVersion.Parse("dev-" + p.VersionText);
}
