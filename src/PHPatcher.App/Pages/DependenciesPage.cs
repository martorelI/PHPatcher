using PHPatcher.App.Ui;
using PHPatcher.Core;
using PHPatcher.Core.Composer;
using PHPatcher.Core.Reports;
using PHPatcher.Core.Runs;
using PHPatcher.Core.Versioning;
using PHPatcher.Operations;
using PHPatcher.Operations.Composer;
using PHPatcher.Operations.Net;
using PHPatcher.Operations.Processes;
using static PHPatcher.App.Ui.Text;

namespace PHPatcher.App.Pages;

/// <summary>
/// Composer dependencies of a project: the level (RF-01), review (RF-02), update with validation (RF-03 / RF-04),
/// discard on failure (RF-05) and the record (RF-06).
/// </summary>
internal sealed class DependenciesPage : Page
{
    private readonly Tabs tabs = new();
    private readonly PathField project;
    private readonly Label detected = Make.Note(string.Empty);
    private readonly LevelPicker level;
    private readonly Label levelNote = Make.Note(string.Empty, Theme.TextColor);
    private readonly ComboBox tests;
    private readonly TextBox testCommand = Make.Input(string.Empty, 420);
    private readonly ComboBox audit;
    private readonly RadioButton isolationCopy = Make.Radio(S("Isolated copy of the project on this machine"), true);
    private readonly RadioButton isolationDocker = Make.Radio(S("Container (Docker)"));
    private readonly TextBox dockerImage;
    private readonly CheckBox cleanCache;
    private readonly NumericUpDown resolveTimeout;
    private readonly NumericUpDown testTimeout;
    private readonly CheckBox installInProject = Make.Check(S("Install the new versions in the project (composer install)"), true);
    private readonly ComboBox git;
    private readonly CheckBox push = Make.Check(S("Push"));
    private readonly CheckBox pullRequest = Make.Check(S("Open a pull request (GitHub CLI)"));
    private readonly Label tools = Make.Note(string.Empty, Theme.TextColor);
    private readonly Button downloadComposer;
    private readonly ListView plan = Make.List((S("Package"), 300), (S("Current"), 120), (S("Target"), 120), (S("Change"), 110), (S("Scope"), 170));
    private readonly Label planSummary = Make.Note(S("Run a review or an update to see the plan."), Theme.TextColor);
    private readonly ListView available = Make.List((S("Package"), 300), (S("Current"), 120), (S("Latest"), 120), (S("Change"), 110), (S("In this level"), 170));
    private readonly LogView log = new();
    private readonly Button review;
    private readonly Button update;
    private readonly Button record;
    private string? lastRecord;

