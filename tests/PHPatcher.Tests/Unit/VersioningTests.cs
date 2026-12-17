using PHPatcher.Core.Versioning;

namespace PHPatcher.Tests.Unit;

public class VersioningTests
{
    private static PackageVersion V(string s) => PackageVersion.Parse(s);

    [Theory]
    [InlineData("1.2.3", 1, 2, 3, "1.2.3")]
    [InlineData("v2.0.1", 2, 0, 1, "2.0.1")]
    [InlineData("3", 3, 0, 0, "3.0.0")]
    [InlineData("1.2", 1, 2, 0, "1.2.0")]
    [InlineData("1.2.3.0", 1, 2, 3, "1.2.3")]
    [InlineData("1.2.3.4", 1, 2, 3, "1.2.3.4")]
    [InlineData("2.0.0-RC1", 2, 0, 0, "2.0.0-rc1")]
    [InlineData("1.0.0-beta.2", 1, 0, 0, "1.0.0-beta2")]
    public void Parses_numeric_versions(string text, long major, long minor, long patch, string normalized)
    {
        var v = V(text);
        Assert.False(v.IsBranch);
        Assert.Equal((major, minor, patch), (v.Major, v.Minor, v.Patch));
        Assert.Equal(normalized, v.Normalized);
    }

    [Theory]
    [InlineData("dev-main")]
    [InlineData("dev-feature/x")]
    [InlineData("2.x-dev")]
    public void Branches_are_recognized(string text)
    {
        Assert.True(V(text).IsBranch);
        Assert.Null(Ranges.For(UpdateLevel.Patch, V(text)));
    }

    [Theory]
    [InlineData("")]
    [InlineData("latest")]
    [InlineData("1.2.x")]
    [InlineData("^1.2")]
    public void Rejects_what_is_not_a_version(string text) => Assert.False(PackageVersion.TryParse(text, out _));

    [Theory]
    [InlineData("1.0.0-alpha1", "1.0.0-beta1")]
    [InlineData("1.0.0-beta1", "1.0.0-RC1")]
    [InlineData("1.0.0-RC1", "1.0.0")]
    [InlineData("1.0.0", "1.0.0-p1")]
    [InlineData("1.9.9", "1.10.0")]
    [InlineData("1.2.3", "1.2.3.1")]
    public void Orders_by_numbers_then_stability(string lower, string higher)
    {
        Assert.True(V(lower) < V(higher));
        Assert.True(V(higher) > V(lower));
    }

    [Fact]
    public void Equal_versions_with_different_text_are_equal()
    {
        Assert.Equal(V("v1.2.0"), V("1.2"));
        Assert.Equal(V("v1.2.0").GetHashCode(), V("1.2").GetHashCode());
        Assert.Equal("1.2", V("1.2.9").Branch);
    }

    [Theory]
    [InlineData("1.2.3", "1.2.4", ChangeKind.Patch)]
    [InlineData("1.2.3", "1.3.0", ChangeKind.Minor)]
    [InlineData("1.2.3", "2.0.0", ChangeKind.Major)]
    [InlineData("0.3.0", "0.4.0", ChangeKind.Minor)]
    [InlineData("0.3.0", "1.0.0", ChangeKind.Major)]
    [InlineData("1.2.3", "1.2.2", ChangeKind.Downgrade)]
    [InlineData("1.2.3", "v1.2.3", ChangeKind.None)]
    [InlineData("1.2.3", "1.2.3.1", ChangeKind.Patch)]
    [InlineData("dev-main", "1.0.0", ChangeKind.Branch)]
    public void Classifies_by_the_first_number_that_changes(string from, string to, ChangeKind expected) =>
        Assert.Equal(expected, Changes.Classify(V(from), V(to)));

    [Fact]
    public void Branch_changes_by_reference()
    {
        Assert.Equal(ChangeKind.None, Changes.Classify(V("dev-main"), V("dev-main"), "abc", "abc"));
        Assert.Equal(ChangeKind.Branch, Changes.Classify(V("dev-main"), V("dev-main"), "abc", "def"));
        Assert.Equal(ChangeKind.Added, Changes.Classify(null, V("1.0.0")));
        Assert.Equal(ChangeKind.Removed, Changes.Classify(V("1.0.0"), null));
    }

    [Theory]
    [InlineData(ChangeKind.None, UpdateLevel.None)]
    [InlineData(ChangeKind.Patch, UpdateLevel.Patch)]
    [InlineData(ChangeKind.Added, UpdateLevel.Patch)]
    [InlineData(ChangeKind.Minor, UpdateLevel.Minor)]
    [InlineData(ChangeKind.Major, UpdateLevel.Major)]
    [InlineData(ChangeKind.Downgrade, UpdateLevel.Major)]
    [InlineData(ChangeKind.Branch, UpdateLevel.Major)]
    public void Each_change_needs_a_level(ChangeKind kind, UpdateLevel level) => Assert.Equal(level, Changes.RequiredLevel(kind));

