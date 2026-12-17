using System.Text.Json;

namespace PHPatcher.Core.Composer;

/// <summary>Severity of a security advisory. Unknown (no severity published) counts as High.</summary>
public enum Severity
{
    Unknown = 0,
    Low = 1,
    Medium = 2,
    High = 3,
    Critical = 4,
}

/// <summary>From which severity the security audit fails the build (RF-04.2 / RF-05).</summary>
public enum AuditFailOn
{
    Never = 0,
    Low = 1,
    Medium = 2,
    High = 3,
    Critical = 4,
}

public sealed record Advisory(string Id, string Package, string Title, string? Cve, string? Link, Severity Severity, string AffectedVersions)
{
    /// <summary>The severity used for the decision: an advisory without one is treated as High (the safe side).</summary>
    public Severity Effective => Severity == Severity.Unknown ? Severity.High : Severity;
}

/// <summary>"composer audit --format=json": advisories by package and abandoned packages.</summary>
public sealed class AuditReport
{
    public IReadOnlyList<Advisory> Advisories { get; private init; } = [];

    /// <summary>Abandoned package -> suggested replacement (empty if none).</summary>
    public IReadOnlyDictionary<string, string> Abandoned { get; private init; } = new Dictionary<string, string>();

    public static AuditReport Empty { get; } = new();

    public static AuditReport Parse(string json)
    {
        var start = json.IndexOf('{', StringComparison.Ordinal);
        if (start < 0)
        {
            throw new FormatException("The audit did not return JSON.");
        }
        using var doc = JsonDocument.Parse(json[start..]);
        var root = doc.RootElement;
        var list = new List<Advisory>();
        if (root.TryGetProperty("advisories", out var adv) && adv.ValueKind == JsonValueKind.Object)
        {
            foreach (var pkg in adv.EnumerateObject())
            {
                IEnumerable<JsonElement> items = pkg.Value.ValueKind switch
                {
                    JsonValueKind.Array => pkg.Value.EnumerateArray(),
                    JsonValueKind.Object => pkg.Value.EnumerateObject().Select(p => p.Value),
                    _ => [],
                };
                foreach (var a in items.Where(i => i.ValueKind == JsonValueKind.Object))
                {
                    string? Str(string n) => a.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
                    var package = Str("packageName") ?? pkg.Name;
                    list.Add(new Advisory(Str("advisoryId") ?? Str("cve") ?? (package + ":" + Str("title")), package, Str("title") ?? string.Empty, Str("cve"), Str("link"),
                        ParseSeverity(Str("severity")), Str("affectedVersions") ?? string.Empty));
                }
            }
        }
        var abandoned = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (root.TryGetProperty("abandoned", out var ab) && ab.ValueKind == JsonValueKind.Object)
        {
            foreach (var p in ab.EnumerateObject())
            {
                abandoned[p.Name] = p.Value.ValueKind == JsonValueKind.String ? p.Value.GetString() ?? string.Empty : string.Empty;
            }
        }
        return new AuditReport { Advisories = list, Abandoned = abandoned };
    }

    public static Severity ParseSeverity(string? s) => s?.Trim().ToLowerInvariant() switch
    {
        "low" => Severity.Low,
        "medium" or "moderate" => Severity.Medium,
        "high" => Severity.High,
        "critical" => Severity.Critical,
        _ => Severity.Unknown,
    };

    /// <summary>The advisories that fail the build with this threshold.</summary>
    public IReadOnlyList<Advisory> Failing(AuditFailOn threshold) =>
        threshold == AuditFailOn.Never ? [] : [.. Advisories.Where(a => (int)a.Effective >= (int)threshold)];

    /// <summary>Count per severity, highest first, e.g. "critical 1, high 2".</summary>
    public string Summary()
    {
        if (Advisories.Count == 0)
        {
            return "0";
        }
        return string.Join(", ", Advisories.GroupBy(a => a.Severity).OrderByDescending(g => g.Key).Select(g => Inv.F("{0} {1}", g.Key.ToString().ToLowerInvariant(), g.Count())));
    }
}

public static class AuditThresholds
{
    public static string Code(this AuditFailOn a) => a switch
    {
        AuditFailOn.Never => "none",
        AuditFailOn.Low => "low",
        AuditFailOn.Medium => "medium",
        AuditFailOn.High => "high",
        AuditFailOn.Critical => "critical",
        _ => throw new ArgumentOutOfRangeException(nameof(a)),
    };

    public static bool TryParse(string? s, out AuditFailOn value)
    {
        value = AuditFailOn.High;
        switch (s?.Trim().ToLowerInvariant())
        {
            case "none" or "never" or "off":
                value = AuditFailOn.Never;
                return true;
            case "low":
                value = AuditFailOn.Low;
                return true;
            case "medium" or "moderate":
                value = AuditFailOn.Medium;
                return true;
            case "high":
                value = AuditFailOn.High;
                return true;
            case "critical":
                value = AuditFailOn.Critical;
                return true;
            default:
                return false;
        }
    }
}
