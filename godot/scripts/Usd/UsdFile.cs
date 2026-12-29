using System.Numerics;
using System.Text.Json;
using System.Text.Json.Serialization;
using Pixapillars.Shading;

namespace Pixapillars.Usd;

/// <summary>What a value of a surface is: a number, a color in linear light, an image, or the colors of the points.</summary>
public sealed record UsdValue
{
    public JsonElement? Value { get; init; }

    public bool Points { get; init; }

    public string? Image { get; init; }

    /// <summary>One of r, g, b, a, or rgb.</summary>
    public string Channel { get; init; } = "rgb";

    public IReadOnlyList<float> Scale { get; init; } = [1, 1, 1, 1];

    public IReadOnlyList<float> Bias { get; init; } = [0, 0, 0, 0];

    /// <summary>srgb, raw, or auto, which is up to the image.</summary>
    public string Space { get; init; } = "auto";

    public IReadOnlyList<string> Wrap { get; init; } = [];

    /// <summary>How places on the image are changed: two sizes, a turn in degrees and two steps.</summary>
    public IReadOnlyList<float>? Moved { get; init; }

    [JsonIgnore]
    public float? Number => Value is { ValueKind: JsonValueKind.Number } value ? value.GetSingle() : null;

    [JsonIgnore]
    public Vector3? Color => Value is { ValueKind: JsonValueKind.Array } value && value.GetArrayLength() >= 3
        ? new Vector3(value[0].GetSingle(), value[1].GetSingle(), value[2].GetSingle())
        : null;

    internal bool IsValid => Scale is { Count: >= 3 } && Bias is { Count: >= 3 } && Wrap is not null && Moved is null or { Count: 5 }
        && (Image is null || Scenes.Sound.IsFileName(Image))
        && (Value is not { ValueKind: JsonValueKind.Array } list || (list.GetArrayLength() <= 4 && list.EnumerateArray().All(part => part.ValueKind == JsonValueKind.Number)));
}

public sealed record UsdMaterial
{
    /// <summary>The same for materials that look the same.</summary>
    public string Id { get; init; } = string.Empty;

    public string? Path { get; init; }

    public string Name { get; init; } = string.Empty;

    public UsdValue? Color { get; init; }

    public UsdValue? Glow { get; init; }

    public UsdValue? Metal { get; init; }

    public UsdValue? Roughness { get; init; }

    public UsdValue? Opacity { get; init; }

    public UsdValue? Bumps { get; init; }

    /// <summary>What is less opaque than this is a hole.</summary>
    public float? Cut { get; init; }

    /// <summary>The nodes it is made of, when it is more than the rest of this can say. Its images are in the folder with the others.</summary>
    public ShaderNetwork? Network { get; init; }

    internal bool IsValid => (Network is null or { IsValid: true }) && Name is not null && UsdFile.IsKey(Id) && new[] { Color, Glow, Metal, Roughness, Opacity, Bumps }.All(value => value is null or { IsValid: true });
}

/// <summary>A shape that one or more objects have. It is in a GLB file called by its key, whose materials are only named there.</summary>
public sealed record UsdModel(string Name, string Key, float[] Low, float[] High, int Points, int Triangles, IReadOnlyList<int> Materials)
{
    /// <summary>What the materials in those files are called: this and their identifier.</summary>
    public const string MaterialPrefix = "usd-";
}

/// <summary>An object: a shape, made larger by its size and then put where it is.</summary>
public sealed record UsdPiece(string Path, string Name, int Model, float[] Place, float Size, bool Hidden)
{
    /// <summary>The surfaces it is made of, to give them other materials.</summary>
    public IReadOnlyList<string> Parts { get; init; } = [];
}

/// <summary>A light that shines along its own -Z axis. Its strength is the app's, and its color is in linear light.</summary>
public sealed record UsdLamp(string Path, string Name, string Kind, float[] Color, float[] Place, float Strength)
{
    public const string Sun = "sun";
    public const string Ball = "ball";
    public const string Rectangle = "rectangle";
    public const string Disc = "disc";
    public const string Tube = "tube";
    public const string Dome = "dome";

    /// <summary>For a sun: its width in degrees.</summary>
    public float Angle { get; init; }

    public float Radius { get; init; }

    public float[] Sides { get; init; } = [1, 1];

    public float? Cone { get; init; }

    public float Edge { get; init; }

    public float Diffuse { get; init; } = 1;

    public float Specular { get; init; } = 1;

    public bool Shadow { get; init; } = true;

    public string? Image { get; init; }

    public bool Hidden { get; init; }

    /// <summary>The objects it falls on, or null for all.</summary>
    public IReadOnlyList<string>? Only { get; init; }
}

