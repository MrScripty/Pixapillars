using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Godot;
using Pixapillars.Generation;
using Pixapillars.Library;
using Pixapillars.Scenes;
using Pixapillars.Shading;
using Pixapillars.Ui;
using Pixapillars.Usd;

namespace Pixapillars.App;

/// <summary>What the work on a USD file is at.</summary>
/// <param name="Title">What is done.</param>
/// <param name="Detail">With which part of it.</param>
/// <param name="Part">How much of it is done, or null when that isn't known.</param>
public sealed record UsdStep(string Title, string Detail, float? Part);

/// <summary>
/// Opens USD files as scenes. The program that reads them works in a folder
/// of its own; what comes of it goes to a wall for that file, like other
/// imported 3D models. The file itself is only read.
/// </summary>
public sealed class UsdDesk
{
    private const int PictureEdge = 512;
    private const int Together = 12;
    private const long LargestImage = 400_000_000;
    private readonly Studio _studio;
    private readonly string _origins;
    private readonly SurfaceShelf _shelf;
    private readonly Dictionary<string, UsdOrigin?> _known = new(StringComparer.Ordinal);
    private readonly Dictionary<string, UsdSaved> _saved = new(StringComparer.Ordinal);
    private CancellationTokenSource? _stop;
    private Func<Task>? _then;

    public UsdDesk(Studio studio, string folder)
    {
        _studio = studio;
        _origins = Path.Combine(folder, "scenes");
        _shelf = SurfaceShelf.Shared = new SurfaceShelf(folder, studio.Textures);
    }

    /// <summary>What it is at changed.</summary>
    public event Action? Changed;

    /// <summary>A file was opened as a scene.</summary>
    public event Action<Project, Scene>? Opened;

    /// <summary>The edits of a scene were written.</summary>
    public event Action<string>? Saved;

    /// <summary>How large lamps are here.</summary>
    internal static UsdArrival.Sizes Sizes { get; } = new(SceneStage.LampSize, SceneStage.TubeWidth, SceneStage.SunSize);

    /// <summary>What is being done, or null.</summary>
    public UsdStep? Step { get; private set; }

    /// <summary>The file that waits for OpenUSD to be installed, or null.</summary>
    public string? Waiting { get; private set; }

    public static bool CanBe(string path) => Extensions.Contains(Path.GetExtension(path).ToLowerInvariant());

    public static IReadOnlyList<string> Extensions { get; } = [".usd", ".usda", ".usdc", ".usdz"];

    /// <summary>What is known about the file a scene came from, or null when it came from none or that was lost.</summary>
    public UsdOrigin? OriginOf(Scene scene)
    {
        if (scene.Usd is not { } name)
        {
            return null;
        }

        if (!_known.TryGetValue(name, out var origin))
        {
            var path = Path.Combine(_origins, name);
            try
            {
                origin = File.Exists(path) ? UsdOrigin.Read(File.ReadAllText(path)) : null;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                GD.PushWarning($"Couldn't read what is known about a USD file: {error.Message}");
            }

            _known[name] = origin;
        }

        return origin;
    }

    /// <summary>What came of saving the edits of a scene the last time since the app was started, or null.</summary>
    public UsdSaved? SavedOf(Scene scene) => _saved.GetValueOrDefault(scene.Id);

    internal void Remember(Scene scene, UsdSaved saved)
    {
        _saved[scene.Id] = saved;
        Saved?.Invoke(scene.Id);
    }

    public void Stop()
    {
        _stop?.Cancel();
        if (Waiting is not null)
        {
            Waiting = null;
            Changed?.Invoke();
        }
    }

