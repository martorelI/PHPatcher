using PHPatcher.Core;

namespace PHPatcher.Operations.Composer;

/// <summary>
/// RNF-02: the clean copy where everything is resolved, installed and tested. The project itself is only touched
/// at the end, when every validation passed. vendor, .git and node_modules (configurable, top level) are not
/// copied, so nothing installed before can leak into the result; the Composer cache can be a new empty folder.
/// </summary>
public sealed class Workspace
{
    private readonly List<string> toDelete = [];

    private Workspace(string projectCopy, string cache)
    {
        ProjectCopy = projectCopy;
        CacheFolder = cache;
    }

    public string ProjectCopy { get; }

    public string CacheFolder { get; }

    public int Files { get; private set; }

    public IReadOnlyList<string> SkippedLinks { get; private set; } = [];

    /// <summary>
    /// Creates the copy. With <paramref name="sameDepth"/> (a repository "../x" outside the project) the copy is a
    /// sibling of the project, so the relative paths still point to the same place; otherwise it goes under
    /// <paramref name="workspacesRoot"/>.
    /// </summary>
    public static Workspace Create(string project, string workspacesRoot, string runId, bool sameDepth, IReadOnlyCollection<string> excludedTop, IReadOnlyCollection<string> neverCopy, CancellationToken ct)
    {
        var name = Path.GetFileName(project.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        var runRoot = Path.Combine(workspacesRoot, runId);
        var copy = sameDepth ? Path.Combine(Path.GetDirectoryName(Path.GetFullPath(project).TrimEnd(Path.DirectorySeparatorChar))!, name + ".phpatcher-" + runId) : Path.Combine(runRoot, name);
        var w = new Workspace(copy, Path.Combine(runRoot, "composer-cache"));
        w.toDelete.Add(runRoot);
        if (sameDepth)
        {
            w.toDelete.Add(copy);
        }
        if (Directory.Exists(copy))
        {
            Directory.Delete(copy, true);
        }
        Directory.CreateDirectory(copy);
        Directory.CreateDirectory(w.CacheFolder);
        var skip = new HashSet<string>(neverCopy.Select(p => Path.GetFullPath(p).TrimEnd(Path.DirectorySeparatorChar)), OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal)
        {
            Path.GetFullPath(copy).TrimEnd(Path.DirectorySeparatorChar),
            Path.GetFullPath(runRoot).TrimEnd(Path.DirectorySeparatorChar),
        };
        var links = new List<string>();
        w.Files = CopyTree(Path.GetFullPath(project), copy, excludedTop, skip, links, top: true, ct);
        w.SkippedLinks = links;
        return w;
    }

    private static int CopyTree(string src, string dst, IReadOnlyCollection<string> excludedTop, HashSet<string> skip, List<string> links, bool top, CancellationToken ct)
    {
        var count = 0;
        Directory.CreateDirectory(dst);
        foreach (var dir in Directory.EnumerateDirectories(src))
        {
            ct.ThrowIfCancellationRequested();
            var name = Path.GetFileName(dir);
            if ((top && excludedTop.Contains(name, StringComparer.OrdinalIgnoreCase)) || skip.Contains(dir.TrimEnd(Path.DirectorySeparatorChar)))
            {
                continue;
            }
            if (new DirectoryInfo(dir).LinkTarget is not null)
            {
                links.Add(dir);
                continue;
            }
            count += CopyTree(dir, Path.Combine(dst, name), excludedTop, skip, links, top: false, ct);
        }
        foreach (var file in Directory.EnumerateFiles(src))
        {
            ct.ThrowIfCancellationRequested();
            File.Copy(file, Path.Combine(dst, Path.GetFileName(file)), overwrite: true);
            count++;
        }
        return count;
    }

    /// <summary>Deletes the copy and the cache; returns the folders that could not be deleted.</summary>
    public IReadOnlyList<string> Delete()
    {
        var left = new List<string>();
        foreach (var d in toDelete.Where(Directory.Exists))
        {
            try
            {
                ClearReadOnly(d);
                Directory.Delete(d, true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                left.Add(Inv.F("{0} ({1})", d, ex.Message));
            }
        }
        return left;
    }

    /// <summary>Git and Composer leave read-only files (packs, cache) that Directory.Delete refuses on Windows.</summary>
    internal static void ClearReadOnly(string folder)
    {
        foreach (var f in Directory.EnumerateFiles(folder, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true }))
        {
            try
            {
                var a = File.GetAttributes(f);
                if ((a & FileAttributes.ReadOnly) != 0)
                {
                    File.SetAttributes(f, a & ~FileAttributes.ReadOnly);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
    }
}
