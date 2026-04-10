using Pixapillars.Models;

namespace Pixapillars.Infrastructure;

public static class ImageDisplayPathResolver
{
    public static string? ResolveThumbnailOrFallback(ImageRecord image)
    {
        ArgumentNullException.ThrowIfNull(image);

        var thumbnailPath = PathValidator.ResolveExistingFile(image.ThumbnailPath);
        if (thumbnailPath != null)
        {
            return thumbnailPath;
        }

        return PathValidator.ResolveExistingFile(image.LocalPath);
    }

    public static bool HasUsableThumbnail(ImageRecord image)
    {
        ArgumentNullException.ThrowIfNull(image);
        return PathValidator.ResolveExistingFile(image.ThumbnailPath) != null;
    }
}
