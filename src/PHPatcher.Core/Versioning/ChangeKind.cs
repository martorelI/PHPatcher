namespace PHPatcher.Core.Versioning;

/// <summary>How a package changed between two locks (or what an available version would mean).</summary>
public enum ChangeKind
{
    None,
    Patch,
    Minor,
    Major,
    Downgrade,

    /// <summary>A branch (dev-main...) moved to another commit or changed name: there are no numbers to judge.</summary>
    Branch,
    Added,
    Removed,
}

public static class Changes
{
    /// <summary>Classifies a change by the first number that differs. Null means "not there".</summary>
    public static ChangeKind Classify(PackageVersion? from, PackageVersion? to, string? fromReference = null, string? toReference = null)
    {
        if (from is null && to is null)
        {
            return ChangeKind.None;
        }
        if (from is null)
        {
            return ChangeKind.Added;
        }
        if (to is null)
        {
            return ChangeKind.Removed;
        }
        if (from.IsBranch || to.IsBranch)
        {
            var same = string.Equals(from.Text, to.Text, StringComparison.Ordinal) && string.Equals(fromReference ?? string.Empty, toReference ?? string.Empty, StringComparison.Ordinal);
            return same ? ChangeKind.None : ChangeKind.Branch;
        }
        var c = to.CompareTo(from);
        if (c == 0)
        {
            return ChangeKind.None;
        }
        if (c < 0)
        {
            return ChangeKind.Downgrade;
        }
        return to.Major != from.Major ? ChangeKind.Major : to.Minor != from.Minor ? ChangeKind.Minor : ChangeKind.Patch;
    }

    /// <summary>The smallest level that allows a change of this kind (None when the change needs no level).</summary>
    public static UpdateLevel RequiredLevel(ChangeKind kind) => kind switch
    {
        ChangeKind.None => UpdateLevel.None,
        ChangeKind.Patch or ChangeKind.Added or ChangeKind.Removed => UpdateLevel.Patch,
        ChangeKind.Minor => UpdateLevel.Minor,
        _ => UpdateLevel.Major,
    };

    /// <summary>English code of the kind (records and logs; translated when shown).</summary>
    public static string Code(this ChangeKind kind) => kind switch
    {
        ChangeKind.None => "unchanged",
        ChangeKind.Patch => "patch",
        ChangeKind.Minor => "minor",
        ChangeKind.Major => "MAJOR",
        ChangeKind.Downgrade => "DOWNGRADE",
        ChangeKind.Branch => "branch",
        ChangeKind.Added => "added",
        ChangeKind.Removed => "removed",
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };
}
