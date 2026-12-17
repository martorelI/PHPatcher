using System.IO.Compression;
using System.Text;
using PHPatcher.Core.Runs;
using PHPatcher.Core.Settings;
using PHPatcher.Operations;
using PHPatcher.Operations.Composer;
using PHPatcher.Operations.Processes;

namespace PHPatcher.Tests.Integration;

/// <summary>
/// A PHP project and a local "artifact" Composer repository (zips), with packagist.org disabled: real Composer,
/// no network. Packages:
/// acme/alpha 1.0.0 1.0.1 1.0.2 1.1.0 1.2.0 2.0.0 (2.0.0 removes acme_alpha_hello(), a breaking change);
/// acme/beta 0.3.0 0.3.1 0.4.0 1.0.0; acme/gamma 1.0.0 1.0.1 1.1.0 (requires acme/beta &gt;=0.3).
/// The project requires alpha ^1.0 and gamma ^1.0 and is locked at alpha 1.0.0, beta 0.3.0, gamma 1.0.0.
/// </summary>
internal sealed class ComposerFixture
{
    public static bool Available { get; } = ToolLocator.FindPhp(null) is not null && ToolLocator.FindComposerPhar(null, Path.GetTempPath()) is not null;

    private ComposerFixture(string root)
    {
        Root = root;
        Repo = Path.Combine(root, "repo");
        Project = Path.Combine(root, "app");
        Data = Path.Combine(root, "data");
        Directory.CreateDirectory(Repo);
        Directory.CreateDirectory(Project);
    }

    public string Root { get; }

    public string Repo { get; }

    public string Project { get; }

    public string Data { get; }

    public DataPaths Paths => DataPaths.ForData(Data, Data);

    public static ComposerFixture Create(string name, bool usesHello = true, bool relativeRepo = false, string? extraScripts = null)
    {
        Environment.SetEnvironmentVariable("COMPOSER_ALLOW_SUPERUSER", "1");
        var f = new ComposerFixture(RepoPaths.NewTemp(name));
        foreach (var v in new[] { "1.0.0", "1.0.1", "1.0.2", "1.1.0", "1.2.0" })
        {
            f.Package("acme/alpha", v, "{}", "function acme_alpha_hello() { return 'hello " + v + "'; }");
        }
        f.Package("acme/alpha", "2.0.0", "{}", "function acme_alpha_greet() { return 'greet 2.0.0'; }");
        foreach (var v in new[] { "0.3.0", "0.3.1", "0.4.0", "1.0.0" })
        {
            f.Package("acme/beta", v, "{}", string.Empty);
        }
        foreach (var v in new[] { "1.0.0", "1.0.1", "1.1.0" })
        {
            f.Package("acme/gamma", v, "{\"acme/beta\": \">=0.3\"}", string.Empty);
        }
        var repoUrl = relativeRepo ? "../repo" : f.Repo.Replace("\\", "/", StringComparison.Ordinal);
        f.Write("composer.json", $$"""
            {
                "name": "test/app",
                "description": "PHPatcher test project",
                "license": "proprietary",
                "require": { "acme/alpha": "^1.0", "acme/gamma": "^1.0" },
                "repositories": [ { "type": "artifact", "url": "{{repoUrl}}" }, { "packagist.org": false } ],
                "minimum-stability": "stable",
                "scripts": { "test": "php tests/check.php"{{extraScripts ?? string.Empty}} }
            }
            """);
        f.Write("tests/check.php", usesHello
            ? "<?php require __DIR__ . '/../vendor/autoload.php'; echo acme_alpha_hello(), \"\\n\"; exit(0);\n"
            : "<?php require __DIR__ . '/../vendor/autoload.php'; echo \"no use of alpha\\n\"; exit(0);\n");
        var res = f.Composer("update", "--with=acme/alpha:1.0.0", "--with=acme/beta:0.3.0", "--with=acme/gamma:1.0.0", "--no-install", "--no-interaction", "--no-ansi");
        if (!res.Ok)
        {
            throw new InvalidOperationException("fixture lock failed:\n" + res.Output);
        }
        return f;
    }

    public void Write(string relative, string text)
    {
        var p = Path.Combine(Project, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllText(p, text.Replace("\r\n", "\n", StringComparison.Ordinal), new UTF8Encoding(false));
    }

    public void Package(string name, string version, string requireJson, string php)
    {
        var file = Path.Combine(Repo, name.Replace('/', '_') + "-" + version + ".zip");
        using var zip = ZipFile.Open(file, ZipArchiveMode.Create);
        void Entry(string n, string content)
        {
            using var w = new StreamWriter(zip.CreateEntry(n).Open(), new UTF8Encoding(false));
            w.Write(content);
        }
        Entry("composer.json", "{\"name\":\"" + name + "\",\"version\":\"" + version + "\",\"require\":" + requireJson + ",\"autoload\":{\"files\":[\"src.php\"]}}");
        Entry("src.php", "<?php\nfunction " + name.Replace('/', '_').Replace('-', '_') + "_version() { return '" + version + "'; }\n" + php + "\n");
    }

    public CommandResult Composer(params string[] args)
    {
        var host = new LocalHost(ToolLocator.FindPhp(null)!, ToolLocator.FindComposerPhar(null, Path.GetTempPath())!, new Dictionary<string, string?>());
        return new ProcessRunner().Run(host.Composer(args, Project, TimeSpan.FromMinutes(3)), null, CancellationToken.None);
    }

    public byte[] Bytes(string relative) => File.ReadAllBytes(Path.Combine(Project, relative));

    public Dictionary<string, string> Locked() =>
        PHPatcher.Core.Composer.LockFile.Read(Path.Combine(Project, "composer.lock")).Packages.Values.ToDictionary(p => p.Name, p => p.VersionText, StringComparer.Ordinal);

    public static Initiator Tester(bool scheduled = false) => new("tester", "tests", null, scheduled);

    /// <summary>Runs the pipeline; the log lines are collected for assertions.</summary>
    public (DependencyRun Run, List<string> Log) Run(DependencyOptions options, IDependencyUi? ui = null, IProcessRunner? runner = null)
    {
        var lines = new List<string>();
        using var log = new OperationLog(PHPatcher.Core.Localization.Translator.English, (_, l) => { lock (lines) { lines.Add(l); } });
        var r = new DependencyUpdate(Paths, log, runner ?? new ProcessRunner(), ui ?? new AcceptPlan()).Run(options, CancellationToken.None);
        return (r, lines);
    }

    public DependencyOptions Options(PHPatcher.Core.Versioning.UpdateLevel level) => new()
    {
        Project = Project,
        Initiator = Tester(),
        Level = level,
        ResolveTimeout = TimeSpan.FromMinutes(3),
        TestTimeout = TimeSpan.FromMinutes(2),
    };
}
