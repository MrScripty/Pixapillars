using Godot;
using Pixapillars.Library;
using Pixapillars.Scenes;

namespace Pixapillars.App;

/// <summary>A 3D model as it came from its file: its parts, its box, and its triangles for finding what is under the pointer.</summary>
public sealed record ShapeAsset(IReadOnlyList<(Mesh Mesh, Transform3D Place)> Parts, Aabb Box, Vector3[] Triangles, TriangleMesh Solid);

/// <summary>An image in full size, what of it isn't transparent if anything is, and its pixels in small for finding its background.</summary>
public sealed record PictureAsset(Texture2D Texture, Vector2 Size, Mask? Opaque, byte[] Small, Vector2I SmallSize)
{
    private readonly Dictionary<float, (Texture2D Texture, Mask Mask)> _outlines = [];

    /// <summary>What stays of the image when its background is cut out.</summary>
    public Texture2D Outline(float tolerance) => CutOut(tolerance).Texture;

    /// <summary>Whether the image can be seen at a place, given in fractions of its size from the top left.</summary>
    public bool Shows(Vector2 place, float tolerance) =>
        Opaque?.Shows(place.X, place.Y) != false && (tolerance <= 0 || CutOut(tolerance).Mask.Shows(place.X, place.Y));

    private (Texture2D Texture, Mask Mask) CutOut(float tolerance)
    {
        if (!_outlines.TryGetValue(tolerance, out var outline))
        {
            var mask = new Mask(Cutout.Find(Small, SmallSize.X, SmallSize.Y, tolerance), SmallSize.X, SmallSize.Y);
            using var image = Image.CreateFromData(SmallSize.X, SmallSize.Y, false, Image.Format.L8, mask.Values);
            if (_outlines.Count > 8)
            {
                _outlines.Clear();
            }

            _outlines[tolerance] = outline = (ImageTexture.CreateFromImage(image), mask);
        }

        return outline;
    }
}

/// <summary>
/// Loads what a scene shows and shares it between the objects that show the
/// same. Files are read off the main thread, a few at a time.
/// </summary>
public sealed class SceneAssets(GalleryStore store, Surrounds surrounds)
{
    /// <summary>Small enough that the grain of a background doesn't stop the search for its edge.</summary>
    private const int SmallEdge = 320;
    private readonly Dictionary<string, object?> _loaded = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _readers = new(3, 3);
    private int _generation;

    /// <summary>Something finished loading.</summary>
    public event Action? Arrived;

    /// <summary>How many files are on their way.</summary>
    public int Loading { get; private set; }

    /// <summary>The 3D model if it is there. Otherwise it is loaded, unless its file can't be read.</summary>
    public ShapeAsset? Shape(GalleryImage image) => image.Shape is { } shape
        ? Get(shape.File, () => ReadShapeAsync(store.ShapePath(image.Wall, shape))) as ShapeAsset
        : null;

    public PictureAsset? Picture(GalleryImage image) => Get(image.Id, () => ReadPictureAsync(store.ImagePath(image.Wall, image))) as PictureAsset;

    public SurroundAsset? Surround(string file) => Get($"surround {file}", async () => await surrounds.ReadAsync(file)) as SurroundAsset;

    /// <summary>Lets go of everything, also of what is still loading.</summary>
    public void Clear()
    {
        _generation++;
        _loaded.Clear();
        Loading = 0;
    }

    private object? Get(string key, Func<Task<object?>> read)
    {
        if (!_loaded.TryGetValue(key, out var asset))
        {
            _loaded[key] = null;
            _ = LoadAsync(key, read);
        }

        return asset;
    }

    private async Task LoadAsync(string key, Func<Task<object?>> read)
    {
        var generation = _generation;
        Loading++;
        await _readers.WaitAsync();
        object? asset = null;
        try
        {
            if (generation == _generation)
            {
                asset = await read();
            }
        }
        finally
        {
            _readers.Release();
        }

        if (generation == _generation)
        {
            Loading--;
            _loaded[key] = asset;
            Arrived?.Invoke();
        }
    }

