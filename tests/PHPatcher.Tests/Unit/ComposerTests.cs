using PHPatcher.Core.Composer;
using PHPatcher.Core.Versioning;

namespace PHPatcher.Tests.Unit;

public class ComposerTests
{
    private const string Json = """
        {
          "name": "acme/app",
          "require": { "php": ">=8.1", "ext-json": "*", "acme/alpha": "^1.0", "acme/beta": "~0.3.0", "acme/branchy": "dev-main" },
          "require-dev": { "phpunit/phpunit": "^10.5" },
          "scripts": { "test": "phpunit" },
          "repositories": [ { "type": "path", "url": "../packages/*" }, { "type": "composer", "url": "https://repo.example" } ]
        }
        """;

    private static string Lock(params (string Name, string Version, bool Dev)[] packages) =>
        "{\"content-hash\":\"abc\",\"packages\":[" + string.Join(",", packages.Where(p => !p.Dev).Select(P)) + "],\"packages-dev\":[" + string.Join(",", packages.Where(p => p.Dev).Select(P)) + "]}";

    private static string P((string Name, string Version, bool Dev) p) =>
        "{\"name\":\"" + p.Name + "\",\"version\":\"" + p.Version + "\",\"source\":{\"reference\":\"ref-" + p.Version + "\"}}";

    [Fact]
    public void Reads_composer_json()
    {
        var j = ComposerJson.Parse(Json);
        Assert.Equal("acme/app", j.Name);
        Assert.True(j.IsDirect("acme/alpha"));
        Assert.True(j.IsDirect("phpunit/phpunit"));
        Assert.False(j.IsDirect("acme/gamma"));
        Assert.Equal(("^10.5", true), j.Declared("phpunit/phpunit"));
        Assert.Contains("test", j.Scripts);
        Assert.True(j.HasRepositoryAboveProject);
        Assert.True(ComposerJson.IsPlatform("php"));
        Assert.True(ComposerJson.IsPlatform("ext-json"));
        Assert.False(ComposerJson.IsPlatform("acme/alpha"));
    }

    [Fact]
    public void Reads_the_lock_and_compares_two_locks()
    {
        var json = ComposerJson.Parse(Json);
        var before = LockFile.Parse(Lock(("acme/alpha", "1.0.0", false), ("acme/beta", "0.3.0", false), ("acme/gone", "1.0.0", false), ("acme/branchy", "dev-main", false), ("phpunit/phpunit", "10.5.0", true)));
        var after = LockFile.Parse(Lock(("acme/alpha", "1.1.0", false), ("acme/beta", "0.3.1", false), ("acme/new", "2.0.0", false), ("acme/branchy", "dev-main", false), ("phpunit/phpunit", "11.0.0", true)));
        Assert.Equal(5, before.Packages.Count);
        Assert.True(before.Packages["phpunit/phpunit"].IsDev);
        Assert.Equal("ref-1.0.0", before.Packages["acme/alpha"].Reference);
        var changes = LockDiff.Compare(before, after, json);
        Assert.Equal(
            ["acme/alpha minor direct", "acme/beta patch direct", "acme/gone removed", "acme/new added", "phpunit/phpunit MAJOR direct dev"],
            changes.Select(c => c.Name + " " + c.Kind.Code() + (c.IsDirect ? " direct" : string.Empty) + (c.IsDev ? " dev" : string.Empty)));
    }

    [Fact]
    public void Unreadable_versions_compare_by_text_and_reference()
    {
        var a = LockFile.Parse("{\"packages\":[{\"name\":\"x/y\",\"version\":\"weird\",\"source\":{\"reference\":\"1\"}}]}");
        var b = LockFile.Parse("{\"packages\":[{\"name\":\"x/y\",\"version\":\"weird\",\"source\":{\"reference\":\"2\"}}]}");
        Assert.Empty(LockDiff.Compare(a, a));
        Assert.Equal(ChangeKind.Branch, Assert.Single(LockDiff.Compare(a, b)).Kind);
    }

