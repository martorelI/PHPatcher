using System.Net;
using System.Text;
using PHPatcher.Core.Composer;
using PHPatcher.Core.Localization;
using PHPatcher.Core.Runs;
using PHPatcher.Core.Versioning;

namespace PHPatcher.Core.Reports;

/// <summary>The readable forms of a run (RF-06 / RNF-04): log tables, Markdown (PR body, CI summary) and HTML.</summary>
public static class RunReports
{
    public static string StatusText(Translator t, RunStatus s) => t.T(s switch
    {
        RunStatus.Succeeded => "SUCCEEDED",
        RunStatus.UpToDate => "UP TO DATE",
        RunStatus.DryRun => "REVIEW ONLY",
        RunStatus.Failed => "FAILED",
        RunStatus.Cancelled => "CANCELLED",
        RunStatus.Refused => "REFUSED",
        _ => "?",
    });

    public static string KindText(Translator t, ChangeKind k) => t.T(k.Code());

    public static string StepText(Translator t, StepStatus s) => t.T(s switch
    {
        StepStatus.Ok => "OK",
        StepStatus.Warning => "WARNING",
        StepStatus.Failed => "FAILED",
        StepStatus.Skipped => "SKIPPED",
        _ => "?",
    });

    /// <summary>Planned / applied changes: package, from, to, kind, dev.</summary>
    public static string ChangesTable(Translator t, IEnumerable<PackageChange> changes) => TextTable.Render(
        [t.T("Package"), t.T("Current"), t.T("Target"), t.T("Change"), t.T("Scope")],
        changes.Select(c => (IReadOnlyList<string>)[c.Name, c.From ?? "-", c.To ?? "-", KindText(t, c.Kind), Scope(t, c)]));

    /// <summary>Available versions (whatever the level): package, current, latest, what it would be, in scope?</summary>
    public static string AvailableTable(Translator t, UpdateLevel level, IEnumerable<OutdatedPackage> available) => TextTable.Render(
        [t.T("Package"), t.T("Current"), t.T("Latest"), t.T("Change"), t.T("In this level")],
        available.Where(a => a.Kind != ChangeKind.None).Select(a => (IReadOnlyList<string>)[a.Name, a.Current, a.Latest, KindText(t, a.Kind), InLevel(t, level, a.Kind)]));

    public static string InLevel(Translator t, UpdateLevel level, ChangeKind kind) =>
        kind == ChangeKind.Branch ? t.T(level == UpdateLevel.Major ? "yes" : "no (branch)")
        : Changes.RequiredLevel(kind) <= level && level != UpdateLevel.None ? t.T("yes") : t.F("needs {0}", Changes.RequiredLevel(kind).Title());

    private static string Scope(Translator t, PackageChange c) => (c.IsDirect ? t.T("direct") : t.T("transitive")) + (c.IsDev ? ", dev" : string.Empty);

    /// <summary>The block printed at the end of the log and at the top of the reports.</summary>
    public static string Summary(Translator t, DependencyRun r)
    {
        ArgumentNullException.ThrowIfNull(r);
        var sb = new StringBuilder();
        sb.Append(t.F("Result: {0}", StatusText(t, r.Status)));
        if (r.FailedStep is not null)
        {
            sb.Append(" - ").Append(t.F("failed at: {0}", t.T(r.FailedStep)));
        }
        sb.Append('\n').Append(t.F("Project: {0}", r.Project));
        sb.Append('\n').Append(t.F("Level: {0} ({1}){2}", r.Level.Title(), r.Level.Pattern(), r.DryRun ? " - " + t.T("review only") : string.Empty));
        sb.Append('\n').Append(t.F("Triggered by: {0}", r.Initiator));
        sb.Append('\n').Append(t.F("Changes: {0} (patch {1}, minor {2}, major {3}, other {4})", r.Changes.Count,
            r.Changes.Count(c => c.Kind == ChangeKind.Patch), r.Changes.Count(c => c.Kind == ChangeKind.Minor), r.Changes.Count(c => c.Kind == ChangeKind.Major),
            r.Changes.Count(c => c.Kind is not (ChangeKind.Patch or ChangeKind.Minor or ChangeKind.Major))));
        if (r.Status is RunStatus.Failed or RunStatus.Cancelled)
        {
            sb.Append('\n').Append(r.ProjectUntouched ? t.T("Dependency files: discarded, the project was not modified.") : t.T("Dependency files: restored from the backup of this run."));
        }
        else if (r.Applied)
        {
            sb.Append('\n').Append(t.T("Dependency files: composer.json and composer.lock updated in the project."));
        }
        if (r.Error is { Length: > 0 } e)
        {
            sb.Append('\n').Append(t.F("Error: {0}", e));
        }
        return sb.ToString();
    }