    private static async Task<object?> ReadShapeAsync(string path)
    {
        if (await ShapeStage.ReadAsync(path) is not { } model)
        {
            return null;
        }

        var parts = new List<(Mesh, Transform3D)>();
        var arrays = new List<(Vector3[] Points, int[] Indices, Transform3D Place)>();
        Aabb? box = null;
        foreach (var part in model.FindChildren("*", nameof(MeshInstance3D), recursive: true, owned: false).OfType<MeshInstance3D>())
        {
            var place = part.Transform;
            for (var parent = part.GetParent() as Node3D; parent is not null; parent = parent.GetParent() as Node3D)
            {
                place = parent.Transform * place;
            }

            parts.Add((part.Mesh, place));
            var bounds = place * part.Mesh.GetAabb();
            box = box?.Merge(bounds) ?? bounds;
            for (var surface = 0; surface < part.Mesh.GetSurfaceCount(); surface++)
            {
                var data = part.Mesh.SurfaceGetArrays(surface);
                arrays.Add((data[(int)Mesh.ArrayType.Vertex].AsVector3Array(), data[(int)Mesh.ArrayType.Index].AsInt32Array(), place));
            }
        }

        model.QueueFree();
        if (box is not { } whole || whole.Size.Length() < 1e-6f)
        {
            return null;
        }

        return await Task.Run(object? () =>
        {
            var triangles = arrays.SelectMany(array => array.Indices.Length > 0
                ? array.Indices.Select(index => array.Place * array.Points[index])
                : array.Points.Select(point => array.Place * point)).ToArray();
            var solid = new TriangleMesh();
            return solid.CreateFromFaces(triangles) ? new ShapeAsset(parts, whole, triangles, solid) : null;
        });
    }

    private static async Task<object?> ReadPictureAsync(string path)
    {
        var read = await Task.Run<(Image Full, Mask? Opaque, byte[] Small, Vector2I SmallSize)?>(() =>
        {
            var full = new Image();
            try
            {
                if (!File.Exists(path) || full.LoadPngFromBuffer(File.ReadAllBytes(path)) != Error.Ok)
                {
                    return null;
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                GD.PushWarning($"Couldn't read an image: {error.Message}");
                return null;
            }

            using var small = (Image)full.Duplicate();
            small.Convert(Image.Format.Rgb8);
            var scale = Math.Min(1f, SmallEdge / (float)Math.Max(small.GetWidth(), small.GetHeight()));
            small.Resize(Math.Max(1, (int)(small.GetWidth() * scale)), Math.Max(1, (int)(small.GetHeight() * scale)), Image.Interpolation.Bilinear);
            var opaque = OpaqueOf(full);
            full.GenerateMipmaps();
            return (full, opaque, small.GetData(), small.GetSize());
        });
        if (read is not { } picture)
        {
            return null;
        }

        using (picture.Full)
        {
            return new PictureAsset(ImageTexture.CreateFromImage(picture.Full), picture.Full.GetSize(), picture.Opaque, picture.Small, picture.SmallSize);
        }
    }

    /// <summary>In full size, so that thin lines are kept, or null for an image without transparency.</summary>
    private static Mask? OpaqueOf(Image image)
    {
        if (image.DetectAlpha() == Image.AlphaMode.None)
        {
            return null;
        }

        using var copy = (Image)image.Duplicate();
        copy.Convert(Image.Format.Rgba8);
        var pixels = copy.GetData();
        var opaque = new byte[pixels.Length / 4];
        for (var at = 0; at < opaque.Length; at++)
        {
            opaque[at] = pixels[(at * 4) + 3];
        }

        return new Mask(opaque, copy.GetWidth(), copy.GetHeight());
    }
}
