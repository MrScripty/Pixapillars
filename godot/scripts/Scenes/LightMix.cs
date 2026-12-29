using System.Text.Json;
using System.Text.Json.Serialization;
using Pixapillars.Grading;

namespace Pixapillars.Scenes;

/// <summary>What is changed about one light after rendering.</summary>
/// <param name="Brightness">How many times as bright.</param>
/// <param name="Color">A color its light goes through.</param>
/// <param name="IsOff">Whether it is left out.</param>
public sealed record LightGain(float Brightness = 1, string Color = LightGain.White, bool IsOff = false)
{
    public const string White = "ffffff";
    public const float Most = 4;

    public static LightGain Usual { get; } = new();

    /// <summary>A color to store, or null when it changes nothing.</summary>
    public static string? Unless(string color) => color.ToLowerInvariant() is var plain && plain == White ? null : plain;

    /// <summary>What its red, green and blue are multiplied with.</summary>
    public (float Red, float Green, float Blue) Factor
    {
        get
        {
            var (red, green, blue) = Tints.ToLight(Color);
            return IsOff ? (0, 0, 0) : (red * Brightness, green * Brightness, blue * Brightness);
        }
    }

    /// <summary>
    /// A strength and a color that together have what is left of a light after this. The color is as bright as it can be, since it has only 256
    /// steps.
    /// </summary>
    public static (float Strength, string Color) Through(float strength, string color, LightGain gain)
    {
        if (gain is { IsOff: true } or { Brightness: 0 })
        {
            return (0, color);
        }

        if (gain.Color == White)
        {
            return (strength * gain.Brightness, color);
        }

        var (red, green, blue) = Tints.ToLight(color);
        var factor = gain.Factor;
        (red, green, blue) = (red * factor.Red, green * factor.Green, blue * factor.Blue);
        var strongest = Math.Max(red, Math.Max(green, blue));
        return strongest <= 0 ? (0, color) : (strength * strongest, Tints.ToColor(red / strongest, green / strongest, blue / strongest));
    }
}

/// <summary>The brightness and color of all lights in a finished picture. What isn't named is as usual.</summary>
public sealed record LightMix
{
    public static LightMix Usual { get; } = new();

    /// <summary>By the names of the lights.</summary>
    public IReadOnlyDictionary<string, LightGain> Gains { get; init; } = new Dictionary<string, LightGain>();

    /// <summary>The light that is looked at alone, or null.</summary>
    public string? Alone { get; init; }

    public bool IsUsual => Alone is null && Gains.Count == 0;

    public LightGain Of(string light) => Gains.GetValueOrDefault(light, LightGain.Usual);

    /// <summary>What counts in the end, also with one light alone.</summary>
    public LightGain Counted(string light) => Alone is null || Alone == light ? Of(light) : Of(light) with { IsOff = true };

    public LightMix With(string light, Func<LightGain, LightGain> change)
    {
        var gains = new Dictionary<string, LightGain>(Gains);
        var gain = change(Of(light));
        if (gain == LightGain.Usual)
        {
            gains.Remove(light);
        }
        else
        {
            gains[light] = gain;
        }

        return this with { Gains = gains };
    }
}

/// <summary>A light as it was when the picture was made.</summary>
/// <param name="Name">What its picture is called in the file.</param>
/// <param name="Kind">Where it came from.</param>
/// <param name="Lamp">The object, if it was a lamp.</param>
/// <param name="Strength">How strong it was.</param>
/// <param name="Color">The color it had, or the color its light went through.</param>
public sealed record MixedLight(string Name, LightKind Kind, string? Lamp, float Strength, string Color)
{
    [JsonIgnore]
    public bool IsValid => Name is { Length: > 0 and <= 100 } && Enum.IsDefined(Kind) && (Kind == LightKind.Lamp) == Lamp is { Length: > 0 }
        && Sound.Within(Strength, 0, Scenes.Lamp.Brightest) && Sound.IsColor(Color);
}

/// <summary>What a file with the pictures of lights has to say, so that they can be put together as the picture was, and changed in the scene.</summary>
/// <param name="Scene">The scene it shows.</param>
/// <param name="Shot">The shot, or null for the scene itself.</param>
/// <param name="Lights">All lights of the picture.</param>
public sealed record MixNotes(string Scene, string? Shot, IReadOnlyList<MixedLight> Lights)
{
    /// <summary>Its name among the notes of the file.</summary>
    public const string Name = "pixapillars";
    private const int Newest = 1;
    private const int Longest = 1 << 20;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    public int Version { get; init; } = Newest;

    /// <summary>How the light was fitted to a screen.</summary>
    public bool ExactColors { get; init; }

    public float Bloom { get; init; }

    public Grade Grade { get; init; } = Grade.Neutral;

    [JsonIgnore]
    public bool IsValid => Version == Newest && Scene is { Length: > 0 } && Lights is { Count: > 0 } && Lights.All(light => light is { IsValid: true })
        && Lights.Select(light => light.Name).Distinct().Count() == Lights.Count
        && Sound.Within(Bloom, 0, 1) && Grade is { IsValid: true };

    /// <param name="scene">The scene as it is seen, with the open shot. Its lights count without what rules do to them, since that still is done after a mix.</param>
    /// <param name="plain">Makes the names of lights fit for the file.</param>
    /// <param name="textOf">What is written about an object, for the rules.</param>
    public static MixNotes Of(Scene scene, Func<string, string>? plain = null, Func<Piece, PieceText>? textOf = null) => new(
        scene.Id,
        scene.OpenShot,
        LightPart.Of(scene.Lit(textOf), plain).Select(part =>
        {
            var (strength, color) = part.Kind switch
            {
                LightKind.Sun => (scene.Light.Sun, scene.Light.SunColor ?? LightGain.White),
                LightKind.Lamp => scene.Find(part.Lamp!)!.Lamp is { } lamp ? (lamp.Strength, lamp.Color) : default,
                LightKind.Surroundings => (scene.Light.Surroundings, scene.Light.SurroundColor ?? LightGain.White),
                _ => (1, LightGain.White),
            };
            return new MixedLight(part.Name, part.Kind, part.Lamp, strength, color);
        }).ToArray())
    {
        ExactColors = scene.Light.ExactColors,
        Bloom = scene.Light.Bloom,
        Grade = scene.Grade,
    };

