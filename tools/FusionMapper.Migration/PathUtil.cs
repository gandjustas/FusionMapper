namespace FusionMapper.Migration;

// Cross-platform path helpers. The tool must work on Windows, Linux and macOS CI,
// so never hardcode '\' or compare raw path strings.
internal static class PathUtil
{
    private static StringComparison PathComparison =>
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    public static bool IsUnder(string filePath, string dir)
    {
        var fullDir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(dir)) + Path.DirectorySeparatorChar;
        return Path.GetFullPath(filePath).StartsWith(fullDir, PathComparison);
    }

    // True when any path segment is a build-artifact directory (obj/bin), not a substring match.
    public static bool IsBuildArtifact(string filePath)
    {
        var segments = filePath.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return segments.Contains("obj") || segments.Contains("bin");
    }

    public static string TrimEndingSeparator(string path) =>
        path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
}
