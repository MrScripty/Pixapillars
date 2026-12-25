using System.Numerics;
using System.Text.Json.Serialization;

namespace Pixapillars.Scenes;

/// <summary>How a version of an asset was cut out by hand, kept while another one is shown.</summary>
public sealed record Cut(float Cutout, IReadOnlyList<BrushStroke> Strokes)
{
    [JsonIgnore]
    public bool IsValid => Sound.Within(Cutout, 0, 1) && Strokes is { Count: <= Piece.MostStrokes } && Strokes.All(stroke => stroke is { IsValid: true });
}

/// <summary>What a picture was made for: the asset, and the part of its sheet that it fills.</summary>
/// <param name="Asset">The key of the asset.</param>
/// <param name="Frame">In fractions of the sheet.</param>
/// <param name="InScene">Whether it was made into the scene, with its light.</param>
/// <param name="HasBackground">Whether there is a plain background to cut away.</param>
public sealed record PictureGuide(string Asset, Bounds Frame, bool InScene = false, bool HasBackground = true)
{
    [JsonIgnore]
    public bool IsValid => Asset is { Length: > 0 and <= 64 } && Frame.IsValid;
}

/// <summary>
/// What makes an object an asset: the shape that was painted for it, and the
/// words that pictures are made from. It is painted on a sheet, which is the
/// whole picture as the camera saw it at the first stroke, standing in the
/// scene. The object is the part of that sheet which it shows, so it can be
/// moved and turned like any other, and its strokes go along.
/// </summary>
/// <param name="Key">Names it for its versions. Copies of an object have the same one, and so share them.</param>
/// <param name="Color">What it is painted with.</param>
/// <param name="Aspect">The width of the sheet by its height.</param>
/// <param name="Shown">What of the sheet the object shows now, in fractions.</param>
public sealed record Block(string Key, string Color, float Aspect, Bounds Shown)
{
    public const int LongestPrompt = 4000;
    private const int MostCuts = 5000;
    private static readonly Dictionary<string, Cut> NoCuts = [];
    private readonly IReadOnlyList<BrushStroke> _strokes = [];

    /// <summary>What it is to be.</summary>
    public string Prompt { get; init; } = string.Empty;

    /// <summary>What was painted, in fractions of the sheet.</summary>
    public IReadOnlyList<BrushStroke> Strokes
    {
        get => _strokes;
        init => _strokes = value is { Count: 0 } ? [] : value;
    }

    /// <summary>Whether pictures are made into the scene as it is behind it, or alone to be cut out.</summary>
    public bool InScene { get; init; }

    /// <summary>Whether the version it shows is chosen, so that nothing new is made or tried for it.</summary>
    public bool IsKept { get; init; }

    /// <summary>For an object that wasn't painted: the picture of it that new ones are made from.</summary>
    public PictureName? Source { get; init; }

    /// <summary>What was cut out of its versions by hand, by picture.</summary>
    public IReadOnlyDictionary<string, Cut> Cuts { get; init; } = NoCuts;

    /// <summary>The proportions of what it shows.</summary>
    [JsonIgnore]
    public float ShownAspect => Shown.Width * Aspect / Shown.Height;

    [JsonIgnore]
    public bool IsValid => Key is { Length: > 0 and <= 64 } && Sound.IsColor(Color) && Sound.Within(Aspect, 0.1f, 10) && Shown.IsValid
        && Prompt is { Length: <= LongestPrompt } && Strokes is { Count: <= Piece.MostStrokes } && Strokes.All(stroke => stroke is { IsValid: true })
        && Source is null or { Wall.Length: > 0, Image.Length: > 0 }
        && Cuts is { Count: <= MostCuts } && Cuts.Values.All(cut => cut is { IsValid: true });
}

/// <summary>A color to paint an asset with. Models are told its name.</summary>
public sealed record AssetColor(string Name, string Color);

/// <summary>From where an asset is seen.</summary>
/// <param name="Down">How far the camera looks down on it, in degrees. Below 0 it looks up.</param>
/// <param name="Angle">How much of the field of view it fills, in degrees. Large ones show strong perspective.</param>
public readonly record struct Sight(float Down, float Angle);

/// <summary>The geometry of painted assets: where their sheets stand, and what of them is seen.</summary>
public static class Guiding
{
    public static readonly IReadOnlyList<AssetColor> Colors =
    [
        new("red", "e5484d"), new("blue", "3e7bfa"), new("green", "46a758"), new("yellow", "f5d90a"), new("purple", "8e4ec6"),
        new("orange", "f76b15"), new("cyan", "05c0dc"), new("pink", "e93d82"), new("brown", "ad7f58"), new("lime", "b0e63b"),
    ];

