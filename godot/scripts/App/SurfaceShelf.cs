using System.Runtime.InteropServices;
using Godot;
using Pixapillars.Library;
using Pixapillars.Shading;
using Pixapillars.Usd;

namespace Pixapillars.App;

/// <summary>
/// The materials of models from USD files. A model only names its materials,
/// so that hundreds of objects share the same images in memory.
/// </summary>
public sealed class SurfaceShelf(string folder, Textures textures)
{
    private const int LargestEdge = 4096;

    /// <summary>Larger images are compressed on the graphics card, which takes a quarter of the memory.</summary>
    private const int LargestLoose = 1024;
    private static readonly float[] AsNormals = [2, 2, 2, -1, -1, -1];

    /// <summary>What is being read, so that all who ask meanwhile get the same.</summary>
    private readonly Dictionary<string, Task<Resource?>> _reading = new(StringComparer.Ordinal);

    /// <summary>The nodes of the materials that were read, by their identifiers.</summary>
    private readonly Dictionary<string, ShaderNetwork> _networks = new(StringComparer.Ordinal);

    /// <summary>What was read while someone wanted it to stay.</summary>
    private List<Resource>? _held;

    /// <summary>The one of this app. Models are read in many places, and all of them mean this one.</summary>
    public static SurfaceShelf? Shared { get; set; }

    private string Materials => Path.Combine(folder, "materials");

    private string Images => Path.Combine(folder, "images");

    /// <summary>Keeps everything in memory that is read until this is given back.</summary>
    public IDisposable Hold()
    {
        _held = [];
        return new Holding(() => _held = null);
    }

    /// <summary>
    /// The same for everyone who asks for it. The engine knows what is still
    /// in use; what nothing shows any more is read again.
    /// </summary>
    private async Task<T?> SharedAsync<T>(string name, Func<Task<T?>> read)
        where T : Resource
    {
        var path = $"usd-shelf://{name}";
        if (ResourceLoader.GetCachedRef(path) is T there)
        {
            _held?.Add(there);
            return there;
        }

        if (!_reading.TryGetValue(path, out var reading))
        {
            _reading[path] = reading = Read();
        }

        return (T?)await reading;

        async Task<Resource?> Read()
        {
            // Not at once, since it has to be in the list first.
            await Task.Yield();
            try
            {
                var resource = await read();
                if (resource is not null)
                {
                    resource.TakeOverPath(path);
                    _held?.Add(resource);
                }

                return resource;
            }
            finally
            {
                _reading.Remove(path);
            }
        }
    }

    /// <summary>Gives a model that was just read the materials that it names.</summary>
    public async Task DressAsync(Node3D model)
    {
        var named = model.FindChildren("*", nameof(MeshInstance3D), recursive: true, owned: false).OfType<MeshInstance3D>()
            .SelectMany(part => Enumerable.Range(0, part.Mesh.GetSurfaceCount()).Select(surface => (Part: part, part.Mesh, Surface: surface, Name: part.Mesh.SurfaceGetMaterial(surface)?.ResourceName ?? string.Empty)))
            .Where(part => part.Name.StartsWith(UsdModel.MaterialPrefix, StringComparison.Ordinal)).ToArray();
        foreach (var group in named.GroupBy(part => part.Name))
        {
            if (await ReadAsync(group.Key[UsdModel.MaterialPrefix.Length..]) is not { } material)
            {
                continue;
            }

            foreach (var (part, mesh, surface, _) in group)
            {
                mesh.SurfaceSetMaterial(surface, material);
                if (NetworkOf(material) is { } network)
                {
                    // Scenes make their own of what the mesh has. This is for looking at the model by itself.
                    part.SetSurfaceOverrideMaterial(surface, await ShownAsync(material, network, SceneStage.HasHome(mesh, surface), ShapeStage.IsLoose(mesh)));
                }
            }
        }
    }

