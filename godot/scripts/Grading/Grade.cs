using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Pixapillars.Grading;

/// <summary>One color wheel: where its handle is, from -1 to 1 with neutral in the middle, and its level.</summary>
public readonly record struct Wheel(float X, float Y, float Level)
{
    [JsonIgnore]
    public bool IsValid => InRange(X) && InRange(Y) && InRange(Level) && (X * X) + (Y * Y) <= 1.001f;

    /// <summary>What red, green and blue get: each pulls toward its own place on the wheel, and they add up to nothing.</summary>
    [JsonIgnore]
    public (float R, float G, float B) Balance => (
        X,
        (-0.5f * X) + (0.8660254f * Y),
        (-0.5f * X) - (0.8660254f * Y));

    private static bool InRange(float value) => value is >= -1 and <= 1;
}

/// <summary>
/// A color correction in the terms of Crispen's primaries. Everything is
/// neutral at its default, and a neutral grade changes nothing.
/// </summary>
public sealed record Grade
{
    /// <summary>What Crispen calls these at full strength here. Its own scales go far beyond what is of use for a picture.</summary>
    private const float StrongestGrain = 0.15f;
    private const float StrongestMist = 0.6f;

    public static Grade Neutral { get; } = new();

    /// <summary>Kelvin to add; warmer above 0.</summary>
    public float Temperature { get; init; }

    /// <summary>Toward green below 0 and magenta above.</summary>
    public float Tint { get; init; }

    public float Contrast { get; init; } = 1;

    public float Saturation { get; init; } = 1;

    /// <summary>Saturation of what has little color.</summary>
    public float ColorBoost { get; init; }

    /// <summary>Degrees to turn every hue by.</summary>
    public float Hue { get; init; }

    public float Shadows { get; init; }

    public float Highlights { get; init; }

    public Wheel Lift { get; init; }

    public Wheel Gamma { get; init; }

    public Wheel Gain { get; init; }

    public Wheel Offset { get; init; }

    /// <summary>Local contrast. It and the ones below need the neighbouring pixels, so no color table can hold them.</summary>
    public float Detail { get; init; }

    public float Sharpness { get; init; }

    public float Mist { get; init; }

    public float Grain { get; init; }

    [JsonIgnore]
    public bool IsNeutral => this == Neutral;

    /// <summary>The part that treats each color by itself, which a color table can hold.</summary>
    [JsonIgnore]
    public Grade Colors => this with { Detail = 0, Sharpness = 0, Mist = 0, Grain = 0 };

    /// <summary>The part that a color table can't hold.</summary>
    [JsonIgnore]
    public bool HasFinish => Colors != this;

    [JsonIgnore]
    public bool IsValid => Within(Temperature, -4000, 4000) && Within(Tint, -100, 100) && Within(Contrast, 0, 2) && Within(Saturation, 0, 2)
        && Within(ColorBoost, -1, 1) && Within(Hue, -180, 180) && Within(Shadows, -1, 1) && Within(Highlights, -1, 1)
        && Lift.IsValid && Gamma.IsValid && Gain.IsValid && Offset.IsValid
        && Within(Detail, -1, 1) && Within(Sharpness, 0, 2) && Within(Mist, 0, 1) && Within(Grain, 0, 1);

    /// <summary>
    /// The settings of a Crispen node. All are named, also neutral ones,
    /// because Crispen keeps what a request leaves out.
    /// </summary>
    public JsonObject ToParams() => new()
    {
        ["primaries"] = new JsonObject
        {
            ["temperature"] = Temperature,
            ["tint"] = Tint,
            ["contrast"] = Contrast,
            ["saturation"] = Saturation,
            ["color_boost"] = ColorBoost,
            ["hue"] = Hue,
            ["shadows"] = Shadows,
            ["highlights"] = Highlights,
            ["midtone_detail"] = Detail,
            ["lift"] = Channels(Lift, 0, 0.12f, 0.2f),
            ["gamma"] = Channels(Gamma, 1, 0.3f, 0.6f),
            ["gain"] = Channels(Gain, 1, 0.3f, 0.6f),
            ["offset"] = Channels(Offset, 0, 0.12f, 0.2f),
        },
        ["blur"] = new JsonObject { ["sharpen"] = Sharpness },
        ["mist"] = new JsonObject { ["amount"] = Mist * StrongestMist },
        ["grain"] = new JsonObject { ["amount"] = Grain * StrongestGrain },
    };

    private static JsonObject Channels(Wheel wheel, float neutral, float color, float level)
    {
        var (r, g, b) = wheel.Balance;
        return new JsonObject
        {
            ["master"] = neutral + (wheel.Level * level),
            ["r"] = neutral + (r * color),
            ["g"] = neutral + (g * color),
            ["b"] = neutral + (b * color),
        };
    }

    private static bool Within(float value, float low, float high) => value >= low && value <= high;
}
