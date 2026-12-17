using System.Diagnostics;
using System.Security.Principal;
using PHPatcher.App.Ui;
using PHPatcher.Core;
using PHPatcher.Core.Php;
using PHPatcher.Core.Reports;
using PHPatcher.Core.Runs;
using PHPatcher.Core.Versioning;
using PHPatcher.Operations;
using PHPatcher.Operations.Net;
using PHPatcher.Operations.Php;
using PHPatcher.Operations.Processes;
using static PHPatcher.App.Ui.Text;

namespace PHPatcher.App.Pages;

/// <summary>
/// RNF-05: every PHP of the machine, the ones to update chosen by the operator, and the operator's decision on the
/// previous version: back it up (default) or delete it for good (security).
/// </summary>
internal sealed class PhpPage : Page
{
    private readonly Tabs tabs = new();
    private readonly ListView list = Make.List((S("Folder"), 300), (S("Version"), 80), (S("Build"), 120), (S("Support"), 150), (S("Installed by"), 100), (S("Found by"), 130), (S("Target"), 160), (S("Notes"), 260));
    private readonly LevelPicker level;
    private readonly RadioButton backup = Make.Radio(S("Back up the current PHP (zip in PhpBackups) before replacing it - recommended"), true);
    private readonly RadioButton noBackup = Make.Radio(S("Do not keep a copy: delete the current version for good (security)"));
    private readonly CheckBox stopProcesses = Make.Check(S("Stop the processes that use the folder (php-cgi, Apache...) if needed"));
    private readonly Label adminNote = Make.Note(string.Empty, Theme.WarningColor);
    private readonly LogView log = new();
    private readonly Button update;
    private readonly Button remove;
    private readonly Button record;
    private readonly List<string> extraFolders = [];
    private IReadOnlyList<PhpInstallation> found = [];
    private string? lastRecord;
    private bool scanned;

    public PhpPage(MainForm shell) : base(shell, S("PHP installations"), S("Every PHP of this machine: check, update or remove the ones you choose."))
    {
        var setup = new CardList();
        var listCard = setup.Add(new Card(S("Installations found"), S("PATH, C:\\php*, Program Files, XAMPP, WampServer, Laragon, MAMP, Scoop, Chocolatey, Laravel Herd, IIS (FastCGI), IIS Express and the registry. Check the ones to update or remove.")));
        list.CheckBoxes = true;
        list.Height = 250;
        list.Dock = DockStyle.None;
        list.ItemChecked += (_, _) => UpdateButtons();
        listCard.Add(list);
        listCard.Add(Make.Row(
            Make.Secondary(S("Scan again"), async (_, _) => await Scan().ConfigureAwait(true)),
            Make.Secondary(S("Add a folder..."), async (_, _) => await AddFolder().ConfigureAwait(true)),
            Make.Secondary(S("Check for updates"), async (_, _) => await Check().ConfigureAwait(true))));

        var levelCard = setup.Add(new Card(S("Update level"), S("The same scale as the dependencies: Patch stays in the branch (8.3.x), Minor stays in the major (8.x), Major takes the newest branch.")));
        level = new LevelPicker(UpdateLevel.Patch, includeNone: false, l => l switch
        {
            UpdateLevel.Patch => S("Newest release of the same branch (8.3.4 -> 8.3.x). Same extensions and php.ini."),
            UpdateLevel.Minor => S("Newest branch of the same major (8.1 -> 8.x). Review php.ini and third-party extensions."),
            _ => S("Newest branch available. Applications must support it."),
        });
        level.Changed += (_, _) => ClearTargets();
        levelCard.Add(level);

        var previous = setup.Add(new Card(S("Previous version"), S("The official zip of windows.php.net is used (SHA-256 checked); php.ini and the files the package does not bring are kept. If the new PHP does not start, the previous one is put back.")));
        previous.Add(backup);
        previous.Add(noBackup);
        previous.Add(Make.Note(S("Without a backup the old binaries are deleted as soon as the new version is verified; files in use are deleted at the next restart. Use it when a vulnerable version must disappear from the server."), Theme.Danger));
        previous.Add(stopProcesses);
        previous.Add(adminNote);
        if (OperatingSystem.IsWindows() && !IsAdministrator())
        {
            adminNote.Text = S("PHPatcher is not running as administrator: folders under Program Files or used by IIS cannot be changed.");
            previous.Add(Make.Secondary(S("Restart as administrator"), (_, _) => RestartElevated()));
        }

        var logPanel = new Panel { Dock = DockStyle.Fill, Padding = new Padding(24, 12, 24, 16), BackColor = Theme.Background };
        logPanel.Controls.Add(log);
        tabs.Add(S("Installations"), setup);
        tabs.Add(S("Log"), logPanel);
        SetBody(tabs);

        record = Action(Make.Secondary(S("Open the record"), (_, _) => OpenPath(lastRecord)));
        remove = Action(Make.Danger(S("Remove checked"), async (_, _) => await RemoveChecked().ConfigureAwait(true)));
        update = Action(Make.Primary(S("Update checked"), async (_, _) => await UpdateChecked().ConfigureAwait(true)));
        UpdateButtons();
    }

