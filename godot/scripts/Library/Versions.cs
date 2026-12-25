namespace Pixapillars.Library;

/// <summary>Finds the versions of an image: the one it all began with and everything it was changed into.</summary>
public static class Versions
{
    /// <summary>The first image and all changed from it, also over several steps, from the oldest to the newest.</summary>
    public static IReadOnlyList<GalleryImage> Of(GalleryImage image)
    {
        var wall = image.Wall;
        var root = Root(image);
        return wall.Images.Where(other => Root(other) == root).OrderBy(other => other.Number).ToArray();

        string Root(GalleryImage from)
        {
            // An image can't be changed from a newer one, so this ends.
            while (from.Change is { } change && wall.Find(change.Of) is { } before && before.Number < from.Number)
            {
                from = before;
            }

            return from.Id;
        }
    }
}
