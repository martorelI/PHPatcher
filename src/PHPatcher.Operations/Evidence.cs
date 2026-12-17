using System.Text;
using PHPatcher.Core.Localization;
using PHPatcher.Core.Reports;
using PHPatcher.Core.Runs;

namespace PHPatcher.Operations;

/// <summary>Writes the record of a run in its evidence folder: summary.json, report.html and report.md (RF-06).</summary>
public static class Evidence
{
    private static readonly UTF8Encoding Utf8 = new(false);

    public static void Write(DependencyRun r, Translator t)
    {
        ArgumentNullException.ThrowIfNull(r);
        if (r.EvidenceFolder.Length == 0)
        {
            return;
        }
        Directory.CreateDirectory(r.EvidenceFolder);
        File.WriteAllText(Path.Combine(r.EvidenceFolder, "summary.json"), RunJson.Write(r), Utf8);
        File.WriteAllText(Path.Combine(r.EvidenceFolder, "report.html"), RunReports.Html(t, r), Utf8);
        File.WriteAllText(Path.Combine(r.EvidenceFolder, "report.md"), RunReports.Markdown(t, r), Utf8);
    }

    public static void Write(PhpRun r, Translator t)
    {
        ArgumentNullException.ThrowIfNull(r);
        if (r.EvidenceFolder.Length == 0)
        {
            return;
        }
        Directory.CreateDirectory(r.EvidenceFolder);
        File.WriteAllText(Path.Combine(r.EvidenceFolder, "summary.json"), RunJson.Write(r), Utf8);
        File.WriteAllText(Path.Combine(r.EvidenceFolder, "report.html"), RunReports.Html(t, r), Utf8);
    }
}
