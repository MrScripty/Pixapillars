using System.Globalization;
using System.Text.Json.Serialization;
using Pixapillars.Grading;
using Pixapillars.Shading;

namespace Pixapillars.Scenes;

/// <summary>A place, a distance or three angles.</summary>
public readonly record struct Triple(float X, float Y, float Z)
{
    [JsonIgnore]
    public bool IsValid => Sound.Within(X, -Limit, Limit) && Sound.Within(Y, -Limit, Limit) && Sound.Within(Z, -Limit, Limit);

    private const float Limit = 10_000;

    public static Triple operator +(Triple left, Triple right) => new(left.X + right.X, left.Y + right.Y, left.Z + right.Z);
}

/// <summary>
/// Where an object stands. The position is that of the middle of its foot,
/// the turn is in degrees about X, Y and Z, and the size is its longest edge
/// before it is stretched.
/// </summary>
public sealed record Placement(Triple Position, Triple Turn, float Size)
{
    public const float Smallest = 0.02f;
    public const float Largest = 200;

    /// <summary>What a file from another program may have, which can be smaller or larger than what is set here by hand.</summary>
    public const float Least = 0.00001f;
    public const float Most = 100_000;
    public const float LeastStretch = 0.01f;
    public const float MostStretch = 100;

    /// <summary>How much longer it is along each of its own axes than it was made.</summary>
    public Triple Stretch { get; init; } = new(1, 1, 1);

    /// <summary>Another size. What a file made smaller or larger than what is set by hand can go on so.</summary>
    public float SizedBy(float factor) => Size is < Smallest or > Largest
        ? Math.Clamp(Size * factor, Least, Most)
        : Math.Clamp(Size * factor, Smallest, Largest);

    [JsonIgnore]
    public bool IsValid => Position.IsValid && Turn.IsValid && Sound.Within(Size, Least, Most)
        && IsStretch(Stretch.X) && IsStretch(Stretch.Y) && IsStretch(Stretch.Z);

    private static bool IsStretch(float value) => Sound.Within(value, LeastStretch, MostStretch);
}

[JsonConverter(typeof(JsonStringEnumConverter<PieceKind>))]
public enum PieceKind
{
    /// <summary>The 3D model of an image.</summary>
    Shape,

    /// <summary>The image itself, standing like a board.</summary>
    Picture,

    Lamp,
}

/// <summary>The image a piece shows, on the wall it belongs to. Only named, never copied.</summary>
public sealed record PictureName(string Wall, string Image);

/// <summary>One object of a scene.</summary>
public sealed record Piece(string Id, string Name, PieceKind Kind, Placement Placement)
{
    public const int MostStrokes = 2000;
    private readonly IReadOnlyList<BrushStroke> _strokes = [];

    /// <summary>What it shows. A lamp has none, and neither has an asset that is only painted yet.</summary>
    public PictureName? Picture { get; init; }

    /// <summary>For an image that is made for its place in the scene: what was painted and said for it.</summary>
    public Block? Block { get; init; }

    /// <summary>The group it was taken from, whose look it follows.</summary>
    public string? Group { get; init; }

    public Lamp? Lamp { get; init; }

    public bool Hidden { get; init; }

    /// <summary>For an image: shows it as it is, whatever light falls on it.</summary>
    public bool Unlit { get; init; }

    /// <summary>For an image: how different from its border something must be to stay. Nothing is cut away at 0.</summary>
    public float Cutout { get; init; }

    /// <summary>For an image: what a brush cut away or brought back after that, in this order.</summary>
    public IReadOnlyList<BrushStroke> Strokes
    {
        get => _strokes;

        // No strokes are always the same none, so that pieces compare as equal.
        init => _strokes = value is { Count: 0 } ? [] : value;
    }

    /// <summary>For an image: whether anything of it is left out.</summary>
    [JsonIgnore]
    public bool IsCut => Cutout > 0 || Strokes.Count > 0;

    /// <summary>What is set for this object alone.</summary>
    public Look Look { get; init; } = Look.Unset;

    /// <summary>For what came from a USD file: its path there.</summary>
    public string? Prim { get; init; }

