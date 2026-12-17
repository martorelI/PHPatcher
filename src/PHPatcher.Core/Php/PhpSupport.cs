namespace PHPatcher.Core.Php;

public enum SupportStatus
{
    Active,
    SecurityOnly,
    EndOfLife,
    Unknown,
}

/// <summary>
/// Support of each PHP branch (php.net/supported-versions). From 8.1 on, every branch gets two years of active
/// support and two of security fixes, ending on December 31. Branches newer than the table count as active.
/// </summary>
public static class PhpSupport
{
    private static readonly Dictionary<string, (DateOnly ActiveUntil, DateOnly SecurityUntil)> Table = new(StringComparer.Ordinal)
    {
        ["7.4"] = (new(2021, 11, 28), new(2022, 11, 28)),
        ["8.0"] = (new(2022, 11, 26), new(2023, 11, 26)),
        ["8.1"] = (new(2023, 11, 25), new(2025, 12, 31)),
        ["8.2"] = (new(2024, 12, 31), new(2026, 12, 31)),
        ["8.3"] = (new(2025, 12, 31), new(2027, 12, 31)),
        ["8.4"] = (new(2026, 12, 31), new(2028, 12, 31)),
        ["8.5"] = (new(2027, 12, 31), new(2029, 12, 31)),
        ["8.6"] = (new(2028, 12, 31), new(2030, 12, 31)),
    };

    public static (SupportStatus Status, DateOnly? Until) For(string branch, DateOnly today)
    {
        if (Table.TryGetValue(branch, out var d))
        {
            return today <= d.ActiveUntil ? (SupportStatus.Active, d.SecurityUntil)
                : today <= d.SecurityUntil ? (SupportStatus.SecurityOnly, d.SecurityUntil)
                : (SupportStatus.EndOfLife, d.SecurityUntil);
        }
        var parts = branch.Split('.');
        if (parts.Length == 2 && int.TryParse(parts[0], System.Globalization.NumberStyles.None, Inv.Culture, out var major) && int.TryParse(parts[1], System.Globalization.NumberStyles.None, Inv.Culture, out var minor))
        {
            return major < 7 || (major == 7 && minor < 4) ? (SupportStatus.EndOfLife, null) : (SupportStatus.Active, null);
        }
        return (SupportStatus.Unknown, null);
    }

    public static string Code(SupportStatus s) => s switch
    {
        SupportStatus.Active => "supported",
        SupportStatus.SecurityOnly => "security fixes only",
        SupportStatus.EndOfLife => "END OF LIFE",
        _ => "unknown",
    };
}