    public string Write() => JsonSerializer.Serialize(this, Json);

    /// <summary>Null when there are none, or none that this version of the app understands.</summary>
    public static MixNotes? Read(IReadOnlyDictionary<string, string> notes)
    {
        if (!notes.TryGetValue(Name, out var text) || text.Length > Longest)
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<MixNotes>(text, Json) is { IsValid: true } read ? read : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// Gives lights of the scene the brightness and color they have in the mix. It counts from what they were in the picture,
    /// so doing it twice is the same as once.
    /// </summary>
    /// <param name="scene">The scene with all its shots.</param>
    /// <param name="mix">What was changed.</param>
    /// <param name="before">The mix that was given to the scene before. What it changed goes back when it is as usual now, unless the user changed it in the scene since.</param>
    /// <returns>The scene, how many lights were set, and what couldn't be done as whole sentences.</returns>
    public (Scene Scene, int Count, IReadOnlyList<string> Left) Apply(Scene scene, LightMix mix, LightMix? before = null)
    {
        var left = new List<string>();
        if (scene.Id != Scene || (Shot is not null && scene.FindShot(Shot) is null))
        {
            return (scene, 0, [scene.Id == Scene ? "The shot of this image is gone." : "This image shows another scene."]);
        }

        var count = 0;
        var (open, playhead) = (scene.OpenShot, scene.Playhead);
        var changed = (scene with { OpenShot = Shot }).Edit(seen =>
        {
            foreach (var light in Lights)
            {
                var (gain, last) = (mix.Counted(light.Name), before?.Counted(light.Name) ?? LightGain.Usual);
                if (gain != LightGain.Usual || (last != LightGain.Usual && Now(seen, light) == Wanted(light, last)))
                {
                    seen = Set(seen, light, gain);
                }
            }

            return seen;
        });
        return (changed with { OpenShot = open, Playhead = playhead }, count, left);

        // Lights of USD files can be stronger than what is set by hand.
        static float Most(MixedLight light) =>
            light.Kind switch { LightKind.Sun => Lighting.StrongestSun, LightKind.Lamp => Scenes.Lamp.Strongest, _ => Lighting.StrongestSurroundings } is var usual && light.Strength > usual
                ? Scenes.Lamp.Brightest
                : usual;

        static (float, string) Wanted(MixedLight light, LightGain gain) =>
            LightGain.Through(light.Strength, light.Color, gain) is var (strength, color) ? (Math.Min(strength, Most(light)), color) : default;

        static (float, string)? Now(Scene seen, MixedLight light) => light.Kind switch
        {
            LightKind.Sun => (seen.Light.Sun, seen.Light.SunColor ?? LightGain.White),
            LightKind.Surroundings => (seen.Light.Surroundings, seen.Light.SurroundColor ?? LightGain.White),
            LightKind.Lamp => seen.Find(light.Lamp!)?.Lamp is { } lamp ? (lamp.Strength, lamp.Color) : null,
            _ => null,
        };

        Scene Set(Scene seen, MixedLight light, LightGain gain)
        {
            var most = Most(light);
            var (strength, color) = LightGain.Through(light.Strength, light.Color, gain);
            if (light.Kind == LightKind.Itself)
            {
                if (gain != LightGain.Usual)
                {
                    left.Add($"{light.Name} can only be changed in the image.");
                }

                return seen;
            }

            if (strength > most)
            {
                left.Add($"{light.Name} can't be brighter than {most} in the scene.");
                strength = most;
            }

            var tint = LightGain.Unless(color);
            switch (light.Kind)
            {
                case LightKind.Sun:
                    count++;
                    return seen with { Light = seen.Light with { Sun = strength, SunColor = tint } };
                case LightKind.Surroundings:
                    count++;
                    return seen with { Light = seen.Light with { Surroundings = strength, SurroundColor = tint } };
                default:
                    if (seen.Find(light.Lamp!) is not { Lamp: not null })
                    {
                        left.Add($"{light.Name} isn't in the scene any more.");
                        return seen;
                    }

                    count++;
                    return seen.With(piece => piece.Id == light.Lamp, piece => piece with { Lamp = piece.Lamp! with { Strength = strength, Color = color } });
            }
        }
    }
}

/// <summary>Colors of six hexadecimal digits as light and back.</summary>
public static class Tints
{
    public static (float Red, float Green, float Blue) ToLight(string color)
    {
        var bits = Convert.ToInt32(color, 16);
        return (Part(bits >> 16), Part(bits >> 8), Part(bits));

        static float Part(int bits)
        {
            var value = (bits & 255) / 255f;
            return value <= 0.04045f ? value / 12.92f : MathF.Pow((value + 0.055f) / 1.055f, 2.4f);
        }
    }

    public static string ToColor(float red, float green, float blue)
    {
        return $"{Part(red):x2}{Part(green):x2}{Part(blue):x2}";

        static int Part(float light)
        {
            light = Math.Clamp(light, 0, 1);
            return (int)MathF.Round(255 * (light <= 0.0031308f ? light * 12.92f : (1.055f * MathF.Pow(light, 1 / 2.4f)) - 0.055f));
        }
    }
}