    [JsonIgnore]
    public bool IsValid => Id is { Length: > 0 } && Name is not null && Prim is null or { Length: > 0 and <= 4000 } && Placement is { IsValid: true } && Look is { IsValid: true }
        && Sound.Within(Cutout, 0, 1) && Strokes is { Count: <= MostStrokes } && Strokes.All(stroke => stroke is { IsValid: true })
        && (Kind == PieceKind.Lamp
            ? Lamp is { IsValid: true } && Picture is null && Block is null
            : Enum.IsDefined(Kind) && Lamp is null && (Picture is { Wall.Length: > 0, Image.Length: > 0 } || (Picture is null && Block is not null))
                && (Block is null || (Kind == PieceKind.Picture && Block.IsValid)));
}

/// <summary>
/// How a surface looks, relative to how it was generated. What is null isn't
/// set here and comes from the next wider look.
/// </summary>
public sealed record Look
{
    public static Look Unset { get; } = new();

    /// <summary>A color to paint it with.</summary>
    public string? Paint { get; init; }

    /// <summary>How much of the paint covers its own colors, from 0 to 1.</summary>
    public float? Cover { get; init; }

    /// <summary>Smoother above 0, rougher below.</summary>
    public float? Gloss { get; init; }

    public float? Metal { get; init; }

    /// <summary>A layer of clear varnish.</summary>
    public float? Varnish { get; init; }

    /// <summary>Light of its own.</summary>
    public float? Glow { get; init; }

    /// <summary>A color correction of its surface colors, before any light falls on them.</summary>
    public Grade? Grade { get; init; }

    /// <summary>
    /// A material made of nodes, in place of what its file describes. All else in the look comes on top of it.
    /// It is here by value, so that what looks at an earlier version or an approved shot sees the material of then.
    /// </summary>
    public ShaderNetwork? Material { get; init; }

    [JsonIgnore]
    public bool IsValid => (Paint is null || Sound.IsColor(Paint)) && In(Cover, 0, 1) && In(Gloss, -1, 1) && In(Metal, -1, 1)
        && In(Varnish, 0, 1) && In(Glow, 0, 8) && Grade is null or { IsValid: true } && Material is null or { IsValid: true };

    /// <summary>This look, completed by a wider one.</summary>
    public Look Over(Look wider) => new()
    {
        Paint = Paint ?? wider.Paint,
        Cover = Cover ?? wider.Cover,
        Gloss = Gloss ?? wider.Gloss,
        Metal = Metal ?? wider.Metal,
        Varnish = Varnish ?? wider.Varnish,
        Glow = Glow ?? wider.Glow,
        Grade = Grade ?? wider.Grade,
        Material = Material ?? wider.Material,
    };

    private static bool In(float? value, float low, float high) => value is null || Sound.Within(value.Value, low, high);
}

/// <summary>A look kept in the project to use again.</summary>
public sealed record SavedLook(string Id, string Name, Look Look);

[JsonConverter(typeof(JsonStringEnumConverter<Backdrop>))]
public enum Backdrop
{
    Color,
    Sky,
    Picture,

    /// <summary>The panorama that lights the scene.</summary>
    Surround,
}

/// <summary>The light of a scene and what is around it.</summary>
public sealed record Lighting
{
    public const float StrongestSun = 8;
    public const float StrongestSurroundings = 4;

    /// <summary>Where the main light comes from, in degrees around the scene and above the floor.</summary>
    public float SunTurn { get; init; } = -40;

    public float SunHeight { get; init; } = 48;

    public float Sun { get; init; } = 2.4f;

    /// <summary>Its color temperature in Kelvin.</summary>
    public float Warmth { get; init; } = 5600;

    /// <summary>Soft shadows of a large light at 1, hard ones at 0.</summary>
    public float Softness { get; init; } = 0.4f;

    /// <summary>Which objects the main light falls on.</summary>
    public LightLink Link { get; init; } = LightLink.Everything;

    /// <summary>A color that the light of its warmth goes through, or null for none.</summary>
    public string? SunColor { get; init; }

    /// <summary>How much of the main light surfaces scatter, or null for all of it.</summary>
    public float? SunDiffuse { get; init; }

    /// <summary>How strong the main light shows in what shines, or null for as strong as it is.</summary>
    public float? SunShine { get; init; }

    /// <summary>How dark the shadows of the main light are, or null for as dark as they get.</summary>
    public float? SunShadow { get; init; }

