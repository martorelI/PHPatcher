using PHPatcher.Core.Php;
using PHPatcher.Core.Versioning;

namespace PHPatcher.Tests.Unit;

public class PhpTests
{
    private static readonly PhpReleaseCatalog Catalog = PhpReleaseCatalog.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "releases.json")));

    private static PackageVersion V(string s) => PackageVersion.Parse(s);

    [Fact]
    public void Reads_releases_json_and_ignores_unsafe_paths()
    {
        Assert.Equal(["7.4", "8.1", "8.3", "8.4", "8.6"], Catalog.Branches.Select(b => b.Branch));
        var b83 = Catalog.Branches.Single(b => b.Branch == "8.3");
        Assert.Equal(V("8.3.38"), b83.Version);
        Assert.DoesNotContain(b83.Packages, p => p.ZipFile.Contains("..", StringComparison.Ordinal));
        Assert.All(Catalog.Branches.SelectMany(b => b.Packages), p => Assert.Equal(64, p.Sha256.Length));
    }

    [Fact]
    public void Patch_stays_in_the_branch()
    {
        var (t, reason) = Catalog.Pick(V("8.3.4"), new PhpBuild(false, "x64", "vs16"), UpdateLevel.Patch);
        Assert.Null(reason);
        Assert.Equal(V("8.3.38"), t!.Version);
        Assert.Equal("nts-vs16-x64", t.Package.Key);
        Assert.False(t.BranchChanged);
        Assert.False(t.CompilerChanged);
    }

    [Fact]
    public void Minor_stays_in_the_major_and_reports_the_compiler_change()
    {
        var (t, _) = Catalog.Pick(V("8.1.2"), new PhpBuild(true, "x64", "vs16"), UpdateLevel.Minor);
        Assert.Equal(V("8.6.1"), t!.Version);
        Assert.True(t.Package.ThreadSafe);
        Assert.Equal("vs18", t.Package.Compiler);
        Assert.True(t.BranchChanged);
        Assert.True(t.CompilerChanged);
    }

    [Fact]
    public void Major_takes_the_newest_branch()
    {
        var (t, _) = Catalog.Pick(V("7.4.10"), new PhpBuild(false, "x64", "vc15"), UpdateLevel.Major);
        Assert.Equal(V("8.6.1"), t!.Version);
        var (minor, reason) = Catalog.Pick(V("7.4.10"), new PhpBuild(false, "x64", "vc15"), UpdateLevel.Minor);
        Assert.Equal(V("7.4.33"), minor!.Version);
        Assert.Null(reason);
    }

    [Fact]
    public void No_target_explains_why()
    {
        Assert.Equal("Level None: nothing is changed.", Catalog.Pick(V("8.3.4"), new PhpBuild(false, "x64", "vs16"), UpdateLevel.None).Reason);
        Assert.Equal("Already the newest version for this level.", Catalog.Pick(V("8.3.38"), new PhpBuild(false, "x64", "vs16"), UpdateLevel.Patch).Reason);
        Assert.Contains("does not publish the branch", Catalog.Pick(V("8.2.10"), new PhpBuild(false, "x64", "vs16"), UpdateLevel.Patch).Reason, StringComparison.Ordinal);
        Assert.Contains("No release for this build", Catalog.Pick(V("8.2.10"), new PhpBuild(false, "arm64", null), UpdateLevel.Major).Reason, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("8.4", "2026-12-17", SupportStatus.Active)]
    [InlineData("8.3", "2026-12-17", SupportStatus.SecurityOnly)]
    [InlineData("8.2", "2026-12-31", SupportStatus.SecurityOnly)]
    [InlineData("8.2", "2027-01-01", SupportStatus.EndOfLife)]
    [InlineData("8.1", "2026-12-17", SupportStatus.EndOfLife)]
    [InlineData("7.2", "2026-12-17", SupportStatus.EndOfLife)]
    [InlineData("9.0", "2026-12-17", SupportStatus.Active)]
    [InlineData("x", "2026-12-17", SupportStatus.Unknown)]
    public void Support_status(string branch, string today, SupportStatus expected) =>
        Assert.Equal(expected, PhpSupport.For(branch, DateOnly.Parse(today, System.Globalization.CultureInfo.InvariantCulture)).Status);

    [Fact]
    public void Reads_the_probe_and_the_version_line()
    {
        var p = PhpProbe.ParseProbe("Deprecated: something\n8.3.6|1|64|Windows\n");
        Assert.Equal((V("8.3.6"), true, "x64"), p!.Value);
        Assert.Equal("x86", PhpProbe.ParseProbe("7.4.33|0|32|Windows")!.Value.Architecture);
        Assert.Null(PhpProbe.ParseProbe("garbage"));
        Assert.Equal("vs16", PhpProbe.CompilerFromVersionLine("PHP 8.2.12 (cli) (built: Oct 24 2023) (ZTS Visual C++ 2019 x64)"));
        Assert.Equal("vs17", PhpProbe.CompilerFromVersionLine("(NTS Visual C++ 2022 x64)"));
        Assert.Equal("vc15", PhpProbe.CompilerFromVersionLine("(NTS Visual C++ 2017 x64)"));
        Assert.Null(PhpProbe.CompilerFromVersionLine("PHP 8.3.6 (cli) (NTS)"));
        Assert.Equal(V("8.2.12"), PhpProbe.VersionFromFolderName(@"C:\wamp64\bin\php\php8.2.12"));
        Assert.Equal(V("8.3.4"), PhpProbe.VersionFromFolderName(@"C:\php-8.3.4-nts-Win32-vs16-x64\"));
        Assert.Null(PhpProbe.VersionFromFolderName(@"C:\php"));
    }

    [Theory]
    [InlineData((ushort)0x8664, "x64")]
    [InlineData((ushort)0x014C, "x86")]
    [InlineData((ushort)0xAA64, "arm64")]
    [InlineData((ushort)0x1234, null)]
    public void Reads_the_architecture_of_php_exe(ushort machine, string? expected)
    {
        var header = new byte[0x100];
        header[0] = (byte)'M';
        header[1] = (byte)'Z';
        BitConverter.GetBytes(0x80).CopyTo(header, 0x3C);
        header[0x80] = (byte)'P';
        header[0x81] = (byte)'E';
        BitConverter.GetBytes(machine).CopyTo(header, 0x84);
        Assert.Equal(expected, PhpProbe.PeArchitecture(header));
        Assert.Null(PhpProbe.PeArchitecture(new byte[10]));
    }

    [Theory]
    [InlineData(@"C:\xampp\php", PhpManager.Xampp)]
    [InlineData(@"C:\wamp64\bin\php\php8.2.12", PhpManager.WampServer)]
    [InlineData(@"C:\laragon\bin\php\php-8.3.4-Win32-vs16-x64", PhpManager.Laragon)]
    [InlineData(@"C:\Users\ana\scoop\apps\php\current", PhpManager.Scoop)]
    [InlineData(@"C:\tools\php83", PhpManager.Chocolatey)]
    [InlineData(@"C:\Users\ana\.config\herd\bin\php83", PhpManager.Herd)]
    [InlineData(@"C:\Program Files\IIS Express\PHP\v8.3", PhpManager.IisExpress)]
    [InlineData("/usr/bin", PhpManager.System)]
    [InlineData(@"C:\php", PhpManager.Standalone)]
    public void Knows_who_manages_a_folder(string folder, PhpManager expected) => Assert.Equal(expected, PhpLocations.ManagerOf(folder));

    [Fact]
    public void Managed_installations_carry_a_warning()
    {
        Assert.Null(PhpLocations.ManagerWarning(PhpManager.Standalone));
        Assert.NotNull(PhpLocations.ManagerWarning(PhpManager.Scoop));
        Assert.NotNull(PhpLocations.ManagerWarning(PhpManager.Xampp));
    }

    [Fact]
    public void Windows_spots_cover_every_drive_and_stack()
    {
        var spots = PhpLocations.WindowsSpots(["C:\\", "D:\\"], n => n switch
        {
            "ProgramFiles" => @"C:\Program Files",
            "USERPROFILE" => @"C:\Users\ana",
            _ => null,
        });
        var folders = spots.Select(s => s.Folder).ToList();
        Assert.Contains(@"C:\xampp\php", folders);
        Assert.Contains(@"D:\wamp64\bin\php", folders);
        Assert.Contains(@"C:\Users\ana\scoop\apps", folders);
        Assert.Contains(@"C:\Program Files\IIS Express\PHP", folders);
    }

    [Fact]
    public void Reads_the_php_folders_of_iis()
    {
        const string config = """
            <configuration><system.webServer><fastCgi>
              <application fullPath="C:\PHP\8.3\php-cgi.exe" maxInstances="4" />
              <application fullPath="C:\PHP\8.3\php-cgi.exe" arguments="-d x=1" />
              <application fullPath="C:\Python\python.exe" />
              <application fullPath="C:/php82/php-cgi.exe" />
            </fastCgi></system.webServer></configuration>
            """;
        Assert.Equal([@"C:\PHP\8.3", @"C:\php82"], PhpLocations.IisPhpFolders(config).Select(f => f.Replace('/', '\\')));
        Assert.Empty(PhpLocations.IisPhpFolders("not xml"));
    }

    [Fact]
    public void Carries_configuration_and_holds_back_third_party_extensions_across_branches()
    {
        string[] current = ["php.exe", "php.ini", "ext/php_curl.dll", "ext/php_xdebug.dll", "extras/ssl/cacert.pem", "wampserver.conf"];
        string[] incoming = ["php.exe", "php.ini-production", "ext/php_curl.dll", "extras/ssl/openssl.cnf"];
        var same = FolderMerge.Plan(current, incoming, sameBranch: true);
        Assert.Equal(["ext/php_xdebug.dll", "extras/ssl/cacert.pem", "php.ini", "wampserver.conf"], same.Carry);
        Assert.Empty(same.ThirdPartyExtensions);
        var other = FolderMerge.Plan(current, incoming, sameBranch: false);
        Assert.Equal(["extras/ssl/cacert.pem", "php.ini", "wampserver.conf"], other.Carry);
        Assert.Equal(["ext/php_xdebug.dll"], other.ThirdPartyExtensions);
        Assert.Equal(["php.ini"], FolderMerge.Plan([@"\php.ini", @"PHP.EXE"], ["php.exe"], true).Carry);
    }
}
