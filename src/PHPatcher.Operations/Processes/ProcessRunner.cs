using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using PHPatcher.Core;

namespace PHPatcher.Operations.Processes;

/// <summary>A command to run: program, arguments (passed one by one, never through a shell), folder and time limit.</summary>
public sealed record CommandSpec(string FileName, IReadOnlyList<string> Arguments, string WorkingDirectory, TimeSpan Timeout)
{
    /// <summary>Variables to set (a null value removes the variable).</summary>
    public IReadOnlyDictionary<string, string?> Environment { get; init; } = new Dictionary<string, string?>();

    /// <summary>The command line as it is shown in the log.</summary>
    public string Display => string.Join(' ', new[] { FileName }.Concat(Arguments).Select(a => a.Length == 0 ? "\"\"" : a.Any(c => char.IsWhiteSpace(c) || c is '"' or '<' or '>' or '|' or '&') ? "\"" + a.Replace("\"", "\\\"", StringComparison.Ordinal) + "\"" : a));
}

public sealed record CommandResult(int ExitCode, string StdOut, string StdErr, string Output, bool TimedOut, TimeSpan Duration)
{
    public bool Ok => ExitCode == 0 && !TimedOut;

    /// <summary>The last lines of the combined output (what explains a failure).</summary>
    public string Tail(int lines = 25)
    {
        var all = Output.Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd('\n').Split('\n');
        return string.Join('\n', all.Skip(Math.Max(0, all.Length - lines)));
    }
}

public interface IProcessRunner
{
    /// <summary>
    /// Runs the command; every output line goes to <paramref name="onLine"/> as it arrives. On time-out the whole
    /// process tree is killed and TimedOut is true (RNF-03). On cancellation it is killed and
    /// OperationCanceledException is thrown.
    /// </summary>
    CommandResult Run(CommandSpec spec, Action<string>? onLine, CancellationToken ct);
}

public sealed class ProcessRunner : IProcessRunner
{
    private const int MaxCaptured = 16 * 1024 * 1024;

    public CommandResult Run(CommandSpec spec, Action<string>? onLine, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(spec);
        var psi = new ProcessStartInfo(spec.FileName)
        {
            WorkingDirectory = spec.WorkingDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in spec.Arguments)
        {
            psi.ArgumentList.Add(a);
        }
        foreach (var (k, v) in spec.Environment)
        {
            if (v is null)
            {
                psi.Environment.Remove(k);
            }
            else
            {
                psi.Environment[k] = v;
            }
        }
        var gate = new Lock();
        var stdout = new StringBuilder();
        var stderr = new StringBuilder();
        var all = new StringBuilder();
        void Add(StringBuilder sb, string? line)
        {
            if (line is null)
            {
                return;
            }
            lock (gate)
            {
                if (all.Length < MaxCaptured)
                {
                    sb.Append(line).Append('\n');
                    all.Append(line).Append('\n');
                }
            }
            onLine?.Invoke(line);
        }
        var watch = Stopwatch.StartNew();
        using var p = new Process { StartInfo = psi };
        p.OutputDataReceived += (_, e) => Add(stdout, e.Data);
        p.ErrorDataReceived += (_, e) => Add(stderr, e.Data);
        try
        {
            p.Start();
        }
        catch (Win32Exception ex)
        {
            throw new StepFailedException(Inv.F("{0}: {1}", spec.FileName, ex.Message));
        }
        p.StandardInput.Close();
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
        var timedOut = false;
        var cancelled = false;
        while (!p.WaitForExit(200))
        {
            if (ct.IsCancellationRequested)
            {
                cancelled = true;
                break;
            }
            if (watch.Elapsed > spec.Timeout)
            {
                timedOut = true;
                break;
            }
        }
        if (timedOut || cancelled)
        {
            try
            {
                p.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException)
            {
            }
            p.WaitForExit(10_000);
        }
        else
        {
            p.WaitForExit();
        }
        ct.ThrowIfCancellationRequested();
        lock (gate)
        {
            return new CommandResult(timedOut ? -1 : p.ExitCode, stdout.ToString(), stderr.ToString(), all.ToString(), timedOut, watch.Elapsed);
        }
    }
}
