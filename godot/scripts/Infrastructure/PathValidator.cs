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

        return resolved.StartsWith(normalizedRoot, StringComparison.OrdinalIgnoreCase)
            ? resolved
            : null;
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
}