    public static string Markdown(Translator t, DependencyRun r)
    {
        ArgumentNullException.ThrowIfNull(r);
        var sb = new StringBuilder();
        sb.Append("## ").Append(AppInfo.Name).Append(": ").Append(t.F("{0} update of PHP dependencies", r.Level.Title())).Append(" - ").Append(StatusText(t, r.Status)).Append("\n\n");
        sb.Append("| | |\n|---|---|\n");
        void Row(string k, string v) => sb.Append("| ").Append(k).Append(" | ").Append(v.Replace("|", "\\|", StringComparison.Ordinal)).Append(" |\n");
        Row(t.T("Project"), "`" + r.Project + "`");
        Row(t.T("Level"), Inv.F("**{0}** ({1})", r.Level.Title(), r.Level.Pattern()) + (r.DryRun ? " - " + t.T("review only") : string.Empty));
        Row(t.T("Triggered by"), r.Initiator.ToString());
        Row(t.T("Started"), Inv.When(r.Started));
        Row(t.T("Duration"), Inv.Duration(r.Finished - r.Started));
        Row(t.T("Run"), "`" + r.Id + "`");
        if (r.FailedStep is not null)
        {
            Row(t.T("Failed at"), t.T(r.FailedStep));
        }
        if (r.Error is not null)
        {
            Row(t.T("Error"), r.Error);
        }
        sb.Append('\n');
        if (r.Rewrites.Count > 0)
        {
            sb.Append("### ").Append(t.T("Constraints raised (Major)")).Append("\n\n| ").Append(t.T("Package")).Append(" | ").Append(t.T("Before")).Append(" | ").Append(t.T("After")).Append(" |\n|---|---|---|\n");
            foreach (var w in r.Rewrites)
            {
                sb.Append(Inv.F("| {0}{1} | `{2}` | `{3}` |\n", w.Name, w.IsDev ? " (dev)" : string.Empty, w.From, w.To));
            }
            sb.Append('\n');
        }
        sb.Append("### ").Append(t.F("Changes ({0})", r.Changes.Count)).Append("\n\n");
        if (r.Changes.Count == 0)
        {
            sb.Append(t.T("No package changes.")).Append("\n\n");
        }
        else
        {
            sb.Append("| ").Append(t.T("Package")).Append(" | ").Append(t.T("Current")).Append(" | ").Append(t.T("Target")).Append(" | ").Append(t.T("Change")).Append(" | ").Append(t.T("Scope")).Append(" |\n|---|---|---|---|---|\n");
            foreach (var c in r.Changes)
            {
                sb.Append(Inv.F("| {0} | {1} | {2} | {3} | {4} |\n", c.Name, c.From ?? "-", c.To ?? "-", KindText(t, c.Kind), Scope(t, c)));
            }
            sb.Append('\n');
        }
        if (r.Violations.Count > 0)
        {
            sb.Append("### ").Append(t.T("Policy violations")).Append("\n\n");
            foreach (var v in r.Violations)
            {
                sb.Append(Inv.F("- {0} {1} -> {2}: {3}\n", v.Change.Name, v.Change.From ?? "-", v.Change.To ?? "-", t.F(v.Reason, r.Level.Title())));
            }
            sb.Append('\n');
        }
        sb.Append("### ").Append(t.T("Validation")).Append("\n\n| ").Append(t.T("Step")).Append(" | ").Append(t.T("Result")).Append(" | ").Append(t.T("Time")).Append(" | ").Append(t.T("Detail")).Append(" |\n|---|---|---|---|\n");
        foreach (var s in r.Steps)
        {
            sb.Append(Inv.F("| {0} | {1} | {2} | {3} |\n", t.T(s.Name), StepText(t, s.Status), Inv.Duration(TimeSpan.FromSeconds(s.Seconds)), s.Detail.Replace("\n", " ", StringComparison.Ordinal).Replace("|", "\\|", StringComparison.Ordinal)));
        }
        sb.Append('\n');
        if (r.AdvisoriesAfter.Count > 0 || r.AdvisoriesBefore.Count > 0)
        {
            sb.Append("### ").Append(t.T("Security advisories")).Append("\n\n");
            sb.Append(t.F("Before: {0}. After: {1}.", r.AdvisoriesBefore.Count, r.AdvisoriesAfter.Count)).Append("\n\n");
            foreach (var a in r.AdvisoriesAfter)
            {
                sb.Append(Inv.F("- **{0}** {1}: {2} {3}\n", a.Severity.ToString().ToLowerInvariant(), a.Package, a.Title, a.Cve ?? a.Id));
            }
            sb.Append('\n');
        }
        if (r.Warnings.Count > 0)
        {
            sb.Append("### ").Append(t.T("Warnings")).Append("\n\n");
            foreach (var w in r.Warnings)
            {
                sb.Append("- ").Append(w).Append('\n');
            }
            sb.Append('\n');
        }
        sb.Append("_").Append(t.F("Generated by {0} {1}.", AppInfo.Name, AppInfo.Version)).Append("_\n");
        return sb.ToString();
    }