/// <summary>A camera. The lens is for a film 24 millimeters high, and the aspect is how much wider than high its picture is.</summary>
public sealed record UsdView(string Path, string Name, float[] Place, float Lens, float Aspect, float Focus, float Stop);

/// <summary>Something that can't be shown as it is in the file. The kinds are left out, approximated, moving, gone, and choice.</summary>
public sealed record UsdNote(string Path, string Words, string Kind);

/// <summary>What the helper found in a file.</summary>
public sealed record UsdFile
{
    public const string SceneName = "scene.json";
    private const long LargestScene = 256L << 20;

    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public int Version { get; init; }

    public string File { get; init; } = string.Empty;

    public string Up { get; init; } = "Y";

    public float Meters { get; init; } = 1;

    /// <summary>The frame that is shown of what moves, or null.</summary>
    public double? Frame { get; init; }

    public IReadOnlyList<UsdModel> Models { get; init; } = [];

    public IReadOnlyList<UsdMaterial> Materials { get; init; } = [];

    public IReadOnlyList<UsdPiece> Objects { get; init; } = [];

    public IReadOnlyList<UsdLamp> Lights { get; init; } = [];

    public IReadOnlyList<UsdView> Cameras { get; init; } = [];

    public IReadOnlyList<UsdNote> Missing { get; init; } = [];

    /// <summary>Reads what the helper wrote into a folder.</summary>
    /// <exception cref="UsdException">It isn't whole, or is of another version.</exception>
    public static async Task<UsdFile> ReadAsync(string folder, CancellationToken cancellationToken)
    {
        try
        {
            var scene = new FileInfo(Path.Combine(folder, SceneName));
            if (scene.Length > LargestScene)
            {
                throw new UsdException("This file is too large to be opened.");
            }

            await using var from = scene.OpenRead();
            var file = await JsonSerializer.DeserializeAsync<UsdFile>(from, Json, cancellationToken).ConfigureAwait(false);
            if (file is null || file.Version != UsdHelper.Version)
            {
                throw new UsdException("The program that reads USD doesn't fit this app. Run ./launcher.sh --get-usd again.");
            }

            // One material with something strange in it is no reason to refuse the rest.
            var odd = (file.Materials ?? []).Where(material => material?.Network is { IsValid: false }).ToHashSet();
            if (odd.Count > 0)
            {
                file = file with
                {
                    Materials = file.Materials!.Select(material => odd.Contains(material) ? material with { Network = null } : material).ToArray(),
                    Missing = [.. file.Missing ?? [], .. odd.Select(material => new UsdNote(material.Path ?? "/", "Its nodes can't be used here, so it is shown with its plain values", "approximated"))],
                };
            }

            return file.IsWhole(folder) ? file : throw new UsdException("What was read from this file isn't whole.");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            throw new UsdException("What was read from this file can't be used.", error);
        }
    }

    private bool IsWhole(string folder)
    {
        return Models is not null && Materials is not null && Objects is not null && Lights is not null && Cameras is not null && Missing is not null
            && Materials.All(material => material is { IsValid: true })
            && Models.All(model => model is { Name: not null, Low.Length: 3, High.Length: 3, Materials.Count: > 0, Points: > 0, Triangles: > 0 } && AreNumbers(model.Low) && AreNumbers(model.High)
                && model.Materials.All(material => material >= 0 && material < Materials.Count) && IsKey(model.Key) && Path.Exists(Path.Combine(folder, $"{model.Key}.glb")))
            && Objects.All(piece => piece is { Path.Length: > 0, Name: not null, Place.Length: 16, Parts: not null } && piece.Model >= 0 && piece.Model < Models.Count
                && AreNumbers(piece.Place) && float.IsFinite(piece.Size) && piece.Size > 0)
            && Lights.All(light => light is { Path.Length: > 0, Name: not null, Place.Length: 16, Color.Length: 3, Sides.Length: 2 } && AreNumbers(light.Place)
                && AreNumbers(light.Color) && AreNumbers([light.Strength, light.Radius, .. light.Sides]) && (light.Image is null || Scenes.Sound.IsFileName(light.Image)))
            && Cameras.All(camera => camera is { Path.Length: > 0, Name: not null, Place.Length: 16 } && AreNumbers([.. camera.Place, camera.Lens, camera.Aspect, camera.Focus, camera.Stop]))
            && Missing.All(note => note is { Path: not null, Words: not null, Kind: not null });

        static bool AreNumbers(float[] values) => values.All(float.IsFinite);
    }

    internal static bool IsKey(string? key) => key is { Length: 32 } && key.All(char.IsAsciiHexDigitLower);
}
