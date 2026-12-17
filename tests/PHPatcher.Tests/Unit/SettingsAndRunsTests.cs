using System.Text.Json.Nodes;
using PHPatcher.Core.Composer;
using PHPatcher.Core.Runs;
using PHPatcher.Core.Settings;
using PHPatcher.Core.Versioning;

namespace PHPatcher.Tests.Unit;

public class SettingsAndRunsTests
{
    [Fact]
    public void Creates_the_settings_file_with_safe_defaults()
    {
        var dir = RepoPaths.NewTemp("settings");
        var path = AppSettings.PathFor(dir);
        var s = AppSettings.Read(path);
        Assert.True(File.Exists(path));
        Assert.Empty(s.Warnings);
        Assert.Equal(UpdateLevel.Patch, s.DefaultLevel);
        Assert.Equal(AuditFailOn.High, s.AuditFailOn);
        Assert.True(s.CleanComposerCache);
        Assert.Equal(["vendor", ".git", "node_modules"], s.ExcludedFolders);
        Assert.StartsWith("https://", s.PhpReleasesUrl, StringComparison.Ordinal);
        Directory.Delete(dir, true);
    }

    // RNF-01: the default level of unattended runs can only be None or Patch.
    [Fact]
    public void Invalid_values_fall_back_to_defaults_with_a_warning()
    {
        var dir = RepoPaths.NewTemp("settings");
        var path = AppSettings.PathFor(dir);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, """
            {
              // comments and trailing commas are accepted
              "language": "fr",
              "DefaultLevel": "major",
              "AuditFailOn": "sometimes",
              "ResolveTimeoutMinutes": 0,
              "TestTimeoutMinutes": "45",
              "CleanComposerCache": "yes",
              "ExcludedFolders": ["vendor", "../secret", "cache"],
              "PhpReleasesUrl": "http://insecure.example/releases.json",
            }
            """);
        var s = AppSettings.Read(path);
        Assert.Equal("en", s.Language);
        Assert.Equal(UpdateLevel.Patch, s.DefaultLevel);
        Assert.Equal(AuditFailOn.High, s.AuditFailOn);
        Assert.Equal(15, s.ResolveTimeoutMinutes);
        Assert.Equal(45, s.TestTimeoutMinutes);
        Assert.True(s.CleanComposerCache);
        Assert.Equal(["vendor", "cache"], s.ExcludedFolders);
        Assert.StartsWith("https://windows.php.net/", s.PhpReleasesUrl, StringComparison.Ordinal);
        Assert.Equal(7, s.Warnings.Count);
        Directory.Delete(dir, true);
    }

    [Fact]
    public void Accepts_none_as_default_level_and_saves_one_value_keeping_the_rest()
    {
        var dir = RepoPaths.NewTemp("settings");
        var path = AppSettings.PathFor(dir);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "{\"DefaultLevel\":\"none\",\"DockerImage\":\"composer:2.8\",\"Custom\":1}");
        Assert.Equal(UpdateLevel.None, AppSettings.Read(path).DefaultLevel);
        AppSettings.SaveValue(path, "language", JsonValue.Create("es"));
        var s = AppSettings.Read(path);
        Assert.Equal("es", s.Language);
        Assert.Equal("composer:2.8", s.DockerImage);
        Assert.Contains("\"Custom\": 1", File.ReadAllText(path), StringComparison.Ordinal);
        Directory.Delete(dir, true);
    }

    [Fact]
    public void Broken_json_keeps_the_defaults()
    {
        var dir = RepoPaths.NewTemp("settings");
        var path = AppSettings.PathFor(dir);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "{ not json");
        var s = AppSettings.Read(path);
        Assert.Single(s.Warnings);
        Assert.Equal(UpdateLevel.Patch, s.DefaultLevel);
        Assert.Throws<FormatException>(() => AppSettings.SaveValue(path, "Language", JsonValue.Create("es")));
        Directory.Delete(dir, true);
    }

    [Fact]
    public void Data_folders_follow_DataFolder()
    {
        var baseDir = Path.Combine(Path.GetTempPath(), "phpatcher-base");
        var s = new AppSettings();
        Assert.Equal(Path.Combine(baseDir, "Runs"), DataPaths.From(baseDir, s).Runs);
        s.DataFolder = "data";
        Assert.Equal(Path.Combine(baseDir, "data", "PhpBackups"), DataPaths.From(baseDir, s).PhpBackups);
    }

    // RF-06: who or what started the run.
    [Fact]
    public void Initiator_from_a_github_actions_schedule_is_scheduled()
    {
        var env = new Dictionary<string, string>
        {
            ["GITHUB_ACTIONS"] = "true",
            ["GITHUB_EVENT_NAME"] = "schedule",
            ["GITHUB_ACTOR"] = "octo",
            ["GITHUB_SERVER_URL"] = "https://github.com",
            ["GITHUB_REPOSITORY"] = "acme/app",
            ["GITHUB_RUN_ID"] = "42",
        };
        var i = Initiator.Detect(n => env.GetValueOrDefault(n), "CLI");
        Assert.True(i.Scheduled);
        Assert.Equal("octo", i.User);
        Assert.Equal("GitHub Actions, schedule, scheduled", i.Mechanism);
        Assert.Equal("https://github.com/acme/app/actions/runs/42", i.Detail);
    }

    [Fact]
    public void Initiator_from_a_manual_dispatch_and_from_a_person()
    {
        var gh = Initiator.Detect(n => n switch { "GITHUB_ACTIONS" => "true", "GITHUB_EVENT_NAME" => "workflow_dispatch", "GITHUB_TRIGGERING_ACTOR" => "ana", _ => null }, "CLI");
        Assert.False(gh.Scheduled);
        Assert.Equal("ana", gh.User);
        var gitlab = Initiator.Detect(n => n switch { "GITLAB_CI" => "true", "CI_PIPELINE_SOURCE" => "schedule", _ => null }, "CLI");
        Assert.True(gitlab.Scheduled);
        var azure = Initiator.Detect(n => n switch { "TF_BUILD" => "True", "BUILD_REASON" => "Schedule", _ => null }, "CLI");
        Assert.True(azure.Scheduled);
        var person = Initiator.Detect(n => n switch { "USERNAME" => "jose", "USERDOMAIN" => "ACME", "COMPUTERNAME" => "PC1", _ => null }, "window");
        Assert.Equal(@"ACME\jose", person.User);
        Assert.Equal("PHPatcher window", person.Mechanism);
        Assert.False(person.Scheduled);
        var task = Initiator.Detect(_ => null, "CLI", "nightly-task", scheduledFlag: true);
        Assert.Equal("nightly-task", task.User);
        Assert.True(task.Scheduled);
    }

    [Fact]
    public void Run_records_round_trip_as_json_with_readable_enums()
    {
        var r = new DependencyRun
        {
            Id = "RUN_1",
            Project = "/p",
            Level = UpdateLevel.Minor,
            Status = RunStatus.Succeeded,
            Initiator = new Initiator("ana", "PHPatcher CLI", null, false),
            Changes = [new PackageChange("acme/alpha", "1.0.0", "1.1.0", ChangeKind.Minor, false, true)],
            EvidenceFolder = "/not/serialized",
        };
        var json = RunJson.Write(r);
        Assert.Contains("\"Level\": \"Minor\"", json, StringComparison.Ordinal);
        Assert.Contains("\"Kind\": \"Minor\"", json, StringComparison.Ordinal);
        Assert.DoesNotContain("EvidenceFolder", json, StringComparison.Ordinal);
        var back = RunJson.Read<DependencyRun>(json)!;
        Assert.Equal(UpdateLevel.Minor, back.Level);
        Assert.Equal("acme/alpha", Assert.Single(back.Changes).Name);
        Assert.Equal("ana", back.Initiator.User);
    }
}
