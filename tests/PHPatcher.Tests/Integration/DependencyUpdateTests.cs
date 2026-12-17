using PHPatcher.Core.Composer;
using PHPatcher.Core.Runs;
using PHPatcher.Core.Versioning;
using PHPatcher.Operations.Composer;
using PHPatcher.Operations.Processes;

namespace PHPatcher.Tests.Integration;

/// <summary>The acceptance criteria (Definition of Done) against real Composer, offline.</summary>
public sealed class DependencyUpdateTests
{
    private static string Dump((DependencyRun Run, List<string> Log) x) => string.Join('\n', x.Log) + "\nERROR: " + x.Run.Error;

    [SkippableFact]
    public void Patch_changes_only_the_third_number_and_applies_it()
    {
        Skip.IfNot(ComposerFixture.Available, "php and composer are needed");
        var f = ComposerFixture.Create("patch");
        var x = f.Run(f.Options(UpdateLevel.Patch));
        Assert.True(x.Run.Status == RunStatus.Succeeded, Dump(x));
        var locked = f.Locked();
        Assert.Equal("1.0.2", locked["acme/alpha"]);
        Assert.Equal("0.3.1", locked["acme/beta"]);
        Assert.Equal("1.0.1", locked["acme/gamma"]);
        Assert.All(x.Run.Changes, c => Assert.Equal(ChangeKind.Patch, c.Kind));
        Assert.True(x.Run.Applied);
        Assert.True(File.Exists(Path.Combine(f.Project, "vendor", "autoload.php")), "installed in the project");
        Assert.True(File.Exists(Path.Combine(x.Run.EvidenceFolder, "report.html")));
        Assert.True(File.Exists(Path.Combine(x.Run.EvidenceFolder, "summary.json")));
        Assert.True(File.Exists(Path.Combine(x.Run.EvidenceFolder, "before", "composer.lock")));
        Assert.False(Directory.Exists(Path.Combine(f.Paths.Workspaces, x.Run.Id)), "workspace deleted");
        Assert.Contains(x.Log, l => l.Contains("acme/alpha", StringComparison.Ordinal) && l.Contains("1.0.0", StringComparison.Ordinal) && l.Contains("1.0.2", StringComparison.Ordinal));
    }

    [SkippableFact]
    public void Minor_never_changes_the_first_number_even_below_1_0()
    {
        Skip.IfNot(ComposerFixture.Available, "php and composer are needed");
        var f = ComposerFixture.Create("minor");
        var x = f.Run(f.Options(UpdateLevel.Minor));
        Assert.True(x.Run.Status == RunStatus.Succeeded, Dump(x));
        var locked = f.Locked();
        Assert.Equal("1.2.0", locked["acme/alpha"]);
        Assert.Equal("0.4.0", locked["acme/beta"]);
        Assert.Equal("1.1.0", locked["acme/gamma"]);
        Assert.DoesNotContain(x.Run.Changes, c => c.Kind == ChangeKind.Major);
    }

    [SkippableFact]
    public void Major_that_breaks_a_test_is_discarded_and_the_project_is_untouched()
    {
        Skip.IfNot(ComposerFixture.Available, "php and composer are needed");
        var f = ComposerFixture.Create("major-broken");
        var json = f.Bytes("composer.json");
        var lockBytes = f.Bytes("composer.lock");
        var x = f.Run(f.Options(UpdateLevel.Major));
        Assert.True(x.Run.Status == RunStatus.Failed, Dump(x));
        Assert.Equal("Tests", x.Run.FailedStep);
        Assert.Contains(x.Run.Rewrites, w => w.Name == "acme/alpha" && w.To == "^2.0");
        Assert.Equal(json, f.Bytes("composer.json"));
        Assert.Equal(lockBytes, f.Bytes("composer.lock"));
        Assert.False(Directory.Exists(Path.Combine(f.Project, "vendor")), "nothing installed in the project");
        Assert.True(x.Run.ProjectUntouched);
        Assert.False(x.Run.Applied);
    }

