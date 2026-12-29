namespace Pixapillars.Library;

/// <summary>Finds the versions of an image: the one it all began with and everything it was changed into.</summary>
public static class Versions
{
    /// <summary>The first image and all changed from it, also over several steps, from the oldest to the newest.</summary>
    public static IReadOnlyList<GalleryImage> Of(GalleryImage image)
    {
        var wall = image.Wall;
        var root = KeyOf(image);
        return wall.Images.Where(other => KeyOf(other) == root).OrderBy(other => other.Number).ToArray();
    }

    /// <summary>The same for all versions: what was painted for them, or else the image they all come from, even when it is deleted.</summary>
    public static string KeyOf(GalleryImage image)
    {
        var first = First(image);
        return first.Guide?.Asset ?? first.Change?.First ?? first.Change?.Of ?? first.Id;
    }

    /// <summary>The image it all began with, as far as it is still there.</summary>
    public static GalleryImage First(GalleryImage image)
    {
        // An image can't be changed from a newer one, so this ends.
        while (image.Change is { } change && image.Wall.Find(change.Of) is { } before && before.Number < image.Number)
        {
            image = before;
        }

        return image;
    }
}
