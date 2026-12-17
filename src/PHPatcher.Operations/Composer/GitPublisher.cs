using System.Text;
using PHPatcher.Core;
using PHPatcher.Core.Reports;
using PHPatcher.Core.Runs;
using PHPatcher.Core.Versioning;
using PHPatcher.Operations.Processes;

namespace PHPatcher.Operations.Composer;

/// <summary>
/// RF-06 in Git: commits only composer.json and composer.lock (other changes of the working copy are left alone),
/// on the current branch or on a new "phpatcher/&lt;level&gt;-&lt;date&gt;" branch, optionally pushes it and opens a pull
/// request with the GitHub CLI. Problems here never undo the update: they are reported as warnings.
/// </summary>
internal sealed class GitPublisher(IProcessRunner runner, OperationLog log, Func<DateTimeOffset> now)
{
    private static readonly TimeSpan Limit = TimeSpan.FromMinutes(3);

    public (StepStatus Status, string Detail) Publish(string project, DependencyRun r, DependencyOptions o, string bodyFile, CancellationToken ct)
    {
        var t = log.T;
        var git = ToolLocator.FindOnPath("git");
        if (git is null)
        {
            return Warn(r, t.T("Git was not found on the PATH: no commit was made."));
        }
        CommandResult G(params string[] args)
        {
            var spec = new CommandSpec(git, args, project, Limit) { Environment = new Dictionary<string, string?> { ["GIT_TERMINAL_PROMPT"] = "0" } };
            log.Text(LogKind.Info, "$ " + spec.Display);
            return runner.Run(spec, log.Detail, ct);
        }
        if (!G("rev-parse", "--is-inside-work-tree").Ok)
        {
            return Warn(r, t.T("The project is not a Git repository: no commit was made."));
        }
        var baseBranch = G("rev-parse", "--abbrev-ref", "HEAD").StdOut.Trim();
        var branch = baseBranch;
        if (o.Git == GitMode.NewBranch)
        {
            branch = Inv.F("phpatcher/{0}-{1}", r.Level.Code(), now().ToString("yyyyMMdd-HHmmss", Inv.Culture));
            var sw = G("switch", "-c", branch);
            if (!sw.Ok && !G("checkout", "-b", branch).Ok)
            {
                return Warn(r, t.F("The branch {0} could not be created: no commit was made.", branch));
            }
        }
        var identity = new List<string>();
        if (G("config", "user.email").StdOut.Trim().Length == 0)
        {
            identity.AddRange(["-c", "user.name=" + AppInfo.Name, "-c", "user.email=phpatcher@localhost"]);
        }
        G("add", "--", "composer.json", "composer.lock");
        var subject = Inv.F("chore(deps): composer {0} update ({1} packages)", r.Level.Code(), r.Changes.Count);
        var body = new StringBuilder();
        foreach (var c in r.Changes)
        {
            body.Append(Inv.F("- {0} {1} -> {2} ({3})\n", c.Name, c.From ?? "-", c.To ?? "-", c.Kind.Code()));
        }
        body.Append('\n').Append(Inv.F("PHPatcher-Level: {0}\nPHPatcher-Triggered-By: {1}\nPHPatcher-Run: {2}\n", r.Level.Code(), r.Initiator, r.Id));
        var commit = G([.. identity, "commit", "-m", subject, "-m", body.ToString(), "--", "composer.json", "composer.lock"]);
        if (!commit.Ok)
        {
            return Warn(r, t.F("git commit failed: {0}", commit.Tail(3).Replace('\n', ' ')));
        }
        r.GitBranch = branch;
        r.GitCommit = G("rev-parse", "--short", "HEAD").StdOut.Trim();
        var detail = t.F("commit {0} on {1}", r.GitCommit, branch);
        if (!o.Push)
        {
            return (StepStatus.Ok, detail);
        }
        var push = G("push", "-u", "origin", branch);
        if (!push.Ok)
        {
            return Warn(r, detail + "; " + t.F("git push failed: {0}", push.Tail(3).Replace('\n', ' ')));
        }
        detail += "; " + t.T("pushed");
        if (!o.PullRequest || o.Git != GitMode.NewBranch)
        {
            return (StepStatus.Ok, detail);
        }
        var gh = ToolLocator.FindOnPath("gh");
        if (gh is null)
        {
            return Warn(r, detail + "; " + t.T("the GitHub CLI (gh) was not found: no pull request was opened."));
        }
        File.WriteAllText(bodyFile, RunReports.Markdown(t, r), new UTF8Encoding(false));
        var prSpec = new CommandSpec(gh, ["pr", "create", "--base", baseBranch, "--head", branch, "--title", subject, "--body-file", bodyFile], project, Limit);
        log.Text(LogKind.Info, "$ " + prSpec.Display);
        var pr = runner.Run(prSpec, log.Detail, ct);
        if (!pr.Ok)
        {
            return Warn(r, detail + "; " + t.F("gh pr create failed: {0}", pr.Tail(3).Replace('\n', ' ')));
        }
        r.PullRequest = pr.StdOut.Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.StartsWith("https://", StringComparison.Ordinal));
        return (StepStatus.Ok, detail + "; " + t.F("pull request {0}", r.PullRequest ?? "?"));
    }

    private static (StepStatus, string) Warn(DependencyRun r, string text)
    {
        r.Warnings.Add(text);
        return (StepStatus.Warning, text);
    }
}
