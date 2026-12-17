namespace PHPatcher.Core.Runs;

/// <summary>Who or what started a run (RF-06): the user, the mechanism and, in a pipeline, the run link.</summary>
public sealed record Initiator(string User, string Mechanism, string? Detail, bool Scheduled)
{
    public override string ToString() => Detail is null ? Inv.F("{0} ({1})", User, Mechanism) : Inv.F("{0} ({1}; {2})", User, Mechanism, Detail);

    /// <summary>
    /// Reads the pipeline variables (GitHub Actions, GitLab CI, Azure Pipelines, Jenkins) or, outside a pipeline,
    /// the user of the session. <paramref name="tool"/> is "window" or "CLI". A scheduled pipeline trigger marks
    /// the run as scheduled, which limits it to the Patch level (RNF-01).
    /// </summary>
    public static Initiator Detect(Func<string, string?> env, string tool, string? userOverride = null, bool scheduledFlag = false)
    {
        ArgumentNullException.ThrowIfNull(env);
        string? V(string name) => env(name) is { Length: > 0 } v ? v : null;
        string user;
        string mechanism;
        string? detail = null;
        var scheduled = scheduledFlag;
        if (Inv.Eq(V("GITHUB_ACTIONS"), "true"))
        {
            var evt = V("GITHUB_EVENT_NAME") ?? "?";
            user = V("GITHUB_TRIGGERING_ACTOR") ?? V("GITHUB_ACTOR") ?? "github-actions";
            mechanism = Inv.F("GitHub Actions, {0}", evt);
            if (V("GITHUB_SERVER_URL") is { } server && V("GITHUB_REPOSITORY") is { } repo && V("GITHUB_RUN_ID") is { } run)
            {
                detail = Inv.F("{0}/{1}/actions/runs/{2}", server, repo, run);
            }
            scheduled |= evt == "schedule";
        }
        else if (Inv.Eq(V("GITLAB_CI"), "true"))
        {
            var source = V("CI_PIPELINE_SOURCE") ?? "?";
            user = V("GITLAB_USER_LOGIN") ?? "gitlab-ci";
            mechanism = Inv.F("GitLab CI, {0}", source);
            detail = V("CI_PIPELINE_URL");
            scheduled |= source == "schedule";
        }
        else if (Inv.Eq(V("TF_BUILD"), "true"))
        {
            var reason = V("BUILD_REASON") ?? "?";
            user = V("BUILD_REQUESTEDFOR") ?? "azure-pipelines";
            mechanism = Inv.F("Azure Pipelines, {0}", reason);
            detail = V("BUILD_BUILDURI");
            scheduled |= Inv.Eq(reason, "Schedule");
        }
        else if (V("JENKINS_URL") is not null)
        {
            user = V("BUILD_USER_ID") ?? V("BUILD_USER") ?? "jenkins";
            mechanism = "Jenkins";
            detail = V("BUILD_URL");
        }
        else
        {
            var name = V("USERNAME") ?? V("USER") ?? Environment.UserName;
            user = V("USERDOMAIN") is { } domain && !Inv.Eq(domain, V("COMPUTERNAME")) ? domain + "\\" + name : name;
            mechanism = Inv.F("PHPatcher {0}", tool);
        }
        if (userOverride is { Length: > 0 } u)
        {
            user = u.Trim();
        }
        if (scheduled)
        {
            mechanism += ", scheduled";
        }
        return new Initiator(user, mechanism, detail, scheduled);
    }
}
