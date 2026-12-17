using System.Text.Json;
using System.Text.Json.Serialization;
using PHPatcher.Core.Composer;
using PHPatcher.Core.Versioning;

namespace PHPatcher.Core.Runs;

/// <summary>How a run ended. English codes: only their presentation is translated.</summary>
public enum RunStatus
{
    /// <summary>Changes validated and applied (or nothing to change at level None, with the validations passed).</summary>
    Succeeded,

    /// <summary>Nothing to update at this level; the current state passed the validations.</summary>
    UpToDate,

    /// <summary>Review only (RF-02): nothing was applied.</summary>
    DryRun,

    /// <summary>A step failed: the changes were discarded (RF-05).</summary>
    Failed,

    /// <summary>The operator stopped it or did not confirm.</summary>
    Cancelled,

    /// <summary>Refused before starting (policy: level above Patch in a scheduled run).</summary>
    Refused,
}

public enum StepStatus
{
    Ok,
    Warning,
    Failed,
    Skipped,
}

public sealed record StepRecord(string Name, StepStatus Status, double Seconds, string Detail);

/// <summary>Everything a dependency run leaves on record (RF-06): summary.json, report.html and report.md.</summary>
public sealed class DependencyRun
{
    public string Kind { get; set; } = "dependencies";
    public string Id { get; set; } = string.Empty;
    public string Project { get; set; } = string.Empty;
    public UpdateLevel Level { get; set; } = UpdateLevel.Patch;
    public bool DryRun { get; set; }
    public Initiator Initiator { get; set; } = new("?", "?", null, false);
    public DateTimeOffset Started { get; set; }
    public DateTimeOffset Finished { get; set; }
    public string Php { get; set; } = string.Empty;
    public string Composer { get; set; } = string.Empty;
    public string Isolation { get; set; } = string.Empty;
    public string Tests { get; set; } = string.Empty;
    public AuditFailOn AuditFailOn { get; set; } = AuditFailOn.High;
    public RunStatus Status { get; set; } = RunStatus.Failed;
    public string? FailedStep { get; set; }
    public string? Error { get; set; }
    public List<ConstraintRewrite> Rewrites { get; set; } = [];
    public List<PackageChange> Changes { get; set; } = [];
    public List<PolicyViolation> Violations { get; set; } = [];
    public List<OutdatedPackage> Available { get; set; } = [];
    public List<string> Frozen { get; set; } = [];
    public List<Advisory> AdvisoriesBefore { get; set; } = [];
    public List<Advisory> AdvisoriesAfter { get; set; } = [];
    public List<string> Abandoned { get; set; } = [];
    public List<StepRecord> Steps { get; set; } = [];
    public List<string> Warnings { get; set; } = [];

    /// <summary>composer.json / composer.lock of the project were replaced with the validated ones.</summary>
    public bool Applied { get; set; }

    /// <summary>The dependency files of the project are byte for byte as before the run (checked at the end).</summary>
    public bool ProjectUntouched { get; set; } = true;
    public string? GitBranch { get; set; }
    public string? GitCommit { get; set; }
    public string? PullRequest { get; set; }

    /// <summary>Folder of the evidence (not serialized: it is where summary.json lives).</summary>
    [JsonIgnore]
    public string EvidenceFolder { get; set; } = string.Empty;
}

/// <summary>Backup policy of a PHP installation that is replaced or removed (RNF-05).</summary>
public enum BackupPolicy
{
    /// <summary>Default: a zip of the current folder is kept in PhpBackups before touching it.</summary>
    Backup,

    /// <summary>Security: no copy is kept; the old version is deleted for good (scheduled at restart if locked).</summary>
    NoBackup,
}

/// <summary>Record of a PHP runtime update or removal.</summary>
public sealed class PhpRun
{
    public string Kind { get; set; } = "php";
    public string Id { get; set; } = string.Empty;
    public string Action { get; set; } = "update";
    public string Folder { get; set; } = string.Empty;
    public UpdateLevel Level { get; set; } = UpdateLevel.Patch;
    public string From { get; set; } = string.Empty;
    public string? To { get; set; }
    public string? Package { get; set; }
    public string? Sha256 { get; set; }
    public BackupPolicy Backup { get; set; } = BackupPolicy.Backup;
    public string? BackupFile { get; set; }
    public Initiator Initiator { get; set; } = new("?", "?", null, false);
    public DateTimeOffset Started { get; set; }
    public DateTimeOffset Finished { get; set; }
    public RunStatus Status { get; set; } = RunStatus.Failed;
    public string? Error { get; set; }
    public List<StepRecord> Steps { get; set; } = [];
    public List<string> Warnings { get; set; } = [];
    public List<string> StoppedProcesses { get; set; } = [];
    public List<string> PendingDeletes { get; set; } = [];

    /// <summary>Folder of the evidence (not serialized: it is where summary.json lives).</summary>
    [JsonIgnore]
    public string EvidenceFolder { get; set; } = string.Empty;
}

public static class RunJson
{
    public static JsonSerializerOptions Options { get; } = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static string Write<T>(T run) => JsonSerializer.Serialize(run, Options);

    public static T? Read<T>(string json) => JsonSerializer.Deserialize<T>(json, Options);
}
