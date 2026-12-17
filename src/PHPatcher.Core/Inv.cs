using System.Globalization;

namespace PHPatcher.Core;

/// <summary>Invariant formatting and ordinal comparisons (versions, package names, paths and commands).</summary>
public static class Inv
{
    public static readonly CultureInfo Culture = CultureInfo.InvariantCulture;

    public static string F(string format, params object?[] args) => string.Format(Culture, format, args);

    public static string S(long n) => n.ToString(Culture);

    public static bool Eq(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    public static string Stamp(DateTimeOffset t) => t.ToString("yyyyMMdd_HHmmss", Culture);

    public static string When(DateTimeOffset t) => t.ToString("yyyy-MM-dd HH:mm:ss", Culture);

    public static string Duration(TimeSpan d) =>
        d.TotalHours >= 1 ? d.ToString(@"h\:mm\:ss", Culture)
        : d.TotalMinutes >= 1 ? d.ToString(@"m\:ss", Culture) + " min"
        : (Math.Round(d.TotalSeconds, 1)).ToString("0.0", Culture) + " s";

    /// <summary>A name safe for a folder (project or PHP folder in an evidence folder name).</summary>
    public static string SafeName(string text, int max = 40)
    {
        var chars = text.Select(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' ? c : '_').ToArray();
        var s = new string(chars).Trim('_', '.');
        if (s.Length == 0)
        {
            s = "project";
        }
        return s.Length > max ? s[..max] : s;
    }
}
