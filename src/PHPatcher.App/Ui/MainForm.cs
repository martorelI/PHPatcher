using System.ComponentModel;
using PHPatcher.App.Pages;
using PHPatcher.Core;
using static PHPatcher.App.Ui.Text;

namespace PHPatcher.App.Ui;

/// <summary>The shell: navigation on the left, the page in the middle, status and Stop at the bottom.</summary>
internal sealed class MainForm : Form
{
    private readonly Panel host = new() { Dock = DockStyle.Fill, BackColor = Theme.Background };
    private readonly FlowLayoutPanel nav = new() { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, BackColor = Theme.Sidebar, Padding = new Padding(0, 8, 0, 0) };
    private readonly Label status = new() { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, ForeColor = Theme.Muted, Font = Theme.Small, AutoEllipsis = true, Padding = new Padding(16, 0, 0, 0) };
    private readonly ProgressBar progress = new() { Dock = DockStyle.Right, Width = 200, Style = ProgressBarStyle.Marquee, Visible = false, Margin = new Padding(0, 12, 12, 12) };
    private readonly Button stop;
    private readonly List<(Button Button, Page Page)> pages = [];
    private CancellationTokenSource? cts;
    private Page? current;

    public MainForm(AppState app)
    {
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        SuspendLayout();
        App = app;
        Text = AppInfo.Name;
        Font = Theme.Body;
        BackColor = Theme.Background;
        StartPosition = FormStartPosition.CenterScreen;
        MinimumSize = new Size(1120, 720);
        Size = new Size(1320, 860);
        try
        {
            Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        }
        catch (ArgumentException)
        {
        }

        stop = Make.Danger(S("Stop"), (_, _) => cts?.Cancel());
        stop.Dock = DockStyle.Right;
        stop.Visible = false;

        var sidebar = new Panel { Dock = DockStyle.Left, Width = 236, BackColor = Theme.Sidebar };
        var brand = new Panel { Dock = DockStyle.Top, Height = 92, BackColor = Theme.Sidebar, Padding = new Padding(18, 20, 12, 12) };
        var logo = new PictureBox { Image = Theme.Logo, SizeMode = PictureBoxSizeMode.Zoom, Size = new Size(44, 44), Dock = DockStyle.Left };
        var name = new Label { Text = AppInfo.Name, ForeColor = Color.White, Font = new Font("Segoe UI Semibold", 15f), Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(10, 0, 0, 0) };
        brand.Controls.Add(name);
        brand.Controls.Add(logo);
        var version = new Label { Text = F("Version {0}", AppInfo.Version), Dock = DockStyle.Bottom, Height = 34, ForeColor = Theme.Muted, Font = Theme.Small, Padding = new Padding(20, 0, 0, 0) };
        sidebar.Controls.Add(nav);
        sidebar.Controls.Add(version);
        sidebar.Controls.Add(brand);

        var bar = new Panel { Dock = DockStyle.Bottom, Height = 44, BackColor = Theme.Surface, Padding = new Padding(0, 6, 12, 6) };
        bar.Controls.Add(status);
        bar.Controls.Add(progress);
        bar.Controls.Add(stop);

        Controls.Add(host);
        Controls.Add(new Panel { Dock = DockStyle.Bottom, Height = 1, BackColor = Theme.Border });
        Controls.Add(bar);
        Controls.Add(sidebar);

        AddPage("⬆", S("Dependencies"), new DependenciesPage(this));
        AddPage("⚙", S("PHP installations"), new PhpPage(this));
        AddPage("☷", S("History"), new HistoryPage(this));
        AddPage("☰", S("Settings"), new SettingsPage(this));
        AddPage("ⓘ", S("About"), new AboutPage(this));
        Show(0);
        SetStatus(S("Ready."));
        ResumeLayout(true);
        FormClosing += (_, e) =>
        {
            if (Busy && !Dialogs.Ask(this, S("An operation is running. Close anyway? It will be stopped and its changes discarded.")))
            {
                e.Cancel = true;
            }
            else
            {
                cts?.Cancel();
            }
        };
    }

    [Browsable(false)]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public AppState App { get; }

    [Browsable(false)]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool Busy { get; private set; }

    private void AddPage(string glyph, string title, Page page)
    {
        var index = pages.Count;
        var b = new Button
        {
            Text = "   " + glyph + "   " + title,
            TextAlign = ContentAlignment.MiddleLeft,
            FlatStyle = FlatStyle.Flat,
            ForeColor = Theme.SidebarText,
            BackColor = Theme.Sidebar,
            Font = Theme.Nav,
            Width = 236,
            Height = 46,
            Margin = new Padding(0),
            Cursor = Cursors.Hand,
            UseVisualStyleBackColor = false,
        };
        b.FlatAppearance.BorderSize = 0;
        b.FlatAppearance.MouseOverBackColor = Theme.SidebarHover;
        b.Click += (_, _) => Show(index);
        b.Paint += (_, e) =>
        {
            if (current == page)
            {
                using var brush = new SolidBrush(Theme.Accent);
                e.Graphics.FillRectangle(brush, 0, 8, 4, b.Height - 16);
            }
        };
        nav.Controls.Add(b);
        page.Visible = false;
        host.Controls.Add(page);
        pages.Add((b, page));
    }

    public void Show(int index)
    {
        if (Busy)
        {
            return;
        }
        for (var i = 0; i < pages.Count; i++)
        {
            var on = i == index;
            pages[i].Page.Visible = on;
            pages[i].Button.BackColor = on ? Theme.SidebarHover : Theme.Sidebar;
            pages[i].Button.ForeColor = on ? Color.White : Theme.SidebarText;
            if (on)
            {
                current = pages[i].Page;
            }
            pages[i].Button.Invalidate();
        }
        current?.Activated();
    }

    public void SetStatus(string text) => status.Text = text;

    /// <summary>
    /// Runs an operation on a background thread with the Stop button active. Unexpected errors are shown in a
    /// dialog. Returns default if it failed or was stopped before returning a result.
    /// </summary>
    public async Task<T?> RunAsync<T>(string what, Func<CancellationToken, T> work)
    {
        if (Busy)
        {
            return default;
        }
        Busy = true;
        cts = new CancellationTokenSource();
        foreach (var (b, _) in pages)
        {
            b.Enabled = false;
        }
        current?.SetBusy(true);
        stop.Visible = true;
        progress.Visible = true;
        SetStatus(what);
        try
        {
            var token = cts.Token;
            return await Task.Run(() => work(token), token).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            SetStatus(S("Operation stopped by the operator."));
            return default;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            SetStatus(ex.Message.Split('\n')[0]);
            Dialogs.Error(this, ex.Message);
            return default;
        }
        finally
        {
            stop.Visible = false;
            progress.Visible = false;
            foreach (var (b, _) in pages)
            {
                b.Enabled = true;
            }
            Busy = false;
            current?.SetBusy(false);
            cts.Dispose();
            cts = null;
        }
    }
}
