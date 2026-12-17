using System.Text.Json;
using PHPatcher.Core.Versioning;

namespace PHPatcher.Core.Composer;

/// <summary>One line of "composer outdated --format=json": the newest version that exists, whatever the level.</summary>
public sealed record OutdatedPackage(string Name, string Current, string Latest, string LatestStatus, bool Direct, string? Abandoned)
{
    /// <summary>What reaching the latest version would be (patch / minor / major...).</summary>
    public ChangeKind Kind =>
        PackageVersion.TryParse(Current, out var a) && PackageVersion.TryParse(Latest, out var b) ? Changes.Classify(a, b) : ChangeKind.Branch;

    /// <summary>Composer's verdict: the latest version does not satisfy the declared constraint.</summary>
    public bool NeedsConstraintChange => string.Equals(LatestStatus, "update-possible", StringComparison.Ordinal);
}

public static class OutdatedReport
{
    /// <summary>Parses the JSON (key "locked" with --locked, "installed" otherwise). Up-to-date entries are kept.</summary>
    public static IReadOnlyList<OutdatedPackage> Parse(string json)
    {
        var start = json.IndexOf('{', StringComparison.Ordinal);
        if (start < 0)
        {
            return [];
        }
        using var doc = JsonDocument.Parse(json[start..]);
        var root = doc.RootElement;
        JsonElement list = default;
        if (!(root.TryGetProperty("locked", out list) || root.TryGetProperty("installed", out list)) || list.ValueKind != JsonValueKind.Array)
        {
            return [];
        }
        var result = new List<OutdatedPackage>();
        foreach (var p in list.EnumerateArray())
        {
            string Str(string n) => p.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? string.Empty : string.Empty;
            var direct = p.TryGetProperty("direct-dependency", out var d) && d.ValueKind == JsonValueKind.True;
            string? abandoned = null;
            if (p.TryGetProperty("abandoned", out var ab))
            {
                abandoned = ab.ValueKind switch
                {
                    JsonValueKind.True => string.Empty,
                    JsonValueKind.String => ab.GetString(),
                    _ => null,
                };
            }
            result.Add(new OutdatedPackage(Str("name"), Str("version"), Str("latest"), Str("latest-status"), direct, abandoned));
        }
        return result;
    }
}
