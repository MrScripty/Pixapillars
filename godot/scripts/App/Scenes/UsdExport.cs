using Godot;
using Pixapillars.Library;
using Pixapillars.Scenes;
using Pixapillars.Shading;
using Pixapillars.Ui;
using Pixapillars.Usd;

namespace Pixapillars.App;

/// <summary>
/// Writes a scene as USD, with its 3D models, images and light, into a folder
/// of its own. A shot that has its own light or looks gets a file of its own
/// beside the scene; the others are cameras in it.
/// </summary>
public sealed partial class UsdExport(Studio studio, SceneAssets assets, SceneStage stage, SceneCanvas canvas) : Node
{
    private const string ModelFolder = "models";
    private const string TextureFolder = "textures";
    private static readonly Vector2I SkySize = new(1024, 512);

    /// <summary>The folder grows under this name, so that a half-written one can't be mistaken for a whole one.</summary>
    private const string Unfinished = ".unfinished";

    public bool IsBusy { get; private set; }

    public async Task ExportAsync(Project project, Scene whole, Viewpoint view)
    {
        if (IsBusy || canvas.IsRendering)
        {
            return;
        }

        IsBusy = canvas.IsRendering = true;
        var folder = Free(Path.Combine(studio.Exports, AssetExport.SafeName(project.Name), $"{AssetExport.SafeName(whole.Name)} USD"));
        var unfinished = folder + Unfinished;
        try
        {
            Directory.CreateDirectory(Path.Combine(unfinished, ModelFolder));
            Directory.CreateDirectory(Path.Combine(unfinished, TextureFolder));
            var work = new Work(unfinished);
            var cameras = whole.Shots.Select(shot => (shot.Name, shot.View)).Prepend(("View", view)).ToArray();
            await WriteAsync(work, whole.Name, whole with { OpenShot = null, View = view }, cameras);
            foreach (var shot in whole.Shots.Where(shot => shot.Light is not null || shot.Looks is not null))
            {
                await WriteAsync(work, $"{whole.Name} {shot.Name}", whole.In(shot), [(shot.Name, shot.View)]);
            }

            Directory.Move(unfinished, folder);
            studio.Say($"{whole.Name} was exported as USD.{Missing(work)}");
            OS.ShellOpen(folder);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            studio.Say($"The scene couldn't be exported. {error.Message}");
        }
        catch (OperationCanceledException)
        {
            // The app is closing.
        }
        finally
        {
            if (Directory.Exists(unfinished))
            {
                Directory.Delete(unfinished, recursive: true);
            }

            IsBusy = canvas.IsRendering = false;
            canvas.Refresh();
            stage.Again();
        }
    }

    /// <summary>Writes what was changed in a scene as a layer that lies on top of the USD file it came from.</summary>
    public async Task SaveEditsAsync(Project project, Scene whole, UsdOrigin origin)
    {
        if (IsBusy || canvas.IsRendering || studio.Usd.Step is not null || UsdDesk.FindPython() is not { } python)
        {
            return;
        }

        UsdSaved? result = null;
        var title = $"Saving edits of {Path.GetFileName(origin.File)}";
        await studio.Usd.WorkAsync(title, async cancellationToken =>
        {
            var folder = Directory.CreateTempSubdirectory("pixapillars-edits-").FullName;
            IsBusy = canvas.IsRendering = true;
            try
            {
                var edits = new UsdEdits(whole with { OpenShot = null }, origin, UsdDesk.Sizes, studio.Desk.TextOf);
                studio.Usd.Report(title, "What is new", null);
                var (fresh, lost) = await FreshAsync(edits, whole with { OpenShot = null }, Path.Combine(folder, "new"), cancellationToken);
                string[] places = [Path.GetDirectoryName(origin.File)!, Path.Combine(studio.Exports, AssetExport.SafeName(project.Name))];
                var description = Path.Combine(folder, "edits.json");
                await File.WriteAllTextAsync(description, edits.Write(places, fresh), cancellationToken);
                var kinds = Path.Combine(folder, "kinds.json");
                await File.WriteAllTextAsync(kinds, NodeKinds.Describe(), cancellationToken);
                var steps = new Progress<UsdProgress>(step => studio.Usd.Report(title, step.Words, step.Total > 1 ? (float)step.Done / step.Total : null));
                var saved = UsdSaved.Read(await UsdDesk.Helper(python).RunAsync(["write", description, "--kinds", kinds], steps, cancellationToken));
                result = saved with { Missed = [.. saved.Missed, .. lost] };
            }
            finally
            {
                Directory.Delete(folder, recursive: true);
                IsBusy = canvas.IsRendering = false;
                canvas.Refresh();
                stage.Again();
            }
        }, Path.GetFileName(origin.File));
        if (result is not null)
        {
            studio.Usd.Remember(whole, result);
        }
    }

