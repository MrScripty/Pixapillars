using System.Collections.Concurrent;
using Godot;
using Pixapillars.Library;

namespace Pixapillars.App;

/// <summary>
/// Makes, loads and keeps thumbnails. Decoding happens off the main thread and
/// only a bounded number stay in memory, so a wall can be any length.
/// </summary>
public sealed class Thumbnails(GalleryStore store) : IDisposable
{
    private const int LongEdge = 512;
    private const int Kept = 260;
    private const int UploadsPerFrame = 4;
    private const int Decoders = 4;
    private readonly Dictionary<string, LinkedListNode<Entry>> _entries = new(StringComparer.Ordinal);
    private readonly LinkedList<Entry> _byUse = new();
    private readonly HashSet<string> _loading = new(StringComparer.Ordinal);
    private readonly ConcurrentQueue<(Request Request, Image? Image)> _decoded = new();
    private readonly LinkedList<Request> _waiting = new();
    private readonly LinkedList<Request> _undrawn = new();
    private int _decoding;
    private bool _closed;

    /// <summary>Draws 3D models. Set once the window exists.</summary>
    public ShapePainter? Painter { get; set; }

    /// <summary>
    /// Returns what represents an image on the wall if it is in memory, and
    /// otherwise starts loading it: its 3D model once it has one, or the image.
    /// </summary>
    public Texture2D? Get(Wall wall, GalleryImage image, Func<bool> stillWanted)
    {
        // The image stands in while its 3D model is being drawn.
        return image.Shape is { } shape && GetShape(wall, image, shape, stillWanted) is { } drawn
            ? drawn
            : GetImage(wall, image, stillWanted);
    }

    public Texture2D? GetImage(Wall wall, GalleryImage image, Func<bool> stillWanted) => Find(image.Id)
        ?? Load(new Request(image.Id, store.ImagePath(wall, image), store.ThumbnailPath(wall, image), stillWanted));

    public Texture2D? GetShape(Wall wall, GalleryImage image, GalleryShape shape, Func<bool> stillWanted) => Find(shape.File)
        ?? Load(new Request(shape.File, store.ShapePath(wall, shape), store.PreviewPath(wall, shape), stillWanted)
        {
            // Shaped like the image, so the tile keeps its place on the wall.
            DrawnSize = new Vector2I(image.Width, image.Height),
        });

    /// <summary>Makes the thumbnail of a new image from its PNG bytes and keeps it ready to show.</summary>
    public async Task PrepareAsync(Wall wall, GalleryImage image, byte[] png)
    {
        var path = store.ThumbnailPath(wall, image);
        var small = await Task.Run(() =>
        {
            var full = new Image();
            if (full.LoadPngFromBuffer(png) != Error.Ok)
            {
                full.Dispose();
                return null;
            }

            return Shrink(full, path);
        });
        Keep(image.Id, small);
    }

    /// <summary>
    /// Runs once per frame: starts waiting loads and moves decoded thumbnails
    /// to the GPU, a few at a time. Returns whether any arrived.
    /// </summary>
    public bool Advance()
    {
        // Newest requests first, and none for tiles that were only scrolled past.
        while (_decoding < Decoders && _waiting.First is { Value: var request })
        {
            _waiting.RemoveFirst();
            if (request.StillWanted())
            {
                _decoding++;
                _ = Task.Run(() => _decoded.Enqueue((request, Read(request))));
            }
            else
            {
                _loading.Remove(request.Id);
            }
        }

        var arrived = false;
        for (var count = 0; count < UploadsPerFrame && _decoded.TryDequeue(out var item); count++)
        {
            _decoding--;
            if (item.Image is null && item.Request.DrawnSize is not null && File.Exists(item.Request.SourcePath))
            {
                _undrawn.AddLast(item.Request);
                continue;
            }

            _loading.Remove(item.Request.Id);
            Keep(item.Request.Id, item.Image);
            arrived = true;
        }

        if (Painter is { IsBusy: false } painter && _undrawn.First is { Value: var undrawn })
        {
            _undrawn.RemoveFirst();
            _ = DrawAsync(painter, undrawn);
        }

        return arrived;
    }

