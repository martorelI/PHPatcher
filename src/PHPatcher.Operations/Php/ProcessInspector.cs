using System.ComponentModel;
using System.Diagnostics;

namespace PHPatcher.Operations.Php;

public sealed record RunningProcess(int Id, string Name, string Path);

public interface IProcessInspector
{
    /// <summary>The processes whose program (or, for Apache, a loaded module) is inside the folder.</summary>
    IReadOnlyList<RunningProcess> Using(string folder);

    void Stop(RunningProcess process);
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
}