    /// <summary>Writes the files of what the USD file doesn't have, and says whose files are gone.</summary>
    private async Task<(UsdFresh Fresh, IReadOnlyList<UsdNote> Lost)> FreshAsync(UsdEdits edits, Scene whole, string folder, CancellationToken cancellationToken)
    {
        const string Objects = "objects.usda";
        var pictures = edits.Pictures.ToArray();
        var looks = edits.Materials.ToArray();
        if (!edits.HasNewObjects && !edits.NeedsAround && pictures.Length == 0 && looks.Length == 0)
        {
            return (UsdFresh.None, []);
        }

        Directory.CreateDirectory(Path.Combine(folder, ModelFolder));
        Directory.CreateDirectory(Path.Combine(folder, TextureFolder));
        var work = new Work(folder);
        var paths = UsdFresh.None.Paths;
        if (edits.HasNewObjects)
        {
            var (objects, floor) = await ObjectsAsync(work, edits.NewObjects);
            paths = await Task.Run(() =>
            {
                using var to = new StreamWriter(Path.Combine(folder, Objects));
                return UsdWriter.WriteScene(to, new UsdStage("New", 1, objects, [], null, [], floor));
            }, cancellationToken);
        }

        string? around = null;
        if (edits.NeedsAround || looks.Length > 0)
        {
            await ShowAsync(whole);
        }

        var materials = await MaterialsAsync(work, looks, cancellationToken);
        if (edits.NeedsAround)
        {
            around = Dome(work, whole.Light)?.File;
        }

        var copies = new Dictionary<PictureName, string>();
        foreach (var picture in pictures)
        {
            if (studio.Desk.Find(picture) is { } image && studio.Store.ImagePath(image.Wall, image) is var path && File.Exists(path))
            {
                copies[picture] = work.Copy(path);
            }
        }

        var lost = whole.Pieces.Where(piece => work.Lost.Contains(piece.Id)).Select(piece => new UsdNote("/", $"The files of {piece.Name} are gone", "left out"))
            .Concat(whole.Pieces.Where(piece => work.Bare.Contains(piece.Id)).Select(piece => new UsdNote("/", $"The material of {piece.Name} couldn't be drawn, so it keeps the one before", "left out"))).ToArray();
        return (new UsdFresh(Path.GetFileName(folder), edits.HasNewObjects ? Objects : null, paths, copies, around) { Materials = materials }, lost);
    }

    /// <summary>Writes the materials that objects of a USD file have now. Programs that don't know nodes show their mean, since their images belong to the file.</summary>
    private async Task<IReadOnlyDictionary<string, UsdFreshMaterial>> MaterialsAsync(Work work, IReadOnlyList<(Piece Piece, Look Look)> looks, CancellationToken cancellationToken)
    {
        const string Materials = "materials.usda";
        var made = new List<(UsdSurface Mean, Look Look, ShaderNetwork Network)>();
        var numbers = new Dictionary<(string Material, Look Look), int>();
        var ofPieces = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var (piece, look) in looks)
        {
            // Objects that look alike share one, also when what is shown of them differs a little.
            var key = (look.Material!.Write(), look with { Material = null, Grade = null });
            if (!numbers.TryGetValue(key, out var number))
            {
                if (piece.Picture is not { } name || studio.Desk.Find(name) is not { } image || assets.Shape(image) is not { } shape
                    || (await stage.BakeAsync(piece, shape, canvas, cancellationToken, onlyMean: true)).Values.FirstOrDefault() is not { } mean)
                {
                    work.Bare.Add(piece.Id);
                    continue;
                }

                numbers[key] = number = made.Count;
                made.Add((mean.Surface, look with { Grade = null }, Named(work, look.Material!)));
            }

            work.HasGrades |= look.Grade is { Colors.IsNeutral: false };
            ofPieces[piece.Id] = number;
        }

