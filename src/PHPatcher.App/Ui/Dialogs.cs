using PHPatcher.Core;
using PHPatcher.Core.Reports;
using PHPatcher.Core.Runs;
using PHPatcher.Core.Versioning;
using PHPatcher.Operations.Composer;
using static PHPatcher.App.Ui.Text;

namespace PHPatcher.App.Ui;

/// <summary>Messages, questions, the strong warning and the confirmation of a plan.</summary>
internal static class Dialogs
{
    public static void Info(IWin32Window? owner, string text, string? title = null) =>
        MessageBox.Show(owner, text, title ?? AppInfo.Name, MessageBoxButtons.OK, MessageBoxIcon.Information);

    public static void Error(IWin32Window? owner, string text, string? title = null) =>
        MessageBox.Show(owner, text, title ?? AppInfo.Name, MessageBoxButtons.OK, MessageBoxIcon.Error);

    public static bool Ask(IWin32Window? owner, string text, string? title = null) =>
        MessageBox.Show(owner, text, title ?? AppInfo.Name, MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.Yes;

    private static Form Shell(string title, Size size) => new()
    {
        AutoScaleDimensions = new SizeF(96F, 96F),
        AutoScaleMode = AutoScaleMode.Dpi,
        Text = title,
        StartPosition = FormStartPosition.CenterParent,
        FormBorderStyle = FormBorderStyle.FixedDialog,
        MinimizeBox = false,
        MaximizeBox = false,
        ShowInTaskbar = false,
        ClientSize = size,
        BackColor = Theme.Surface,
        Font = Theme.Body,
    };

    /// <summary>Strong warning: red band, the text in a scrollable box and "Cancel" as the default button.</summary>
    public static bool Warn(IWin32Window? owner, string text, string title, string? continueText = null)
    {
        using var f = Shell(title, new Size(640, 420));
        var band = new Panel { Dock = DockStyle.Top, Height = 54, BackColor = Theme.Danger };
        band.Controls.Add(new Label { Text = "⚠  " + title, Dock = DockStyle.Fill, ForeColor = Color.White, Font = Theme.Section, TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(18, 0, 0, 0) });
        var box = new TextBox { Text = Crlf(text), Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, BorderStyle = BorderStyle.None, BackColor = Theme.Surface, Dock = DockStyle.Fill, Font = Theme.Body };
        var middle = new Panel { Dock = DockStyle.Fill, Padding = new Padding(20, 16, 20, 8) };
        middle.Controls.Add(box);
        var (buttons, cancel) = Buttons(Make.Danger(continueText ?? S("Continue")));
        f.Controls.Add(middle);
        f.Controls.Add(buttons);
        f.Controls.Add(band);
        f.AcceptButton = cancel;
        f.CancelButton = cancel;
        f.Shown += (_, _) => cancel.Focus();
        return f.ShowDialog(owner) == DialogResult.OK;
    }

    private static (FlowLayoutPanel Panel, Button Cancel) Buttons(Button ok)
    {
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(16, 10, 16, 10), BackColor = Theme.Background };
        var cancel = Make.Secondary(S("Cancel"));
        cancel.DialogResult = DialogResult.Cancel;
        ok.DialogResult = DialogResult.OK;
        buttons.Controls.Add(cancel);
        buttons.Controls.Add(ok);
        return (buttons, cancel);
    }

    private static string Crlf(string s) => s.Replace("\r\n", "\n", StringComparison.Ordinal).Replace("\n", "\r\n", StringComparison.Ordinal);

    /// <summary>
    /// The plan after the resolution in the isolated copy: what changes (current -> target, colored by kind) and,
    /// for Major, the constraints raised. Nothing is applied unless the operator accepts.
    /// </summary>
    public static bool ConfirmPlan(IWin32Window? owner, DependencyRun plan)
    {
        var t = Translator;
        var major = plan.Level == UpdateLevel.Major;
        using var f = Shell(S("Confirm the update"), new Size(820, 560));
        var band = new Panel { Dock = DockStyle.Top, Height = 64, BackColor = major ? Theme.Danger : Theme.Accent, Padding = new Padding(18, 8, 18, 8) };
        band.Controls.Add(new Label
        {
            Text = F("{0} update: {1} packages would change", plan.Level.Title(), plan.Changes.Count) + "\r\n" + S("Next: install, consistency, security audit and tests in the isolated copy; only then the project is changed."),
            Dock = DockStyle.Fill,
            ForeColor = Color.White,
            Font = Theme.Body,
        });
        var list = Make.List((S("Package"), 260), (S("Current"), 110), (S("Target"), 110), (S("Change"), 100), (S("Scope"), 160));
        foreach (var c in plan.Changes)
        {
            var item = new ListViewItem([c.Name, c.From ?? "-", c.To ?? "-", RunReports.KindText(t, c.Kind), c.IsDirect ? S("direct") : S("transitive")]);
            item.ForeColor = c.Kind is ChangeKind.Major or ChangeKind.Downgrade ? Theme.Danger : c.Kind == ChangeKind.Minor ? Theme.WarningColor : Theme.TextColor;
            list.Items.Add(item);
        }
        var middle = new Panel { Dock = DockStyle.Fill, Padding = new Padding(16, 12, 16, 8) };
        middle.Controls.Add(list);
        if (plan.Rewrites.Count > 0)
        {
            var rewrites = new Label
            {
                Text = S("Constraints raised in composer.json:") + " " + string.Join(", ", plan.Rewrites.Select(w => Inv.F("{0} {1} -> {2}", w.Name, w.From, w.To))),
                Dock = DockStyle.Top,
                AutoSize = false,
                Height = 40,
                ForeColor = Theme.Danger,
                Font = Theme.Small,
            };
            middle.Controls.Add(rewrites);
        }
        var (buttons, cancel) = Buttons(major ? Make.Danger(S("Validate and apply")) : Make.Primary(S("Validate and apply")));
        f.Controls.Add(middle);
        f.Controls.Add(buttons);
        f.Controls.Add(band);
        f.CancelButton = cancel;
        f.Shown += (_, _) => cancel.Focus();
        return f.ShowDialog(owner) == DialogResult.OK;
    }
}

/// <summary>IDependencyUi for the operation, which runs on a background thread: the dialog goes to the window thread.</summary>
internal sealed class PlanConfirm(Control owner) : IDependencyUi
{
    public bool ConfirmPlan(DependencyRun plan) =>
        owner.InvokeRequired ? (bool)owner.Invoke(() => Dialogs.ConfirmPlan(owner.FindForm(), plan))! : Dialogs.ConfirmPlan(owner.FindForm(), plan);
}