    /// <summary>Opens a file as a new scene.</summary>
    /// <param name="path">The file.</param>
    /// <param name="project">Where the scene goes, or null for where the user is.</param>
    /// <param name="byPart">Whether every mesh is an object, and not only what the file calls a whole.</param>
    public async Task OpenAsync(string path, Project? project = null, bool byPart = false)
    {
        if (Step is not null)
        {
            _studio.Say("Wait until the other USD file is done.");
            return;
        }

        if (FindPython() is not { } python)
        {
            WaitFor(path, () => OpenAsync(path, project, byPart));
            return;
        }

        var name = Path.GetFileName(path);
        await WorkAsync($"Opening {name}", async cancellationToken =>
        {
            var folder = Directory.CreateTempSubdirectory("pixapillars-usd-").FullName;
            try
            {
                var kinds = Path.Combine(folder, "kinds.json");
                await File.WriteAllTextAsync(kinds, NodeKinds.Describe(), cancellationToken);
                string[] arguments = ["read", path, folder, "--kinds", kinds, "--most", $"{Scene.MostPieces - 20}", .. byPart ? new[] { "--parts" } : []];
                await Helper(python).RunAsync(arguments, new Progress<UsdProgress>(step => Report($"Opening {name}", step.Words, step.Total > 1 ? (float)step.Done / step.Total / 2 : null)), cancellationToken);
                var file = await UsdFile.ReadAsync(folder, cancellationToken);
                if (file.Objects.Count == 0 && file.Lights.Count == 0 && file.Cameras.Count == 0)
                {
                    throw new UsdException(file.Missing.Count > 0 ? $"Nothing in it can be shown. {file.Missing[0].Words}." : "It is empty.");
                }

                Report($"Opening {name}", "Materials", 0.5f);
                var lost = (await _shelf.AddAsync(file.Materials, folder, cancellationToken)).ToList();
                var assets = await BringAsync(name, file, folder, lost, cancellationToken);
                await ArriveAsync(path, project, file with { Missing = [.. file.Missing, .. lost] }, assets);
            }
            finally
            {
                Directory.Delete(folder, recursive: true);
            }
        }, name);
    }

    /// <summary>Offers to install OpenUSD, and does something with a file once it is there.</summary>
    internal void WaitFor(string path, Func<Task> then)
    {
        (Waiting, _then) = (path, then);
        Changed?.Invoke();
    }