        if (made.Count == 0)
        {
            return UsdFresh.None.Materials;
        }

        using var to = new StreamWriter(Path.Combine(work.Folder, Materials));
        var paths = UsdWriter.WriteMaterials(to, made);
        return ofPieces.ToDictionary(pair => pair.Key, pair => new UsdFreshMaterial(Materials, paths[pair.Value].Path, paths[pair.Value].HasOwn), StringComparer.Ordinal);
    }

    /// <summary>Copies the images of a material, and names them in it as the file has them.</summary>
    private ShaderNetwork Named(Work work, ShaderNetwork network) =>
        network.WithImages(network.Images.Distinct().ToDictionary(image => image, image => work.Shared(studio.Textures.PathOf(image)), StringComparer.Ordinal));

    private static string Missing(Work work)
    {
        var parts = new List<string>();
        if (work.Lost.Count > 0)
        {
            parts.Add($"{Words.Count(work.Lost.Count, "object", "objects")} whose files are gone");
        }

        if (work.HasGrades)
        {
            parts.Add("color corrections of surfaces");
        }

        if (work.HasBeams)
        {
            parts.Add("some of what its lamps can do here, such as thrown images and another falloff");
        }

        return parts.Count == 0 ? string.Empty : $" It is without {string.Join(" and ", parts)}.";
    }

    private async Task WriteAsync(Work work, string name, Scene scene, IReadOnlyList<(string Name, Viewpoint View)> cameras)
    {
        var (objects, floor) = await ObjectsAsync(work, scene);
        var document = new UsdStage(name, scene.FrameShape.Aspect, objects, Lights(work, scene.Lit(studio.Desk.TextOf)), Dome(work, scene.Light), cameras.Select(Camera).ToArray(), floor);
        await Task.Run(() =>
        {
            using var to = new StreamWriter(Path.Combine(work.Folder, $"{AssetExport.SafeName(name)}.usda"));
            UsdWriter.WriteScene(to, document);
        });
    }

    /// <summary>Has the stage load the files of a scene. Its sky can only be read once it was drawn.</summary>
    private async Task ShowAsync(Scene scene)
    {
        stage.Show(scene, studio.Desk);
        do
        {
            studio.Closing.ThrowIfCancellationRequested();
            await Frames.DrawnAsync(canvas);
        }
        while (stage.IsLoading || stage.IsMeasuring);
    }

    /// <summary>Writes the models of a scene, and says where they stand and what color its floor has.</summary>
    private async Task<(IReadOnlyList<UsdObject> Objects, System.Numerics.Vector3? Floor)> ObjectsAsync(Work work, Scene scene)
    {
        await ShowAsync(scene);
        var objects = new List<UsdObject>();
        foreach (var piece in scene.Pieces.Where(piece => !piece.Hidden && piece.Kind != PieceKind.Lamp))
        {
            if (piece.Picture is not { } shown || studio.Desk.Find(shown) is not { } image || await ModelAsync(work, piece, image) is not { } model)
            {
                work.Lost.Add(piece.Id);
                continue;
            }

            var look = scene.LookOf(piece, studio.Desk.TextOf);
            work.HasGrades |= look.Grade is { Colors.IsNeutral: false };
            var made = new UsdObject(piece.Id, piece.Name, model.File, Matrix(SceneStage.PlaceOf(piece.Placement, model.Box)), model.Surfaces, look) { Group = piece.Group };
            objects.Add(piece.Kind == PieceKind.Shape && assets.Shape(image) is { } shape ? await WithNodesAsync(work, piece, shape, made, model.Box) : made);
        }

        var light = scene.Light;
        var floor = light.Floor && light.Behind is Backdrop.Color or Backdrop.Sky ? Linear(new Color(light.FloorColor)) : (System.Numerics.Vector3?)null;
        return (objects, floor);
    }

    /// <summary>Adds the nodes that an object's material is made of, and the images of what they look like.</summary>
    private async Task<UsdObject> WithNodesAsync(Work work, Piece piece, ShapeAsset shape, UsdObject made, Aabb box)
    {
        // Many objects can be the same but for where they stand, and each takes a second.
        var key = (piece.Picture is { } picture ? studio.Desk.Find(picture)?.Shape?.File is { } model ? $"{picture} {model} {piece.Placement.Stretch}" : null : null, made.Look.Material);
        var canShare = key.Item1 is not null && !stage.DependsOnScene(piece);
        if (!canShare || !work.Baked.TryGetValue(key, out var baked))
        {
            var saved = new Dictionary<int, UsdSurface>();
            foreach (var (number, drawn) in await stage.BakeAsync(piece, shape, canvas, studio.Closing))
            {
                saved[number] = await work.SaveAsync($"{piece.Name} {made.Surfaces[number].Item1}", drawn);
            }

            baked = saved;
            if (canShare)
            {
                work.Baked[key] = baked;
            }
        }

        if (baked.Count == 0)
        {
            return made;
        }

        var surfaces = made.Surfaces.ToArray();
        var nodes = new Dictionary<string, UsdNodes>(StringComparer.Ordinal);
        for (var number = 0; number < surfaces.Length; number++)
        {
            var (mesh, own) = surfaces[number];
            if (!baked.TryGetValue(number, out var found))
            {
                continue;
            }

            surfaces[number] = (mesh, found);
            if (made.Look.Material is { } network)
            {
                nodes[mesh] = new UsdNodes(Named(work, network), own, Matrix(SceneStage.HomeOf(box)));
            }
        }

        return made with { Surfaces = surfaces, Nodes = nodes };
    }

    /// <summary>Writes the 3D model or board that an object shows, unless another object had the same.</summary>
    private async Task<Model?> ModelAsync(Work work, Piece piece, GalleryImage image)
    {
        var isShape = piece.Kind == PieceKind.Shape;
        var key = isShape ? image.Shape?.File ?? string.Empty : $"{image.Id} {piece.Cutout} {piece.Unlit} {string.Concat(piece.Strokes)}";
        if (work.Models.TryGetValue(key, out var known))
        {
            return known;
        }

        var file = $"{ModelFolder}/{work.Name(piece.Name)}.usda";
        List<UsdMesh> meshes;
        Model model;
        if (isShape && assets.Shape(image) is { } shape)
        {
            (meshes, var surfaces) = Read(work, shape, piece.Name);
            model = new Model(file, shape.Box, surfaces);
        }
        else if (!isShape && assets.Picture(image) is { } picture)
        {
            var (x, y) = (picture.Size / Math.Max(picture.Size.X, picture.Size.Y) / 2);
            var forward = System.Numerics.Vector3.UnitZ;
            meshes = [new UsdMesh("Board", [new(-x, y, 0), new(x, y, 0), new(x, -y, 0), new(-x, -y, 0)], [forward, forward, forward, forward], [new(0, 0), new(1, 0), new(1, 1), new(0, 1)], [0, 1, 2, 0, 2, 3])];
            model = new Model(file, new Aabb(new Vector3(-x, -y, -0.005f), new Vector3(2 * x, 2 * y, 0.01f)),
            [
                ("Board", new UsdSurface { Colors = work.Texture(piece.Name, CutOut(picture, piece)), Roughness = 0.85f, IsCutOut = piece.IsCut || picture.Opaque is not null, IsUnlit = piece.Unlit }),
            ]);
        }
        else
        {
            return null;
        }

        await Task.Run(() =>
        {
            using var to = new StreamWriter(Path.Combine(work.Folder, file));
            UsdWriter.WriteModel(to, meshes);
        });
        return work.Models[key] = model;
    }

    private static (List<UsdMesh> Meshes, List<(string, UsdSurface)> Surfaces) Read(Work work, ShapeAsset shape, string name)
    {
        var meshes = new List<UsdMesh>();
        var surfaces = new List<(string, UsdSurface)>();
        foreach (var (mesh, place) in shape.Parts)
        {
            var turn = place.Basis.Inverse().Transposed();
            for (var surface = 0; surface < mesh.GetSurfaceCount(); surface++)
            {
                var data = mesh.SurfaceGetArrays(surface);
                var points = data[(int)Mesh.ArrayType.Vertex].AsVector3Array();
                var corners = data[(int)Mesh.ArrayType.Index].AsInt32Array();
                var part = $"Part_{meshes.Count + 1}";
                var made = mesh.SurfaceGetMaterial(surface) as BaseMaterial3D;
                meshes.Add(new UsdMesh(
                    part,
                    points.Select(point => Vector(place * point)).ToArray(),
                    data[(int)Mesh.ArrayType.Normal].AsVector3Array().Select(normal => Vector((turn * normal).Normalized())).ToArray(),
                    data[(int)Mesh.ArrayType.TexUV].AsVector2Array().Select(at => new System.Numerics.Vector2(at.X, at.Y)).ToArray(),
                    corners.Length > 0 ? corners : Enumerable.Range(0, points.Length - (points.Length % 3)).ToArray())
                {
                    Colors = made is { VertexColorUseAsAlbedo: true } ? data[(int)Mesh.ArrayType.Color].AsColorArray().Select(color => new System.Numerics.Vector3(color.R, color.G, color.B)).ToArray() : [],
                });
                surfaces.Add((part, made is null ? new UsdSurface() : new UsdSurface
                {
                    Colors = work.Texture($"{name} colors", made.AlbedoTexture),
                    Tint = Linear(made.AlbedoColor),
                    Rough = work.Texture($"{name} surface", made.RoughnessTexture ?? made.MetallicTexture),
                    Roughness = made.Roughness,
                    Metallic = made.Metallic,
                    Bumps = made.NormalEnabled ? work.Texture($"{name} bumps", made.NormalTexture) : null,
                    BumpDepth = made.NormalScale,
                    HasPointColors = made.VertexColorUseAsAlbedo,
                    Ends = !made.TextureRepeat,
                }));
                if (SceneStage.IsRich(made))
                {
                    var isShining = made!.EmissionEnabled;
                    surfaces[^1] = (part, surfaces[^1].Item2 with
                    {
                        IsCutOut = made.Transparency != BaseMaterial3D.TransparencyEnum.Disabled,
                        Cut = made.Transparency == BaseMaterial3D.TransparencyEnum.AlphaScissor ? made.AlphaScissorThreshold : 0,
                        Opacity = made.AlbedoColor.A,
                        Shine = isShining ? work.Texture($"{name} glow", made.EmissionTexture) : null,
                        ShineColor = isShining ? Linear(made.Emission) * made.EmissionEnergyMultiplier : default,
                    });
                }
            }
        }

        return (meshes, surfaces);
    }

    /// <summary>The image with what is cut out of it made transparent.</summary>
    private static Texture2D CutOut(PictureAsset picture, Piece piece)
    {
        if (picture.CutOut(piece) is not { } cutout)
        {
            return picture.Texture;
        }

        using var image = picture.Texture.GetImage();
        using var outline = cutout.Texture.GetImage();
        image.ClearMipmaps();
        image.Convert(Image.Format.Rgba8);
        outline.Resize(image.GetWidth(), image.GetHeight(), Image.Interpolation.Bilinear);
        var (pixels, mask) = (image.GetData(), outline.GetData());
        for (var at = 0; at < mask.Length; at++)
        {
            pixels[(at * 4) + 3] = Math.Min(pixels[(at * 4) + 3], mask[at]);
        }

        using var cut = Image.CreateFromData(image.GetWidth(), image.GetHeight(), false, Image.Format.Rgba8, pixels);
        return ImageTexture.CreateFromImage(cut);
    }

    private UsdLight[] Lights(Work work, Scene scene)
    {
        var lights = new List<UsdLight>();
        var main = scene.Light;
        if (main.Sun > 0)
        {
            lights.Add(new UsdLight("Main light", UsdLightKind.Sun, Matrix(new Transform3D(SceneStage.SunTurn(main), Vector3.Zero)), Linear(SceneStage.SunColor(main)), main.Sun, main.Link)
            {
                Size = Math.Max(0.5f, 2 * main.Softness * SceneStage.SunSize),
                Diffuse = main.SunDiffuse ?? 1,
                Specular = main.SunShine ?? 1,
                HasShadow = main.SunShadow != 0,
            });
            work.HasBeams |= main.SunShadow is > 0 and < 1;
        }

        foreach (var piece in scene.Pieces.Where(piece => piece is { Hidden: false, Lamp: not null }))
        {
            var (lamp, placement) = (piece.Lamp!, piece.Placement);
            var box = SceneStage.BoxOf(lamp.Kind);
            var body = SceneStage.PlaceOf(placement, box);
            var place = new Transform3D(SceneStage.TurnOf(placement) * SceneStage.Downward, body * box.GetCenter());
            var scale = placement.Size / Math.Max(box.Size.X, Math.Max(box.Size.Y, box.Size.Z));
            var picture = lamp.Picture is { } name && studio.Desk.Find(name) is { } image ? studio.Store.ImagePath(image.Wall, image) : null;
            var kind = lamp.Kind switch { LampKind.Panel => UsdLightKind.Rectangle, LampKind.Disc => UsdLightKind.Disc, LampKind.Tube => UsdLightKind.Tube, _ => UsdLightKind.Ball };
            var isShown = kind == UsdLightKind.Rectangle && File.Exists(picture);
            work.HasBeams |= lamp.Falloff is not null || lamp.Shadow is > 0 and < 1 || (picture is not null && !isShown);
            lights.Add(new UsdLight(piece.Name, kind, Matrix(place), Linear(new Color(lamp.Color)), lamp.Strength, lamp.Link)
            {
                Size = SceneStage.LampSize / 2 * scale,
                Sides = new System.Numerics.Vector2(placement.Stretch.X, placement.Stretch.Z * (lamp.Kind == LampKind.Tube ? SceneStage.TubeWidth : 1)) * scale,
                File = isShown ? work.Copy(picture!) : null,
                Diffuse = lamp.Diffuse ?? 1,
                Specular = lamp.Shine ?? 1,
                HasShadow = lamp.Shadow != 0,
                Cone = lamp.Kind == LampKind.Spot ? lamp.Cone : null,
                Edge = lamp.Edge,
            });
        }

        return [.. lights];
    }

    /// <summary>The panorama of the scene, or a picture of its sky.</summary>
    private UsdDome? Dome(Work work, Lighting light)
    {
        if (light.Surroundings <= 0)
        {
            return null;
        }

        if (light is { Surround: { } around, Behind: not Backdrop.Sky } && File.Exists(studio.Surrounds.PathOf(around)))
        {
            return new UsdDome(work.Copy(studio.Surrounds.PathOf(around)), light.Surroundings, light.SurroundTurn) { Color = Linear(new Color(light.SurroundColor ?? LightGain.White)) };
        }

        using var sky = stage.DrawSky(SkySize);
        // The picture is as bright as the light is.
        return new UsdDome(work.Sky(sky), 1, 0);
    }

    private static UsdCamera Camera((string Name, Viewpoint View) camera) => new(camera.Name, Matrix(SceneStage.CameraPlace(camera.View)), camera.View);

    private static string Free(string folder)
    {
        for (var number = 2; ; number++)
        {
            if (!Directory.Exists(folder) && !Directory.Exists(folder + Unfinished))
            {
                return folder;
            }

            folder = number == 2 ? $"{folder} 2" : $"{folder[..folder.LastIndexOf(' ')]} {number}";
        }
    }

    private static System.Numerics.Vector3 Vector(Vector3 value) => new(value.X, value.Y, value.Z);

    private static System.Numerics.Vector3 Linear(Color color) => color.SrgbToLinear() is var linear ? new(linear.R, linear.G, linear.B) : default;

    /// <summary>For row vectors: each axis is a row, and the place is the last.</summary>
    private static System.Numerics.Matrix4x4 Matrix(Transform3D place)
    {
        var (x, y, z, at) = (place.Basis.X, place.Basis.Y, place.Basis.Z, place.Origin);
        return new(x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, z.X, z.Y, z.Z, 0, at.X, at.Y, at.Z, 1);
    }

    private sealed record Model(string File, Aabb Box, IReadOnlyList<(string Mesh, UsdSurface Surface)> Surfaces);

    /// <summary>What was written so far, so that nothing is written twice.</summary>
    private sealed class Work(string folder)
    {
        private readonly Dictionary<ulong, string> _textures = [];
        private readonly Dictionary<string, string> _shared = new(StringComparer.Ordinal);
        private readonly HashSet<string> _names = new(StringComparer.OrdinalIgnoreCase);

        public string Folder => folder;

        public Dictionary<string, Model> Models { get; } = new(StringComparer.Ordinal);

        public HashSet<string> Lost { get; } = new(StringComparer.Ordinal);

        /// <summary>Objects whose materials couldn't be drawn.</summary>
        public HashSet<string> Bare { get; } = new(StringComparer.Ordinal);

        /// <summary>The surfaces of objects that are made of nodes, for those that have the same.</summary>
        public Dictionary<(string? Model, ShaderNetwork? Material), IReadOnlyDictionary<int, UsdSurface>> Baked { get; } = [];

        public bool HasGrades { get; set; }

        /// <summary>Whether a lamp does something that USD has no word for.</summary>
        public bool HasBeams { get; set; }

        /// <summary>A file name nothing else has, without its ending.</summary>
        public string Name(string wanted)
        {
            var first = UsdWriter.Identifier(wanted);
            var free = first;
            for (var number = 2; !_names.Add(free); number++)
            {
                free = $"{first}_{number}";
            }

            return free;
        }

        public string? Texture(string name, Texture2D? texture)
        {
            if (texture is null)
            {
                return null;
            }

            if (!_textures.TryGetValue(texture.GetInstanceId(), out var file))
            {
                using var image = texture.GetImage();
                if (image.IsCompressed())
                {
                    // Compressed normal maps only have two of their three numbers.
                    var isFlat = image.GetFormat() == Image.Format.RgtcRg;
                    image.Decompress();
                    if (isFlat)
                    {
                        image.ClearMipmaps();
                        image.Convert(Image.Format.Rgb8);
                        var pixels = image.GetData();
                        for (var at = 0; at < pixels.Length; at += 3)
                        {
                            var (x, y) = ((pixels[at] / 127.5f) - 1, (pixels[at + 1] / 127.5f) - 1);
                            pixels[at + 2] = (byte)((MathF.Sqrt(Math.Max(0, 1 - (x * x) - (y * y))) * 127.5f) + 128);
                        }

                        image.SetData(image.GetWidth(), image.GetHeight(), false, Image.Format.Rgb8, pixels);
                    }
                }

                image.ClearMipmaps();
                _textures[texture.GetInstanceId()] = file = $"{TextureFolder}/{Name(name)}.png";
                Save(file, image.SavePngToBuffer());
            }

            return file;
        }

        public string Sky(Image sky)
        {
            var file = $"{TextureFolder}/{Name("sky")}.exr";
            sky.Convert(Image.Format.Rgbh);
            Save(file, sky.SaveExrToBuffer());
            return file;
        }

        /// <summary>Saves the images of a surface, and says what it is with them.</summary>
        public async Task<UsdSurface> SaveAsync(string name, BakedSurface baked)
        {
            return baked.Surface with
            {
                Colors = await PngAsync("colors", baked.Colors, !baked.Surface.IsCutOut),
                Rough = await PngAsync("surface", baked.Rough, true),
                Shine = await PngAsync("glow", baked.Shine, true),
                Bumps = await PngAsync("bumps", baked.Bumps, true),
            };

            async Task<string?> PngAsync(string what, byte[]? pixels, bool isOpaque)
            {
                if (pixels is null)
                {
                    return null;
                }

                var file = $"{TextureFolder}/{Name($"{name} {what}")}.png";
                await Task.Run(() =>
                {
                    var size = (int)Math.Sqrt(pixels.Length / 4);
                    using var image = Image.CreateFromData(size, size, false, Image.Format.Rgba8, pixels);
                    if (isOpaque)
                    {
                        image.Convert(Image.Format.Rgb8);
                    }

                    Save(file, image.SavePngToBuffer());
                });
                return file;
            }
        }

        /// <summary>A copy of a file that several may use, or null when it is gone.</summary>
        public string? Shared(string path)
        {
            if (!_shared.TryGetValue(path, out var file) && File.Exists(path))
            {
                _shared[path] = file = Copy(path);
            }

            return file;
        }

        public string Copy(string path)
        {
            var file = $"{TextureFolder}/{Name(Path.GetFileNameWithoutExtension(path))}{Path.GetExtension(path)}";
            File.Copy(path, Path.Combine(folder, file));
            return file;
        }

        private void Save(string file, byte[] content) => File.WriteAllBytes(Path.Combine(folder, file), content);
    }
}