    // RF-02: what can be updated, current -> newest, and the level it needs.
    [Fact]
    public void Reads_composer_outdated()
    {
        const string output = """
            Some warning before the JSON
            {"locked":[
              {"name":"acme/alpha","direct-dependency":true,"version":"1.0.0","latest":"2.0.0","latest-status":"update-possible"},
              {"name":"acme/beta","direct-dependency":true,"version":"0.3.0","latest":"0.3.1","latest-status":"semver-safe-update"},
              {"name":"acme/old","direct-dependency":false,"version":"1.0.0","latest":"1.0.0","latest-status":"up-to-date","abandoned":"acme/new"}
            ]}
            """;
        var list = OutdatedReport.Parse(output);
        Assert.Equal(3, list.Count);
        Assert.Equal(ChangeKind.Major, list[0].Kind);
        Assert.True(list[0].NeedsConstraintChange);
        Assert.Equal(ChangeKind.Patch, list[1].Kind);
        Assert.False(list[1].NeedsConstraintChange);
        Assert.Equal("acme/new", list[2].Abandoned);
        Assert.False(list[2].Direct);
        Assert.Empty(OutdatedReport.Parse("no json at all"));
        Assert.Single(OutdatedReport.Parse("{\"installed\":[{\"name\":\"a/b\",\"version\":\"1.0.0\",\"latest\":\"1.0.1\"}]}"));
    }

    [Fact]
    public void Reads_composer_audit_with_and_without_advisories()
    {
        var clean = AuditReport.Parse("{\"advisories\":[],\"abandoned\":[]}");
        Assert.Empty(clean.Advisories);
        Assert.Equal("0", clean.Summary());

        const string found = """
            {"advisories":{
              "acme/alpha":[
                {"advisoryId":"PKSA-1","packageName":"acme/alpha","title":"RCE","cve":"CVE-2026-0001","link":"https://example/1","severity":"critical","affectedVersions":"<1.0.1"},
                {"advisoryId":"PKSA-2","packageName":"acme/alpha","title":"XSS","severity":"moderate","affectedVersions":"<1.0.2"}
              ],
              "acme/beta":{"0":{"advisoryId":"PKSA-3","packageName":"acme/beta","title":"Unrated","affectedVersions":"*"}}
            },"abandoned":{"acme/old":"acme/new","acme/dead":null}}
            """;
        var r = AuditReport.Parse(found);
        Assert.Equal(3, r.Advisories.Count);
        Assert.Equal(Severity.Critical, r.Advisories[0].Severity);
        Assert.Equal(Severity.Medium, r.Advisories[1].Severity);
        Assert.Equal(Severity.Unknown, r.Advisories[2].Severity);
        Assert.Equal(Severity.High, r.Advisories[2].Effective);
        Assert.Equal("acme/new", r.Abandoned["acme/old"]);
        Assert.Equal(string.Empty, r.Abandoned["acme/dead"]);
        Assert.Single(r.Failing(AuditFailOn.Critical));
        Assert.Equal(2, r.Failing(AuditFailOn.High).Count);
        Assert.Equal(3, r.Failing(AuditFailOn.Low).Count);
        Assert.Empty(r.Failing(AuditFailOn.Never));
        Assert.Equal("critical 1, medium 1, unknown 1", r.Summary());
        Assert.Throws<FormatException>(() => AuditReport.Parse("Composer could not run"));
    }

    [Theory]
    [InlineData("critical", AuditFailOn.Critical)]
    [InlineData("HIGH", AuditFailOn.High)]
    [InlineData("medium", AuditFailOn.Medium)]
    [InlineData("low", AuditFailOn.Low)]
    [InlineData("none", AuditFailOn.Never)]
    public void Audit_thresholds_parse(string text, AuditFailOn expected)
    {
        Assert.True(AuditThresholds.TryParse(text, out var value));
        Assert.Equal(expected, value);
        Assert.False(AuditThresholds.TryParse("sometimes", out _));
    }