    private static string H(string? s) => WebUtility.HtmlEncode(s ?? string.Empty);

    private static string Css => """
        body{font-family:"Segoe UI",Arial,sans-serif;color:#1f2937;margin:32px;max-width:1100px}
        h1{font-size:22px;margin:0}h2{font-size:16px;margin:28px 0 8px;border-bottom:1px solid #e1e5eb;padding-bottom:4px}
        .head{display:flex;gap:16px;align-items:center;margin-bottom:18px}.head img{width:56px;height:56px}
        .muted{color:#6b7280}table{border-collapse:collapse;width:100%;font-size:13px}th,td{border:1px solid #e1e5eb;padding:5px 8px;text-align:left;vertical-align:top}
        th{background:#f3f5f8}.kv td:first-child{width:220px;color:#6b7280}
        .badge{display:inline-block;padding:3px 10px;border-radius:12px;font-weight:600;font-size:13px}
        .ok{background:#e6f4ea;color:#1e7b34}.bad{background:#fdecee;color:#b00020}.warn{background:#fff4e0;color:#b36b00}.info{background:#eceefb;color:#4b4fc9}
        .major{color:#b00020;font-weight:600}.minor{color:#b36b00}.mono{font-family:Consolas,monospace}
        @media print{body{margin:12mm}}
        """;

    private static string Logo()
    {
        using var s = typeof(RunReports).Assembly.GetManifestResourceStream("PHPatcher.Core.logo.png");
        if (s is null)
        {
            return string.Empty;
        }
        using var m = new MemoryStream();
        s.CopyTo(m);
        return "<img alt=\"\" src=\"data:image/png;base64," + Convert.ToBase64String(m.ToArray()) + "\">";
    }

    private static string Badge(Translator t, RunStatus s) =>
        Inv.F("<span class=\"badge {0}\">{1}</span>", s switch
        {
            RunStatus.Succeeded or RunStatus.UpToDate => "ok",
            RunStatus.DryRun => "info",
            RunStatus.Cancelled => "warn",
            _ => "bad",
        }, H(StatusText(t, s)));