    public void Forget(Wall wall, GalleryImage image)
    {
        Drop(image.Id);
        File.Delete(store.ThumbnailPath(wall, image));
        if (image.Shape is { } shape)
        {
            Forget(wall, shape);
        }
    }

    public void Forget(Wall wall, GalleryShape shape)
    {
        Drop(shape.File);
        File.Delete(store.PreviewPath(wall, shape));
    }

    public void Dispose()
    {
        _closed = true;
        _waiting.Clear();
        _undrawn.Clear();
        _entries.Clear();
        _byUse.Clear();
    }

    /// <summary>Returns null, never an exception, for an image that can't be read: its tile stays empty.</summary>
    private static Image? Read(Request request)
    {
        var image = new Image();
        try
        {
            if (File.Exists(request.SavedPath) && image.LoadWebpFromBuffer(File.ReadAllBytes(request.SavedPath)) == Error.Ok)
            {
                image.GenerateMipmaps();
                return image;
            }

            if (request.DrawnSize is null
                && File.Exists(request.SourcePath)
                && image.LoadPngFromBuffer(File.ReadAllBytes(request.SourcePath)) == Error.Ok)
            {
                return Shrink(image, request.SavedPath);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            GD.PushWarning($"Couldn't read an image: {error.Message}");
        }

        image.Dispose();
        return null;
    }

    private static Image Shrink(Image image, string savePath)
    {
        var scale = Math.Min(1f, (float)LongEdge / Math.Max(image.GetWidth(), image.GetHeight()));
        if (scale < 1)
        {
            image.Resize(
                Math.Max(1, (int)MathF.Round(image.GetWidth() * scale)),
                Math.Max(1, (int)MathF.Round(image.GetHeight() * scale)),
                Image.Interpolation.Lanczos);
        }

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(savePath)!);
            File.WriteAllBytes(savePath, image.SaveWebpToBuffer(lossy: true, quality: 0.86f));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // Without a saved thumbnail the image is only slower to show next time.
            GD.PushWarning($"Couldn't save a thumbnail: {error.Message}");
        }

        image.GenerateMipmaps();
        return image;
    }

    private Texture2D? Find(string id)
    {
        if (!_entries.TryGetValue(id, out var node))
        {
            return null;
        }

        _byUse.Remove(node);
        _byUse.AddFirst(node);
        return node.Value.Texture;
    }

    private Texture2D? Load(Request request)
    {
        if (!_entries.ContainsKey(request.Id) && _loading.Add(request.Id))
        {
            _waiting.AddFirst(request);
        }

        return null;
    }

    private async Task DrawAsync(ShapePainter painter, Request request)
    {
        var size = (Vector2)request.DrawnSize!.Value;
        var scale = LongEdge / Math.Max(size.X, size.Y);
        var drawn = await painter.DrawAsync(request.SourcePath, new Vector2I((int)MathF.Round(size.X * scale), (int)MathF.Round(size.Y * scale)));
        var saved = drawn is null ? null : await Task.Run(() => Shrink(drawn, request.SavedPath));
        _decoded.Enqueue((request with { DrawnSize = null }, saved));
        _decoding++;
    }

    private void Drop(string id)
    {
        if (_entries.Remove(id, out var node))
        {
            _byUse.Remove(node);
        }
    }

    private void Keep(string id, Image? image)
    {
        if (_closed || _entries.ContainsKey(id))
        {
            image?.Dispose();
            return;
        }

        var texture = image is null ? null : ImageTexture.CreateFromImage(image);
        image?.Dispose();
        _entries[id] = _byUse.AddFirst(new Entry(id, texture));
        while (_byUse.Count > Kept)
        {
            _entries.Remove(_byUse.Last!.Value.Id);
            _byUse.RemoveLast();
        }
    }

    /// <summary>Where a thumbnail is saved and what it can be made from again.</summary>
    private sealed record Request(string Id, string SourcePath, string SavedPath, Func<bool> StillWanted)
    {
        /// <summary>Set when the source is a 3D model, which has to be drawn in these proportions.</summary>
        public Vector2I? DrawnSize { get; init; }
    }

    private sealed record Entry(string Id, Texture2D? Texture);
}