    public override async void Activated()
    {
        if (!scanned)
        {
            scanned = true;
            await Scan().ConfigureAwait(true);
        }
    }

    private static bool IsAdministrator()
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }
        using var id = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
    }

    private static void RestartElevated()
    {
        try
        {
            Process.Start(new ProcessStartInfo(Application.ExecutablePath) { UseShellExecute = true, Verb = "runas" });
            Application.Exit();
        }
        catch (System.ComponentModel.Win32Exception)
        {
            // The operator said no to the elevation prompt.
        }
    }

    private List<PhpInstallation> Checked => [.. list.CheckedItems.Cast<ListViewItem>().Select(i => (PhpInstallation)i.Tag!)];

    protected override void UpdateButtons()
    {
        var any = list.CheckedItems.Count > 0 && !Shell.Busy;
        update.Enabled = any;
        remove.Enabled = any;
        record.Enabled = lastRecord is not null && !Shell.Busy;
    }

    private async Task Scan()
    {
        var result = await Shell.RunAsync(S("Looking for PHP installations..."), ct => new PhpScanner(new ProcessRunner()).Scan(App.Settings.PhpSearchFolders.Concat(extraFolders), ct)).ConfigureAwait(true);
        if (result is null)
        {
            return;
        }
        found = result;
        Fill();
        Shell.SetStatus(F("{0} PHP installations found.", found.Count));
    }

    private async Task AddFolder()
    {
        using var d = new FolderBrowserDialog { UseDescriptionForTitle = true, Description = S("Folder that contains php.exe") };
        if (d.ShowDialog(FindForm()) != DialogResult.OK)
        {
            return;
        }
        if (!File.Exists(Path.Combine(d.SelectedPath, "php.exe")))
        {
            Dialogs.Error(FindForm(), S("There is no php.exe in that folder."));
            return;
        }
        extraFolders.Add(d.SelectedPath);
        await Scan().ConfigureAwait(true);
    }

    private void Fill()
    {
        var today = DateOnly.FromDateTime(DateTime.Today);
        list.BeginUpdate();
        list.Items.Clear();
        foreach (var p in found)
        {
            var (status, until) = p.Version is null ? (SupportStatus.Unknown, (DateOnly?)null) : PhpSupport.For(p.Version.Branch, today);
            var support = App.T.T(PhpSupport.Code(status)) + (until is { } u ? Inv.F(" ({0:yyyy-MM-dd})", u) : string.Empty);
            var notes = new List<string>();
            if (p.Problem is not null)
            {
                notes.Add(p.Problem);
            }
            if (PhpLocations.ManagerWarning(p.Manager) is { } w)
            {
                notes.Add(App.T.T(w));
            }
            if ((p.FoundBy & FoundBy.Iis) != 0)
            {
                notes.Add(S("used by IIS"));
            }
            var item = new ListViewItem([p.Folder, p.Version?.Text ?? "?", p.Build?.ToString() ?? "?", support, p.Manager.ToString(), p.FoundBy.ToString(), string.Empty, string.Join(" ", notes)])
            {
                Tag = p,
                ForeColor = status == SupportStatus.EndOfLife ? Theme.Danger : status == SupportStatus.SecurityOnly ? Theme.WarningColor : Theme.TextColor,
            };
            list.Items.Add(item);
        }
        list.EndUpdate();
        UpdateButtons();
    }

    private void ClearTargets()
    {
        foreach (ListViewItem i in list.Items)
        {
            i.SubItems[6].Text = string.Empty;
        }
    }

    private PhpUpdater Updater(OperationLog oplog) =>
        new(App.Paths, oplog, new HttpDownloader(), new PhpVerifier(new ProcessRunner()), new ProcessInspector(), App.Settings.PhpReleasesUrl);

    private async Task Check()
    {
        var chosen = level.Level;
        var targets = await Shell.RunAsync(S("Reading the PHP releases of windows.php.net..."), ct =>
        {
            using var quiet = new OperationLog(App.T);
            var u = Updater(quiet);
            return found.Select(p => u.Preview(p, chosen, ct).Text).ToList();
        }).ConfigureAwait(true);
        if (targets is null)
        {
            return;
        }
        for (var i = 0; i < targets.Count && i < list.Items.Count; i++)
        {
            list.Items[i].SubItems[6].Text = targets[i];
        }
        list.Columns[6].Text = F("Target ({0})", chosen.Title());
    }

    private async Task UpdateChecked()
    {
        var chosen = Checked;
        var lvl = level.Level;
        var policy = noBackup.Checked ? BackupPolicy.NoBackup : BackupPolicy.Backup;
        var text = F("Update {0} PHP installations at the level {1}:", chosen.Count, lvl.Title()) + "\r\n\r\n"
            + string.Join("\r\n", chosen.Select(p => "• " + p.Folder + "  (" + (p.Version?.Text ?? "?") + ")")) + "\r\n\r\n"
            + (policy == BackupPolicy.Backup ? S("A zip backup of each folder is kept in PhpBackups.") : S("NO backup is kept: the current versions are deleted for good."))
            + "\r\n" + S("Stop the web server (Apache, IIS application pool, PHP-FPM) that uses them first, or allow PHPatcher to stop the processes.");
        var ok = policy == BackupPolicy.NoBackup || lvl == UpdateLevel.Major
            ? Dialogs.Warn(FindForm(), text, S("Update PHP"))
            : Dialogs.Ask(FindForm(), text, S("Update PHP"));
        if (!ok)
        {
            return;
        }
        await RunEach(chosen, (u, p, who, ct) => u.Update(p, new PhpUpdateOptions(lvl, policy, stopProcesses.Checked, who), ct)).ConfigureAwait(true);
    }

    private async Task RemoveChecked()
    {
        var chosen = Checked;
        var policy = noBackup.Checked ? BackupPolicy.NoBackup : BackupPolicy.Backup;
        var text = F("Remove {0} PHP installations:", chosen.Count) + "\r\n\r\n" + string.Join("\r\n", chosen.Select(p => "• " + p.Folder + "  (" + (p.Version?.Text ?? "?") + ")")) + "\r\n\r\n"
            + (policy == BackupPolicy.Backup ? S("A zip backup is made first.") : S("NO backup is made."))
            + "\r\n" + S("The folder is deleted; files in use are deleted at the next restart. Web servers and scripts that use this PHP will stop working.");
        if (!Dialogs.Warn(FindForm(), text, S("Remove PHP"), S("Remove")))
        {
            return;
        }
        await RunEach(chosen, (u, p, who, ct) => u.Remove(p, policy, stopProcesses.Checked, who, ct)).ConfigureAwait(true);
    }

    private async Task RunEach(List<PhpInstallation> chosen, Func<PhpUpdater, PhpInstallation, Initiator, CancellationToken, PhpRun> action)
    {
        log.Clear();
        tabs.Select(1);
        var who = Initiator.Detect(Environment.GetEnvironmentVariable, "window");
        var runs = await Shell.RunAsync(S("Working on the PHP installations..."), ct =>
        {
            var results = new List<PhpRun>();
            foreach (var p in chosen)
            {
                ct.ThrowIfCancellationRequested();
                using var oplog = new OperationLog(App.T, (_, line) => log.Append(line));
                results.Add(action(Updater(oplog), p, who, ct));
            }
            return results;
        }).ConfigureAwait(true);
        if (runs is null)
        {
            return;
        }
        lastRecord = runs.Count > 0 ? Path.Combine(runs[^1].EvidenceFolder, "report.html") : null;
        var summary = string.Join("\r\n", runs.Select(r => Inv.F("{0}: {1}{2}", r.Folder, RunReports.StatusText(App.T, r.Status), r.To is null ? string.Empty : Inv.F(" ({0} -> {1})", r.From, r.To)) + (r.Error is null ? string.Empty : "\r\n   " + r.Error)));
        if (runs.All(r => r.Status is RunStatus.Succeeded or RunStatus.UpToDate))
        {
            Dialogs.Info(FindForm(), summary);
        }
        else
        {
            Dialogs.Error(FindForm(), summary);
        }
        await Scan().ConfigureAwait(true);
    }
}
