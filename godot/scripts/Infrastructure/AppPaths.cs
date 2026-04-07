namespace Pixapillars.Infrastructure;

public sealed record AppPaths(
    string StateRoot,
    string CacheRoot,
    string ImageRoot,
    string ThumbnailRoot,
    string StateFilePath)
{
    private const string StateRootEnvVar = "PIXAPILLARS_STATE_ROOT";

    public static AppPaths BuildDefault()
    {
        var configuredStateRoot = Environment.GetEnvironmentVariable(StateRootEnvVar);
        var stateRoot = string.IsNullOrWhiteSpace(configuredStateRoot)
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Pixapillars")
            : configuredStateRoot;
        var cacheRoot = Path.Combine(stateRoot, "cache");
        var imageRoot = Path.Combine(stateRoot, "images");
        var thumbnailRoot = Path.Combine(cacheRoot, "thumbnails");
        var stateFilePath = Path.Combine(stateRoot, "app-state.json");

        Directory.CreateDirectory(stateRoot);
        Directory.CreateDirectory(cacheRoot);
        Directory.CreateDirectory(imageRoot);
        Directory.CreateDirectory(thumbnailRoot);

        return new AppPaths(stateRoot, cacheRoot, imageRoot, thumbnailRoot, stateFilePath);
    }
}
