namespace Pixapillars.Infrastructure;

public sealed record AppPaths(
    string StateRoot,
    string CacheRoot,
    string ImageRoot,
    string ThumbnailRoot,
    string StateFilePath)
{
    public static AppPaths BuildDefault()
    {
        var appDataRoot = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var stateRoot = Path.Combine(appDataRoot, "Pixapillars");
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
