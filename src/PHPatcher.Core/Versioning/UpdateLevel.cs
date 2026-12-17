namespace PHPatcher.Core.Versioning;

/// <summary>
/// Scope of an update (RF-01). The same scale applies to Composer dependencies and to the PHP runtime:
/// <list type="bullet">
/// <item>None: keeps the frozen versions (composer install from the lock; PHP untouched).</item>
/// <item>Patch (0.0.X): never changes the first or the second number.</item>
/// <item>Minor (0.X.0): never changes the first number.</item>
/// <item>Major (X.0.0): may cross major versions (breaking changes); the declared constraints are raised first.</item>
/// </list>
/// </summary>
public enum UpdateLevel
{
    None = 0,
    Patch = 1,
    Minor = 2,
    Major = 3,
}

public static class UpdateLevels
{
    /// <summary>The safe default (RNF-01): what an unattended run uses when no level is given.</summary>
    public const UpdateLevel SafeDefault = UpdateLevel.Patch;

    public static IReadOnlyList<UpdateLevel> All { get; } = [UpdateLevel.None, UpdateLevel.Patch, UpdateLevel.Minor, UpdateLevel.Major];

    /// <summary>"none", "patch", "minor" or "major" (the code used in arguments, settings and records).</summary>
    public static string Code(this UpdateLevel level) => level switch
    {
        UpdateLevel.None => "none",
        UpdateLevel.Patch => "patch",
        UpdateLevel.Minor => "minor",
        UpdateLevel.Major => "major",
        _ => throw new ArgumentOutOfRangeException(nameof(level)),
    };

    /// <summary>"None", "Patch", "Minor" or "Major" (display name; the same in both languages).</summary>
    public static string Title(this UpdateLevel level) => level switch
    {
        UpdateLevel.None => "None",
        UpdateLevel.Patch => "Patch",
        UpdateLevel.Minor => "Minor",
        UpdateLevel.Major => "Major",
        _ => throw new ArgumentOutOfRangeException(nameof(level)),
    };

    /// <summary>The digit the level may change: "=", "0.0.X", "0.X.0", "X.0.0".</summary>
    public static string Pattern(this UpdateLevel level) => level switch
    {
        UpdateLevel.None => "=",
        UpdateLevel.Patch => "0.0.X",
        UpdateLevel.Minor => "0.X.0",
        UpdateLevel.Major => "X.0.0",
        _ => throw new ArgumentOutOfRangeException(nameof(level)),
    };

    /// <summary>Accepts the code or the title in any case; also the Spanish words (ninguno, parche, menor, mayor).</summary>
    public static bool TryParse(string? text, out UpdateLevel level)
    {
        level = SafeDefault;
        switch (text?.Trim().ToLowerInvariant())
        {
            case "none" or "ninguno" or "ninguna":
                level = UpdateLevel.None;
                return true;
            case "patch" or "parche":
                level = UpdateLevel.Patch;
                return true;
            case "minor" or "menor":
                level = UpdateLevel.Minor;
                return true;
            case "major" or "mayor":
                level = UpdateLevel.Major;
                return true;
            default:
                return false;
        }
    }

    /// <summary>
    /// RNF-01: an unattended scheduled run never goes above Patch. Returns null when the level is allowed, or the
    /// reason (English template) when it is refused.
    /// </summary>
    public static string? RefuseForScheduled(UpdateLevel requested, bool scheduled) =>
        scheduled && requested > UpdateLevel.Patch
            ? "Scheduled (unattended) runs are limited to the Patch level: {0} requires someone to start it on purpose."
            : null;
}
