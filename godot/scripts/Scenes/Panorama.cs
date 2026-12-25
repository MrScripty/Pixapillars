namespace Pixapillars.Scenes;

/// <summary>Reads directions from a panorama that shows everything around and is twice as wide as high.</summary>
public static class Panorama
{
    /// <summary>The proportions of a file must be this near to a panorama's.</summary>
    public static bool IsOne(int width, int height) => height > 0 && Math.Abs(((double)width / height) - 2) < 0.1;

    /// <summary>Where the most light comes from, as a turn around the scene and a height above the floor in degrees, for a panorama that isn't turned.</summary>
    /// <param name="brightness">The rows from top to bottom.</param>
    /// <param name="width">How many are in a row.</param>
    public static (float Turn, float Height) Brightest(ReadOnlySpan<float> brightness, int width)
    {
        var height = brightness.Length / width;
        var (best, most) = (0, -1f);

        // Light from below the floor doesn't reach the scene.
        for (var at = 0; at < width * Math.Max(1, height / 2); at++)
        {
            if (brightness[at] > most)
            {
                (best, most) = (at, brightness[at]);
            }
        }

        var across = ((best % width) + 0.5f) / width;
        var down = ((best / width) + 0.5f) / height;
        return (Wrap(180 - (360 * across)), Math.Clamp(90 - (180 * down), 0, 90));
    }

    /// <summary>The same direction between -180 and 180 degrees.</summary>
    public static float Wrap(float degrees) => degrees - (360 * MathF.Floor((degrees + 180) / 360));
}