    /// <summary>Installs OpenUSD as the launcher does, and then opens what waited for it.</summary>
    public async Task InstallAsync()
    {
        if (Step is not null || Waiting is null || _then is not { } then)
        {
            return;
        }

        Waiting = null;
        var isThere = false;
        await WorkAsync("Getting OpenUSD", async cancellationToken =>
        {
            var start = new ProcessStartInfo("bash") { UseShellExecute = false, RedirectStandardError = true, RedirectStandardOutput = true };
            start.ArgumentList.Add(Launcher);
            start.ArgumentList.Add("--get-usd");
            using var process = Process.Start(start) ?? throw new UsdException("The launcher can't be started.");
            try
            {
                var output = process.StandardOutput.ReadToEndAsync(cancellationToken);
                var errors = await process.StandardError.ReadToEndAsync(cancellationToken);
                await output;
                await process.WaitForExitAsync(cancellationToken);
                if (process.ExitCode != 0)
                {
                    var last = errors.Split('\n', StringSplitOptions.RemoveEmptyEntries).LastOrDefault() ?? "Look at ./launcher.sh --get-usd.";
                    throw new UsdException(last.Replace("[error] ", string.Empty, StringComparison.Ordinal));
                }
            }
            finally
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                }
            }

            isThere = true;
        }, "OpenUSD");
        if (isThere)
        {
            await then();
        }
    }

    private static string Root => Path.GetFullPath(Path.Combine(ProjectSettings.GlobalizePath("res://"), ".."));

    private static string Launcher => Path.Combine(Root, "launcher.sh");

    /// <summary>The Python named by the environment, or the one that the launcher made meanwhile.</summary>
    internal static string? FindPython()
    {
        var installed = Path.Combine(Root, "redistributable", "usd");
        return UsdHelper.FindPython() ?? (IsSame(Path.Combine(installed, "installed.txt"), ProjectSettings.GlobalizePath("res://usd/requirements.txt")) ? Path.Combine(installed, "bin", "python") : null);

        // An app that needs another version offers to get it.
        static bool IsSame(string made, string wanted)
        {
            try
            {
                return File.Exists(made) && File.Exists(wanted) && File.ReadAllBytes(made).AsSpan().SequenceEqual(File.ReadAllBytes(wanted));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                return false;
            }
        }
    }

    internal static UsdHelper Helper(string python) => new(python, ProjectSettings.GlobalizePath("res://usd/pixusd"));

    /// <summary>Does one thing at a time, and says when it didn't work.</summary>
    internal async Task WorkAsync(string title, Func<CancellationToken, Task> work, string about)
    {
        using var stop = _stop = CancellationTokenSource.CreateLinkedTokenSource(_studio.Closing);
        Report(title, string.Empty, null);
        try
        {
            await work(stop.Token);
        }
        catch (UsdException error)
        {
            _studio.Say($"{about}: {error.Message}");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or System.ComponentModel.Win32Exception)
        {
            _studio.Say($"{about}: {error.Message}");
        }
        catch (OperationCanceledException)
        {
            // The user stopped it, or the app is closing.
        }
        finally
        {
            (_stop, Step) = (null, null);
            Changed?.Invoke();
        }
    }

    internal void Report(string title, string detail, float? part)
    {
        if (_stop is null)
        {
            // A step that arrives after the end.
            return;
        }

        Step = new UsdStep(title, detail, part);
        Changed?.Invoke();
    }

    /// <summary>Puts the shapes on a wall for this file, and keeps its images. What is there already isn't made again.</summary>
    private async Task<UsdAssets> BringAsync(string name, UsdFile file, string folder, List<UsdNote> lost, CancellationToken cancellationToken)
    {
        var wall = await _studio.WallOfAsync($"USD: {name}");
        await AddModelsAsync(wall, name, file.Models, folder, cancellationToken);
        var models = file.Models.Select(model => (PictureName?)new PictureName(wall.Id, IdOf(wall, model.Key))).ToArray();

        var pictures = new Dictionary<string, PictureName>(StringComparer.Ordinal);
        foreach (var light in file.Lights.Where(light => light is { Kind: not UsdLamp.Dome, Image: not null }).DistinctBy(light => light.Image))
        {
            if (await AddPictureAsync(wall, name, light.Name, Path.Combine(folder, light.Image!), cancellationToken) is { } picture)
            {
                pictures[light.Image!] = picture;
            }
            else
            {
                lost.Add(new UsdNote(light.Path, "The image it shines with can't be read", "gone"));
            }
        }

        _studio.AnnounceWall();
        return new UsdAssets(models, pictures, await PanoramaAsync(name, file, folder, lost));
    }

    private static string IdOf(Wall wall, string key) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{wall.Id} {key}")))[..32].ToLowerInvariant();

    /// <summary>Draws and keeps the shapes that aren't on the wall yet, many at a time, since each has to wait for the screen.</summary>
    private async Task AddModelsAsync(Wall wall, string file, IReadOnlyList<UsdModel> models, string folder, CancellationToken cancellationToken)
    {
        var fresh = models.DistinctBy(model => model.Key).Where(model => wall.Find(IdOf(wall, model.Key)) is not { Shape: not null }).ToArray();
        var place = _studio.Thumbnails.Painter!.GetParent();
        var painters = Enumerable.Range(0, Math.Min(Together, fresh.Length)).Select(_ => new ShapePainter()).ToArray();
        foreach (var painter in painters)
        {
            place.AddChild(painter);
        }

        using var held = _shelf.Hold();
        try
        {
            var done = 0;
            foreach (var some in fresh.Chunk(Together))
            {
                Report($"Opening {file}", some[0].Name, 0.5f + (0.5f * done / fresh.Length));
                var drawn = await Task.WhenAll(some.Select((model, index) => DrawAsync(painters[index], model, Path.Combine(folder, $"{model.Key}.glb"))));
                cancellationToken.ThrowIfCancellationRequested();
                await KeepAsync(wall, file, some.Zip(drawn).ToArray());
                done += some.Length;
            }
        }
        finally
        {
            foreach (var painter in painters)
            {
                painter.QueueFree();
            }
        }
    }

    private static async Task<(byte[] Glb, byte[] Png)> DrawAsync(ShapePainter painter, UsdModel model, string path)
    {
        using var drawn = await painter.DrawAsync(path, new Vector2I(PictureEdge, PictureEdge)) ?? throw new InvalidDataException($"The shape of {model.Name} can't be read.");
        return await Task.Run(async () =>
        {
            drawn.Convert(Image.Format.Rgb8);
            return (await File.ReadAllBytesAsync(path), drawn.SavePngToBuffer());
        });
    }

    /// <summary>Once some are drawn, all of them are kept, so that a stop leaves nothing half done.</summary>
    private async Task KeepAsync(Wall wall, string file, IReadOnlyList<(UsdModel Model, (byte[] Glb, byte[] Png) Files)> drawn)
    {
        var first = wall.NextNumber;
        var made = drawn.Select((item, index) =>
        {
            // One that was drawn before, when the app was closed in the middle, only misses its shape.
            var id = IdOf(wall, item.Model.Key);
            var known = wall.Find(id);
            var image = known ?? Describe(id, file, item.Model.Name, PictureEdge, PictureEdge, first + index);
            var shape = new GalleryShape(
                $"{image.Number:D5}-{id[..6]}{AssetExport.SharesMaterials}", item.Model.Points, item.Model.Triangles, item.Files.Glb.Length, 0, image.Model, new ShapeSettings(null, null, null, null), 0, DateTimeOffset.Now);
            return (Image: image, Shape: shape, item.Files, IsNew: known is null);
        }).ToArray();
        await Task.Run(async () =>
        {
            foreach (var item in made)
            {
                if (item.IsNew)
                {
                    await _studio.Store.AddAsync(wall, item.Image, item.Files.Png, CancellationToken.None);
                }

                await _studio.Store.AddShapeAsync(wall, item.Image.Id, item.Shape, item.Files.Glb, CancellationToken.None);
            }
        });
        await Task.WhenAll(made.Where(item => item.IsNew).Select(item => _studio.Thumbnails.PrepareAsync(wall, item.Image, item.Files.Png)));
        foreach (var item in made)
        {
            if (item.IsNew)
            {
                wall.Add(item.Image);
            }

            wall.Change(item.Image.Id, latest => latest with { Shape = item.Shape });
        }
    }

    /// <summary>The image that a lamp shines with. Returns null when it can't be read.</summary>
    private async Task<PictureName?> AddPictureAsync(Wall wall, string file, string name, string path, CancellationToken cancellationToken)
    {
        var read = await Task.Run(() =>
        {
            if (new FileInfo(path) is not { Exists: true, Length: <= LargestImage } || Image.LoadFromFile(path) is not { } image || image.IsEmpty())
            {
                return ((byte[] Png, Vector2I Size, string Key)?)null;
            }

            using (image)
            {
                using var shown = image.GetFormat() is Image.Format.Rgb8 or Image.Format.Rgba8 or Image.Format.L8 ? (Image)image.Duplicate() : ForScreens(image);
                var png = shown.SavePngToBuffer();
                return (png, image.GetSize(), Convert.ToHexString(SHA256.HashData(png)));
            }
        }, cancellationToken);
        if (read is not var (content, size, key))
        {
            return null;
        }

        var id = IdOf(wall, key);
        if (wall.Find(id) is null)
        {
            var image = Describe(id, file, name, size.X, size.Y, wall.NextNumber);
            await _studio.Store.AddAsync(wall, image, content, CancellationToken.None);
            await _studio.Thumbnails.PrepareAsync(wall, image, content);
            wall.Add(image);
        }

        return new PictureName(wall.Id, id);
    }

    /// <summary>Numbers of light as a usual image. The engine only does this for images that have whole numbers already.</summary>
    private static Image ForScreens(Image image)
    {
        image.Convert(Image.Format.Rgbf);
        var light = MemoryMarshal.Cast<byte, float>(image.GetData());
        var pixels = new byte[light.Length];
        for (var at = 0; at < pixels.Length; at++)
        {
            var level = Math.Clamp(light[at], 0, 1);
            pixels[at] = (byte)(((level <= 0.0031308f ? level * 12.92f : (1.055f * MathF.Pow(level, 1 / 2.4f)) - 0.055f) * 255) + 0.5f);
        }

        return Image.CreateFromData(image.GetWidth(), image.GetHeight(), false, Image.Format.Rgb8, pixels);
    }

    private static GalleryImage Describe(string id, string file, string name, int width, int height, int number) =>
        new(id, number, $"{number:D5}-{id[..6]}.png", width, height, 0, $"From {file}", new GenerationSettings(width, height, null, null, null, null), 0, DateTimeOffset.Now)
        {
            Name = name,
        };

    /// <summary>The panorama that lights the file, or a white one for light of one color. Returns null when it has none that can be shown.</summary>
    private async Task<string?> PanoramaAsync(string name, UsdFile file, string folder, List<UsdNote> lost)
    {
        if (UsdArrival.DomesOf(file).FirstOrDefault() is not { } dome)
        {
            return null;
        }

        string from;
        if (dome.Image is { } image)
        {
            from = Path.Combine(folder, $"{AssetExport.SafeName(Path.GetFileNameWithoutExtension(name))} {AssetExport.SafeName(dome.Name)}{Path.GetExtension(image)}");
            File.Copy(Path.Combine(folder, image), from, overwrite: true);
        }
        else
        {
            from = Path.Combine(folder, "White.png");
            using var white = Image.CreateEmpty(64, 32, false, Image.Format.Rgb8);
            white.Fill(Colors.White);
            white.SavePng(from);
        }

        try
        {
            return await _studio.Surrounds.FindAsync(from) ?? await _studio.Surrounds.AddAsync(from, stretches: true);
        }
        catch (InvalidDataException error)
        {
            lost.Add(new UsdNote(dome.Path, $"Its light isn't shown. {error.Message}".TrimEnd('.'), "gone"));
            return null;
        }
    }

    /// <summary>Makes the scene, and remembers what it was at first.</summary>
    private async Task ArriveAsync(string path, Project? project, UsdFile file, UsdAssets assets)
    {
        if (project is null || !_studio.Book.Projects.Contains(project))
        {
            // It could have been deleted meanwhile.
            project = await _studio.Book.HomeAsync();
        }

        var known = $"{Guid.NewGuid():N}.json";
        UsdOrigin? origin = null;
        var scene = await _studio.Book.CreateSceneAsync(project, Path.GetFileNameWithoutExtension(path), empty =>
        {
            (var filled, origin) = UsdArrival.Make(empty, Path.GetFullPath(path), file, assets, Sizes);
            return filled with { Usd = known };
        }, async () =>
        {
            Directory.CreateDirectory(_origins);
            await AtomicFile.WriteAsync(Path.Combine(_origins, known), Encoding.UTF8.GetBytes(origin!.Write()), CancellationToken.None);
        });
        _known[known] = origin;
        _studio.Say($"{Path.GetFileName(path)} is open: {Words.Count(scene.Pieces.Count, "object", "objects")}.{(origin!.Missing.Count > 0 ? " Not all is shown as in the file; the scene's USD button says what." : string.Empty)}");
        Opened?.Invoke(project, scene);
    }
}
