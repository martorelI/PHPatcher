namespace PHPatcher.Core.Versioning;

/// <summary>
/// RF-03: what each level allows. The resolution is already restricted with temporary constraints
/// (<see cref="Ranges"/>); this check runs afterwards on the resulting lock as a second, independent barrier.
/// </summary>
public static class LevelPolicy
{
    /// <summary>
    /// Null if the level allows the change; otherwise the reason (English template, {0} = level). Additions and
    /// removals (a dependency that starts or stops requiring another package) do not change any number, so they
    /// are allowed from Patch and reported.
    /// </summary>
    public static string? Violation(UpdateLevel level, ChangeKind kind) => (level, kind) switch
    {
        (_, ChangeKind.None) => null,
        (UpdateLevel.None, _) => "The level {0} does not allow any change.",
        (UpdateLevel.Patch, ChangeKind.Patch or ChangeKind.Added or ChangeKind.Removed) => null,
        (UpdateLevel.Patch, ChangeKind.Minor) => "The level {0} forbids changing the second number.",
        (UpdateLevel.Minor, ChangeKind.Patch or ChangeKind.Minor or ChangeKind.Added or ChangeKind.Removed) => null,
        (UpdateLevel.Patch or UpdateLevel.Minor, ChangeKind.Major) => "The level {0} forbids changing the first number.",
        (UpdateLevel.Patch or UpdateLevel.Minor, ChangeKind.Downgrade) => "The level {0} does not allow downgrades.",
        (UpdateLevel.Patch or UpdateLevel.Minor, ChangeKind.Branch) => "The level {0} keeps branch versions (dev-*) frozen.",
        (UpdateLevel.Major, _) => null,
        _ => "The level {0} does not allow this change.",
    };
}

/// <summary>The temporary constraint that keeps a package inside a level during the resolution.</summary>
public static class Ranges
{
    /// <summary>
    /// Patch: "&gt;=X.Y.Z,&lt;X.(Y+1).0"; Minor: "&gt;=X.Y.Z,&lt;(X+1).0.0". The lower bound is the current version
    /// (no downgrades). Composer reads "&lt;A.B.C" as "&lt;A.B.C-dev", so the pre-releases of the next step are
    /// excluded too. Null for None, Major and branches (no numeric range).
    /// </summary>
    public static string? For(UpdateLevel level, PackageVersion current)
    {
        ArgumentNullException.ThrowIfNull(current);
        if (current.IsBranch)
        {
            return null;
        }
        return level switch
        {
            UpdateLevel.Patch => Inv.F(">={0},<{1}.{2}.0", current.Normalized, current.Major, current.Minor + 1),
            UpdateLevel.Minor => Inv.F(">={0},<{1}.0.0", current.Normalized, current.Major + 1),
            _ => null,
        };
    }
}
