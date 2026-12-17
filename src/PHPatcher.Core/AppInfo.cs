namespace PHPatcher.Core;

/// <summary>Product identity shown in the window, the About section, the CLI and the records.</summary>
public static class AppInfo
{
    public const string Name = "PHPatcher";
    public const string Author = "José Martorell";
    public const string SupportEmail = "support@martorell.mx";

    /// <summary>Where the source code is published (GPL-3.0: the source must be available to whoever gets the program).</summary>
    public const string Repository = "https://github.com/martorelI/PHPatcher";

    public const string LicenseUrl = "https://www.gnu.org/licenses/gpl-3.0.html";

    /// <summary>Shown in the records and About; keep it equal to VersionPrefix in Directory.Build.props (a test checks it).</summary>
    public const string Version = "0.1.0";
}