    /// <summary>
    /// A number that never did anything. It is kept as it is, and in this place, because the fingerprint of what someone
    /// approved is made from everything that is written.
    /// </summary>
    public float Fill { get; init; } = 0.5f;

    /// <summary>How strong the light from all around is.</summary>
    [JsonIgnore]
    public float Surroundings
    {
        get => SurroundingsSet ?? 1;
        init => SurroundingsSet = value == 1 ? null : value;
    }

    /// <summary>The same as it is written: null for 1, as in all scenes from before it was there.</summary>
    [JsonPropertyName("surroundings")]
    public float? SurroundingsSet { get; init; }

    /// <summary>A color that the light from all around goes through, or null for none.</summary>
    public string? SurroundColor { get; init; }

    /// <summary>The file of the panorama whose light comes from all around and which shiny things mirror, or null for a plain studio.</summary>
    public string? Surround { get; init; }

    /// <summary>How far the panorama is turned, in degrees.</summary>
    public float SurroundTurn { get; init; }

    /// <summary>Light that surfaces throw on each other. New scenes have it; scenes from before it was there stay as they were.</summary>
    public float Bounce { get; init; }

    public Backdrop Behind { get; init; } = Backdrop.Color;

    public string BackdropColor { get; init; } = "a6a9ad";

    public PictureName? BackdropPicture { get; init; }

    public bool Floor { get; init; } = true;

    public string FloorColor { get; init; } = "8b8d90";

    /// <summary>How much the floor mirrors.</summary>
    public float FloorShine { get; init; } = 0.15f;

    /// <summary>Light spilling from bright places.</summary>
    public float Bloom { get; init; }

    /// <summary>In stops.</summary>
    public float Exposure { get; init; }

    /// <summary>Shows the colors of images exactly, at the price of hard edges where light is too bright.</summary>
    public bool ExactColors { get; init; }

    [JsonIgnore]
    public bool IsValid => Sound.Within(SunTurn, -360, 360) && Sound.Within(SunHeight, 0, 90) && Sound.Within(Sun, 0, Scenes.Lamp.Brightest)
        && Sound.Within(Warmth, 1500, 15000) && Sound.Within(Softness, 0, 1) && Sound.Within(Fill, 0, 4) && Sound.Within(Surroundings, 0, Scenes.Lamp.Brightest)
        && Enum.IsDefined(Behind) && Sound.IsColor(BackdropColor) && Sound.IsColor(FloorColor)
        && (Behind != Backdrop.Picture || BackdropPicture is not null)
        && BackdropPicture is null or { Wall.Length: > 0, Image.Length: > 0 }
        && Lamp.AreShares(SunDiffuse, SunShine, SunShadow) && (SunColor is null || Sound.IsColor(SunColor)) && (SurroundColor is null || Sound.IsColor(SurroundColor))
        && Link is { IsValid: true } && Sound.Within(SurroundTurn, -360, 360) && Sound.Within(Bounce, 0, 2)
        && (Surround is null ? Behind != Backdrop.Surround : Sound.IsFileName(Surround))
        && Sound.Within(FloorShine, 0, 1) && Sound.Within(Bloom, 0, 1) && Sound.Within(Exposure, -4, 4);
}

/// <summary>Where the scene is seen from: a camera that turns around a point. Angles are in degrees.</summary>
public sealed record Viewpoint(Triple Target, float Turn, float Tilt, float Distance, float Lens)
{
    public const float ShortestLens = 14;
    public const float LongestLens = 200;

    /// <summary>In millimeters.</summary>
    public const float FilmHeight = 24;

    /// <summary>How blurred things out of focus are. The focus is on what the camera turns around.</summary>
    public float Blur { get; init; }

    public static Viewpoint Default { get; } = new(new Triple(0, 0.45f, 0), 25, 14, 4.6f, 50);

    /// <summary>The angle of view from top to bottom.</summary>
    [JsonIgnore]
    public float FieldOfView => 2 * MathF.Atan(FilmHeight / 2 / Lens) * 180 / MathF.PI;

    [JsonIgnore]
    public bool IsValid => Target.IsValid && Sound.Within(Turn, -360, 360) && Sound.Within(Tilt, -89, 89)
        && Sound.Within(Distance, 0.05f, 2000) && Sound.Within(Lens, ShortestLens, LongestLens)
        && Sound.Within(Blur, 0, 1);
}