    [SkippableFact]
    public void Major_raises_the_declared_constraints_and_applies_when_the_tests_pass()
    {
        Skip.IfNot(ComposerFixture.Available, "php and composer are needed");
        var f = ComposerFixture.Create("major-ok", usesHello: false);
        var x = f.Run(f.Options(UpdateLevel.Major) with { InstallInProject = false });
        Assert.True(x.Run.Status == RunStatus.Succeeded, Dump(x));
        Assert.Equal("2.0.0", f.Locked()["acme/alpha"]);
        Assert.Equal("1.0.0", f.Locked()["acme/beta"]);
        Assert.Contains("\"acme/alpha\": \"^2.0\"", File.ReadAllText(Path.Combine(f.Project, "composer.json")), StringComparison.Ordinal);
        Assert.Contains(x.Run.Changes, c => c.Name == "acme/alpha" && c.Kind == ChangeKind.Major);
    }

    [SkippableFact]
    public void None_keeps_the_frozen_versions_and_still_validates()
    {
        Skip.IfNot(ComposerFixture.Available, "php and composer are needed");
        var f = ComposerFixture.Create("none");
        var lockBytes = f.Bytes("composer.lock");
        var x = f.Run(f.Options(UpdateLevel.None));
        Assert.True(x.Run.Status == RunStatus.Succeeded, Dump(x));
        Assert.Empty(x.Run.Changes);
        Assert.Equal(lockBytes, f.Bytes("composer.lock"));
        Assert.Contains(x.Run.Steps, s => s.Name == "Tests" && s.Status == StepStatus.Ok);
        Assert.Contains(x.Run.Steps, s => s.Name == "Security audit" && s.Status == StepStatus.Ok);
    }

    [SkippableFact]
    public void Dry_run_lists_current_and_target_versions_and_applies_nothing()
    {
        Skip.IfNot(ComposerFixture.Available, "php and composer are needed");
        var f = ComposerFixture.Create("dry");
        var lockBytes = f.Bytes("composer.lock");
        var x = f.Run(f.Options(UpdateLevel.Minor) with { DryRun = true });
        Assert.True(x.Run.Status == RunStatus.DryRun, Dump(x));
        Assert.Equal(3, x.Run.Changes.Count);
        Assert.Contains(x.Run.Changes, c => c.Name == "acme/alpha" && c.From == "1.0.0" && c.To == "1.2.0");
        Assert.Equal(lockBytes, f.Bytes("composer.lock"));
        Assert.Contains(x.Run.Available, a => a.Name == "acme/alpha" && a.Latest == "2.0.0");
        Assert.True(File.Exists(Path.Combine(x.Run.EvidenceFolder, "plan.txt")));
    }