    private static string Open(Translator t, string title, RunStatus status, string subtitle) =>
        "<!DOCTYPE html><html lang=\"" + t.Language + "\"><head><meta charset=\"utf-8\"><title>" + H(title) + "</title><style>" + Css + "</style></head><body>"
        + "<div class=\"head\">" + Logo() + "<div><h1>" + H(title) + " " + Badge(t, status) + "</h1><div class=\"muted\">" + H(subtitle) + "</div></div></div>";

    private static string Close(Translator t) => "<p class=\"muted\">" + H(t.F("Generated by {0} {1}.", AppInfo.Name, AppInfo.Version)) + "</p></body></html>";

    public static string Html(Translator t, DependencyRun r)
    {
        ArgumentNullException.ThrowIfNull(r);
        var sb = new StringBuilder();
        sb.Append(Open(t, t.T("PHP dependency update record"), r.Status, r.Id));
        sb.Append("<table class=\"kv\">");
        void Kv(string k, string v) => sb.Append("<tr><td>").Append(H(k)).Append("</td><td>").Append(v).Append("</td></tr>");
        Kv(t.T("Project"), "<span class=\"mono\">" + H(r.Project) + "</span>");
        Kv(t.T("Level"), "<b>" + H(r.Level.Title()) + "</b> (" + H(r.Level.Pattern()) + ")" + (r.DryRun ? " - " + H(t.T("review only")) : string.Empty));
        Kv(t.T("Triggered by"), H(r.Initiator.ToString()));
        Kv(t.T("Started"), H(Inv.When(r.Started)));
        Kv(t.T("Duration"), H(Inv.Duration(r.Finished - r.Started)));
        Kv(t.T("PHP"), H(r.Php));
        Kv(t.T("Composer"), H(r.Composer));
        Kv(t.T("Isolation"), H(r.Isolation));
        Kv(t.T("Tests"), H(r.Tests));
        Kv(t.T("Audit fails on"), H(r.AuditFailOn.Code()));
        if (r.FailedStep is not null)
        {
            Kv(t.T("Failed at"), "<span class=\"major\">" + H(t.T(r.FailedStep)) + "</span>");
        }
        if (r.Error is not null)
        {
            Kv(t.T("Error"), H(r.Error));
        }
        Kv(t.T("Dependency files"), H(r.Applied ? t.T("updated in the project") : r.ProjectUntouched ? t.T("not modified") : t.T("restored from the backup of this run")));
        if (r.GitCommit is not null)
        {
            Kv(t.T("Commit"), H(r.GitCommit + (r.GitBranch is null ? string.Empty : " (" + r.GitBranch + ")")));
        }
        if (r.PullRequest is not null)
        {
            Kv(t.T("Pull request"), "<a href=\"" + H(r.PullRequest) + "\">" + H(r.PullRequest) + "</a>");
        }
        sb.Append("</table>");
        if (r.Rewrites.Count > 0)
        {
            sb.Append("<h2>").Append(H(t.T("Constraints raised (Major)"))).Append("</h2><table><tr><th>").Append(H(t.T("Package"))).Append("</th><th>").Append(H(t.T("Before"))).Append("</th><th>").Append(H(t.T("After"))).Append("</th></tr>");
            foreach (var w in r.Rewrites)
            {
                sb.Append("<tr><td>").Append(H(w.Name + (w.IsDev ? " (dev)" : string.Empty))).Append("</td><td class=\"mono\">").Append(H(w.From)).Append("</td><td class=\"mono\">").Append(H(w.To)).Append("</td></tr>");
            }
            sb.Append("</table>");
        }
        sb.Append("<h2>").Append(H(t.F("Changes ({0})", r.Changes.Count))).Append("</h2>");
        if (r.Changes.Count == 0)
        {
            sb.Append("<p class=\"muted\">").Append(H(t.T("No package changes."))).Append("</p>");
        }
        else
        {
            sb.Append("<table><tr><th>").Append(H(t.T("Package"))).Append("</th><th>").Append(H(t.T("Current"))).Append("</th><th>").Append(H(t.T("Target"))).Append("</th><th>").Append(H(t.T("Change"))).Append("</th><th>").Append(H(t.T("Scope"))).Append("</th></tr>");
            foreach (var c in r.Changes)
            {
                var css = c.Kind is ChangeKind.Major or ChangeKind.Downgrade ? "major" : c.Kind == ChangeKind.Minor ? "minor" : string.Empty;
                sb.Append("<tr><td>").Append(H(c.Name)).Append("</td><td class=\"mono\">").Append(H(c.From ?? "-")).Append("</td><td class=\"mono\">").Append(H(c.To ?? "-"))
                  .Append("</td><td class=\"").Append(css).Append("\">").Append(H(KindText(t, c.Kind))).Append("</td><td>").Append(H(Scope(t, c))).Append("</td></tr>");
            }
            sb.Append("</table>");
        }
        if (r.Violations.Count > 0)
        {
            sb.Append("<h2>").Append(H(t.T("Policy violations"))).Append("</h2><ul>");
            foreach (var v in r.Violations)
            {
                sb.Append("<li class=\"major\">").Append(H(Inv.F("{0} {1} -> {2}: ", v.Change.Name, v.Change.From ?? "-", v.Change.To ?? "-") + t.F(v.Reason, r.Level.Title()))).Append("</li>");
            }
            sb.Append("</ul>");
        }
        sb.Append("<h2>").Append(H(t.T("Validation"))).Append("</h2><table><tr><th>").Append(H(t.T("Step"))).Append("</th><th>").Append(H(t.T("Result"))).Append("</th><th>").Append(H(t.T("Time"))).Append("</th><th>").Append(H(t.T("Detail"))).Append("</th></tr>");
        foreach (var s in r.Steps)
        {
            var css = s.Status switch { StepStatus.Ok => "ok", StepStatus.Failed => "bad", StepStatus.Warning => "warn", _ => "info" };
            sb.Append("<tr><td>").Append(H(t.T(s.Name))).Append("</td><td><span class=\"badge ").Append(css).Append("\">").Append(H(StepText(t, s.Status))).Append("</span></td><td>")
              .Append(H(Inv.Duration(TimeSpan.FromSeconds(s.Seconds)))).Append("</td><td>").Append(H(s.Detail)).Append("</td></tr>");
        }
        sb.Append("</table>");
        if (r.AdvisoriesBefore.Count > 0 || r.AdvisoriesAfter.Count > 0)
        {
            sb.Append("<h2>").Append(H(t.T("Security advisories"))).Append("</h2><p>").Append(H(t.F("Before: {0}. After: {1}.", r.AdvisoriesBefore.Count, r.AdvisoriesAfter.Count))).Append("</p>");
            if (r.AdvisoriesAfter.Count > 0)
            {
                sb.Append("<table><tr><th>").Append(H(t.T("Severity"))).Append("</th><th>").Append(H(t.T("Package"))).Append("</th><th>").Append(H(t.T("Advisory"))).Append("</th></tr>");
                foreach (var a in r.AdvisoriesAfter)
                {
                    sb.Append("<tr><td>").Append(H(a.Severity.ToString().ToLowerInvariant())).Append("</td><td>").Append(H(a.Package)).Append("</td><td>")
                      .Append(a.Link is null ? H(a.Title) : "<a href=\"" + H(a.Link) + "\">" + H(a.Title) + "</a>").Append(' ').Append(H(a.Cve ?? string.Empty)).Append("</td></tr>");
                }
                sb.Append("</table>");
            }
        }
        if (r.Available.Any(a => a.Kind != ChangeKind.None))
        {
            sb.Append("<h2>").Append(H(t.T("Newest versions available (any level)"))).Append("</h2><table><tr><th>").Append(H(t.T("Package"))).Append("</th><th>").Append(H(t.T("Current"))).Append("</th><th>")
              .Append(H(t.T("Latest"))).Append("</th><th>").Append(H(t.T("Change"))).Append("</th><th>").Append(H(t.T("In this level"))).Append("</th></tr>");
            foreach (var a in r.Available.Where(a => a.Kind != ChangeKind.None))
            {
                sb.Append("<tr><td>").Append(H(a.Name)).Append("</td><td class=\"mono\">").Append(H(a.Current)).Append("</td><td class=\"mono\">").Append(H(a.Latest)).Append("</td><td>")
                  .Append(H(KindText(t, a.Kind))).Append("</td><td>").Append(H(InLevel(t, r.Level, a.Kind))).Append("</td></tr>");
            }
            sb.Append("</table>");
        }
        if (r.Frozen.Count > 0)
        {
            sb.Append("<h2>").Append(H(t.T("Kept frozen (branch versions)"))).Append("</h2><p class=\"mono\">").Append(H(string.Join(", ", r.Frozen))).Append("</p>");
        }
        if (r.Warnings.Count > 0)
        {
            sb.Append("<h2>").Append(H(t.T("Warnings"))).Append("</h2><ul>");
            foreach (var w in r.Warnings)
            {
                sb.Append("<li>").Append(H(w)).Append("</li>");
            }
            sb.Append("</ul>");
        }
        sb.Append(Close(t));
        return sb.ToString();
    }

