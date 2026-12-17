namespace PHPatcher.Core.Php;

/// <summary>What is carried from the current PHP folder to the new one.</summary>
public sealed record FolderMergePlan(IReadOnlyList<string> Carry, IReadOnlyList<string> ThirdPartyExtensions);

public static class FolderMerge
{
    /// <summary>
    /// Every file of the current folder that the new package does not bring is carried (php.ini, cacert.pem,
    /// wampserver.conf, logs...). The extensions (ext\*.dll) that the package does not bring are third-party
    /// (xdebug, sqlsrv...): they are carried only inside the same branch (same API); across branches they would not
    /// load, so they are listed to be reinstalled. Paths are relative with '/' or '\'.
    /// </summary>
    public static FolderMergePlan Plan(IEnumerable<string> currentFiles, IEnumerable<string> newFiles, bool sameBranch)
    {
        static string N(string p) => p.Replace('\\', '/').TrimStart('/');
        var incoming = newFiles.Select(N).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var carry = new List<string>();
        var third = new List<string>();
        foreach (var f in currentFiles.Select(N).Order(StringComparer.OrdinalIgnoreCase))
        {
            if (incoming.Contains(f))
            {
                continue;
            }
            var isExt = f.StartsWith("ext/", StringComparison.OrdinalIgnoreCase) && f.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) && f.Count(c => c == '/') == 1;
            if (isExt && !sameBranch)
            {
                third.Add(f);
                continue;
            }
            carry.Add(f);
        }
        return new FolderMergePlan(carry, third);
    }
}
