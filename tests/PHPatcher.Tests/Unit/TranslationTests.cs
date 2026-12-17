using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using PHPatcher.Core;
using PHPatcher.Core.Composer;
using PHPatcher.Core.Localization;
using PHPatcher.Core.Php;
using PHPatcher.Core.Reports;
using PHPatcher.Core.Runs;
using PHPatcher.Core.Versioning;

namespace PHPatcher.Tests.Unit;

/// <summary>Every text the program shows has its Spanish version, with the same placeholders.</summary>
public partial class TranslationTests
{
    /// <summary>Texts that are the same in both languages (product names and pure formats).</summary>
    private static readonly HashSet<string> SameInBothLanguages = new(StringComparer.Ordinal)
    {
        "PHP", "Composer", "Git", "Error", "OK", "{0} {1} - {2}", "{0}: {1}", "{0}: {1} ({2} -> {3})",
    };

    [GeneratedRegex("""(?<!Inv\.)\b(?:S|F|T|Info|Ok|Warn|Error|Step|Fail|Skip|UsageError|Require)\(\s*(?:[a-z]\w*,\s*){0,2}"((?:[^"\\\n]|\\.)*)"(?!\s*\+)""")]
    private static partial Regex TextCall();

    [GeneratedRegex(@"\{(\d+)(?::[^}]*)?\}")]
    private static partial Regex Placeholder();

    private static IReadOnlyDictionary<string, string> Core => Translator.Entries;

    private static Dictionary<string, string> Window()
    {
        using var r = new StreamReader(Path.Combine(RepoPaths.Root, "src", "PHPatcher.App", "Resources", "ui.es.tsv"), Encoding.UTF8);
        return Translator.Parse(r);
    }

    private static string Unescape(string s) => Regex.Replace(s, @"\\(.)", m => m.Groups[1].Value switch
    {
        "n" => "\n",
        "r" => "\r",
        "t" => "\t",
        var c => c,
    });