    [SkippableFact]
    public void Scheduled_run_above_patch_is_refused()
    {
        Skip.IfNot(ComposerFixture.Available, "php and composer are needed");
        var f = ComposerFixture.Create("scheduled");
        var x = f.Run(f.Options(UpdateLevel.Minor) with { Initiator = ComposerFixture.Tester(scheduled: true) });
        Assert.Equal(RunStatus.Refused, x.Run.Status);
        Assert.Contains("Patch", x.Run.Error, StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Combine(x.Run.EvidenceFolder, "summary.json")), "the refusal is recorded too");
    }

    [SkippableFact]
    public void Operator_who_does_not_confirm_cancels_without_changes()
    {
        Skip.IfNot(ComposerFixture.Available, "php and composer are needed");
        var f = ComposerFixture.Create("cancel");
        var lockBytes = f.Bytes("composer.lock");
        var x = f.Run(f.Options(UpdateLevel.Patch), new Refuse());
        Assert.Equal(RunStatus.Cancelled, x.Run.Status);
        Assert.Equal(lockBytes, f.Bytes("composer.lock"));
    }

    [SkippableFact]
    public void A_critical_advisory_fails_the_build_and_discards_the_update()
    {
        Skip.IfNot(ComposerFixture.Available, "php and composer are needed");
        var f = ComposerFixture.Create("audit");
        var lockBytes = f.Bytes("composer.lock");
        var x = f.Run(f.Options(UpdateLevel.Patch), runner: new FakeAudit(new ProcessRunner()));
        Assert.True(x.Run.Status == RunStatus.Failed, Dump(x));
        Assert.Equal("Security audit", x.Run.FailedStep);
        Assert.Equal(lockBytes, f.Bytes("composer.lock"));
        Assert.Contains(x.Run.AdvisoriesAfter, a => a.Severity == Severity.Critical);
    }

    [SkippableFact]
    public void Advisory_below_the_threshold_only_warns()
    {
        Skip.IfNot(ComposerFixture.Available, "php and composer are needed");
        var f = ComposerFixture.Create("audit-threshold");
        var x = f.Run(f.Options(UpdateLevel.Patch) with { AuditFailOn = AuditFailOn.Never, InstallInProject = false }, runner: new FakeAudit(new ProcessRunner()));
        Assert.True(x.Run.Status == RunStatus.Succeeded, Dump(x));
        Assert.Contains(x.Run.Steps, s => s.Name == "Security audit" && s.Status == StepStatus.Warning);
    }

    [SkippableFact]
    public void Stale_lock_stops_before_resolving()
    {
        Skip.IfNot(ComposerFixture.Available, "php and composer are needed");
        var f = ComposerFixture.Create("stale");
        var json = File.ReadAllText(Path.Combine(f.Project, "composer.json")).Replace("\"acme/gamma\": \"^1.0\"", "\"acme/gamma\": \"^1.0\", \"acme/beta\": \"*\"", StringComparison.Ordinal);
        f.Write("composer.json", json);
        var x = f.Run(f.Options(UpdateLevel.Patch));
        Assert.Equal(RunStatus.Failed, x.Run.Status);
        Assert.Equal("Consistency before the update", x.Run.FailedStep);
    }

    [SkippableFact]
    public void Missing_test_suite_fails_unless_skipped_on_purpose()
    {
        Skip.IfNot(ComposerFixture.Available, "php and composer are needed");
        var f = ComposerFixture.Create("notests");
        var json = File.ReadAllText(Path.Combine(f.Project, "composer.json")).Replace("\"scripts\": { \"test\": \"php tests/check.php\" }", "\"scripts\": { }", StringComparison.Ordinal);
        f.Write("composer.json", json);
        f.Composer("update", "--lock", "--no-install", "--no-interaction");
        var failed = f.Run(f.Options(UpdateLevel.Patch) with { InstallInProject = false });
        Assert.True(failed.Run.Status == RunStatus.Failed, Dump(failed));
        Assert.Equal("Tests", failed.Run.FailedStep);
        var skipped = f.Run(f.Options(UpdateLevel.Patch) with { Tests = TestMode.Skip, InstallInProject = false });
        Assert.True(skipped.Run.Status == RunStatus.Succeeded, Dump(skipped));
        Assert.Contains(skipped.Run.Steps, s => s.Name == "Tests" && s.Status == StepStatus.Skipped);
    }

    [SkippableFact]
    public void Custom_test_command_that_fails_discards_the_update()
    {
        Skip.IfNot(ComposerFixture.Available, "php and composer are needed");
        var f = ComposerFixture.Create("custom");
        var lockBytes = f.Bytes("composer.lock");
        var x = f.Run(f.Options(UpdateLevel.Patch) with { Tests = TestMode.Custom, TestCommandLine = "php -r \"exit(3);\"" });
        Assert.Equal(RunStatus.Failed, x.Run.Status);
        Assert.Equal(lockBytes, f.Bytes("composer.lock"));
    }

    [SkippableFact]
    public void Test_suite_over_its_time_limit_is_stopped()
    {
        Skip.IfNot(ComposerFixture.Available, "php and composer are needed");
        var f = ComposerFixture.Create("timeout");
        var x = f.Run(f.Options(UpdateLevel.Patch) with { Tests = TestMode.Custom, TestCommandLine = "php -r \"sleep(30);\"", TestTimeout = TimeSpan.FromSeconds(2) });
        Assert.Equal(RunStatus.Failed, x.Run.Status);
        Assert.Contains("Time limit", x.Run.Error, StringComparison.Ordinal);
    }

    [SkippableFact]
    public void Repository_outside_the_project_is_resolved_from_a_copy_at_the_same_depth()
    {
        Skip.IfNot(ComposerFixture.Available, "php and composer are needed");
        var f = ComposerFixture.Create("relative", relativeRepo: true);
        var x = f.Run(f.Options(UpdateLevel.Patch) with { InstallInProject = false });
        Assert.True(x.Run.Status == RunStatus.Succeeded, Dump(x));
        Assert.Equal("1.0.2", f.Locked()["acme/alpha"]);
        Assert.Empty(Directory.GetDirectories(f.Root, "app.phpatcher-*"));
    }

    [SkippableFact]
    public void Git_commit_on_a_new_branch_records_level_and_initiator()
    {
        Skip.IfNot(ComposerFixture.Available && ToolLocator.FindOnPath("git") is not null, "php, composer and git are needed");
        var f = ComposerFixture.Create("git");
        f.Write(".gitignore", "vendor/\n");
        var git = ToolLocator.FindOnPath("git")!;
        var run = new ProcessRunner();
        CommandResult G(params string[] a) => run.Run(new CommandSpec(git, a, f.Project, TimeSpan.FromMinutes(1)), null, CancellationToken.None);
        G("init", "-q", "-b", "main");
        G("-c", "user.name=t", "-c", "user.email=t@t", "add", ".");
        G("-c", "user.name=t", "-c", "user.email=t@t", "commit", "-q", "-m", "init");
        var x = f.Run(f.Options(UpdateLevel.Patch) with { Git = GitMode.NewBranch, InstallInProject = false });
        Assert.True(x.Run.Status == RunStatus.Succeeded, Dump(x));
        Assert.StartsWith("phpatcher/patch-", x.Run.GitBranch, StringComparison.Ordinal);
        var message = G("log", "-1", "--format=%B").StdOut;
        Assert.Contains("PHPatcher-Level: patch", message, StringComparison.Ordinal);
        Assert.Contains("PHPatcher-Triggered-By: tester", message, StringComparison.Ordinal);
        Assert.Contains("acme/alpha 1.0.0 -> 1.0.2 (patch)", message, StringComparison.Ordinal);
    }

    private sealed class Refuse : IDependencyUi
    {
        public bool ConfirmPlan(DependencyRun plan) => false;
    }

    /// <summary>Answers "composer audit" after the update with a critical advisory (the offline repository has none).</summary>
    private sealed class FakeAudit(IProcessRunner inner) : IProcessRunner
    {
        private int audits;

        public CommandResult Run(CommandSpec spec, Action<string>? onLine, CancellationToken ct)
        {
            if (spec.Arguments.Contains("audit") && ++audits == 2)
            {
                const string json = """{"advisories":{"acme/alpha":[{"advisoryId":"PKSA-test-1","packageName":"acme/alpha","affectedVersions":"<9","title":"Remote code execution","cve":"CVE-2099-0001","link":"https://example.invalid","reportedAt":"2026-01-01","sources":[],"severity":"critical"}]},"abandoned":[]}""";
                return new CommandResult(1, json, string.Empty, json, false, TimeSpan.Zero);
            }
            return inner.Run(spec, onLine, ct);
        }
    }
}