/// <summary>The proportions a scene is framed and rendered in.</summary>
public sealed record FrameShape(string Id, int Width, int Height)
{
    public static IReadOnlyList<FrameShape> All { get; } =
    [
        new("16:9", 16, 9), new("2.39:1", 239, 100), new("3:2", 3, 2), new("4:3", 4, 3), new("1:1", 1, 1), new("4:5", 4, 5), new("9:16", 9, 16),
    ];

    public float Aspect => (float)Width / Height;

    public static FrameShape? Find(string id) => All.FirstOrDefault(shape => shape.Id == id);

    /// <summary>The pixels for a long edge. Both are even, which video programs ask for.</summary>
    public (int Width, int Height) Pixels(int longEdge)
    {
        var shortEdge = (int)Math.Round(longEdge * (double)Math.Min(Width, Height) / Math.Max(Width, Height) / 2) * 2;
        return Width >= Height ? (longEdge, shortEdge) : (shortEdge, longEdge);
    }
}

/// <summary>
/// Objects of a project put together, with their looks, light, camera and
/// color. It never changes; a change makes a new one, which is what undo keeps.
/// </summary>
public sealed record Scene(string Id, string Name, DateTimeOffset CreatedAt)
{
    public const int MostPieces = 500;
    public const int MostRules = 100;
    public const int MostShots = 1000;

    /// <summary>The frames per second that can be chosen.</summary>
    public static readonly IReadOnlyList<int> Rates = [12, 24, 25, 30, 48, 50, 60];
    private readonly IReadOnlyList<SoundClip> _sounds = [];

    public IReadOnlyList<Piece> Pieces { get; init; } = [];

    /// <summary>The look of everything.</summary>
    public Look Look { get; init; } = Look.Unset;

    /// <summary>The looks of whole groups, by group.</summary>
    public IReadOnlyDictionary<string, Look> GroupLooks { get; init; } = new Dictionary<string, Look>();

    /// <summary>Looks for whatever certain words are about. The first one that sets something wins.</summary>
    public IReadOnlyList<LookRule> Rules { get; init; } = [];

    public Lighting Light { get; init; } = new();

    public Viewpoint View { get; init; } = Viewpoint.Default;

    public IReadOnlyList<Shot> Shots { get; init; } = [];

    /// <summary>The shot that is being worked on, or null for the scene as it is without one.</summary>
    public string? OpenShot { get; init; }

    /// <summary>The frame of the open shot that is worked on. It isn't kept with the project.</summary>
    [JsonIgnore]
    public int Playhead { get; init; }

    /// <summary>Frames per second when the shots play.</summary>
    public int FrameRate { get; init; } = 24;

    public IReadOnlyList<SoundClip> Sounds
    {
        get => _sounds;
        init => _sounds = value is { Count: 0 } ? [] : value;
    }

    public string Frame { get; init; } = FrameShape.All[0].Id;

    /// <summary>What the pictures of all assets have in common, in words.</summary>
    public string Style { get; init; } = string.Empty;

    /// <summary>How an image model finishes its pictures, when asked to.</summary>
    public Finish Finish { get; init; } = new();

    /// <summary>The color correction of the finished picture.</summary>
    public Grade Grade { get; init; } = Grade.Neutral;

    /// <summary>For a scene from a USD file: the name of what is known about that file.</summary>
    public string? Usd { get; init; }

    [JsonIgnore]
    public FrameShape FrameShape => FrameShape.Find(Frame)!;

    [JsonIgnore]
    public bool IsValid => Id is { Length: > 0 } && Name is { Length: > 0 } && Look is { IsValid: true } && Light is { IsValid: true }
        && View is { IsValid: true } && Grade is { IsValid: true } && Frame is not null && FrameShape.Find(Frame) is not null
        && Pieces is { Count: <= MostPieces } && Pieces.All(piece => piece is { IsValid: true }) && Pieces.DistinctBy(piece => piece.Id).Count() == Pieces.Count
        && Shots is { Count: <= MostShots } && Shots.All(shot => shot is { IsValid: true }) && Shots.DistinctBy(shot => shot.Id).Count() == Shots.Count
        && (OpenShot is null || FindShot(OpenShot) is not null) && Playhead is >= 0 and < Shot.Longest && Rates.Contains(FrameRate)
        && Sounds is { Count: <= Timeline.MostSounds } && Sounds.All(sound => sound is { IsValid: true } && FindShot(sound.Shot) is not null)
        && Sounds.DistinctBy(sound => sound.Id).Count() == Sounds.Count
        && Style is { Length: <= Block.LongestPrompt } && Finish is { IsValid: true } && Rules is { Count: <= MostRules } && Rules.All(rule => rule is { IsValid: true }) && Rules.DistinctBy(rule => rule.Id).Count() == Rules.Count
        && (Usd is null || Sound.IsFileName(Usd)) && GroupLooks is not null && GroupLooks.Values.All(look => look is { IsValid: true });

