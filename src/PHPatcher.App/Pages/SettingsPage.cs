using System.Diagnostics;
using System.Text.Json.Nodes;
using PHPatcher.App.Ui;
using PHPatcher.Core;
using PHPatcher.Core.Composer;
using PHPatcher.Core.Versioning;
using static PHPatcher.App.Ui.Text;

namespace PHPatcher.App.Pages;

/// <summary>Language, the settings file and the folders where PHPatcher keeps its data.</summary>
internal sealed class SettingsPage : Page
{
    private static readonly (string Code, string Name)[] Languages = [("en", "English"), ("es", "Español")];

    public SettingsPage(MainForm shell) : base(shell, S("Settings"), S("Language, settings file and data folders."))
    {
        var cards = new CardList();
        var s = App.Settings;

        var language = cards.Add(new Card(S("Language"), S("Language of the window, the logs and the records. PHPatcher restarts to apply it.")));
        var current = Array.FindIndex(Languages, l => l.Code == App.T.Language);
        var combo = Make.Combo(Languages.Select(l => l.Name), Math.Max(0, current), 200);
        combo.SelectedIndexChanged += (_, _) =>
        {
            var code = Languages[combo.SelectedIndex].Code;
            if (code == App.T.Language)
            {
                return;
            }
            try
            {
                Core.Settings.AppSettings.SaveValue(App.SettingsPath, "Language", JsonValue.Create(code));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException)
            {
                Dialogs.Error(FindForm(), ex.Message);
                return;
            }
            if (!Shell.Busy)
            {
                Application.Restart();
                Environment.Exit(0);
            }
        };
        language.Add(combo);

        var file = cards.Add(new Card(S("Settings file"), S("Everything else is set in settings.json, next to the program. Changes apply the next time PHPatcher starts. Scheduled and pipeline runs read the same file.")));
        file.Add(Make.Label(App.SettingsPath, Theme.Mono, Theme.TextColor));
        file.Add(Make.Row(
            Make.Secondary(S("Open settings.json"), (_, _) => Open(App.SettingsPath, notepad: true)),
            Make.Secondary(S("Restart PHPatcher"), (_, _) =>
            {
                if (!Shell.Busy)
                {
                    Application.Restart();
                    Environment.Exit(0);
                }
            })));
        foreach (var (template, args) in s.Warnings)
        {
            file.Add(Make.Note(App.T.F(template, args), Theme.WarningColor));
        }

        var values = cards.Add(new Card(S("Values in use")));
        var f = values.Add(new Fields(260));
        void Row(string label, string value)
        {
            var l = Make.Label(value, Theme.Body, Theme.TextColor);
            l.AutoEllipsis = true;
            f.Add(label, l);
        }
        Row(S("Default level (scheduled runs)"), s.DefaultLevel.Title());
        Row(S("PHP"), s.PhpPath.Length == 0 ? S("automatic (PATH)") : s.PhpPath);
        Row(S("Composer"), s.ComposerPath.Length == 0 ? S("automatic (PATH or Tools)") : s.ComposerPath);
        Row(S("Audit fails from severity"), App.T.T(AuditThresholds.Code(s.AuditFailOn)));
        Row(S("Resolution time limit"), F("{0} min", s.ResolveTimeoutMinutes));
        Row(S("Test time limit"), F("{0} min", s.TestTimeoutMinutes));
        Row(S("Empty Composer cache"), s.CleanComposerCache ? S("yes") : S("no"));
        Row(S("Docker image"), s.DockerImage);
        Row(S("Folders not copied to the workspace"), string.Join(", ", s.ExcludedFolders));
        Row(S("Extra folders where PHP is searched"), s.PhpSearchFolders.Count == 0 ? S("none") : string.Join("; ", s.PhpSearchFolders));
        Row(S("PHP releases"), s.PhpReleasesUrl);
        Row(S("composer.phar download"), s.ComposerDownloadUrl);
        Row(S("Keep the workspace"), s.KeepWorkspace ? S("yes") : S("no"));

        var folders = cards.Add(new Card(S("Data folders"), S("Records, backups and downloads. Set DataFolder in settings.json to keep them elsewhere.")));
        var ff = folders.Add(new Fields(260));
        foreach (var (label, path) in new[]
        {
            (S("Dependency runs"), App.Paths.Runs),
            (S("PHP updates"), App.Paths.PhpUpdates),
            (S("PHP backups"), App.Paths.PhpBackups),
            (S("Downloads"), App.Paths.Downloads),
            (S("Workspaces"), App.Paths.Workspaces),
            (S("Tools (composer.phar)"), App.Paths.Tools),
        })
        {
            var link = new LinkLabel { Text = path, AutoSize = true, Font = Theme.Body, LinkColor = Theme.Accent, Margin = new Padding(0, 6, 0, 6) };
            link.LinkClicked += (_, _) => Open(path, notepad: false);
            ff.Add(label, link);
        }
        SetBody(cards);
    }

    private void Open(string path, bool notepad)
    {
        try
        {
            if (notepad)
            {
                Process.Start(new ProcessStartInfo("notepad.exe", "\"" + path + "\"") { UseShellExecute = true });
                return;
            }
            Directory.CreateDirectory(path);
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            Dialogs.Error(FindForm(), ex.Message);
        }
    }
}
