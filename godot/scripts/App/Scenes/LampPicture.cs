using Godot;
using Pixapillars.Scenes;

namespace Pixapillars.App;

/// <summary>An image as the light of a lamp: thrown by a small one, or shone with by one that has a size.</summary>
public sealed class LampPicture
{
    private const int LargestEdge = 1024;

    /// <summary>Fine enough for light that spreads from there in all directions.</summary>
    private const int SmallEdge = 32;
    private readonly Vector3[] _colors = new Vector3[SmallEdge * SmallEdge];
    private readonly Texture2D _picture;
    private readonly Dictionary<LampKind, ImageTexture> _thrown = [];

    public LampPicture(Texture2D picture)
    {
        _picture = picture;
        using var small = Opaque();
        small.Resize(SmallEdge, SmallEdge, Image.Interpolation.Trilinear);
        for (var index = 0; index < _colors.Length; index++)
        {
            var color = small.GetPixel(index % SmallEdge, index / SmallEdge).SrgbToLinear();
            _colors[index] = new Vector3(color.R, color.G, color.B);
        }

        Mean = _colors.Aggregate(Vector3.Zero, (sum, color) => sum + color) / _colors.Length;
    }

    /// <summary>The light of all of it together.</summary>
    public Vector3 Mean { get; }

    /// <summary>The image for the engine to throw. A spot has a round hole, so it gets the middle of it; a bulb throws a whole panorama around itself.</summary>
    public ImageTexture Thrown(LampKind kind)
    {
        if (!_thrown.TryGetValue(kind, out var thrown))
        {
            using var image = Opaque();
            var edge = Math.Min(image.GetWidth(), image.GetHeight());
            using var middle = kind == LampKind.Spot
                ? image.GetRegion(new Rect2I((image.GetWidth() - edge) / 2, (image.GetHeight() - edge) / 2, edge, edge))
                : (Image)image.Duplicate();
            var scale = (float)LargestEdge / Math.Max(middle.GetWidth(), middle.GetHeight());
            if (scale < 1)
            {
                middle.Resize(Math.Max(1, (int)(middle.GetWidth() * scale)), Math.Max(1, (int)(middle.GetHeight() * scale)), Image.Interpolation.Lanczos);
            }

            middle.GenerateMipmaps();
            _thrown[kind] = thrown = ImageTexture.CreateFromImage(middle);
        }

        return thrown;
    }

    /// <summary>
    /// The light at places of the image, one for each frame of a finished picture. Together they are as bright and as
    /// colorful as the whole image, however few there are.
    /// </summary>
    /// <param name="places">From 0 to 1, from the top left.</param>
    public Vector3[] At(IReadOnlyList<Vector2> places)
    {
        var found = places.Select(At).ToArray();
        var mean = found.Aggregate(Vector3.Zero, (sum, color) => sum + color) / Math.Max(1, found.Length);
        return found.Select(color => new Vector3(Even(color.X, mean.X, Mean.X), Even(color.Y, mean.Y, Mean.Y), Even(color.Z, mean.Z, Mean.Z))).ToArray();

        static float Even(float value, float mean, float wanted) => mean > 1e-5f ? value * wanted / mean : wanted;
    }

    private Vector3 At(Vector2 place)
    {
        var (x, y) = (Math.Clamp(place.X * SmallEdge, 0, SmallEdge - 1), Math.Clamp(place.Y * SmallEdge, 0, SmallEdge - 1));
        return _colors[((int)y * SmallEdge) + (int)x];
    }

    /// <summary>Where the image is transparent there is no light.</summary>
    private Image Opaque()
    {
        var image = _picture.GetImage();
        if (image.IsCompressed())
        {
            image.Decompress();
        }

        image.ClearMipmaps();
        image.Convert(Image.Format.Rgba8);
        var pixels = image.GetData();
        for (var at = 0; at < pixels.Length; at += 4)
        {
            var alpha = pixels[at + 3];
            if (alpha < 255)
            {
                (pixels[at], pixels[at + 1], pixels[at + 2], pixels[at + 3]) = ((byte)(pixels[at] * alpha / 255), (byte)(pixels[at + 1] * alpha / 255), (byte)(pixels[at + 2] * alpha / 255), 255);
            }
        }

        var opaque = Image.CreateFromData(image.GetWidth(), image.GetHeight(), false, Image.Format.Rgba8, pixels);
        image.Dispose();
        return opaque;
    }
}