    /// <summary>The scene as the open shot has it, which is what the user sees and changes.</summary>
    [JsonIgnore]
    public Scene Seen => OpenShot is { } id && FindShot(id) is { } shot ? shot.Of(this) : this;

    public Piece? Find(string id) => Pieces.FirstOrDefault(piece => piece.Id == id);

    public Shot? FindShot(string id) => Shots.FirstOrDefault(shot => shot.Id == id);

    /// <summary>The scene as one of its shots has it at a frame, seen from there. Without a frame it is the one that stands for the shot.</summary>
    public Scene In(Shot shot, int? frame = null)
    {
        var at = frame ?? Math.Min(shot.Poster, shot.Length - 1);
        return shot.Of(this with { Playhead = at }) with { View = shot.ViewAt(at), OpenShot = shot.Id };
    }

    /// <summary>
    /// Changes the scene as the open shot has it. What the shot has for itself
    /// changes only there, and what moves in it only at this frame. Recording
    /// lets objects start to move that were still.
    /// </summary>
    public Scene Edit(Func<Scene, Scene> change, bool records = false)
    {
        var seen = Seen;
        var changed = change(seen);
        return changed == seen ? this : OpenShot is { } id && FindShot(id) is { } shot ? shot.Divide(this, changed, records) : changed;
    }

    /// <summary>The color corrections that show on its surfaces, without the one of the whole picture.</summary>
    public IEnumerable<Grade> SurfaceGrades(Func<Piece, PieceText>? textOf = null) =>
        Pieces.Where(piece => !piece.Hidden).Select(piece => LookOf(piece, textOf).Grade).OfType<Grade>();

    /// <summary>What an object looks like: its own look, completed by those of rules, then by its group's and then by that of everything.</summary>
    /// <param name="piece">The object.</param>
    /// <param name="textOf">What is written about an object. Without it, rules know only its name.</param>
    public Look LookOf(Piece piece, Func<Piece, PieceText>? textOf = null) => piece.Look.Over(WiderLook(piece, textOf));

    /// <summary>What an object looks like where nothing is set for it alone.</summary>
    public Look WiderLook(Piece piece, Func<Piece, PieceText>? textOf = null)
    {
        var look = piece.Group is not null && GroupLooks.TryGetValue(piece.Group, out var group) ? group.Over(Look) : Look;
        if (Rules.Count == 0 || piece.Kind == PieceKind.Lamp)
        {
            return look;
        }

        var text = TextOf(piece, textOf);
        return Rules.Reverse().Where(rule => rule.Light is null && rule.Matches(text)).Aggregate(look, (wider, rule) => rule.Look.Over(wider));
    }

    /// <summary>The scene with its lights as rules make them. Everything that shows or measures light needs this one, and everything that changes the scene the other.</summary>
    /// <param name="textOf">What is written about an object. Without it, rules know only its name and kind.</param>
    public Scene Lit(Func<Piece, PieceText>? textOf = null)
    {
        var rules = Rules.Where(rule => rule is { Light: not null, IsOff: false }).Reverse().ToArray();
        if (rules.Length == 0)
        {
            return this;
        }

        return With(piece => piece.Lamp is not null, piece => For(TextOf(piece, textOf)) is var change && change == LightChange.None ? piece : piece with { Lamp = change.Of(piece.Lamp!) }) with
        {
            Light = For(LookRule.MainLight) is var main && main == LightChange.None ? Light : main.Of(Light),
        };

        LightChange For(PieceText text) => rules.Where(rule => rule.Matches(text)).Aggregate(LightChange.None, (wider, rule) => rule.Light!.Over(wider));
    }

