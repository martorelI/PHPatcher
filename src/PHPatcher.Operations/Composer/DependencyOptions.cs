using PHPatcher.Core.Composer;
using PHPatcher.Core.Runs;
using PHPatcher.Core.Versioning;

namespace PHPatcher.Operations.Composer;

/// <summary>What to record in Git after a successful update (RF-06).</summary>
public enum GitMode
{
    None,
    CurrentBranch,
    NewBranch,
}

/// <summary>Everything the operator (window) or the pipeline (CLI) chose for one run.</summary>
public sealed record DependencyOptions
{
    public required string Project { get; init; }
    public required Initiator Initiator { get; init; }
    public UpdateLevel Level { get; init; } = UpdateLevels.SafeDefault;

    /// <summary>RF-02 only: resolve in the workspace, show the plan, apply nothing.</summary>
    public bool DryRun { get; init; }
    public TestMode Tests { get; init; } = TestMode.Auto;
    public string? TestCommandLine { get; init; }
    public AuditFailOn AuditFailOn { get; init; } = AuditFailOn.High;
    public bool CleanCache { get; init; } = true;
    public bool UseDocker { get; init; }
    public string DockerImage { get; init; } = "composer:2";

    /// <summary>After applying, run "composer install" in the project so vendor matches the new lock.</summary>
    public bool InstallInProject { get; init; } = true;
    public GitMode Git { get; init; } = GitMode.None;
    public bool Push { get; init; }
    public bool PullRequest { get; init; }
    public TimeSpan ResolveTimeout { get; init; } = TimeSpan.FromMinutes(15);
    public TimeSpan TestTimeout { get; init; } = TimeSpan.FromMinutes(30);
    public string? PhpPath { get; init; }
    public string? ComposerPath { get; init; }
    public IReadOnlyList<string> ExcludedFolders { get; init; } = ["vendor", ".git", "node_modules"];
    public bool KeepWorkspace { get; init; }
}

/// <summary>The operator's say before anything is applied.</summary>
public interface IDependencyUi
{
    /// <summary>Called with the plan (changes, rewrites) after the resolution; false cancels and nothing is applied.</summary>
    bool ConfirmPlan(DependencyRun plan);
}

/// <summary>Unattended runs (pipeline with --yes, scheduled task): the plan is accepted as it is.</summary>
public sealed class AcceptPlan : IDependencyUi
{
    public bool ConfirmPlan(DependencyRun plan) => true;
}
