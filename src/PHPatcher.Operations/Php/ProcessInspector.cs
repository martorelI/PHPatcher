using System.ComponentModel;
using System.Diagnostics;

namespace PHPatcher.Operations.Php;

public sealed record RunningProcess(int Id, string Name, string Path);

public interface IProcessInspector
{
    /// <summary>The processes whose program (or, for Apache, a loaded module) is inside the folder.</summary>
    IReadOnlyList<RunningProcess> Using(string folder);

    void Stop(RunningProcess process);

    /// <summary>Stops IIS (iisreset /stop) so it does not start new php-cgi processes while the files change.</summary>
    (bool Ok, string Output) StopIis();

    /// <summary>Starts IIS again (iisreset /start).</summary>
    (bool Ok, string Output) StartIis();
}

public sealed class ProcessInspector : IProcessInspector
{
    public IReadOnlyList<RunningProcess> Using(string folder)
    {
        var root = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var list = new List<RunningProcess>();
        foreach (var p in Process.GetProcesses())
        {
            using (p)
            {
                try
                {
                    var exe = p.MainModule?.FileName;
                    if (exe is not null && exe.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                    {
                        list.Add(new RunningProcess(p.Id, p.ProcessName, exe));
                        continue;
                    }
                    if (p.ProcessName.StartsWith("httpd", StringComparison.OrdinalIgnoreCase))
                    {
                        foreach (ProcessModule m in p.Modules)
                        {
                            if (m.FileName.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                            {
                                list.Add(new RunningProcess(p.Id, p.ProcessName, m.FileName));
                                break;
                            }
                        }
                    }
                }
                catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or NotSupportedException)
                {
                }
            }
        }
        return list;
    }

    public void Stop(RunningProcess process)
    {
        ArgumentNullException.ThrowIfNull(process);
        try
        {
            using var p = Process.GetProcessById(process.Id);
            p.Kill(entireProcessTree: true);
            p.WaitForExit(10_000);
        }
        catch (ArgumentException)
        {
        }
    }

    public (bool Ok, string Output) StopIis() => IisReset("/stop");

    public (bool Ok, string Output) StartIis() => IisReset("/start");

    private static (bool Ok, string Output) IisReset(string action)
    {
        var exe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "iisreset.exe");
        if (!File.Exists(exe))
        {
            return (false, exe + ": not found");
        }
        try
        {
            using var p = Process.Start(new ProcessStartInfo(exe, action)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            })!;
            var output = p.StandardOutput.ReadToEndAsync();
            var error = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(180_000))
            {
                p.Kill(true);
                return (false, "iisreset " + action + ": time limit exceeded");
            }
            return (p.ExitCode == 0, (output.Result + error.Result).Trim());
        }
        catch (Win32Exception ex)
        {
            return (false, ex.Message);
        }
    }
}
