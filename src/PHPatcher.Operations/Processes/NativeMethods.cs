using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace PHPatcher.Operations.Processes;

internal static partial class NativeMethods
{
    private const int MoveFileDelayUntilReboot = 0x4;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "MoveFileExW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool MoveFileEx(string existing, string? replacement, int flags);

    /// <summary>Asks Windows to delete a file or an empty folder at the next restart (needs administrator rights).</summary>
    [SupportedOSPlatform("windows")]
    public static bool DeleteAtRestart(string path) => MoveFileEx(path, null, MoveFileDelayUntilReboot);

    [DllImport("libc", EntryPoint = "getuid")]
    private static extern uint GetUid();

    [DllImport("libc", EntryPoint = "getgid")]
    private static extern uint GetGid();

    /// <summary>"uid:gid" of this process on Linux (for files created by a container), null elsewhere.</summary>
    public static string? UnixUser()
    {
        if (!OperatingSystem.IsLinux())
        {
            return null;
        }
        try
        {
            return string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{GetUid()}:{GetGid()}");
        }
        catch (DllNotFoundException)
        {
            return null;
        }
        catch (EntryPointNotFoundException)
        {
            return null;
        }
    }
}
