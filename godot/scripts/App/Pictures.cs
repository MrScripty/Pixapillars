using Godot;
using Pixapillars.Pumas;

namespace Pixapillars.App;

/// <summary>Reads picture files for models, which accept only so many pixels and bytes.</summary>
public static class Pictures
{
    /// <summary>Enough for a model to recognise what a picture shows; more only takes longer.</summary>
    public const int ReadingEdge = 1024;

    /// <summary>Returns the PNG, shrunk only when it is too large, or null when it can't be read.</summary>
    public static Task<byte[]?> ReadAsync(string path, int longestEdge, PictureLimits limits, CancellationToken cancellationToken) =>
        Task.Run(() => Read(path, longestEdge, limits), cancellationToken);

    private static byte[]? Read(string path, int longestEdge, PictureLimits limits)
    {
        if (!File.Exists(path))
        {
            return null;
        }

        var png = File.ReadAllBytes(path);
        if (!PumasContract.TryReadPngSize(png, out var width, out var height))
        {
            return null;
        }

        if (Math.Max(width, height) <= longestEdge && limits.Accept(png.Length, width, height))
        {
            return png;
        }

        using var image = new Image();
        if (image.LoadPngFromBuffer(png) != Error.Ok)
        {
            return null;
        }

        var scale = Math.Min(
            (double)Math.Min(longestEdge, limits.Edge) / Math.Max(width, height),
            Math.Sqrt(limits.Pixels / ((double)width * height)));
        do
        {
            scale = Math.Min(scale, 1);
            image.Resize(Math.Max(1, (int)(width * scale)), Math.Max(1, (int)(height * scale)), Image.Interpolation.Lanczos);
            png = image.SavePngToBuffer();
            scale *= 0.8;
        }
        while (!limits.Accept(png.Length, image.GetWidth(), image.GetHeight()) && scale > 0.05);
        return png;
    }
}