    public static string Html(Translator t, PhpRun r)
    {
        ArgumentNullException.ThrowIfNull(r);
        var sb = new StringBuilder();
        sb.Append(Open(t, r.Action == "remove" ? t.T("PHP removal record") : t.T("PHP update record"), r.Status, r.Id));
        sb.Append("<table class=\"kv\">");
        void Kv(string k, string? v) => sb.Append("<tr><td>").Append(H(k)).Append("</td><td>").Append(H(v)).Append("</td></tr>");
        Kv(t.T("Folder"), r.Folder);
        Kv(t.T("Action"), t.T(r.Action));
        if (r.Action != "remove")
        {
            Kv(t.T("Level"), Inv.F("{0} ({1})", r.Level.Title(), r.Level.Pattern()));
        }
        Kv(t.T("Previous version"), r.From);
        if (r.To is not null)
        {
            Kv(t.T("New version"), r.To);
            Kv(t.T("Package"), r.Package);
            Kv("SHA-256", r.Sha256);
        }
        Kv(t.T("Backup"), r.Backup == BackupPolicy.Backup ? r.BackupFile ?? t.T("(not made)") : t.T("none, by the operator's decision"));
        Kv(t.T("Triggered by"), r.Initiator.ToString());
        Kv(t.T("Started"), Inv.When(r.Started));
        Kv(t.T("Duration"), Inv.Duration(r.Finished - r.Started));
        if (r.Error is not null)
        {
            Kv(t.T("Error"), r.Error);
        }
        if (r.StoppedProcesses.Count > 0)
        {
            Kv(t.T("Stopped processes"), string.Join(", ", r.StoppedProcesses));
        }
        if (r.PendingDeletes.Count > 0)
        {
            Kv(t.T("Deleted at the next restart"), string.Join(", ", r.PendingDeletes));
        }
        sb.Append("</table><h2>").Append(H(t.T("Steps"))).Append("</h2><table><tr><th>").Append(H(t.T("Step"))).Append("</th><th>").Append(H(t.T("Result"))).Append("</th><th>").Append(H(t.T("Detail"))).Append("</th></tr>");
        foreach (var s in r.Steps)
        {
            sb.Append("<tr><td>").Append(H(t.T(s.Name))).Append("</td><td>").Append(H(StepText(t, s.Status))).Append("</td><td>").Append(H(s.Detail)).Append("</td></tr>");
        }
        sb.Append("</table>");
        if (r.Warnings.Count > 0)
        {
            sb.Append("<h2>").Append(H(t.T("Warnings"))).Append("</h2><ul>");
            foreach (var w in r.Warnings)
            {
                sb.Append("<li>").Append(H(w)).Append("</li>");
            }
            sb.Append("</ul>");
        }
        sb.Append(Close(t));
        return sb.ToString();
    }
}
