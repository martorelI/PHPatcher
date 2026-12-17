using System.Text.Json;
using PHPatcher.App.Ui;
using PHPatcher.Core;
using static PHPatcher.App.Ui.Text;

namespace PHPatcher.App.Pages;

/// <summary>RF-06: every run, its level, result, changes and who started it, with its record.</summary>
internal sealed class HistoryPage : Page
{
    private readonly ListView list = Make.List((S("Date"), 140), (S("Type"), 110), (S("Project / folder"), 330), (S("Level"), 70), (S("Result"), 120), (S("Changes"), 80), (S("Triggered by"), 260));
    private readonly Button open;
    private readonly Button folder;

    public HistoryPage(MainForm shell) : base(shell, S("History"), S("Every run with its record: what changed, at which level, and who started it."))
    {
        var panel = new Panel { Dock = DockStyle.Fill, Padding = new Padding(24, 16, 24, 16), BackColor = Theme.Background };
        list.DoubleClick += (_, _) => Open("report.html");
        list.SelectedIndexChanged += (_, _) => UpdateButtons();
        panel.Controls.Add(list);
        SetBody(panel);
        folder = Action(Make.Secondary(S("Open the folder"), (_, _) => Open(null)));
        open = Action(Make.Primary(S("Open the record"), (_, _) => Open("report.html")));
        Action(Make.Secondary(S("Refresh"), (_, _) => Reload()));
    }

    public override void Activated() => Reload();

    protected override void UpdateButtons()
    {
        open.Enabled = folder.Enabled = list.SelectedItems.Count == 1;
    }

    private void Open(string? file)
    {
        if (list.SelectedItems.Count == 1 && list.SelectedItems[0].Tag is string dir)
        {
            OpenPath(file is null ? dir : Path.Combine(dir, file));
        }
    }

    private void Reload()
    {
        var rows = new List<(DateTimeOffset When, ListViewItem Item)>();
        foreach (var root in new[] { App.Paths.Runs, App.Paths.PhpUpdates }.Where(Directory.Exists))
        {
            foreach (var dir in Directory.EnumerateDirectories(root))
            {
                var file = Path.Combine(dir, "summary.json");
                if (!File.Exists(file))
                {
                    continue;
                }
                try
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(file));
                    var j = doc.RootElement;
                    string Str(string n) => j.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? string.Empty : string.Empty;
                    var started = j.TryGetProperty("Started", out var s) && s.TryGetDateTimeOffset(out var d) ? d : DateTimeOffset.MinValue;
                    var kind = Str("Kind") == "php" ? (Str("Action") == "remove" ? S("PHP removal") : S("PHP update")) : S("Dependencies");
                    var target = Str("Kind") == "php" ? Str("Folder") : Str("Project");
                    var changes = Str("Kind") == "php"
                        ? (Str("To").Length > 0 ? Str("From") + " -> " + Str("To") : string.Empty)
                        : Inv.S(j.TryGetProperty("Changes", out var c) && c.ValueKind == JsonValueKind.Array ? c.GetArrayLength() : 0);
                    var who = j.TryGetProperty("Initiator", out var i) && i.ValueKind == JsonValueKind.Object && i.TryGetProperty("User", out var u) ? u.GetString() + " (" + (i.TryGetProperty("Mechanism", out var m) ? m.GetString() : string.Empty) + ")" : string.Empty;
                    var status = Str("Status");
                    var item = new ListViewItem([Inv.When(started), kind, target, Str("Level"), App.T.T(StatusCode(status)), changes, who])
                    {
                        Tag = dir,
                        ForeColor = status is "Failed" or "Refused" ? Theme.Danger : status == "Cancelled" ? Theme.WarningColor : Theme.TextColor,
                    };
                    rows.Add((started, item));
                }
                catch (Exception ex) when (ex is JsonException or IOException)
                {
                }
            }
        }
        list.BeginUpdate();
        list.Items.Clear();
        list.Items.AddRange([.. rows.OrderByDescending(r => r.When).Select(r => r.Item)]);
        list.EndUpdate();
        UpdateButtons();
    }

    private static string StatusCode(string status) => status switch
    {
        "Succeeded" => "SUCCEEDED",
        "UpToDate" => "UP TO DATE",
        "DryRun" => "REVIEW ONLY",
        "Failed" => "FAILED",
        "Cancelled" => "CANCELLED",
        "Refused" => "REFUSED",
        _ => status,
    };
}