    /// <summary>What a plain background needs to be told from what stands before it.</summary>
    public const float UsualCutout = 0.25f;

    /// <summary>The longest edge of a painted shape as it is drawn.</summary>
    public const int MatteEdge = 640;

    private const float Radians = MathF.PI / 180;

    /// <summary>A little room around the shape, so that its edge isn't cut.</summary>
    private const float Rim = 0.02f;

    /// <summary>All of a sheet that strokes can reach.</summary>
    private static readonly Bounds Everywhere = new(-0.5f, -0.5f, 1.5f, 1.5f);

    /// <summary>The color that fewest assets have.</summary>
    public static string NextColor(Scene scene) =>
        Colors.MinBy(color => scene.Pieces.Count(piece => piece.Block?.Color == color.Color))!.Color;

    public static string NameOf(string color) => Colors.FirstOrDefault(known => known.Color == color)?.Name ?? "colored";

    /// <summary>What an asset is called by its words, until the user names it.</summary>
    public static string TitleOf(string prompt)
    {
        const int Longest = 40;
        var words = string.Join(' ', prompt.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return words.Length <= Longest ? words : $"{words[..(words.LastIndexOf(' ', Longest) is > 0 and var end ? end : Longest)].TrimEnd(',', '.', ';')}…";
    }

    /// <summary>The painted shape within a part of the sheet.</summary>
    /// <param name="strokes">In fractions of the sheet.</param>
    /// <param name="aspect">The width of the sheet by its height.</param>
    /// <param name="window">The part of the sheet that the mask is of.</param>
    /// <param name="longEdge">The longer edge of the mask.</param>
    public static Mask Matte(IReadOnlyList<BrushStroke> strokes, float aspect, Bounds window, int longEdge)
    {
        var ratio = window.Width * aspect / window.Height;
        return Matte(strokes, window, Math.Max(1, (int)MathF.Round(longEdge * Math.Min(1, ratio))), Math.Max(1, (int)MathF.Round(longEdge * Math.Min(1, 1 / ratio))));
    }

    public static Mask Matte(IReadOnlyList<BrushStroke> strokes, Bounds window, int width, int height)
    {
        var mask = new Mask(new byte[width * height], width, height);
        MaskBrush.Draw(mask, null, strokes, window: window);
        return mask;
    }

    /// <summary>The part of the sheet that has all of the painted shape, or null when nothing is painted.</summary>
    public static Bounds? Fit(IReadOnlyList<BrushStroke> strokes, float aspect)
    {
        if (strokes.Count == 0)
        {
            return null;
        }

        // First roughly on all of the sheet, then closely around what was found.
        var found = Everywhere;
        foreach (var edge in new[] { 512, 256 })
        {
            var mask = Matte(strokes, aspect, found, edge);
            if (Bounds.Find(mask, 1) is not { } part)
            {
                return null;
            }

            var (pixelX, pixelY) = (found.Width / mask.Width, found.Height / mask.Height);
            found = found.Part(part) is var inner ? new Bounds(inner.Left - pixelX, inner.Top - pixelY, inner.Right + pixelX, inner.Bottom + pixelY) : found;
        }

        var rim = Rim * Math.Max(found.Width * aspect, found.Height);
        return new Bounds(found.Left - (rim / aspect), found.Top - rim, found.Right + (rim / aspect), found.Bottom + rim);
    }

    /// <summary>The lowest point of the painted shape on the sheet, by which it stands on something.</summary>
    public static (float X, float Y)? Foot(IReadOnlyList<BrushStroke> strokes, float aspect)
    {
        if (Fit(strokes, aspect) is not { } bounds)
        {
            return null;
        }

        var mask = Matte(strokes, aspect, bounds, 256);
        for (var y = mask.Height - 1; y >= 0; y--)
        {
            var columns = Enumerable.Range(0, mask.Width).Where(x => mask.Values[(y * mask.Width) + x] >= 128).ToArray();
            if (columns.Length > 0)
            {
                return bounds.At((float)(columns.Average() + 0.5) / mask.Width, (y + 1f) / mask.Height);
            }
        }

        return null;
    }

    /// <summary>Where the camera is.</summary>
    public static Vector3 EyeOf(Viewpoint view) => From(view.Target) + (AwayOf(view) * view.Distance);

    /// <summary>The angles of a board that faces the camera.</summary>
    public static Triple FacingOf(Viewpoint view) => new(-view.Tilt, view.Turn, 0);

    /// <summary>Where a part of a sheet stands that fills the picture at a distance from the camera.</summary>
    public static Placement OnSheet(Viewpoint view, float aspect, float depth, Bounds shown)
    {
        var turn = FacingOf(view);
        var spin = SpinOf(turn);
        var height = 2 * depth * MathF.Tan(view.FieldOfView * Radians / 2);
        var middle = shown.At(0.5f, 0.5f);
        var place = EyeOf(view) - (AwayOf(view) * depth)
            + Vector3.Transform(new Vector3((middle.X - 0.5f) * height * aspect, (0.5f - middle.Y) * height, 0), spin);
        return Standing(place, turn, shown.Width * height * aspect, shown.Height * height, new Triple(1, 1, 1));
    }

    /// <summary>The same sheet at the same place, showing another part of it.</summary>
    public static Placement Reframe(Placement placement, float aspect, Bounds from, Bounds to)
    {
        if (from == to)
        {
            return placement;
        }

        var (width, height) = SizeOf(placement, from.Width * aspect / from.Height);
        var middle = to.At(0.5f, 0.5f);
        var (x, y) = ((middle.X - from.Left) / from.Width, (middle.Y - from.Top) / from.Height);
        return Standing(
            PointAt(placement, from.Width * aspect / from.Height, x, y),
            placement.Turn,
            width * to.Width / from.Width,
            height * to.Height / from.Height,
            placement.Stretch);
    }

    /// <summary>Nearer to the eye or farther from it, and as much smaller or larger, so that it looks the same from there.</summary>
    public static Placement Slide(Placement placement, float aspect, Vector3 eye, float factor)
    {
        var (width, height) = SizeOf(placement, aspect);
        factor = Math.Clamp(factor, Placement.Smallest / placement.Size, Placement.Largest / placement.Size);
        return Standing(eye + ((PointAt(placement, aspect, 0.5f, 0.5f) - eye) * factor), placement.Turn, width * factor, height * factor, placement.Stretch);
    }

    /// <summary>A point of a board in the scene, given in fractions from its top left.</summary>
    /// <param name="placement">How it stands.</param>
    /// <param name="aspect">Its width by its height, before it is stretched.</param>
    /// <param name="x">From its left edge.</param>
    /// <param name="y">From its top edge.</param>
    public static Vector3 PointAt(Placement placement, float aspect, float x, float y)
    {
        var (width, height) = SizeOf(placement, aspect);
        var up = height * placement.Stretch.Y;
        return From(placement.Position) + new Vector3(0, up / 2, 0)
            + Vector3.Transform(new Vector3((x - 0.5f) * width * placement.Stretch.X, (0.5f - y) * up, 0), SpinOf(placement.Turn));
    }

    /// <summary>Where a ray meets the sheet of an asset, in fractions of it, or null when it runs beside or away from it.</summary>
    public static (float X, float Y)? Meet(Placement placement, Block block, Vector3 from, Vector3 direction)
    {
        const float Steepest = 0.05f;
        var spin = SpinOf(placement.Turn);
        var facing = Vector3.Transform(Vector3.UnitZ, spin);
        var across = Vector3.Dot(Vector3.Normalize(direction), facing);
        var middle = PointAt(placement, block.ShownAspect, 0.5f, 0.5f);
        if (MathF.Abs(across) < Steepest || Vector3.Dot(middle - from, facing) / Vector3.Dot(direction, facing) is not (> 0 and var away))
        {
            return null;
        }

        var (width, height) = SizeOf(placement, block.ShownAspect);
        var point = Vector3.Transform(from + (direction * away) - middle, Quaternion.Conjugate(spin));
        return block.Shown.At(0.5f + (point.X / width / placement.Stretch.X), 0.5f - (point.Y / height / placement.Stretch.Y));
    }

    /// <summary>Whether the camera sees enough of a board's front for a picture that is made for its place.</summary>
    public static bool Faces(Placement placement, Viewpoint view) =>
        Vector3.Dot(Vector3.Transform(Vector3.UnitZ, SpinOf(placement.Turn)), Vector3.Normalize(EyeOf(view) - From(placement.Position))) > 0.5f;

    /// <summary>The same strokes a little thicker, so that no edge of what was behind them shows.</summary>
    public static IReadOnlyList<BrushStroke> Grown(IReadOnlyList<BrushStroke> strokes, float aspect, float share)
    {
        if (Fit(strokes, aspect) is not { } bounds)
        {
            return strokes;
        }

        var more = share * Math.Max(bounds.Width * aspect, bounds.Height) / Math.Max(1, aspect);
        return strokes.Select(stroke => stroke with { Size = Math.Clamp(stroke.Size + (stroke.Keeps ? more : -more), BrushStroke.Thinnest, BrushStroke.Widest) }).ToArray();
    }

    /// <summary>How long the longer edge of the whole sheet is in the scene, by which strokes are measured.</summary>
    public static float EdgeOf(Placement placement, Block block)
    {
        var (width, height) = SizeOf(placement, block.ShownAspect);
        var stretch = MathF.Sqrt(placement.Stretch.X * placement.Stretch.Y);
        return Math.Max(width / block.Shown.Width, height / block.Shown.Height) * stretch;
    }

    public static Sight SightOf(Placement placement, Block block, Viewpoint view)
    {
        var way = PointAt(placement, block.ShownAspect, 0.5f, 0.5f) - EyeOf(view);
        var (width, height) = SizeOf(placement, block.ShownAspect);
        var size = Math.Max(width * placement.Stretch.X, height * placement.Stretch.Y);
        return new Sight(MathF.Asin(Math.Clamp(-way.Y / way.Length(), -1, 1)) / Radians, 2 * MathF.Atan(size / 2 / way.Length()) / Radians);
    }

    /// <summary>
    /// The part of a rendered picture that is behind a part of an asset's
    /// sheet, as it would be printed on the sheet. So what a model makes of it
    /// fits from where the picture was taken, however the sheet is turned.
    /// </summary>
    /// <param name="rgb">The rendered picture, three bytes a pixel.</param>
    /// <param name="from">Its size.</param>
    /// <param name="view">Where it was taken from.</param>
    /// <param name="frameAspect">Its proportions.</param>
    /// <param name="placement">How the asset stands.</param>
    /// <param name="block">The asset.</param>
    /// <param name="window">The part of the sheet.</param>
    /// <param name="to">The size of the result.</param>
    public static byte[] Behind(
        byte[] rgb, (int Width, int Height) from, Viewpoint view, float frameAspect, Placement placement, Block block, Bounds window, (int Width, int Height) to)
    {
        if (rgb.Length != from.Width * from.Height * 3)
        {
            throw new ArgumentException("The pixels don't match the size.", nameof(rgb));
        }

        var eye = EyeOf(view);
        var back = Quaternion.Conjugate(SpinOf(FacingOf(view)));
        var tall = MathF.Tan(view.FieldOfView * Radians / 2);

        // The corners are enough: between them a flat sheet is linear before it is divided by the depth.
        var (corner, right, down) = (Seen(0, 0), Seen(1, 0), Seen(0, 1));
        (right, down) = (right - corner, down - corner);
        var result = new byte[to.Width * to.Height * 3];
        Parallel.For(0, to.Height, y =>
        {
            for (var x = 0; x < to.Width; x++)
            {
                var point = corner + (right * ((x + 0.5f) / to.Width)) + (down * ((y + 0.5f) / to.Height));
                var depth = Math.Max(0.001f, -point.Z);
                Take((0.5f + (point.X / depth / tall / frameAspect / 2)) * from.Width, (0.5f - (point.Y / depth / tall / 2)) * from.Height, ((y * to.Width) + x) * 3);
            }
        });
        return result;

        Vector3 Seen(float x, float y)
        {
            var (sheetX, sheetY) = window.At(x, y);
            var place = PointAt(placement, block.ShownAspect, (sheetX - block.Shown.Left) / block.Shown.Width, (sheetY - block.Shown.Top) / block.Shown.Height);
            return Vector3.Transform(place - eye, back);
        }

        void Take(float x, float y, int at)
        {
            // Beyond the picture its border goes on.
            (x, y) = (Math.Clamp(x - 0.5f, 0, from.Width - 1), Math.Clamp(y - 0.5f, 0, from.Height - 1));
            var (left, top) = ((int)x, (int)y);
            var (next, below) = (Math.Min(left + 1, from.Width - 1), Math.Min(top + 1, from.Height - 1));
            for (var channel = 0; channel < 3; channel++)
            {
                var upper = float.Lerp(rgb[(((top * from.Width) + left) * 3) + channel], rgb[(((top * from.Width) + next) * 3) + channel], x - left);
                var lower = float.Lerp(rgb[(((below * from.Width) + left) * 3) + channel], rgb[(((below * from.Width) + next) * 3) + channel], x - left);
                result[at + channel] = (byte)MathF.Round(float.Lerp(upper, lower, y - top));
            }
        }
    }

    /// <summary>
    /// Shows a version of an asset, or with null the shape it was painted with.
    /// The version stands where it was made for, also at every key of every
    /// shot, and what was cut out of it by hand before is cut out again.
    /// </summary>
    public static Scene Show(Scene scene, string id, PictureName? picture, PictureGuide? guide)
    {
        if (scene.Find(id) is not { Block: { } block } piece || (piece.Picture == picture && picture is not null))
        {
            return scene;
        }

        var cuts = block.Cuts;
        if (piece.Picture is { } before)
        {
            var isUsual = piece.Strokes.Count == 0 && piece.Cutout == (piece.Unlit ? 0 : UsualCutout);
            if (!isUsual || cuts.ContainsKey(before.Image))
            {
                cuts = new Dictionary<string, Cut>(cuts) { [before.Image] = new Cut(piece.Cutout, piece.Strokes) };
            }
        }

        var isInScene = guide?.InScene == true;
        var cut = picture is null ? new Cut(0, []) : cuts.GetValueOrDefault(picture.Image) ?? new Cut(guide?.HasBackground == false || isInScene ? 0 : UsualCutout, []);
        var shown = guide?.Frame ?? (picture is null ? Fit(block.Strokes, block.Aspect) : null) ?? block.Shown;
        return Frame(scene, id, shown).With(other => other.Id == id, other => other with
        {
            Picture = picture,
            Cutout = cut.Cutout,
            Strokes = cut.Strokes,
            Unlit = isInScene,
            Block = other.Block! with { Cuts = cuts },
        });
    }

    /// <summary>Changes what is painted for an asset. While it has no picture, it shows just that.</summary>
    /// <param name="scene">The scene with all its shots.</param>
    /// <param name="id">The asset.</param>
    /// <param name="strokes">Everything painted for it.</param>
    /// <param name="stand">Where the sheet stands for what it shows, or null to leave it.</param>
    public static Scene Paint(Scene scene, string id, IReadOnlyList<BrushStroke> strokes, Func<Bounds, Placement>? stand = null)
    {
        if (scene.Find(id) is not { Block: { } block } piece)
        {
            return scene;
        }

        if (piece.Picture is null && Fit(strokes, block.Aspect) is { } shown)
        {
            scene = Frame(scene, id, shown);
            if (stand?.Invoke(shown) is { IsValid: true } placement)
            {
                scene = scene.With(other => other.Id == id, other => other with { Placement = placement });
            }
        }

        return scene.With(other => other.Id == id, other => other with { Block = other.Block! with { Strokes = strokes } });
    }

    /// <summary>Lets an asset show another part of its sheet, which stays where it is.</summary>
    private static Scene Frame(Scene scene, string id, Bounds shown)
    {
        var block = scene.Find(id)!.Block!;
        if (block.Shown == shown)
        {
            return scene;
        }

        Placement Next(Placement placement) => Reframe(placement, block.Aspect, block.Shown, shown);
        return scene.Replace(id, Next).With(piece => piece.Id == id, piece => piece with { Block = block with { Shown = shown } });
    }

    private static Placement Standing(Vector3 middle, Triple turn, float width, float height, Triple stretch) => new(
        new Triple(middle.X, middle.Y - (height * stretch.Y / 2), middle.Z), turn, Math.Clamp(Math.Max(width, height), Placement.Smallest, Placement.Largest))
    {
        Stretch = stretch,
    };

    private static (float Width, float Height) SizeOf(Placement placement, float aspect) => (placement.Size * Math.Min(1, aspect), placement.Size * Math.Min(1, 1 / aspect));

    private static Quaternion SpinOf(Triple turn) => Quaternion.CreateFromYawPitchRoll(turn.Y * Radians, turn.X * Radians, turn.Z * Radians);

    /// <summary>From what the camera looks at to the camera.</summary>
    private static Vector3 AwayOf(Viewpoint view)
    {
        var (turn, tilt) = (view.Turn * Radians, view.Tilt * Radians);
        return new Vector3(MathF.Sin(turn) * MathF.Cos(tilt), MathF.Sin(tilt), MathF.Cos(turn) * MathF.Cos(tilt));
    }

    private static Vector3 From(Triple triple) => new(triple.X, triple.Y, triple.Z);
}
