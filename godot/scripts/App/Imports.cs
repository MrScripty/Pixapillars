using Godot;
using Pixapillars.Generation;
using Pixapillars.Library;

namespace Pixapillars.App;

/// <summary>
/// Brings 3D models from elsewhere onto a wall of their own, where they can
/// be used like the ones made here. Each becomes a self-contained GLB file
/// with a picture of it.
/// </summary>
public sealed class Imports(Studio studio)
{
    public const string WallName = "Imported 3D models";
    private const int PictureEdge = 1024;
    private bool _isBusy;

    /// <summary>Imports files one after another and returns what came of them. Says so when one can't be used.</summary>
    public async Task<IReadOnlyList<GalleryImage>> AddAsync(IReadOnlyList<string> paths)
    {
        var added = new List<GalleryImage>();
        if (_isBusy)
        {
            studio.Say("Wait until the other 3D models are imported.");
            return added;
        }

        _isBusy = true;
        try
        {
            foreach (var path in paths)
            {
                studio.Say($"Importing {Path.GetFileName(path)}…");
                try
                {
                    added.Add(await AddAsync(path));
                }
                catch (Exception error) when (error is InvalidDataException or IOException or UnauthorizedAccessException)
                {
                    studio.Say($"{Path.GetFileName(path)} wasn't imported. {error.Message}");
                }
            }
        }
        catch (OperationCanceledException)
        {
            // The app is closing.
        }
        finally
        {
            _isBusy = false;
        }

        if (added.Count > 0)
        {
            studio.AnnounceWall();
            studio.Say($"{(added.Count == 1 ? added[0].Name : Ui.Words.Count(added.Count, "3D model", "3D models"))} imported to the wall \"{WallName}\".");
        }

        return added;
    }

    private async Task<GalleryImage> AddAsync(string path)
    {
        var isWhole = await Task.Run(() => ModelFile.Check(path), studio.Closing);
        var model = await ShapeStage.LoadAsync(path) ?? throw new InvalidDataException("The file can't be read as a 3D model.");
        byte[] glb;
        int vertices, faces;
        try
        {
            (vertices, faces) = Measure(model);
            if (faces == 0)
            {
                throw new InvalidDataException("There is no surface in it.");
            }

            glb = isWhole ? await File.ReadAllBytesAsync(path, studio.Closing) : Pack(model);
        }
        finally
        {
            model.QueueFree();
        }

        var temporary = Path.Combine(Path.GetTempPath(), $"pixapillars-{Guid.NewGuid():N}.glb");
        byte[] png;
        try
        {
            await File.WriteAllBytesAsync(temporary, glb, studio.Closing);
            png = await DrawAsync(temporary);
        }
        finally
        {
            File.Delete(temporary);
        }

        var wall = await studio.WallOfAsync(WallName);
        var name = Path.GetFileNameWithoutExtension(path);
        var id = Guid.NewGuid().ToString("N");
        var number = wall.NextNumber;
        var from = $"Imported from {Path.GetFileName(path)}";
        var image = new GalleryImage(
            id, number, $"{number:D5}-{id[..6]}.png", PictureEdge, PictureEdge, 0, from,
            new GenerationSettings(PictureEdge, PictureEdge, null, null, null, null), 0, DateTimeOffset.Now)
        {
            Name = name,
        };
        var shape = new GalleryShape($"{number:D5}-{id[..6]}.glb", vertices, faces, glb.Length, 0, from, new ShapeSettings(null, null, null, null), 0, DateTimeOffset.Now);
        await studio.Store.AddAsync(wall, image, png, CancellationToken.None);
        await studio.Store.AddShapeAsync(wall, id, shape, glb, CancellationToken.None);
        await studio.Thumbnails.PrepareAsync(wall, image, png);
        wall.Add(image);
        wall.Change(id, latest => latest with { Shape = shape });
        return wall.Find(id)!;
    }

    private async Task<byte[]> DrawAsync(string path)
    {
        var painter = studio.Thumbnails.Painter!;
        while (painter.IsBusy)
        {
            await Task.Delay(20, studio.Closing);
        }

        using var drawn = await painter.DrawAsync(path, new Vector2I(PictureEdge, PictureEdge)) ?? throw new InvalidDataException("The converted 3D model can't be read.");
        drawn.Convert(Image.Format.Rgb8);
        return drawn.SavePngToBuffer();
    }

    /// <summary>A 3D model of the gallery with its materials put in, for other programs.</summary>
    public static async Task<byte[]> PackAsync(string path)
    {
        var model = await ShapeStage.ReadAsync(path) ?? throw new IOException($"{Path.GetFileName(path)} can't be read.");
        try
        {
            return Pack(model);
        }
        catch (InvalidDataException error)
        {
            throw new IOException(error.Message, error);
        }
        finally
        {
            model.QueueFree();
        }
    }

    /// <summary>Writes a model with everything it refers to into one file.</summary>
    private static byte[] Pack(Node3D model)
    {
        var document = new GltfDocument();
        var state = new GltfState();
        return document.AppendFromScene(model, state) == Error.Ok && document.GenerateBuffer(state) is { Length: > 0 } glb
            ? glb
            : throw new InvalidDataException("The 3D model can't be converted.");
    }

    private static (int Vertices, int Faces) Measure(Node3D model)
    {
        var (vertices, faces) = (0, 0);
        foreach (var mesh in model.FindChildren("*", nameof(MeshInstance3D), recursive: true, owned: false).OfType<MeshInstance3D>().Select(part => part.Mesh))
        {
            for (var surface = 0; surface < mesh.GetSurfaceCount(); surface++)
            {
                if (mesh is ArrayMesh array && array.SurfaceGetPrimitiveType(surface) == Mesh.PrimitiveType.Triangles)
                {
                    var points = array.SurfaceGetArrayLen(surface);
                    var corners = array.SurfaceGetArrayIndexLen(surface);
                    vertices += points;
                    faces += (corners > 0 ? corners : points) / 3;
                }
            }
        }

        return (vertices, faces);
    }
}
