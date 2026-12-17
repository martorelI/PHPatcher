using System.Globalization;
using System.Text;
using PHPatcher.Core.Localization;

namespace PHPatcher.Operations;

public enum LogKind
{
    Step,
    Info,
    Ok,
    Warn,
    Error,

    /// <summary>Output of a command (php, composer, git...), not translated.</summary>
    Detail,

    /// <summary>A table or summary that is always shown.</summary>
    Block,
}

/// <summary>
/// The log of an operation: translated lines with a level, shown live (window or console) and written to
/// log.txt in the evidence folder. Lines written before the file is opened are kept and written when it opens.
/// Safe from any thread (command output arrives from reader threads).
/// </summary>
public sealed class OperationLog(Translator t, Action<LogKind, string>? sink = null) : IDisposable
{
    private readonly Lock gate = new();
    private readonly List<string> pending = [];
    private StreamWriter? file;

    public Translator T { get; } = t;

    public void OpenFile(string path)
    {
        lock (gate)
        {
            file?.Dispose();
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            file = new StreamWriter(path, append: true, new UTF8Encoding(false)) { AutoFlush = true };
            foreach (var l in pending)
            {
                file.WriteLine(l);
            }
            pending.Clear();
        }
    }

    public void Step(string en, params object?[] args) => Write(LogKind.Step, "== " + T.F(en, args) + " ==");

    public void Info(string en, params object?[] args) => Write(LogKind.Info, T.F(en, args));

    public void Ok(string en, params object?[] args) => Write(LogKind.Ok, T.F(en, args));

    public void Warn(string en, params object?[] args) => Write(LogKind.Warn, T.F(en, args));

    public void Error(string en, params object?[] args) => Write(LogKind.Error, T.F(en, args));

    /// <summary>Already translated text (a reason computed elsewhere).</summary>
    public void Text(LogKind kind, string text) => Write(kind, text);

    public void Detail(string raw) => Write(LogKind.Detail, raw);

    public void Block(string text)
    {
        foreach (var l in text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
        {
            Write(LogKind.Block, l);
        }
    }

    private void Write(LogKind kind, string text)
    {
        var tag = kind switch
        {
            LogKind.Ok => "[OK] ",
            LogKind.Warn => "[WARN] ",
            LogKind.Error => "[ERROR] ",
            LogKind.Info => "[INFO] ",
            LogKind.Detail => "    | ",
            _ => string.Empty,
        };
        var line = DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture) + " " + tag + text;
        lock (gate)
        {
            if (file is null)
            {
                pending.Add(line);
            }
            else
            {
                file.WriteLine(line);
            }
        }
        sink?.Invoke(kind, kind == LogKind.Detail ? tag + text : kind == LogKind.Block ? text : tag + text);
    }

    public void Dispose()
    {
        lock (gate)
        {
            file?.Dispose();
            file = null;
        }
    }
}

/// <summary>A step failed: the message is already translated and is shown as is.</summary>
public sealed class StepFailedException(string message) : Exception(message);