    [Theory]
    [InlineData(UpdateLevel.Patch, "1.2.3", ">=1.2.3,<1.3.0")]
    [InlineData(UpdateLevel.Patch, "0.3.0", ">=0.3.0,<0.4.0")]
    [InlineData(UpdateLevel.Minor, "1.2.3", ">=1.2.3,<2.0.0")]
    [InlineData(UpdateLevel.Minor, "0.3.1", ">=0.3.1,<1.0.0")]
    [InlineData(UpdateLevel.Patch, "v2.4.0.1", ">=2.4.0.1,<2.5.0")]
    [InlineData(UpdateLevel.Patch, "1.0.0-RC2", ">=1.0.0-rc2,<1.1.0")]
    public void Ranges_keep_the_package_inside_the_level(UpdateLevel level, string current, string expected) =>
        Assert.Equal(expected, Ranges.For(level, V(current)));

    [Fact]
    public void None_and_Major_have_no_range()
    {
        Assert.Null(Ranges.For(UpdateLevel.None, V("1.0.0")));
        Assert.Null(Ranges.For(UpdateLevel.Major, V("1.0.0")));
    }

    // DoD: Patch never changes the minor or the major; Minor never changes the major.
    [Theory]
    [InlineData(UpdateLevel.None, ChangeKind.Patch, false)]
    [InlineData(UpdateLevel.None, ChangeKind.None, true)]
    [InlineData(UpdateLevel.Patch, ChangeKind.Patch, true)]
    [InlineData(UpdateLevel.Patch, ChangeKind.Added, true)]
    [InlineData(UpdateLevel.Patch, ChangeKind.Removed, true)]
    [InlineData(UpdateLevel.Patch, ChangeKind.Minor, false)]
    [InlineData(UpdateLevel.Patch, ChangeKind.Major, false)]
    [InlineData(UpdateLevel.Patch, ChangeKind.Downgrade, false)]
    [InlineData(UpdateLevel.Patch, ChangeKind.Branch, false)]
    [InlineData(UpdateLevel.Minor, ChangeKind.Minor, true)]
    [InlineData(UpdateLevel.Minor, ChangeKind.Patch, true)]
    [InlineData(UpdateLevel.Minor, ChangeKind.Major, false)]
    [InlineData(UpdateLevel.Minor, ChangeKind.Downgrade, false)]
    [InlineData(UpdateLevel.Major, ChangeKind.Major, true)]
    [InlineData(UpdateLevel.Major, ChangeKind.Branch, true)]
    public void Level_policy(UpdateLevel level, ChangeKind kind, bool allowed) =>
        Assert.Equal(allowed, LevelPolicy.Violation(level, kind) is null);

    [Fact]
    public void Every_level_and_kind_has_a_decision()
    {
        foreach (var level in UpdateLevels.All)
        {
            foreach (var kind in Enum.GetValues<ChangeKind>())
            {
                var reason = LevelPolicy.Violation(level, kind);
                var expected = kind == ChangeKind.None || Changes.RequiredLevel(kind) <= level;
                Assert.True(expected == (reason is null), $"{level} / {kind}");
            }
        }
    }

    [Theory]
    [InlineData("patch", UpdateLevel.Patch)]
    [InlineData("PATCH", UpdateLevel.Patch)]
    [InlineData(" minor ", UpdateLevel.Minor)]
    [InlineData("Major", UpdateLevel.Major)]
    [InlineData("none", UpdateLevel.None)]
    [InlineData("parche", UpdateLevel.Patch)]
    [InlineData("menor", UpdateLevel.Minor)]
    [InlineData("mayor", UpdateLevel.Major)]
    [InlineData("ninguno", UpdateLevel.None)]
    public void Levels_parse(string text, UpdateLevel level)
    {
        Assert.True(UpdateLevels.TryParse(text, out var parsed));
        Assert.Equal(level, parsed);
    }

    [Fact]
    public void Unknown_level_falls_back_to_the_safe_default()
    {
        Assert.False(UpdateLevels.TryParse("everything", out var parsed));
        Assert.Equal(UpdateLevel.Patch, parsed);
        Assert.Equal(UpdateLevel.Patch, UpdateLevels.SafeDefault);
    }

    // RNF-01: unattended runs never go above Patch.
    [Theory]
    [InlineData(UpdateLevel.None, true, true)]
    [InlineData(UpdateLevel.Patch, true, true)]
    [InlineData(UpdateLevel.Minor, true, false)]
    [InlineData(UpdateLevel.Major, true, false)]
    [InlineData(UpdateLevel.Major, false, true)]
    public void Scheduled_runs_are_limited_to_patch(UpdateLevel level, bool scheduled, bool allowed) =>
        Assert.Equal(allowed, UpdateLevels.RefuseForScheduled(level, scheduled) is null);

    [Fact]
    public void Level_texts()
    {
        Assert.Equal(["none", "patch", "minor", "major"], UpdateLevels.All.Select(l => l.Code()));
        Assert.Equal("0.0.X", UpdateLevel.Patch.Pattern());
        Assert.Equal("0.X.0", UpdateLevel.Minor.Pattern());
        Assert.Equal("X.0.0", UpdateLevel.Major.Pattern());
    }
}
