namespace PHPatcher.Tests;

/// <summary>Folders of the repository, found from the test binaries.</summary>
internal static class RepoPaths
{
    public static string Root { get; } = Find();

    public static string Fixtures => Path.Combine(AppContext.BaseDirectory, "Fixtures");

    private static string Find()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !File.Exists(Path.Combine(d.FullName, "PHPatcher.slnx")))
        {
            d = d.Parent;
        }
        return d?.FullName ?? throw new InvalidOperationException("PHPatcher.slnx not found above " + AppContext.BaseDirectory);
    }

    /// <summary>A new empty folder for one test (deleted by the caller or left in the temp folder).</summary>
    public static string NewTemp(string name)
    {
        var p = Path.Combine(Path.GetTempPath(), "phpatcher-tests", name + "-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(p);
        return p;
    }
}
