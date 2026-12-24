using System.Text.Json.Serialization;

namespace Pixapillars.Scenes;

[JsonConverter(typeof(JsonStringEnumConverter<LampKind>))]
public enum LampKind
{
    /// <summary>Shines in all directions.</summary>
    Bulb,

    /// <summary>A cone of light.</summary>
    Spot,

    /// <summary>A lit rectangle, such as a window or a softbox. The larger it is, the softer its shadows.</summary>
    Panel,
}

/// <summary>A lamp. One that isn't turned shines straight down, unless it shines everywhere.</summary>
public sealed record Lamp(string Color, float Strength, float Reach)
{
    public const float NarrowestCone = 5;
    public const float WidestCone = 150;

    public static Lamp Default { get; } = new("ffd9a8", 4, 5);

    public LampKind Kind { get; init; }

    /// <summary>For a spot: its angle from side to side, in degrees.</summary>
    public float Cone { get; init; } = 45;

    /// <summary>For a spot: how gradually its light ends at the rim.</summary>
    public float Edge { get; init; } = 0.3f;

    /// <summary>Which objects it lights.</summary>
    public LightLink Link { get; init; } = LightLink.Everything;

    [JsonIgnore]
    public bool IsValid => Sound.IsColor(Color) && Sound.Within(Strength, 0, 40) && Sound.Within(Reach, 0.1f, 100)
        && Enum.IsDefined(Kind) && Sound.Within(Cone, NarrowestCone, WidestCone) && Sound.Within(Edge, 0, 1) && Link is { IsValid: true };

    /// <summary>What to start from with each kind.</summary>
    public static Lamp Of(LampKind kind) => kind switch
    {
        LampKind.Spot => new Lamp("fff1dc", 12, 8) { Kind = kind },
        LampKind.Panel => new Lamp("ffffff", 6, 8) { Kind = kind },
        _ => Default,
    };
}

[JsonConverter(typeof(JsonStringEnumConverter<LinkMode>))]
public enum LinkMode
{
    Everything,

    /// <summary>Only what is named.</summary>
    Only,

    /// <summary>Everything but what is named.</summary>
    Except,
}

/// <summary>Which objects a light falls on. It names objects or whole groups, so what joins a group later is included.</summary>
public sealed record LightLink
{
    /// <summary>Stands for the floor among the names.</summary>
    public const string Floor = "floor";

    public static LightLink Everything { get; } = new();

    public LinkMode Mode { get; init; }

    public IReadOnlyList<string> Names { get; init; } = [];

    /// <summary>Whether objects it doesn't light throw shadows all the same.</summary>
    public bool ShadowsOfAll { get; init; }

    [JsonIgnore]
    public bool IsValid => Enum.IsDefined(Mode) && Names is not null && Names.All(name => name is { Length: > 0 });

    /// <summary>Two links that are the same say so here, whatever the order of their names.</summary>
    [JsonIgnore]
    public string Key => Mode == LinkMode.Everything ? string.Empty : $"{Mode} {string.Join(' ', Names.Order(StringComparer.Ordinal))}";

    public bool Lights(Piece piece) => Lights(Names.Contains(piece.Id) || (piece.Group is { } group && Names.Contains(group)));

    public bool LightsFloor => Lights(Names.Contains(Floor));

    /// <summary>Two links are equal when they say the same, also when one was just read from a file.</summary>
    public bool Equals(LightLink? other) =>
        other is not null && Mode == other.Mode && ShadowsOfAll == other.ShadowsOfAll && Names.SequenceEqual(other.Names, StringComparer.Ordinal);

    public override int GetHashCode() => HashCode.Combine(Mode, ShadowsOfAll, Names.Count);

    /// <summary>The link with a name added or taken out.</summary>
    public LightLink With(string name, bool isNamed) =>
        this with { Names = isNamed ? [.. Names.Where(other => other != name), name] : Names.Where(other => other != name).ToArray() };

    private bool Lights(bool isNamed) => Mode switch
    {
        LinkMode.Only => isNamed,
        LinkMode.Except => !isNamed,
        _ => true,
    };
}

/// <summary>
/// Turns links into layers, which is how the engine knows what a light falls
/// on: a light and an object meet when they share one. Everything is on the
/// first layer, and each different link has another of its own.
/// </summary>
public sealed class LightLayers
{
    public const uint All = 1;

    /// <summary>The engine has 20 layers.</summary>
    public const int MostLinks = 19;
    private readonly List<LightLink> _links;

    public LightLayers(Scene scene) => _links = Different(scene).Take(MostLinks).ToList();

    /// <summary>Whether a scene has more different links than there are layers.</summary>
    public static bool AreTooMany(Scene scene) => Different(scene).Count() > MostLinks;

    /// <summary>The layers whose objects a light falls on.</summary>
    public uint LitBy(LightLink link)
    {
        var index = _links.FindIndex(other => other.Key == link.Key);
        return index < 0 ? All : 1u << (index + 1);
    }

    /// <summary>The layers whose objects throw shadows in a light.</summary>
    public uint ShadowsIn(LightLink link) => link.ShadowsOfAll ? All : LitBy(link);

    public uint Of(Piece piece) => Collect(link => link.Lights(piece));

    public uint OfFloor() => Collect(link => link.LightsFloor);

    private static IEnumerable<LightLink> Different(Scene scene) => scene.Pieces.Select(piece => piece.Lamp?.Link).OfType<LightLink>()
        .Prepend(scene.Light.Link).Where(link => link.Mode != LinkMode.Everything).DistinctBy(link => link.Key);

    private uint Collect(Func<LightLink, bool> isLit) =>
        _links.Select((link, index) => isLit(link) ? 1u << (index + 1) : 0).Aggregate(All, (layers, layer) => layers | layer);
}

/// <summary>Works out how a lamp must be turned.</summary>
public static class Aim
{
    /// <summary>The turn, in degrees, with which something that points straight down points from one place to another.</summary>
    public static Triple From(Triple place, Triple target)
    {
        var (x, y, z) = (target.X - place.X, target.Y - place.Y, target.Z - place.Z);
        var length = MathF.Sqrt((x * x) + (y * y) + (z * z));
        if (length < 1e-4f)
        {
            return default;
        }

        var tilt = MathF.Acos(Math.Clamp(-y / length, -1, 1));
        var turn = MathF.Abs(x) + MathF.Abs(z) < 1e-4f ? 0 : MathF.Atan2(-x, -z);
        return new Triple(tilt * 180 / MathF.PI, turn * 180 / MathF.PI, 0);
    }

    /// <summary>Where something that points straight down points after it was turned.</summary>
    public static Triple Direction(Triple turn)
    {
        const float Radians = MathF.PI / 180;
        var (tilt, around, roll) = (turn.X * Radians, turn.Y * Radians, turn.Z * Radians);

        // Turned about Z, then X, then Y, as the engine does it.
        var (x, y) = (MathF.Sin(roll), -MathF.Cos(roll));
        var z = y * MathF.Sin(tilt);
        y *= MathF.Cos(tilt);
        return new Triple((x * MathF.Cos(around)) + (z * MathF.Sin(around)), y, (z * MathF.Cos(around)) - (x * MathF.Sin(around)));
    }
}