    public DependenciesPage(MainForm shell) : base(shell, S("Dependencies"), S("Controlled update of the Composer dependencies of a PHP project, by level."))
    {
        var settings = App.Settings;
        var setup = new CardList();

        var projectCard = setup.Add(new Card(S("Project"), S("Folder with composer.json and composer.lock. The project is only changed at the end, if every validation passes.")));
        project = new PathField(string.Empty, folder: true);
        project.Box.TextChanged += (_, _) => Detect();
        projectCard.Add(project);
        projectCard.Add(detected);

        var levelCard = setup.Add(new Card(S("Update level"), S("Choose how far the versions may move. Patch is the safe default.")));
        level = new LevelPicker(settings.DefaultLevel, includeNone: true, Describe);
        level.Changed += (_, _) => LevelChanged();
        levelCard.Add(level);
        levelCard.Add(levelNote);

        var validation = setup.Add(new Card(S("Validation after the update"), S("composer validate, installed = lock and platform requirements always run; then the security audit and the tests.")));
        var vf = new Fields();
        tests = vf.Add(S("Tests"), Make.Combo([S("Detect (Composer \"test\" script, Pest, PHPUnit, Codeception)"), S("This command"), S("Skip the tests (not recommended)")], 0, 420));
        vf.Add(S("Test command"), testCommand);
        audit = vf.Add(S("Security audit fails on"), Make.Combo([S("Critical"), S("High or critical (recommended)"), S("Medium or above"), S("Any advisory"), S("Never (report only)")], AuditIndex(settings.AuditFailOn), 300));
        tests.SelectedIndexChanged += (_, _) => UpdateButtons();
        validation.Add(vf);

        var isolation = setup.Add(new Card(S("Isolation and time limits"), S("Composer and the tests never run in the project itself: a clean copy is used and deleted at the end.")));
        var iso = new Fields();
        iso.Add(S("Where"), Make.Row(isolationCopy, isolationDocker));
        dockerImage = iso.Add(S("Docker image"), Make.Input(settings.DockerImage, 200));
        cleanCache = iso.Add(S("Composer cache"), Make.Check(S("New empty cache for this run (everything is downloaded again)"), settings.CleanComposerCache));
        resolveTimeout = iso.Add(S("Composer time limit (min)"), Make.Number(settings.ResolveTimeoutMinutes, 1, 240));
        testTimeout = iso.Add(S("Tests time limit (min)"), Make.Number(settings.TestTimeoutMinutes, 1, 720));
        isolationDocker.CheckedChanged += (_, _) => UpdateButtons();
        isolation.Add(iso);

        var after = setup.Add(new Card(S("After a successful update"), S("A record (HTML, Markdown and JSON) is always kept in Runs; Git is optional.")));
        after.Add(installInProject);
        var gf = new Fields();
        git = gf.Add(S("Git"), Make.Combo([S("No commit"), S("Commit on the current branch"), S("Commit on a new branch")], 0, 300));
        gf.Add(string.Empty, Make.Row(push, pullRequest));
        git.SelectedIndexChanged += (_, _) => UpdateButtons();
        push.CheckedChanged += (_, _) => UpdateButtons();
        after.Add(gf);

        var toolsCard = setup.Add(new Card(S("Tools")));
        toolsCard.Add(tools);
        downloadComposer = Make.Secondary(S("Download composer.phar (verified)"), async (_, _) => await DownloadComposer().ConfigureAwait(true));
        toolsCard.Add(downloadComposer);

        var planPanel = new Panel { Dock = DockStyle.Fill, Padding = new Padding(24, 12, 24, 16), BackColor = Theme.Background };
        planSummary.Dock = DockStyle.Top;
        planSummary.MaximumSize = new Size(1200, 0);
        planPanel.Controls.Add(plan);
        planPanel.Controls.Add(planSummary);
        var availablePanel = new Panel { Dock = DockStyle.Fill, Padding = new Padding(24, 12, 24, 16), BackColor = Theme.Background };
        var availableNote = Make.Note(S("The newest version of each package, whatever the level, and the level it would need."));
        availableNote.Dock = DockStyle.Top;
        availablePanel.Controls.Add(available);
        availablePanel.Controls.Add(availableNote);
        var logPanel = new Panel { Dock = DockStyle.Fill, Padding = new Padding(24, 12, 24, 16), BackColor = Theme.Background };
        logPanel.Controls.Add(log);

        tabs.Add(S("Setup"), setup);
        tabs.Add(S("Plan"), planPanel);
        tabs.Add(S("Available versions"), availablePanel);
        tabs.Add(S("Log"), logPanel);
        SetBody(tabs);

        record = Action(Make.Secondary(S("Open the record"), (_, _) => OpenPath(lastRecord)));
        review = Action(Make.Secondary(S("Review (dry run)"), async (_, _) => await Execute(dry: true).ConfigureAwait(true)));
        update = Action(Make.Primary(S("Update"), async (_, _) => await Execute(dry: false).ConfigureAwait(true)));
        LevelChanged();
        Detect();
        RefreshTools();
    }

    private static string Describe(UpdateLevel l) => l switch
    {
        UpdateLevel.None => S("Build with the frozen versions of composer.lock. Nothing is updated."),
        UpdateLevel.Patch => S("Bug and security fixes. The first and second numbers never change."),
        UpdateLevel.Minor => S("New features, compatible. The first number never changes."),
        _ => S("Crosses major versions: may break compatibility. Raises the constraints of composer.json."),
    };

    private static int AuditIndex(AuditFailOn a) => a switch
    {
        AuditFailOn.Critical => 0,
        AuditFailOn.High => 1,
        AuditFailOn.Medium => 2,
        AuditFailOn.Low => 3,
        _ => 4,
    };

    private AuditFailOn AuditChoice => audit.SelectedIndex switch
    {
        0 => AuditFailOn.Critical,
        1 => AuditFailOn.High,
        2 => AuditFailOn.Medium,
        3 => AuditFailOn.Low,
        _ => AuditFailOn.Never,
    };

    private void LevelChanged()
    {
        levelNote.Text = level.Level switch
        {
            UpdateLevel.None => S("None: composer install from the lock, then the validations (consistency, audit, tests)."),
            UpdateLevel.Patch => S("Patch: every package is limited to >=current,<X.(Y+1).0; packages on a branch (dev-*) stay frozen."),
            UpdateLevel.Minor => S("Minor: every package is limited to >=current,<(X+1).0.0, also below 1.0; branches stay frozen."),
            _ => S("Major: the constraints of the direct dependencies are raised to the newest version (^X.Y) before resolving. You will be asked to confirm."),
        };
        levelNote.ForeColor = level.Level == UpdateLevel.Major ? Theme.Danger : Theme.TextColor;
        update.Text = level.Level == UpdateLevel.None ? S("Build and validate") : S("Update");
    }

