using System.Text.Json;
using System.Text.Json.Serialization;
using Pixapillars.Scenes;
using Pixapillars.Shading;

namespace Pixapillars.Usd;

/// <summary>
/// A material of models from USD files. It is a file of its own, because many
/// models share it and its images. The images are beside it, by their names.
/// </summary>
public sealed record SurfaceFile
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    public int Version { get; init; } = 1;

    public string Name { get; init; } = string.Empty;

    /// <summary>Its color, with how opaque it is as alpha.</summary>
    public string? Colors { get; init; }

    /// <summary>In linear light: red, green, blue, and how opaque it is.</summary>
    public IReadOnlyList<float> Tint { get; init; } = [1, 1, 1, 1];

    /// <summary>Roughness in green and metal in blue.</summary>
    public string? Rough { get; init; }

    public float Roughness { get; init; } = 0.5f;

    public float Metallic { get; init; }

    public string? Bumps { get; init; }

    /// <summary>The image of its own light.</summary>
    public string? Shine { get; init; }

    /// <summary>The color of its own light, which can be brighter than white.</summary>
    public IReadOnlyList<float> ShineColor { get; init; } = [0, 0, 0];

    /// <summary>What is less opaque than this is a hole. At 0 it is glass.</summary>
    public float Cut { get; init; }

    /// <summary>Whether its points have colors.</summary>
    public bool Points { get; init; }

    /// <summary>Whether its images end at their rims instead of beginning again.</summary>
    public bool Ends { get; init; }

    /// <summary>Set when an image of it couldn't be read. It is then made again the next time that it is met.</summary>
    public bool? Lacks { get; init; }

    /// <summary>
    /// The nodes it is made of, when it is more than the rest of this can say. Their images are among those of all materials. The rest is
    /// then what is shown where nodes can't be.
    /// </summary>
    public ShaderNetwork? Network { get; init; }

    [JsonIgnore]
    public bool IsShining => ShineColor.Any(part => part > 0);

    [JsonIgnore]
    public IEnumerable<string> Images => new[] { Colors, Rough, Bumps, Shine }.OfType<string>();

    [JsonIgnore]
    public bool IsValid => Version == 1 && Name is not null && Tint is { Count: 4 } && Tint.All(part => Sound.Within(part, 0, 1)) && Sound.Within(Roughness, 0, 1)
        && Sound.Within(Metallic, 0, 1) && ShineColor is { Count: 3 } && ShineColor.All(part => Sound.Within(part, 0, 100_000)) && Sound.Within(Cut, 0, 1)
        && Images.All(Sound.IsFileName) && (Network is null or { IsValid: true });

    public string Write() => JsonSerializer.Serialize(this, Json);

    /// <summary>Returns null when it isn't whole.</summary>
    public static SurfaceFile? Read(string text)
    {
        try
        {
            return JsonSerializer.Deserialize<SurfaceFile>(text, Json) is { IsValid: true } surface ? surface : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
