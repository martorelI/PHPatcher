namespace PHPatcher.Core.Composer;

/// <summary>How the test suite is started: a Composer script, a PHP script (vendor/bin/...) or a shell line.</summary>
public enum TestCommandKind
{
    ComposerScript,
    PhpScript,
    Shell,
}

/// <summary>What to do about the test suite (RF-04.3).</summary>
public enum TestMode
{
    /// <summary>Detect it; if the project has none, the build fails (configure a command or skip on purpose).</summary>
    Auto,
    Custom,

    /// <summary>Not recommended: the update is validated without tests (the record says so).</summary>
    Skip,
}

public sealed record TestCommand(TestCommandKind Kind, IReadOnlyList<string> Args, string Display)
{
    /// <summary>
    /// Detection order: the "test" Composer script, Pest, PHPUnit, Codeception. Called on the workspace after
    /// "composer install" (vendor/bin exists then). Null if there is nothing to run.
    /// </summary>
    public static TestCommand? Detect(ComposerJson json, Func<string, bool> fileExists)
    {
        ArgumentNullException.ThrowIfNull(json);
        ArgumentNullException.ThrowIfNull(fileExists);
        if (json.Scripts.Contains("test"))
        {
            return new TestCommand(TestCommandKind.ComposerScript, ["test"], "composer test");
        }
        foreach (var (bin, extra) in new[] { ("vendor/bin/pest", Array.Empty<string>()), ("vendor/bin/phpunit", []), ("vendor/bin/codecept", ["run"]) })
        {
            if (fileExists(bin))
            {
                return new TestCommand(TestCommandKind.PhpScript, [bin, .. extra], string.Join(' ', ["php", bin, .. extra]));
            }
        }
        return null;
    }

    public static TestCommand Custom(string commandLine) => new(TestCommandKind.Shell, [commandLine.Trim()], commandLine.Trim());

    public static string Code(TestMode mode) => mode switch
    {
        TestMode.Auto => "auto",
        TestMode.Custom => "custom",
        TestMode.Skip => "skip",
        _ => throw new ArgumentOutOfRangeException(nameof(mode)),
    };
}