    private void Detect()
    {
        var p = project.Value;
        if (p.Length == 0 || !Directory.Exists(p))
        {
            detected.Text = S("Choose the project folder.");
            detected.ForeColor = Theme.Muted;
            UpdateButtons();
            return;
        }
        var json = File.Exists(Path.Combine(p, "composer.json"));
        var lockFile = File.Exists(Path.Combine(p, "composer.lock"));
        var parts = new List<string>
        {
            (json ? "✔ " : "✘ ") + "composer.json",
            (lockFile ? "✔ " : "✘ ") + "composer.lock",
        };
        if (Directory.Exists(Path.Combine(p, ".git")))
        {
            parts.Add("✔ Git");
        }
        if (json)
        {
            try
            {
                var c = ComposerJson.Read(Path.Combine(p, "composer.json"));
                parts.Add(F("{0} direct dependencies", c.Require.Keys.Count(k => !ComposerJson.IsPlatform(k)) + c.RequireDev.Count));
                parts.Add(c.Scripts.Contains("test") ? S("tests: composer test") : File.Exists(Path.Combine(p, "phpunit.xml")) || File.Exists(Path.Combine(p, "phpunit.xml.dist")) ? S("tests: PHPUnit") : S("tests: none found yet"));
            }
            catch (Exception ex) when (ex is System.Text.Json.JsonException or IOException or FormatException)
            {
                parts.Add(S("composer.json is not valid JSON"));
            }
        }
        detected.Text = string.Join("    ", parts);
        detected.ForeColor = json && lockFile ? Theme.Success : Theme.Danger;
        UpdateButtons();
    }

    private void RefreshTools()
    {
        var php = ToolLocator.FindPhp(App.Settings.PhpPath);
        var composer = ToolLocator.FindComposerPhar(App.Settings.ComposerPath, App.Paths.Tools);
        tools.Text = F("PHP: {0}", php ?? S("not found (PhpPath in settings.json or php on the PATH)")) + "\r\n" + F("Composer: {0}", composer ?? S("not found"));
        tools.ForeColor = php is null || composer is null ? Theme.Danger : Theme.TextColor;
        downloadComposer.Visible = composer is null;
    }

    protected override void UpdateButtons()
    {
        var ok = project.Value.Length > 0 && File.Exists(Path.Combine(project.Value, "composer.json")) && !Shell.Busy;
        review.Enabled = ok && level.Level != UpdateLevel.None;
        update.Enabled = ok;
        record.Enabled = lastRecord is not null && !Shell.Busy;
        testCommand.Enabled = tests.SelectedIndex == 1;
        dockerImage.Enabled = isolationDocker.Checked;
        push.Enabled = git.SelectedIndex > 0;
        pullRequest.Enabled = git.SelectedIndex == 2 && push.Checked;
        if (!pullRequest.Enabled)
        {
            pullRequest.Checked = false;
        }
    }

    private async Task DownloadComposer()
    {
        var file = await Shell.RunAsync(S("Downloading composer.phar..."), ct => ComposerDownload.Run(new HttpDownloader(), App.Settings.ComposerDownloadUrl, App.Paths.Tools, ct)).ConfigureAwait(true);
        if (file is not null)
        {
            Dialogs.Info(FindForm(), F("composer.phar downloaded and verified: {0}", file));
        }
        RefreshTools();
    }

