using PHPatcher.Core;

namespace PHPatcher.Operations.Processes;

/// <summary>Where Composer, PHP and the tests run: on this machine or inside a container (RNF-02).</summary>
public interface IExecutionHost
{
    string Description { get; }

    CommandSpec Composer(IEnumerable<string> args, string folder, TimeSpan timeout, IReadOnlyDictionary<string, string>? env = null);

    CommandSpec Php(IEnumerable<string> args, string folder, TimeSpan timeout, IReadOnlyDictionary<string, string>? env = null);

    CommandSpec Shell(string commandLine, string folder, TimeSpan timeout, IReadOnlyDictionary<string, string>? env = null);
}

/// <summary>
/// This machine: "php composer.phar ...". The Composer cache can point to a clean folder of the run, and every
/// command is non-interactive with Composer's own process time-out aligned to ours.
/// </summary>
public sealed class LocalHost(string php, string composerPhar, IReadOnlyDictionary<string, string?> baseEnv) : IExecutionHost
{
    public string Php => php;

    public string ComposerPhar => composerPhar;

    public string Description => Inv.F("local ({0})", php);

    private Dictionary<string, string?> Env(TimeSpan timeout, IReadOnlyDictionary<string, string>? extra)
    {
        var d = new Dictionary<string, string?>(baseEnv, StringComparer.Ordinal)
        {
            ["COMPOSER_NO_INTERACTION"] = "1",
            ["COMPOSER_PROCESS_TIMEOUT"] = Inv.S((long)Math.Ceiling(timeout.TotalSeconds)),
            ["COMPOSER_DISABLE_XDEBUG_WARN"] = "1",
        };
        foreach (var (k, v) in extra ?? new Dictionary<string, string>())
        {
            d[k] = v;
        }
        return d;
    }

    public CommandSpec Composer(IEnumerable<string> args, string folder, TimeSpan timeout, IReadOnlyDictionary<string, string>? env = null) =>
        new(php, [composerPhar, .. args], folder, timeout) { Environment = Env(timeout, env) };

    CommandSpec IExecutionHost.Php(IEnumerable<string> args, string folder, TimeSpan timeout, IReadOnlyDictionary<string, string>? env) =>
        new(php, [.. args], folder, timeout) { Environment = Env(timeout, env) };

    public CommandSpec Shell(string commandLine, string folder, TimeSpan timeout, IReadOnlyDictionary<string, string>? env = null) =>
        OperatingSystem.IsWindows()
            ? new CommandSpec(Environment.GetEnvironmentVariable("ComSpec") ?? "cmd.exe", ["/d", "/s", "/c", commandLine], folder, timeout) { Environment = Env(timeout, env) }
            : new CommandSpec("/bin/sh", ["-c", commandLine], folder, timeout) { Environment = Env(timeout, env) };
}

/// <summary>
/// A container per command ("docker run --rm"): the folder is mounted on /app and the run's Composer cache on
/// /tmp/composer-cache. On Linux the container runs with this user so the files stay ours. COMPOSER_AUTH is
/// passed through for private repositories.
/// </summary>
public sealed class DockerHost(string docker, string image, string? cacheFolder) : IExecutionHost
{
    public string Description => Inv.F("docker ({0})", image);

    private List<string> Run(string folder, TimeSpan timeout, IReadOnlyDictionary<string, string>? env)
    {
        var a = new List<string> { "run", "--rm", "-v", folder + ":/app", "-w", "/app", "-e", "COMPOSER_NO_INTERACTION=1",
            "-e", "COMPOSER_PROCESS_TIMEOUT=" + Inv.S((long)Math.Ceiling(timeout.TotalSeconds)) };
        if (cacheFolder is not null)
        {
            a.AddRange(["-v", cacheFolder + ":/tmp/composer-cache", "-e", "COMPOSER_CACHE_DIR=/tmp/composer-cache"]);
        }
        if (NativeMethods.UnixUser() is { } user)
        {
            a.AddRange(["--user", user, "-e", "HOME=/tmp", "-e", "COMPOSER_HOME=/tmp/composer-home"]);
        }
        if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("COMPOSER_AUTH")))
        {
            a.AddRange(["-e", "COMPOSER_AUTH"]);
        }
        foreach (var (k, v) in env ?? new Dictionary<string, string>())
        {
            a.AddRange(["-e", k + "=" + v]);
        }
        a.Add(image);
        return a;
    }

    public CommandSpec Composer(IEnumerable<string> args, string folder, TimeSpan timeout, IReadOnlyDictionary<string, string>? env = null) =>
        new(docker, [.. Run(folder, timeout, env), "composer", .. args], folder, timeout);

    public CommandSpec Php(IEnumerable<string> args, string folder, TimeSpan timeout, IReadOnlyDictionary<string, string>? env = null) =>
        new(docker, [.. Run(folder, timeout, env), "php", .. args], folder, timeout);

    public CommandSpec Shell(string commandLine, string folder, TimeSpan timeout, IReadOnlyDictionary<string, string>? env = null) =>
        new(docker, [.. Run(folder, timeout, env), "sh", "-c", commandLine], folder, timeout);
}