    private static IEnumerable<(string File, string Text)> SourceTexts()
    {
        var src = Path.Combine(RepoPaths.Root, "src");
        foreach (var file in Directory.EnumerateFiles(src, "*.cs", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(src, file).Replace('\\', '/');
            if (rel.Contains("/obj/", StringComparison.Ordinal) || rel.Contains("/bin/", StringComparison.Ordinal))
            {
                continue;
            }
            foreach (Match m in TextCall().Matches(File.ReadAllText(file)))
            {
                yield return (rel, Unescape(m.Groups[1].Value));
            }
        }
    }

    [Fact]
    public void Every_text_in_the_code_has_a_spanish_entry()
    {
        var window = Window();
        var missing = SourceTexts()
            .Where(x => !SameInBothLanguages.Contains(x.Text) && !Core.ContainsKey(x.Text) && !(x.File.StartsWith("PHPatcher.App/", StringComparison.Ordinal) && window.ContainsKey(x.Text)))
            .Select(x => x.File + ": " + x.Text)
            .Distinct()
            .ToList();
        Assert.True(missing.Count == 0, "Missing in es.tsv / ui.es.tsv:\n" + string.Join("\n", missing));
        Assert.True(SourceTexts().Count() > 400);
    }

    [Fact]
    public void Texts_chosen_at_run_time_have_a_spanish_entry()
    {
        var texts = new List<string>();
        texts.AddRange(Enum.GetValues<RunStatus>().Select(s => RunReports.StatusText(Translator.English, s)));
        texts.AddRange(Enum.GetValues<StepStatus>().Select(s => RunReports.StepText(Translator.English, s)));
        texts.AddRange(Enum.GetValues<ChangeKind>().Select(k => k.Code()));
        texts.AddRange(Enum.GetValues<SupportStatus>().Select(PhpSupport.Code));
        texts.AddRange(Enum.GetValues<AuditFailOn>().Select(a => a.Code()));
        texts.AddRange(Enum.GetValues<PhpManager>().Select(PhpLocations.ManagerWarning).OfType<string>());
        texts.AddRange(UpdateLevels.All.SelectMany(l => Enum.GetValues<ChangeKind>().Select(k => LevelPolicy.Violation(l, k))).OfType<string>());
        texts.Add(UpdateLevels.RefuseForScheduled(UpdateLevel.Major, true)!);
        var catalog = PhpReleaseCatalog.Parse("""{"8.3":{"version":"8.3.9"}}""");
        texts.Add(catalog.Pick(PackageVersion.Parse("8.3.1"), new PhpBuild(false, "x64", null), UpdateLevel.None).Reason!);
        texts.Add(catalog.Pick(PackageVersion.Parse("8.3.1"), new PhpBuild(false, "x64", null), UpdateLevel.Patch).Reason!);
        texts.Add(catalog.Pick(PackageVersion.Parse("8.3.1"), new PhpBuild(false, "x64", null), UpdateLevel.Major).Reason!);
        texts.Add("Already the newest version for this level.");
        var missing = texts.Where(x => x != "?" && !SameInBothLanguages.Contains(x) && !Core.ContainsKey(x)).Distinct().ToList();
        Assert.True(missing.Count == 0, "Missing in es.tsv:\n" + string.Join("\n", missing));
    }

    [Fact]
    public void Settings_warnings_are_translated()
    {
        var dir = RepoPaths.NewTemp("settings-es");
        var path = Core_SettingsPath(dir);
        File.WriteAllText(path, """{"Language":"xx","DefaultLevel":"major","AuditFailOn":"x","TestTimeoutMinutes":0,"KeepWorkspace":"x","ExcludedFolders":["a/b"],"ComposerDownloadUrl":"ftp://x"}""");
        var s = PHPatcher.Core.Settings.AppSettings.Read(path);
        Assert.Equal(7, s.Warnings.Count);
        Assert.All(s.Warnings, w => Assert.True(Core.ContainsKey(w.Template), w.Template));
        Directory.Delete(dir, true);
    }

    private static string Core_SettingsPath(string dir)
    {
        var p = PHPatcher.Core.Settings.AppSettings.PathFor(dir);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        return p;
    }

    [Fact]
    public void Translations_keep_the_placeholders()
    {
        foreach (var (en, es) in Core.Concat(Window()))
        {
            var a = Placeholder().Matches(en).Select(m => m.Value).Order().ToList();
            var b = Placeholder().Matches(es).Select(m => m.Value).Order().ToList();
            Assert.True(a.Distinct().SequenceEqual(b.Distinct()), en + " => " + es);
            Assert.False(string.IsNullOrWhiteSpace(es), en);
        }
    }

    // Like the other apps: the console/log table is plain ASCII (any code page), the window table has accents.
    [Fact]
    public void The_core_table_is_plain_ascii()
    {
        var bad = Core.Values.Where(v => v.Any(c => c > 127)).ToList();
        Assert.True(bad.Count == 0, string.Join("\n", bad));
        Assert.Contains(Window().Values, v => v.Contains('ó', StringComparison.Ordinal));
    }

    [Fact]
    public void Spanish_translator_translates_and_english_does_not()
    {
        Assert.Equal("Operacion detenida por el operador.", Translator.Spanish.T("Operation stopped by the operator."));
        Assert.Equal("Operation stopped by the operator.", Translator.English.T("Operation stopped by the operator."));
        Assert.Equal("Nivel: Patch (0.0.X)", Translator.Spanish.F("Level: {0} ({1}){2}", "Patch", "0.0.X", string.Empty));
        Assert.Equal("text without entry", Translator.Spanish.T("text without entry"));
        Assert.Same(Translator.Spanish, Translator.For("ES"));
        Assert.Same(Translator.English, Translator.For("fr"));
        var parsed = Translator.Parse(new StringReader("a\\nb\tc\\r\\nd\nno tab\n\tstarts with tab\n"));
        Assert.Equal("c\r\nd", parsed["a\nb"]);
        Assert.Single(parsed);
    }

    [Fact]
    public void AppInfo_version_matches_the_build_version()
    {
        var props = XDocument.Load(Path.Combine(RepoPaths.Root, "Directory.Build.props"));
        var prefix = props.Descendants("VersionPrefix").Single().Value;
        Assert.Equal(AppInfo.Version, prefix);
        Assert.Equal("PHPatcher", AppInfo.Name);
    }
}