    private async Task Execute(bool dry)
    {
        var p = project.Value;
        if (tests.SelectedIndex == 1 && testCommand.Text.Trim().Length == 0)
        {
            Dialogs.Error(FindForm(), S("Write the test command, or choose to detect it."));
            return;
        }
        if (!dry && tests.SelectedIndex == 2 && !Dialogs.Warn(FindForm(), S("The update will be applied WITHOUT running the test suite. A change that breaks the application would not be detected.\r\n\r\nThe record will say that the tests were skipped by the operator."), S("Skip the tests")))
        {
            return;
        }
        if (!dry && level.Level == UpdateLevel.Major && !Dialogs.Warn(FindForm(), S("A Major update crosses major versions and may include breaking changes. The declared constraints of composer.json are raised before resolving.\r\n\r\nEverything is validated in an isolated copy first, and the project is not changed if the validation fails, but review the plan and the changelogs of each package."), S("Major update")))
        {
            return;
        }
        var options = new DependencyOptions
        {
            Project = p,
            Initiator = Initiator.Detect(Environment.GetEnvironmentVariable, "window"),
            Level = level.Level,
            DryRun = dry,
            Tests = tests.SelectedIndex switch { 1 => TestMode.Custom, 2 => TestMode.Skip, _ => TestMode.Auto },
            TestCommandLine = testCommand.Text.Trim(),
            AuditFailOn = AuditChoice,
            CleanCache = cleanCache.Checked,
            UseDocker = isolationDocker.Checked,
            DockerImage = dockerImage.Text.Trim().Length > 0 ? dockerImage.Text.Trim() : App.Settings.DockerImage,
            InstallInProject = installInProject.Checked,
            Git = git.SelectedIndex switch { 1 => GitMode.CurrentBranch, 2 => GitMode.NewBranch, _ => GitMode.None },
            Push = push.Checked && push.Enabled,
            PullRequest = pullRequest.Checked && pullRequest.Enabled,
            ResolveTimeout = TimeSpan.FromMinutes((double)resolveTimeout.Value),
            TestTimeout = TimeSpan.FromMinutes((double)testTimeout.Value),
            PhpPath = App.Settings.PhpPath,
            ComposerPath = App.Settings.ComposerPath,
            ExcludedFolders = App.Settings.ExcludedFolders,
            KeepWorkspace = App.Settings.KeepWorkspace,
        };
        log.Clear();
        plan.Items.Clear();
        available.Items.Clear();
        tabs.Select(3);
        var confirm = new PlanConfirm(this);
        var r = await Shell.RunAsync(dry ? S("Reviewing the available updates...") : S("Updating and validating..."), ct =>
        {
            using var oplog = new OperationLog(App.T, (_, line) => log.Append(line));
            return new DependencyUpdate(App.Paths, oplog, new ProcessRunner(), confirm).Run(options, ct);
        }).ConfigureAwait(true);
        if (r is null)
        {
            return;
        }
        Show(r);
        lastRecord = Path.Combine(r.EvidenceFolder, "report.html");
        UpdateButtons();
        var summary = RunReports.Summary(App.T, r);
        Shell.SetStatus(RunReports.StatusText(App.T, r.Status) + " - " + F("{0} changes", r.Changes.Count) + " - " + r.Id);
        switch (r.Status)
        {
            case RunStatus.Succeeded or RunStatus.UpToDate:
                Dialogs.Info(FindForm(), summary);
                break;
            case RunStatus.DryRun:
                tabs.Select(1);
                break;
            case RunStatus.Cancelled:
                Dialogs.Info(FindForm(), summary);
                break;
            default:
                Dialogs.Error(FindForm(), summary);
                break;
        }
    }

    private void Show(DependencyRun r)
    {
        plan.BeginUpdate();
        plan.Items.Clear();
        foreach (var c in r.Changes)
        {
            var item = new ListViewItem([c.Name, c.From ?? "-", c.To ?? "-", RunReports.KindText(App.T, c.Kind), (c.IsDirect ? S("direct") : S("transitive")) + (c.IsDev ? ", dev" : string.Empty)])
            {
                ForeColor = r.Violations.Any(v => v.Change.Name == c.Name) || c.Kind is ChangeKind.Major or ChangeKind.Downgrade ? Theme.Danger : c.Kind == ChangeKind.Minor ? Theme.WarningColor : Theme.TextColor,
            };
            plan.Items.Add(item);
        }
        plan.EndUpdate();
        planSummary.Text = RunReports.Summary(App.T, r).Replace("\n", "\r\n", StringComparison.Ordinal)
            + (r.Rewrites.Count > 0 ? "\r\n" + S("Constraints raised in composer.json:") + " " + string.Join(", ", r.Rewrites.Select(w => Inv.F("{0} {1} -> {2}", w.Name, w.From, w.To))) : string.Empty)
            + (r.Frozen.Count > 0 ? "\r\n" + F("Kept frozen (branch versions, no numbers to judge): {0}", string.Join(", ", r.Frozen)) : string.Empty);
        planSummary.ForeColor = r.Status is RunStatus.Failed or RunStatus.Refused ? Theme.Danger : Theme.TextColor;
        tabs.Caption(1, F("Plan ({0})", r.Changes.Count));

        available.BeginUpdate();
        available.Items.Clear();
        foreach (var a in r.Available.Where(a => a.Kind != ChangeKind.None))
        {
            var inLevel = RunReports.InLevel(App.T, r.Level, a.Kind);
            available.Items.Add(new ListViewItem([a.Name, a.Current, a.Latest, RunReports.KindText(App.T, a.Kind), inLevel])
            {
                ForeColor = a.Kind == ChangeKind.Major ? Theme.Danger : a.Kind == ChangeKind.Minor ? Theme.WarningColor : Theme.TextColor,
            });
        }
        available.EndUpdate();
        tabs.Caption(2, F("Available versions ({0})", available.Items.Count));
    }
}