    /// <summary>Whether a material has an image of its bumps, by its name in a model. It is asked from other threads.</summary>
    public bool IsBumpy(string name)
    {
        try
        {
            return name.StartsWith(UsdModel.MaterialPrefix, StringComparison.Ordinal) && name[UsdModel.MaterialPrefix.Length..] is var id && id.All(char.IsAsciiHexDigitLower)
                && Path.Combine(Materials, $"{id}.json") is var path && File.Exists(path) && SurfaceFile.Read(File.ReadAllText(path)) is { Bumps: not null };
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>The nodes of a material that this gave out, or null when it has none.</summary>
    public ShaderNetwork? NetworkOf(Material? material) =>
        material?.ResourceName is { } name && name.StartsWith(UsdModel.MaterialPrefix, StringComparison.Ordinal) ? _networks.GetValueOrDefault(name[UsdModel.MaterialPrefix.Length..]) : null;

    private async Task<ShaderMaterial> ShownAsync(StandardMaterial3D made, ShaderNetwork network, bool hasHome, bool isLoose)
    {
        var material = SceneStage.From(made);
        var written = NetworkShaders.Write(network, null, made.NormalEnabled, SceneStage.IsRich(made), hasHome);
        material.Shader = NetworkShaders.Of(written);
        material.SetShaderParameter("is_loose", isLoose);
        foreach (var value in written.Values)
        {
            material.SetShaderParameter(value.Name, NetworkShaders.Of(value));
        }

        foreach (var image in written.Images)
        {
            material.SetShaderParameter(image.Name, await SharedAsync($"textures/{image.File}", () => textures.ReadAsync(image.File)) ?? default(Variant));
        }

        return material;
    }

    private Task<StandardMaterial3D?> ReadAsync(string id) => SharedAsync($"materials/{id}", () => MaterialAsync(id));

    private async Task<StandardMaterial3D?> MaterialAsync(string id)
    {
        var path = Path.Combine(Materials, $"{id}.json");
        var file = await Task.Run(() =>
        {
            try
            {
                return id.All(char.IsAsciiHexDigitLower) && File.Exists(path) ? SurfaceFile.Read(File.ReadAllText(path)) : null;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        });
        if (file is null)
        {
            return null;
        }

        if (file.Network is { } network)
        {
            _networks[id] = network;
        }

        var tint = new Color(file.Tint[0], file.Tint[1], file.Tint[2], file.Tint[3]).LinearToSrgb();
        var rough = await TextureAsync(file.Rough);
        var material = new StandardMaterial3D
        {
            ResourceName = UsdModel.MaterialPrefix + id,
            AlbedoColor = tint,
            AlbedoTexture = await TextureAsync(file.Colors),
            VertexColorUseAsAlbedo = file.Points,
            Roughness = file.Roughness,
            Metallic = file.Metallic,
            RoughnessTexture = rough,
            RoughnessTextureChannel = BaseMaterial3D.TextureChannel.Green,
            MetallicTexture = rough,
            MetallicTextureChannel = BaseMaterial3D.TextureChannel.Blue,
            NormalEnabled = file.Bumps is not null,
            NormalTexture = await TextureAsync(file.Bumps, isNormals: true),
            CullMode = BaseMaterial3D.CullModeEnum.Disabled,
            TextureRepeat = !file.Ends,
        };
        if (file.IsShining)
        {
            var most = Math.Max(1, file.ShineColor.Max());
            material.EmissionEnabled = true;
            material.EmissionTexture = await TextureAsync(file.Shine);
            material.EmissionOperator = BaseMaterial3D.EmissionOperatorEnum.Multiply;
            material.Emission = new Color(file.ShineColor[0] / most, file.ShineColor[1] / most, file.ShineColor[2] / most).LinearToSrgb();
            material.EmissionEnergyMultiplier = most;
        }

        if (file.Cut > 0 || file.Tint[3] < 1 || (file.Colors is { } colors && colors.StartsWith('a')))
        {
            material.Transparency = file.Cut > 0 ? BaseMaterial3D.TransparencyEnum.AlphaScissor : BaseMaterial3D.TransparencyEnum.AlphaDepthPrePass;
            material.AlphaScissorThreshold = file.Cut;
        }

        return material;
    }

    /// <summary>Reads an image once for all who show it.</summary>
    private async Task<Texture2D?> TextureAsync(string? file, bool isNormals = false) =>
        file is null ? null : await SharedAsync($"images/{file}", () => LoadAsync(file, isNormals));

    private async Task<Texture2D?> LoadAsync(string file, bool isNormals)
    {
        var image = await Task.Run(() =>
        {
            var read = Load(Path.Combine(Images, file));
            if (read is null)
            {
                return null;
            }

            if (file.StartsWith('c') && read.DetectAlpha() != Image.AlphaMode.None)
            {
                // Its surface is opaque whatever the image has there.
                read.Convert(Image.Format.Rgb8);
            }

            read.GenerateMipmaps(isNormals);
            if (Math.Max(read.GetWidth(), read.GetHeight()) > LargestLoose && read.GetWidth() % 4 == 0 && read.GetHeight() % 4 == 0)
            {
                read.Compress(Image.CompressMode.S3Tc, isNormals ? Image.CompressSource.Normal : Image.CompressSource.Generic);
            }

            return read;
        });
        if (image is null)
        {
            return null;
        }

        using (image)
        {
            return ImageTexture.CreateFromImage(image);
        }
    }

    /// <summary>Keeps the materials of a file that was read into a folder. What is there already stays. Returns which of them lack an image.</summary>
    public Task<IReadOnlyList<UsdNote>> AddAsync(IReadOnlyList<UsdMaterial> materials, string source, CancellationToken cancellationToken) => Task.Run<IReadOnlyList<UsdNote>>(
        async () =>
        {
            var lost = new List<UsdNote>();
            Directory.CreateDirectory(Materials);
            Directory.CreateDirectory(Images);
            foreach (var material in materials.DistinctBy(material => material.Id))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var target = Path.Combine(Materials, $"{material.Id}.json");
                if (File.Exists(target) && SurfaceFile.Read(await File.ReadAllTextAsync(target, cancellationToken).ConfigureAwait(false)) is { Lacks: null })
                {
                    continue;
                }

                var made = await MakeAsync(material, source, cancellationToken).ConfigureAwait(false);
                await AtomicFile.WriteAsync(target, System.Text.Encoding.UTF8.GetBytes(made.Write()), cancellationToken).ConfigureAwait(false);
                if (made.Lacks is not null)
                {
                    lost.Add(new UsdNote(material.Name, "An image of this material can't be read", "gone"));
                }
            }

            return lost;
        },
        cancellationToken);

    /// <summary>Puts what a file says about a surface into the images and numbers that the app draws with.</summary>
    private async Task<SurfaceFile> MakeAsync(UsdMaterial material, string source, CancellationToken cancellationToken)
    {
        var made = new SurfaceFile
        {
            Name = material.Name,
            Cut = Math.Clamp(material.Cut ?? 0, 0, 1),
            Points = material.Color is { Points: true },
            Ends = material.Color is { Wrap: ["clamp" or "black", "clamp" or "black"] },
        };

        // The color, and how opaque it is.
        var opaque = material.Opacity?.Number ?? 1;
        var color = material.Color?.Color ?? System.Numerics.Vector3.One;
        made = made with { Tint = [Part(color.X), Part(color.Y), Part(color.Z), Part(opaque)] };
        if (material.Color is { Image: not null } colors)
        {
            var scale = colors.Scale;
            var isPlain = colors.Channel == "rgb" && colors.Bias.Take(3).All(part => part == 0) && scale.Take(3).All(part => part is >= 0 and <= 1);
            made = made with { Tint = [isPlain ? scale[0] : 1, isPlain ? scale[1] : 1, isPlain ? scale[2] : 1, Part(opaque)] };
            made = made with { Colors = await ColorsAsync(isPlain ? colors with { Scale = [1, 1, 1, 1] } : colors, material.Opacity is { Image: not null } ? material.Opacity : null) };
        }
        else if (material.Opacity is { Image: not null } holes)
        {
            made = made with { Colors = await ColorsAsync(null, holes) };
        }

        // Roughness and metal are in one image.
        made = made with { Roughness = Part(material.Roughness?.Number ?? 0.5f), Metallic = Part(material.Metal?.Number ?? 0) };
        if (material.Roughness is { Image: not null } || material.Metal is { Image: not null })
        {
            var (rough, metal) = (material.Roughness is { Image: not null } ? material.Roughness : null, material.Metal is { Image: not null } ? material.Metal : null);
            made = made with
            {
                Roughness = rough is null ? made.Roughness : 1,
                Metallic = metal is null ? made.Metallic : 1,
                Rough = await BakeAsync("r", [rough, metal], (inputs, pixel) => new Color(1, inputs[0]?.At(pixel) ?? 1, inputs[1]?.At(pixel) ?? 1)),
            };
        }

        if (material.Bumps is { Image: { } bumps } normal)
        {
            var isUsual = normal.Scale.Take(3).Concat(normal.Bias.Take(3)).SequenceEqual(AsNormals);
            made = made with
            {
                Bumps = isUsual && await KeepAsync("n", bumps) is { } kept ? kept : await BakeAsync("n", [normal], (inputs, pixel) =>
                {
                    var way = inputs[0]!.Color(pixel);
                    var length = MathF.Sqrt((way.R * way.R) + (way.G * way.G) + (way.B * way.B));
                    return length > 0 ? new Color((way.R / length / 2) + 0.5f, (way.G / length / 2) + 0.5f, (way.B / length / 2) + 0.5f) : new Color(0.5f, 0.5f, 1);
                }),
            };
        }

        if (material.Glow is { Image: not null } glow)
        {
            // What is brighter than white is in the number, so that the image can be a usual one.
            var most = Math.Clamp(Math.Max(glow.Scale[0], Math.Max(glow.Scale[1], glow.Scale[2])), 0.0001f, 100_000);
            var dimmed = glow with { Scale = glow.Scale.Select(part => part / most).ToArray(), Bias = glow.Bias.Select(part => part / most).ToArray() };
            made = made with { Shine = await ColorsAsync(dimmed, null), ShineColor = [most, most, most] };
        }
        else if (material.Glow?.Color is { } shine)
        {
            made = made with { ShineColor = [Bright(shine.X), Bright(shine.Y), Bright(shine.Z)] };
        }

        if (material.Network is { } network)
        {
            var kept = new Dictionary<string, string?>(StringComparer.Ordinal);
            foreach (var image in network.Images)
            {
                kept[image] = await TryAsync(Path.Combine(source, image));
            }

            made = made with { Network = network.WithImages(kept) };
            if (kept.Values.Any(image => image is null))
            {
                return made with { Lacks = true };
            }
        }

        var wanted = new[] { material.Color, material.Opacity, material.Roughness, material.Metal, material.Bumps, material.Glow }
            .Select(value => value?.Image).OfType<string>().Distinct().ToArray();
        return wanted.Length > 0 && wanted.Any(image => !CanRead(Path.Combine(source, image))) ? made with { Lacks = true } : made;

        async Task<string?> TryAsync(string path)
        {
            try
            {
                return await textures.AddAsync(path);
            }
            catch (InvalidDataException)
            {
                return null;
            }
        }

        static float Part(float value) => Math.Clamp(value, 0, 1);

        static float Bright(float value) => Math.Clamp(value, 0, 100_000);

        // An image for colors is as screens want it. Its name begins with an a when it has holes.
        async Task<string?> ColorsAsync(UsdValue? colors, UsdValue? opacity)
        {
            var usesAlpha = opacity is { Channel: "a" } && opacity.Image == colors?.Image && opacity.Scale[^1] == 1 && opacity.Bias[^1] == 0;
            if (colors is { Channel: "rgb", Space: not "raw" } && IsForScreens(colors.Image!) && (opacity is null || usesAlpha)
                && colors.Scale.Take(3).All(part => part == 1) && colors.Bias.Take(3).All(part => part == 0) && await KeepAsync(opacity is null ? "c" : "a", colors.Image!) is { } kept)
            {
                return kept;
            }

            return await BakeAsync(opacity is null ? "c" : "a", [colors, opacity], (inputs, pixel) =>
            {
                var color = inputs[0]?.Color(pixel) ?? Godot.Colors.White;
                return new Color(Part(color.R), Part(color.G), Part(color.B)).LinearToSrgb() with { A = inputs[1]?.At(pixel) is { } alpha ? Part(alpha) : 1 };
            });
        }

        // Keeps an image as it is.
        async Task<string?> KeepAsync(string use, string image)
        {
            var from = Path.Combine(source, image);
            var ending = Path.GetExtension(image).ToLowerInvariant();
            if (ending is not (".png" or ".jpg" or ".jpeg" or ".webp"))
            {
                return null;
            }

            await using var file = File.OpenRead(from);
            var sum = Convert.ToHexString(await System.Security.Cryptography.SHA256.HashDataAsync(file, cancellationToken))[..32].ToLowerInvariant();
            var target = Path.Combine(Images, $"{use}-{sum}{ending}");
            if (!File.Exists(target))
            {
                await AtomicFile.CopyAsync(from, target, cancellationToken);
            }

            return Path.GetFileName(target);
        }

        // Makes an image of others, pixel by pixel.
        async Task<string?> BakeAsync(string use, UsdValue?[] values, Func<Input?[], Vector2I, Color> mix)
        {
            var inputs = values.Select(value => value is null ? null : Input.Open(value, Path.Combine(source, value.Image!))).ToArray();
            try
            {
                if (inputs.All(input => input is null))
                {
                    return null;
                }

                var size = new Vector2I(inputs.Max(input => input?.Size.X ?? 1), inputs.Max(input => input?.Size.Y ?? 1));
                foreach (var input in inputs)
                {
                    input?.Fit(size);
                }

                var pixels = new byte[size.X * size.Y * 4];
                Parallel.For(0, size.Y, y =>
                {
                    for (var x = 0; x < size.X; x++)
                    {
                        var color = mix(inputs, new Vector2I(x, y));
                        var at = ((y * size.X) + x) * 4;
                        (pixels[at], pixels[at + 1], pixels[at + 2], pixels[at + 3]) = (Byte(color.R), Byte(color.G), Byte(color.B), Byte(color.A));
                    }
                });
                var sum = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(pixels))[..32].ToLowerInvariant();
                var target = Path.Combine(Images, $"{use}-{sum}.png");
                if (!File.Exists(target))
                {
                    using var image = Image.CreateFromData(size.X, size.Y, false, Image.Format.Rgba8, pixels);
                    if (use != "a")
                    {
                        image.Convert(Image.Format.Rgb8);
                    }

                    await AtomicFile.WriteAsync(target, image.SavePngToBuffer(), cancellationToken);
                }

                return Path.GetFileName(target);
            }
            finally
            {
                foreach (var input in inputs)
                {
                    input?.Dispose();
                }
            }
        }

        static byte Byte(float value) => (byte)((Math.Clamp(value, 0, 1) * 255) + 0.5f);
    }

    private static bool CanRead(string path)
    {
        using var image = File.Exists(path) ? Image.LoadFromFile(path) : null;
        return image?.IsEmpty() == false;
    }

    private static bool IsForScreens(string file) => Path.GetExtension(file).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg" or ".webp" or ".tga" or ".bmp";

    /// <summary>Reads an image and makes it smaller when it is larger than any that is shown. Returns null when it can't be read.</summary>
    private static Image? Load(string path)
    {
        var image = File.Exists(path) ? Image.LoadFromFile(path) : null;
        if (image is null || image.IsEmpty())
        {
            image?.Dispose();
            return null;
        }

        if (image.IsCompressed())
        {
            image.Decompress();
        }

        var most = Math.Max(image.GetWidth(), image.GetHeight());
        if (most > LargestEdge)
        {
            image.Resize(Math.Max(1, image.GetWidth() * LargestEdge / most), Math.Max(1, image.GetHeight() * LargestEdge / most), Image.Interpolation.Lanczos);
        }

        return image;
    }

    private sealed class Holding(Action end) : IDisposable
    {
        public void Dispose() => end();
    }

    /// <summary>An image that a surface is made of, as the numbers its file means.</summary>
    private sealed class Input(UsdValue value, Image image, bool isForScreens) : IDisposable
    {
        private float[] _pixels = [];

        public Vector2I Size { get; private set; } = image.GetSize();

        /// <summary>Returns null when the image can't be read.</summary>
        public static Input? Open(UsdValue value, string path) =>
            Load(path) is { } image
                ? new Input(value, image, value.Space == "srgb" || (value.Space == "auto" && value.Channel == "rgb" && value.Bias[0] == 0 && IsForScreens(path)))
                : null;

        /// <summary>Brings it to the size of the others.</summary>
        public void Fit(Vector2I size)
        {
            image.Convert(Image.Format.Rgbaf);
            if (image.GetSize() != size)
            {
                image.Resize(size.X, size.Y, Image.Interpolation.Bilinear);
            }

            (Size, _pixels) = (size, MemoryMarshal.Cast<byte, float>(image.GetData()).ToArray());
        }

        /// <summary>The number of one channel.</summary>
        public float At(Vector2I pixel) => Channel(pixel, value.Channel switch { "g" => 1, "b" => 2, "a" => 3, _ => 0 });

        /// <summary>All three, or three times the one that is meant.</summary>
        public Color Color(Vector2I pixel) => value.Channel == "rgb"
            ? new Color(Channel(pixel, 0), Channel(pixel, 1), Channel(pixel, 2))
            : At(pixel) is var one ? new Color(one, one, one) : default;

        public void Dispose() => image.Dispose();

        private float Channel(Vector2I pixel, int channel)
        {
            var number = _pixels[(((pixel.Y * Size.X) + pixel.X) * 4) + channel];
            if (isForScreens && channel < 3)
            {
                number = number <= 0.04045f ? number / 12.92f : MathF.Pow((number + 0.055f) / 1.055f, 2.4f);
            }

            var (scale, bias) = (channel < value.Scale.Count ? value.Scale[channel] : 1, channel < value.Bias.Count ? value.Bias[channel] : 0);
            return (number * scale) + bias;
        }
    }
}
