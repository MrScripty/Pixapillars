using Godot;
using Pixapillars.Library;
using Pixapillars.Scenes;

namespace Pixapillars.App;

/// <summary>A 3D model as it came from its file: its parts, its box, and its triangles for finding what is under the pointer.</summary>
public sealed record ShapeAsset(IReadOnlyList<(Mesh Mesh, Transform3D Place)> Parts, Aabb Box, Vector3[] Triangles, TriangleMesh Solid);

/// <summary>What stays of an image, for drawing it and for finding what is under the pointer.</summary>
public sealed record Outline(ImageTexture Texture, Mask Mask);

/// <summary>An image in full size, what of it isn't transparent if anything is, and its pixels in small for finding its background.</summary>
public sealed record PictureAsset(Texture2D Texture, Vector2 Size, Mask? Opaque, byte[] Small, Vector2I SmallSize)
{
    private const int MostBrushed = 6;
    private readonly Dictionary<float, Outline> _outlines = [];

    /// <summary>The last few masks that were drawn on, the latest at the end. Undo mostly returns to one of them.</summary>
    private readonly List<Brushed> _brushed = [];
    private byte[]? _colors;
    private LampPicture? _light;

    /// <summary>The image as the light of a lamp.</summary>
    public LampPicture Light => _light ??= new LampPicture(Texture);

    /// <summary>Whether the image can be seen at a place, given in fractions of its size from the top left.</summary>
    public bool Shows(Vector2 place, Outline? outline) =>
        Opaque?.Shows(place.X, place.Y) != false && outline?.Mask.Shows(place.X, place.Y) != false;

    /// <summary>What stays of the image for a piece that shows it, or null when all of it does.</summary>
    public Outline? CutOut(Piece piece)
    {
        if (piece.Strokes is not { Count: > 0 } strokes)
        {
            return piece.Cutout > 0 ? CutOut(piece.Cutout) : null;
        }

        var brushed = _brushed.Find(known => known.Tolerance == piece.Cutout && known.Drawn(strokes) == strokes.Count);
        if (brushed is null)
        {
            // From the mask that has the most of these strokes already, or else from the one without any.
            var start = _brushed.Where(known => known.Tolerance == piece.Cutout && known.Strokes.Count < strokes.Count && known.Drawn(strokes) == known.Strokes.Count)
                .MaxBy(known => known.Strokes.Count);
            var (width, height) = MaskBrush.SizeFor((int)Size.X, (int)Size.Y);
            var mask = start is null
                ? MaskBrush.Enlarge(piece.Cutout > 0 ? CutOut(piece.Cutout).Mask : null, width, height)
                : start.Outline.Mask with { Values = [.. start.Outline.Mask.Values] };
            var rest = strokes.Skip(start?.Strokes.Count ?? 0).ToArray();
            MaskBrush.Draw(mask, rest.Any(stroke => stroke.MatchesColor) ? Colors(mask) : null, rest);
            using var image = ImageOf(mask);
            brushed = new Brushed(piece.Cutout, new Outline(ImageTexture.CreateFromImage(image), mask)) { Strokes = strokes };
            if (_brushed.Count >= MostBrushed)
            {
                _brushed.RemoveAt(0);
            }
        }
        else if (!ReferenceEquals(brushed.Strokes, strokes))
        {
            // The last stroke is still being drawn.
            var stroke = strokes[^1];
            var mask = brushed.Outline.Mask;
            MaskBrush.Draw(mask, stroke.MatchesColor ? Colors(mask) : null, [stroke], brushed.Strokes[^1].Path.Count);
            using var image = ImageOf(mask);
            brushed.Outline.Texture.Update(image);
            brushed.Strokes = strokes;
        }

        _brushed.Remove(brushed);
        _brushed.Add(brushed);
        return brushed.Outline;
    }

    private Outline CutOut(float tolerance)
    {
        if (!_outlines.TryGetValue(tolerance, out var outline))
        {
            var mask = new Mask(Cutout.Find(Small, SmallSize.X, SmallSize.Y, tolerance), SmallSize.X, SmallSize.Y);
            using var image = ImageOf(mask);
            if (_outlines.Count > 8)
            {
                _outlines.Clear();
            }

            _outlines[tolerance] = outline = new Outline(ImageTexture.CreateFromImage(image), mask);
        }

        return outline;
    }

    /// <summary>The colors of the image in the size of a mask, kept because every stroke that matches them asks.</summary>
    private byte[] Colors(Mask mask)
    {
        if (_colors is null)
        {
            using var image = Texture.GetImage();
            image.ClearMipmaps();
            image.Convert(Image.Format.Rgb8);
            if (image.GetSize() != new Vector2I(mask.Width, mask.Height))
            {
                image.Resize(mask.Width, mask.Height, Image.Interpolation.Bilinear);
            }

            _colors = image.GetData();
        }

        return _colors;
    }