    // RF-03: Patch and Minor pass every locked package with its range, never an empty list.
    [Fact]
    public void Restricted_packages_for_patch_and_minor()
    {
        var l = LockFile.Parse(Lock(("acme/beta", "0.3.0", false), ("Acme/Alpha", "1.2.3", false), ("acme/branchy", "dev-main", false), ("phpunit/phpunit", "10.5.0", true)));
        var patch = UpdatePlanner.RestrictedPackages(UpdateLevel.Patch, l, out var frozen);
        Assert.Equal(["acme/alpha:>=1.2.3,<1.3.0", "acme/beta:>=0.3.0,<0.4.0", "phpunit/phpunit:>=10.5.0,<10.6.0"], patch);
        Assert.Equal(["acme/branchy dev-main"], frozen);
        var minor = UpdatePlanner.RestrictedPackages(UpdateLevel.Minor, l, out _);
        Assert.Equal(["acme/alpha:>=1.2.3,<2.0.0", "acme/beta:>=0.3.0,<1.0.0", "phpunit/phpunit:>=10.5.0,<11.0.0"], minor);
        Assert.Throws<ArgumentOutOfRangeException>(() => UpdatePlanner.RestrictedPackages(UpdateLevel.Major, l, out _));
        Assert.Empty(UpdatePlanner.RestrictedPackages(UpdateLevel.Patch, LockFile.Parse(Lock(("acme/branchy", "dev-main", false))), out _));
    }

    // RF-03: Major raises the declared constraints before resolving.
    [Fact]
    public void Major_rewrites_only_direct_packages_that_need_it()
    {
        var json = ComposerJson.Parse(Json);
        var outdated = new[]
        {
            new OutdatedPackage("acme/alpha", "1.0.0", "2.3.1", "update-possible", true, null),
            new OutdatedPackage("acme/beta", "0.3.0", "0.3.1", "semver-safe-update", true, null),
            new OutdatedPackage("phpunit/phpunit", "10.5.0", "11.2.0", "update-possible", true, null),
            new OutdatedPackage("acme/transitive", "1.0.0", "2.0.0", "update-possible", false, null),
            new OutdatedPackage("acme/branchy", "dev-main", "dev-main", "update-possible", true, null),
        };
        var rewrites = UpdatePlanner.MajorRewrites(json, outdated);
        Assert.Equal(
            [new ConstraintRewrite("acme/alpha", "^1.0", "^2.3", false), new ConstraintRewrite("phpunit/phpunit", "^10.5", "^11.2", true)],
            rewrites);
    }

    [Fact]
    public void Violations_list_changes_outside_the_level()
    {
        PackageChange C(string name, ChangeKind kind) => new(name, "1.0.0", "x", kind, false, true);
        var v = UpdatePlanner.Violations(UpdateLevel.Patch, [C("a/patch", ChangeKind.Patch), C("a/minor", ChangeKind.Minor), C("a/major", ChangeKind.Major)]);
        Assert.Equal(["a/minor", "a/major"], v.Select(x => x.Change.Name));
        Assert.Empty(UpdatePlanner.Violations(UpdateLevel.Major, [C("a/major", ChangeKind.Major)]));
    }

    [Theory]
    [InlineData("acme/alpha", true)]
    [InlineData("my-vendor/my_package.name", true)]
    [InlineData("Acme/Alpha", false)]
    [InlineData("acme/alpha --dev", false)]
    [InlineData("acme", false)]
    [InlineData("../acme/alpha", false)]
    public void Package_names(string name, bool valid) => Assert.Equal(valid, UpdatePlanner.IsValidPackageName(name));

    // RF-04: the test suite is found in the usual places, in a fixed order.
    [Fact]
    public void Test_command_detection()
    {
        var withScript = ComposerJson.Parse("{\"scripts\":{\"test\":\"pest\"}}");
        var plain = ComposerJson.Parse("{}");
        Assert.Equal("composer test", TestCommand.Detect(withScript, _ => true)!.Display);
        Assert.Equal("php vendor/bin/pest", TestCommand.Detect(plain, f => f is "vendor/bin/pest" or "vendor/bin/phpunit")!.Display);
        Assert.Equal("php vendor/bin/phpunit", TestCommand.Detect(plain, f => f == "vendor/bin/phpunit")!.Display);
        Assert.Equal(["vendor/bin/codecept", "run"], TestCommand.Detect(plain, f => f == "vendor/bin/codecept")!.Args);
        Assert.Null(TestCommand.Detect(plain, _ => false));
        Assert.Equal("make test", TestCommand.Custom("  make test ").Display);
    }
}
