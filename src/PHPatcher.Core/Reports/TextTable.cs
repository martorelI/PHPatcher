using System.Text;

namespace PHPatcher.Core.Reports;

/// <summary>Aligned plain-text table for the build log (RNF-04): readable in a console, a CI log or log.txt.</summary>
public static class TextTable
{
    public static string Render(IReadOnlyList<string> headers, IEnumerable<IReadOnlyList<string>> rows, string indent = "  ")
    {
        ArgumentNullException.ThrowIfNull(headers);
        var all = rows.ToList();
        var widths = headers.Select(h => h.Length).ToArray();
        foreach (var r in all)
        {
            for (var i = 0; i < widths.Length && i < r.Count; i++)
            {
                widths[i] = Math.Max(widths[i], r[i].Length);
            }
        }
        var sb = new StringBuilder();
        void Line(IReadOnlyList<string> cells)
        {
            sb.Append(indent);
            for (var i = 0; i < widths.Length; i++)
            {
                var c = i < cells.Count ? cells[i] : string.Empty;
                sb.Append(i == widths.Length - 1 ? c : c.PadRight(widths[i] + 2));
            }
            sb.Append('\n');
        }
        Line(headers);
        sb.Append(indent).Append(string.Join("  ", widths.Select(w => new string('-', w)))).Append('\n');
        foreach (var r in all)
        {
            Line(r);
        }
        return sb.ToString().TrimEnd('\n');
    }
}