    private static Image ImageOf(Mask mask) => Image.CreateFromData(mask.Width, mask.Height, false, Image.Format.L8, mask.Values);

    /// <summary>A mask with strokes on it.</summary>
    private sealed class Brushed(float tolerance, Outline outline)
    {
        public float Tolerance { get; } = tolerance;

        public Outline Outline { get; } = outline;

        public required IReadOnlyList<BrushStroke> Strokes { get; set; }

        /// <summary>How many of these strokes are on it, counting a last one that went on since. None if it has others.</summary>
        public int Drawn(IReadOnlyList<BrushStroke> strokes)
        {
            if (ReferenceEquals(Strokes, strokes))
            {
                return strokes.Count;
            }

            if (Strokes.Count > strokes.Count)
            {
                return 0;
            }

            var last = Strokes.Count - 1;
            for (var index = 0; index < last; index++)
            {
                if (!ReferenceEquals(Strokes[index], strokes[index]))
                {
                    return 0;
                }
            }

            return ReferenceEquals(Strokes[last], strokes[last]) || (Strokes.Count == strokes.Count && strokes[last].Continues(Strokes[last])) ? Strokes.Count : 0;
        }
    }
}

/// <summary>
/// Loads what a scene shows and shares it between the objects that show the
/// same. Files are read off the main thread, a few at a time.
/// </summary>
public sealed class SceneAssets(GalleryStore store, Surrounds surrounds, Textures textures)
{
    /// <summary>Small enough that the grain of a background doesn't stop the search for its edge.</summary>
    private const int SmallEdge = 320;

    /// <summary>One takes about 6 MB of graphics memory, and there can be any number of versions to look through.</summary>
    private const int MostPictures = 72;
    private readonly Dictionary<string, object?> _loaded = new(StringComparer.Ordinal);
    private readonly HashSet<string> _coming = new(StringComparer.Ordinal);
    private readonly LinkedList<string> _pictures = new();
    private readonly SemaphoreSlim _readers = new(3, 3);

    /// <summary>Models without images of their own are small, and there can be hundreds of them.</summary>
    private readonly SemaphoreSlim _smallReaders = new(16, 16);
    private int _generation;

    /// <summary>Something finished loading.</summary>
    public event Action? Arrived;

    /// <summary>How many files are on their way.</summary>
    public int Loading { get; private set; }

    /// <summary>The 3D model if it is there. Otherwise it is loaded, unless its file can't be read.</summary>
    public ShapeAsset? Shape(GalleryImage image) => image.Shape is { } shape
        ? Get(shape.File, () => ReadShapeAsync(store.ShapePath(image.Wall, shape)), shape.File.EndsWith(AssetExport.SharesMaterials, StringComparison.Ordinal)) as ShapeAsset
        : null;

    public PictureAsset? Picture(GalleryImage image)
    {
        var picture = Get(image.Id, () => ReadPictureAsync(store.ImagePath(image.Wall, image))) as PictureAsset;
        Touch(image);
        return picture;
    }

    /// <summary>Whether an image is on its way. If it isn't there yet, this asks for it.</summary>
    public bool IsComing(GalleryImage image) => Picture(image) is null && _coming.Contains(image.Id);

    /// <summary>Keeps an image longer than those that weren't used since. What nobody uses is let go when there are too many.</summary>
    public void Touch(GalleryImage image)
    {
        if (_pictures.Last?.Value == image.Id || !_loaded.ContainsKey(image.Id))
        {
            return;
        }

        _pictures.Remove(image.Id);
        _pictures.AddLast(image.Id);
        while (_pictures.Count > MostPictures && !_coming.Contains(_pictures.First!.Value))
        {
            _loaded.Remove(_pictures.First.Value);
            _pictures.RemoveFirst();
        }
    }

    public SurroundAsset? Surround(string file) => Get($"surround {file}", async () => await surrounds.ReadAsync(file)) as SurroundAsset;

    /// <summary>An image that a material uses.</summary>
    public Texture2D? Texture(string file) => Get($"texture {file}", async () => await textures.ReadAsync(file)) as Texture2D;

    /// <summary>Lets go of everything, also of what is still loading.</summary>
    public void Clear()
    {
        _generation++;
        _loaded.Clear();
        _coming.Clear();
        _pictures.Clear();
        Loading = 0;
    }

    private object? Get(string key, Func<Task<object?>> read, bool isSmall = false)
    {
        if (!_loaded.TryGetValue(key, out var asset))
        {
            _loaded[key] = null;
            _coming.Add(key);
            _ = LoadAsync(key, read, isSmall ? _smallReaders : _readers);
        }

        return asset;
    }

    private async Task LoadAsync(string key, Func<Task<object?>> read, SemaphoreSlim readers)
    {
        var generation = _generation;
        Loading++;
        await readers.WaitAsync();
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
            readers.Release();
        }

        if (generation == _generation)
        {
            Loading--;
            _coming.Remove(key);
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
