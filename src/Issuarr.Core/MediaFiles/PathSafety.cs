namespace Issuarr.Core.MediaFiles;

/// <summary>Helpers to ensure relative paths stay within their expected base directory.</summary>
public static class PathSafety
{
    /// <summary>
    /// Combines <paramref name="rootDir"/> and <paramref name="relativePath"/> and returns the full path
    /// only if it resolves strictly inside <paramref name="rootDir"/>; otherwise returns null.
    /// </summary>
    public static string? ResolveUnder(string rootDir, string relativePath)
    {
        if (string.IsNullOrWhiteSpace(rootDir) || string.IsNullOrWhiteSpace(relativePath))
        {
            return null;
        }

        try
        {
            var fullRoot = Path.GetFullPath(rootDir);
            var rootWithSep = fullRoot.EndsWith(Path.DirectorySeparatorChar) || fullRoot.EndsWith(Path.AltDirectorySeparatorChar)
                ? fullRoot
                : fullRoot + Path.DirectorySeparatorChar;
            var combined = Path.GetFullPath(Path.Combine(fullRoot, relativePath));
            var cmp = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            return combined.StartsWith(rootWithSep, cmp) ? combined : null;
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }
}
