using System.Text.RegularExpressions;

namespace PHPatcher.Core.Versioning;

/// <summary>
/// A version as Composer and PHP write it: "1.2.3", "v2.0.1", "1.2.3.4", "2.0.0-beta1", "8.3.14", or a branch
/// ("dev-main", "1.x-dev") that has no numbers to compare. Only the numbers decide the level of a change.
/// </summary>
public sealed partial class PackageVersion : IComparable<PackageVersion>, IEquatable<PackageVersion>
{
    private PackageVersion(string text, bool branch, long[] numbers, string suffix)
    {
        Text = text;
        IsBranch = branch;
        Numbers = numbers;
        Suffix = suffix;
    }

    /// <summary>The version as it was written.</summary>
    public string Text { get; }

    /// <summary>A branch (dev-main, 1.x-dev): no semantic version.</summary>
    public bool IsBranch { get; }

    /// <summary>Four numbers (missing ones are 0).</summary>
    public IReadOnlyList<long> Numbers { get; }

    /// <summary>Stability suffix in lower case without separators ("beta1", "rc2", "p1"), empty for a stable version.</summary>
    public string Suffix { get; }

    public long Major => Numbers[0];

    public long Minor => Numbers[1];

    public long Patch => Numbers[2];

    public long Build => Numbers[3];

    public bool IsStable => !IsBranch && (Suffix.Length == 0 || StabilityRank(Suffix) > 4);

    /// <summary>"X.Y" of the version (the PHP branch, for example "8.3").</summary>
    public string Branch => Inv.F("{0}.{1}", Major, Minor);

    /// <summary>Normalized text: "1.2.3", "1.2.3.4" (only if the fourth number is not 0) and "-suffix".</summary>
    public string Normalized =>
        IsBranch ? Text
        : Inv.F("{0}.{1}.{2}", Major, Minor, Patch) + (Build != 0 ? Inv.F(".{0}", Build) : string.Empty) + (Suffix.Length > 0 ? "-" + Suffix : string.Empty);

    public static PackageVersion Parse(string text) =>
        TryParse(text, out var v) ? v : throw new FormatException(Inv.F("Not a version: \"{0}\"", text));

    public static bool TryParse(string? text, out PackageVersion version)
    {
        version = null!;
        var t = text?.Trim() ?? string.Empty;
        if (t.Length == 0)
        {
            return false;
        }
        if (t.StartsWith("dev-", StringComparison.OrdinalIgnoreCase) || t.EndsWith("-dev", StringComparison.OrdinalIgnoreCase))
        {
            version = new PackageVersion(t, true, [0, 0, 0, 0], string.Empty);
            return true;
        }
        var m = VersionPattern().Match(t);
        if (!m.Success)
        {
            return false;
        }
        var numbers = new long[4];
        for (var i = 0; i < 4; i++)
        {
            var g = m.Groups[i + 1];
            if (g.Success && !long.TryParse(g.Value, System.Globalization.NumberStyles.None, Inv.Culture, out numbers[i]))
            {
                return false;
            }
        }
        var suffix = m.Groups[5].Success ? m.Groups[5].Value.ToLowerInvariant().Replace(".", string.Empty, StringComparison.Ordinal).Replace("-", string.Empty, StringComparison.Ordinal) : string.Empty;
        version = new PackageVersion(t, false, numbers, suffix);
        return true;
    }

    [GeneratedRegex(@"^[vV]?(\d+)(?:\.(\d+))?(?:\.(\d+))?(?:\.(\d+))?(?:[-_.+]?((?:alpha|beta|rc|a|b|p|pl|patch|stable)[.-]?\d*))?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 1000)]
    private static partial Regex VersionPattern();

    /// <summary>dev &lt; alpha &lt; beta &lt; RC &lt; stable &lt; patch (pl / p).</summary>
    private static int StabilityRank(string suffix)
    {
        if (suffix.Length == 0 || suffix.StartsWith("stable", StringComparison.Ordinal))
        {
            return 5;
        }
        if (suffix.StartsWith("patch", StringComparison.Ordinal) || suffix.StartsWith("pl", StringComparison.Ordinal) || suffix.StartsWith('p'))
        {
            return 6;
        }
        if (suffix.StartsWith("rc", StringComparison.Ordinal))
        {
            return 4;
        }
        if (suffix.StartsWith("beta", StringComparison.Ordinal) || suffix.StartsWith('b'))
        {
            return 3;
        }
        if (suffix.StartsWith("alpha", StringComparison.Ordinal) || suffix.StartsWith('a'))
        {
            return 2;
        }
        return 1;
    }

    private static long SuffixNumber(string suffix)
    {
        var digits = new string([.. suffix.Where(char.IsAsciiDigit)]);
        return digits.Length == 0 ? 0 : long.Parse(digits, Inv.Culture);
    }

    public int CompareTo(PackageVersion? other)
    {
        if (other is null)
        {
            return 1;
        }
        if (IsBranch || other.IsBranch)
        {
            return IsBranch == other.IsBranch ? string.CompareOrdinal(Text, other.Text) : IsBranch ? 1 : -1;
        }
        for (var i = 0; i < 4; i++)
        {
            var c = Numbers[i].CompareTo(other.Numbers[i]);
            if (c != 0)
            {
                return c;
            }
        }
        var r = StabilityRank(Suffix).CompareTo(StabilityRank(other.Suffix));
        return r != 0 ? r : SuffixNumber(Suffix).CompareTo(SuffixNumber(other.Suffix));
    }

    public bool Equals(PackageVersion? other) => other is not null && CompareTo(other) == 0;

    public override bool Equals(object? obj) => obj is PackageVersion v && Equals(v);

    public override int GetHashCode() => IsBranch ? StringComparer.Ordinal.GetHashCode(Text) : HashCode.Combine(Major, Minor, Patch, Build, Suffix);

    public override string ToString() => Text;

    public static bool operator <(PackageVersion a, PackageVersion b) => a.CompareTo(b) < 0;

    public static bool operator >(PackageVersion a, PackageVersion b) => a.CompareTo(b) > 0;

    public static bool operator <=(PackageVersion a, PackageVersion b) => a.CompareTo(b) <= 0;

    public static bool operator >=(PackageVersion a, PackageVersion b) => a.CompareTo(b) >= 0;

    public static bool operator ==(PackageVersion? a, PackageVersion? b) => a is null ? b is null : a.Equals(b);

    public static bool operator !=(PackageVersion? a, PackageVersion? b) => !(a == b);
}
