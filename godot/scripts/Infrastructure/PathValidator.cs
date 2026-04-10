namespace Pixapillars.Infrastructure;

public static class PathValidator
{
    public static string? ValidateAndResolve(string inputPath, string allowedRoot)
    {
        if (string.IsNullOrWhiteSpace(inputPath) || string.IsNullOrWhiteSpace(allowedRoot))
        {
            return null;
        }

        var resolved = Path.GetFullPath(inputPath);
        var normalizedRoot = Path.GetFullPath(allowedRoot);
        var comparison = GetPathComparison();

        if (string.Equals(resolved, normalizedRoot, comparison))
        {
            return resolved;
        }

        var rootPrefix = normalizedRoot.EndsWith(Path.DirectorySeparatorChar)
            ? normalizedRoot
            : $"{normalizedRoot}{Path.DirectorySeparatorChar}";

        return resolved.StartsWith(rootPrefix, comparison)
            ? resolved
            : null;
    }

    public static string? ValidateExistingFileWithinRoot(string inputPath, string allowedRoot)
    {
        var resolved = ValidateAndResolve(inputPath, allowedRoot);
        return resolved != null && File.Exists(resolved) ? resolved : null;
    }

    public static string? ResolveExistingFile(string inputPath)
    {
        if (string.IsNullOrWhiteSpace(inputPath))
        {
            return null;
        }

        var resolved = Path.GetFullPath(inputPath);
        return File.Exists(resolved) ? resolved : null;
    }

    private static StringComparison GetPathComparison()
    {
        return OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
    }
}