    private static PieceText TextOf(Piece piece, Func<Piece, PieceText>? textOf) => (textOf?.Invoke(piece) ?? new PieceText(piece.Name)) with { Kind = PieceText.KindOf(piece) };

    /// <summary>The objects a rule is about, or the lamps.</summary>
    public IReadOnlyList<Piece> About(LookRule rule, Func<Piece, PieceText>? textOf = null) =>
        Pieces.Where(piece => (piece.Lamp is not null) == (rule.Light is not null) && rule.Matches(TextOf(piece, textOf))).ToArray();

    public Scene With(Func<Piece, bool> which, Func<Piece, Piece> change) =>
        this with { Pieces = Pieces.Select(piece => which(piece) ? change(piece) : piece).ToArray() };

    /// <summary>Places one object otherwise wherever it stands: in the scene and at every key of every shot.</summary>
    public Scene Replace(string id, Func<Placement, Placement> change) =>
        With(piece => piece.Id == id, piece => piece with { Placement = change(piece.Placement) }) with
        {
            Shots = Shots.Select(shot => shot.Moves.TryGetValue(id, out var keys)
                ? shot with
                {
                    Moves = shot.Moves.ToDictionary(
                        move => move.Key,
                        IReadOnlyList<PlaceKey> (move) => move.Key == id ? keys.Select(key => key with { Placement = change(key.Placement) }).ToArray() : move.Value),
                }
                : shot).ToArray(),
        };

    /// <summary>The scene with all of its looks changed, also those that shots have for themselves.</summary>
    public Scene WithLooks(Func<Look, Look> change) => this with
    {
        Look = change(Look),
        GroupLooks = GroupLooks.ToDictionary(look => look.Key, look => change(look.Value)),
        Rules = Rules.Select(rule => rule with { Look = change(rule.Look) }).ToArray(),
        Pieces = Pieces.Select(piece => change(piece.Look) is var look && ReferenceEquals(look, piece.Look) ? piece : piece with { Look = look }).ToArray(),
        Shots = Shots.Select(shot => shot.Looks is not { } own ? shot : shot with
        {
            Looks = new ShotLooks(
                change(own.Look),
                own.GroupLooks.ToDictionary(look => look.Key, look => change(look.Value)),
                own.Rules.Select(rule => rule with { Look = change(rule.Look) }).ToArray(),
                own.Own.ToDictionary(look => look.Key, look => change(look.Value))),
        }).ToArray(),
    };

    /// <summary>All materials made of nodes that are somewhere in it, each once. Where copies differ, the first counts.</summary>
    [JsonIgnore]
    public IReadOnlyList<ShaderNetwork> Materials
    {
        get
        {
            var found = new List<ShaderNetwork>();
            WithLooks(look =>
            {
                if (look.Material is { } material && found.All(known => known.Id != material.Id))
                {
                    found.Add(material);
                }

                return look;
            });
            return found;
        }
    }

    /// <summary>Puts a changed material wherever it is used in the scene as it is seen. What other shots have for themselves stays.</summary>
    /// <param name="id">What was the identifier of the material until now.</param>
    public Scene WithMaterial(string id, ShaderNetwork material)
    {
        if (!(this with { Shots = [] }).Materials.Any(known => known.Id == id))
        {
            return this;
        }

        var changed = (this with { Shots = [] }).WithLooks(look => look.Material?.Id == id ? look with { Material = material } : look);
        return changed with { Shots = Shots };
    }

    public Scene WithGroupLook(string group, Look look)
    {
        var looks = new Dictionary<string, Look>(GroupLooks);
        if (look == Look.Unset)
        {
            looks.Remove(group);
        }
        else
        {
            looks[group] = look;
        }

        return this with { GroupLooks = looks };
    }
}

/// <summary>Checks of single values.</summary>
public static class Sound
{
    /// <summary>False also for what isn't a number.</summary>
    public static bool Within(float value, float low, float high) => value >= low && value <= high;

    /// <summary>The name of a file in a known folder, which can't lead out of it.</summary>
    public static bool IsFileName(string? name) =>
        name is { Length: > 0 and <= 200 } && name[0] != '.' && name.All(letter => !char.IsControl(letter) && letter is not ('/' or '\\' or ':'));

    /// <summary>Six hexadecimal digits.</summary>
    public static bool IsColor(string? color) =>
        color is { Length: 6 } && uint.TryParse(color, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out _);
}
