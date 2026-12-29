namespace Pixapillars.Scenes;

/// <summary>Good places to start from.</summary>
public static class Presets
{
    /// <summary>The light of a new scene.</summary>
    public static Lighting Start { get; } = new() { Bounce = 1 };

    public static IReadOnlyList<(string Name, Lighting Light)> Lights { get; } =
    [
        ("Studio", Start),
        ("Daylight", Start with
        {
            SunTurn = 48, SunHeight = 52, Sun = 2.4f, Warmth = 5800, Softness = 0.12f, Surroundings = 1, Behind = Backdrop.Sky, FloorColor = "8f8d84", FloorShine = 0,
        }),
        ("Golden hour", Start with
        {
            SunTurn = -62, SunHeight = 11, Sun = 3, Warmth = 2900, Softness = 0.25f, Surroundings = 0.55f, BackdropColor = "c98f66", FloorColor = "9a7f6c", FloorShine = 0.1f, Bloom = 0.25f,
        }),
        ("Overcast", Start with
        {
            SunTurn = 20, SunHeight = 80, Sun = 0.45f, Warmth = 7200, Softness = 1, Surroundings = 1.5f, BackdropColor = "b4bac0", FloorColor = "9ea2a5", FloorShine = 0.05f,
        }),
        ("Low key", Start with
        {
            SunTurn = -70, SunHeight = 32, Sun = 2.6f, Warmth = 5200, Softness = 0.35f, Surroundings = 0.08f, BackdropColor = "17181a", FloorColor = "2c2d30", FloorShine = 0.45f,
        }),
        ("Moonlight", Start with
        {
            SunTurn = 130, SunHeight = 40, Sun = 0.9f, Warmth = 11000, Softness = 0.2f, Surroundings = 0.16f, BackdropColor = "141b2a", FloorColor = "3a4252", FloorShine = 0.3f, Bloom = 0.3f,
        }),
        ("White", Start with
        {
            SunTurn = 30, SunHeight = 62, Sun = 1.5f, Warmth = 6200, Softness = 0.7f, Surroundings = 0.8f, BackdropColor = "ffffff", FloorColor = "f2f2f2", FloorShine = 0, ExactColors = true,
        }),
    ];

    public static IReadOnlyList<(string Name, Look Look)> Looks { get; } =
    [
        ("As generated", new Look { Cover = 0, Gloss = 0, Metal = 0, Varnish = 0, Glow = 0 }),
        ("Clay", new Look { Paint = "b9b4ac", Cover = 1, Gloss = -0.5f, Metal = -1, Varnish = 0, Glow = 0 }),
        ("Glazed", new Look { Cover = 0, Gloss = 0.35f, Metal = -1, Varnish = 1, Glow = 0 }),
        ("Gold", new Look { Paint = "ffc45c", Cover = 1, Gloss = 0.55f, Metal = 1, Varnish = 0, Glow = 0 }),
        ("Chrome", new Look { Paint = "e6e8ea", Cover = 1, Gloss = 0.9f, Metal = 1, Varnish = 0, Glow = 0 }),
        ("Bronze", new Look { Paint = "9a6238", Cover = 0.85f, Gloss = 0.3f, Metal = 1, Varnish = 0, Glow = 0 }),
        ("Black lacquer", new Look { Paint = "0d0d0f", Cover = 0.96f, Gloss = 0.4f, Metal = -1, Varnish = 1, Glow = 0 }),
        ("Glowing", new Look { Cover = 0, Glow = 2.5f }),
    ];
}

/// <summary>Works out where new objects go.</summary>
public static class Arrangement
{
    private const float Spacing = 1.35f;

    /// <summary>Rows on the floor, centered, the first object in front at the left.</summary>
    public static IReadOnlyList<Triple> Rows(int count, float size)
    {
        var columns = (int)Math.Ceiling(Math.Sqrt(count * 1.6));
        var rows = (int)Math.Ceiling(count / (double)Math.Max(1, columns));
        var step = size * Spacing;
        return Enumerable.Range(0, count).Select(index =>
        {
            var row = index / columns;
            var inRow = Math.Min(columns, count - (row * columns));
            return new Triple(((index % columns) - ((inRow - 1) / 2f)) * step, 0, (((rows - 1) / 2f) - row) * step);
        }).ToArray();
    }

    /// <summary>The free place nearest to the middle, looking outward in rings.</summary>
    public static Triple Free(IEnumerable<Piece> pieces, float size)
    {
        var taken = pieces.Where(piece => piece.Kind != PieceKind.Lamp).Select(piece => (piece.Placement.Position, piece.Placement.Size)).ToArray();
        var step = size * Spacing;
        for (var ring = 0; ; ring++)
        {
            for (var index = 0; index < Math.Max(1, ring * 8); index++)
            {
                var angle = index * MathF.Tau / Math.Max(1, ring * 8);
                var place = new Triple(MathF.Cos(angle) * ring * step, 0, MathF.Sin(angle) * ring * step);
                if (taken.All(other => MathF.Pow(other.Position.X - place.X, 2) + MathF.Pow(other.Position.Z - place.Z, 2)
                    >= MathF.Pow((other.Size + size) * Spacing / 2 * 0.99f, 2)))
                {
                    return place;
                }
            }
        }
    }
}
