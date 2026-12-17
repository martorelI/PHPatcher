namespace PHPatcher.Cli;

/// <summary>
/// Command line: words first ("deps", "php update"), then options "--name value", "--name=value" or flags. An
/// option may be repeated (--folder). Unknown options are errors, so a typo never runs a different update.
/// </summary>
internal sealed class CliArgs
{
    private static readonly HashSet<string> Flags = new(StringComparer.Ordinal)
    {
        "dry-run", "scheduled", "yes", "docker", "keep-cache", "no-install", "push", "pr", "verbose", "keep-workspace",
        "no-backup", "stop-processes", "check", "help", "version",
    };

    private static readonly HashSet<string> Valued = new(StringComparer.Ordinal)
    {
        "project", "level", "tests", "audit-fail-on", "docker-image", "commit", "resolve-timeout", "test-timeout", "php", "composer",
        "triggered-by", "data", "lang", "folder",
    };

    public List<string> Words { get; } = [];

    public Dictionary<string, List<string>> Options { get; } = new(StringComparer.Ordinal);

    public List<string> Errors { get; } = [];

    public static CliArgs Parse(IReadOnlyList<string> args)
    {
        var a = new CliArgs();
        for (var i = 0; i < args.Count; i++)
        {
            var arg = args[i];
            if (arg is "-h" or "/?")
            {
                arg = "--help";
            }
            if (!arg.StartsWith("--", StringComparison.Ordinal))
            {
                if (a.Options.Count > 0)
                {
                    a.Errors.Add("Unexpected argument: " + arg);
                }
                else
                {
                    a.Words.Add(arg.ToLowerInvariant());
                }
                continue;
            }
            var name = arg[2..];
            string? value = null;
            var eq = name.IndexOf('=', StringComparison.Ordinal);
            if (eq > 0)
            {
                value = name[(eq + 1)..];
                name = name[..eq];
            }
            if (Flags.Contains(name))
            {
                if (value is not null)
                {
                    a.Errors.Add("--" + name + " takes no value");
                }
                a.Add(name, "true");
            }
            else if (Valued.Contains(name))
            {
                if (value is null)
                {
                    if (i + 1 >= args.Count)
                    {
                        a.Errors.Add("--" + name + " needs a value");
                        continue;
                    }
                    value = args[++i];
                }
                a.Add(name, value);
            }
            else
            {
                a.Errors.Add("Unknown option: --" + name);
            }
        }
        return a;
    }

    private void Add(string name, string value)
    {
        if (!Options.TryGetValue(name, out var list))
        {
            Options[name] = list = [];
        }
        list.Add(value);
    }

    public bool Flag(string name) => Options.ContainsKey(name);

    public string? Value(string name) => Options.TryGetValue(name, out var l) ? l[^1] : null;

    public IReadOnlyList<string> Values(string name) => Options.TryGetValue(name, out var l) ? l : [];
}
