using System.Text.Json.Serialization;

namespace Pixapillars.Scenes;

[JsonConverter(typeof(JsonStringEnumConverter<Closeness>))]
public enum Closeness
{
    /// <summary>The scene as it is, only real.</summary>
    Exact,

    /// <summary>The same objects and camera, but better made.</summary>
    Close,

    /// <summary>Only the arrangement stays.</summary>
    Free,
}

/// <summary>
/// How an image model finishes the rendered picture of a scene. Models take
/// no number for how much they may change, so they are told in words.
/// </summary>
public sealed record Finish
{
    public const int LongestWords = 2000;

    /// <summary>What the picture should look like, in the user's words.</summary>
    public string Words { get; init; } = string.Empty;

    public Closeness Closeness { get; init; }

    [JsonIgnore]
    public bool IsValid => Words is { Length: <= LongestWords } && Enum.IsDefined(Closeness);

    [JsonIgnore]
    public string Prompt => $"{Closeness switch
    {
        Closeness.Exact => "Turn this 3D render into a real photograph of the same scene. Keep the camera, the framing and every object exactly where it is, "
            + "with the same shape, size, color and pattern, and add nothing. Keep the direction and color of the light. Only make materials, surfaces, light, shadows and reflections real.",
        Closeness.Close => "Turn this 3D render into a finished picture of the same scene. Keep the camera, the composition and what every object is and where it stands. "
            + "Improve shapes, materials and light wherever they look artificial, and add fine detail.",
        _ => "Use this 3D render as the layout for a new picture. Keep the camera and the arrangement of the objects. Everything else may change to fit the description.",
    }} {Words.Trim()}".Trim();
}
