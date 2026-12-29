using System.Text.Json;
using System.Text.Json.Serialization;
using Pixapillars.Scenes;

namespace Pixapillars.Usd;

/// <summary>An object or a lamp as it was when its file was opened. What differs from it later is an edit.</summary>
/// <param name="Prim">Its path in the file.</param>
/// <param name="Placement">Where it stood.</param>
/// <param name="Low">The corner of its box with the smallest numbers, before it is placed.</param>
/// <param name="High">The opposite corner.</param>
public sealed record UsdOriginal(string Prim, string Name, Placement Placement, Triple Low, Triple High)
{
    public bool Hidden { get; init; }

    public PictureName? Picture { get; init; }

    public Lamp? Lamp { get; init; }

    /// <summary>The surfaces it is made of.</summary>
    public IReadOnlyList<string> Parts { get; init; } = [];
}

/// <summary>A camera as it was, and the shot that was made of it.</summary>
public sealed record UsdOriginalView(string Prim, string Shot, Viewpoint View, float Aspect);

/// <summary>What is known about the file that a scene came from. It is written once and never changed.</summary>
public sealed record UsdOrigin
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    public int Version { get; init; } = 1;

    /// <summary>Where the file is. It is only read.</summary>
    public string File { get; init; } = string.Empty;

    public string Up { get; init; } = "Y";

    public float Meters { get; init; } = 1;

    public double? Frame { get; init; }

    /// <summary>The light of the scene as it was made from the file.</summary>
    public Lighting Light { get; init; } = new();

    /// <summary>The path of the light that is the main one, or null when the file has none.</summary>
    public string? Sun { get; init; }

    /// <summary>The path of the light from all around, or null when the file has none.</summary>
    public string? Dome { get; init; }

    public IReadOnlyList<UsdOriginal> Pieces { get; init; } = [];

    public IReadOnlyList<UsdOriginalView> Views { get; init; } = [];

    /// <summary>What can't be shown as it is in the file.</summary>
    public IReadOnlyList<UsdNote> Missing { get; init; } = [];

    [JsonIgnore]
    public bool IsValid => Version == 1 && File is { Length: > 0 } && Up is "Y" or "Z" && Meters > 0 && Light is { IsValid: true }
        && Pieces is not null && Pieces.All(piece => piece is { Prim.Length: > 0, Name: not null, Placement.IsValid: true, Parts: not null } && piece.Low.IsValid && piece.High.IsValid && piece.Lamp is null or { IsValid: true })
        && Pieces.DistinctBy(piece => piece.Prim).Count() == Pieces.Count
        && Views is not null && Views.All(view => view is { Prim.Length: > 0, Shot.Length: > 0, View.IsValid: true })
        && Missing is not null && Missing.All(note => note is { Path: not null, Words: not null, Kind: not null });

    public string Write() => JsonSerializer.Serialize(this, Json);

    /// <summary>Returns null when it isn't whole.</summary>
    public static UsdOrigin? Read(string text)
    {
        try
        {
            return JsonSerializer.Deserialize<UsdOrigin>(text, Json) is { IsValid: true } origin ? origin : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
