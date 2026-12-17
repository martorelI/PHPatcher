namespace PHPatcher.Operations.Processes;

/// <summary>Finds php, composer.phar, git, gh and docker: the configured path first, then the PATH.</summary>
public static class ToolLocator
{
    /// <summary>The full path of a program on the PATH (with the PATHEXT extensions on Windows), or null.</summary>
    public static string? FindOnPath(string name, string? pathVariable = null)
    {
        var path = pathVariable ?? Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        string[] exts = OperatingSystem.IsWindows() && !Path.HasExtension(name)
            ? [.. (Environment.GetEnvironmentVariable("PATHEXT") ?? ".COM;.EXE;.BAT;.CMD").Split(';', StringSplitOptions.RemoveEmptyEntries)]
            : [string.Empty];
        foreach (var dir in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            foreach (var ext in exts)
            {
                try
                {
                    var candidate = Path.Combine(dir.Trim('"'), name + ext);
                    if (File.Exists(candidate))
                    {
                        return candidate;
                    }
                }
                catch (ArgumentException)
                {
                }
            }
        }
        return null;
    }

    /// <summary>The php to run Composer and the tests: the configured one or "php" on the PATH.</summary>
    public static string? FindPhp(string? configured)
    {
        if (!string.IsNullOrWhiteSpace(configured))
        {
            var c = configured.Trim().Trim('"');
            if (Directory.Exists(c))
            {
                c = Path.Combine(c, OperatingSystem.IsWindows() ? "php.exe" : "php");
            }
            return File.Exists(c) ? Path.GetFullPath(c) : null;
        }
        return FindOnPath("php");
    }

    /// <summary>
    /// composer.phar: the configured file (a .phar, a "composer" phar with a shebang, or composer.bat next to its
    /// composer.phar), then the PATH, then the copy downloaded into Tools. Always run as "php composer.phar".
    /// </summary>
    public static string? FindComposerPhar(string? configured, string toolsFolder)
    {
        if (!string.IsNullOrWhiteSpace(configured))
        {
            return AsPhar(configured.Trim().Trim('"'));
        }
        foreach (var name in new[] { "composer.phar", "composer.bat", "composer" })
        {
            if (FindOnPath(name) is { } found && AsPhar(found) is { } phar)
            {
                return phar;
            }
        }
        var tools = Path.Combine(toolsFolder, "composer.phar");
        return File.Exists(tools) ? tools : null;
    }

    private static string? AsPhar(string file)
    {
        if (!File.Exists(file))
        {
            return null;
        }
        var ext = Path.GetExtension(file);
        if (ext.Equals(".phar", StringComparison.OrdinalIgnoreCase))
        {
            return Path.GetFullPath(file);
        }
        if (ext.Equals(".bat", StringComparison.OrdinalIgnoreCase) || ext.Equals(".cmd", StringComparison.OrdinalIgnoreCase) || ext.Length == 0)
        {
            var sibling = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(file))!, "composer.phar");
            if (File.Exists(sibling))
            {
                return sibling;
            }
        }
        if (ext.Length == 0 && LooksLikePhar(file))
        {
            return Path.GetFullPath(file);
        }
        return null;
    }

    /// <summary>The Linux "composer" is the phar itself with "#!/usr/bin/env php" on the first line.</summary>
    private static bool LooksLikePhar(string file)
    {
        try
        {
            using var s = File.OpenRead(file);
            var buffer = new byte[64];
            var n = s.Read(buffer, 0, buffer.Length);
            var head = System.Text.Encoding.ASCII.GetString(buffer, 0, n);
            return head.StartsWith("#!", StringComparison.Ordinal) && head.Contains("php", StringComparison.Ordinal);
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }
}
