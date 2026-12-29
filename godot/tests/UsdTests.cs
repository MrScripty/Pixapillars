using System.Globalization;
using System.Numerics;
using System.Runtime.InteropServices;
using Pixapillars.Scenes;
using Pixapillars.Shading;

namespace Pixapillars.Tests;

public static class UsdTests
{
    public static IEnumerable<(string, Func<Task>)> All =>
    [
        ("names become identifiers that USD accepts", Identifiers),
        ("triangles go around the other way and textures start at the bottom", Turns),
        ("numbers are written alike in every language, and what isn't a number is 0", Numbers),
        ("paint covers the colors of a surface", Paints),
        ("glass, holes and light of its own are written", Shines),
        ("lights have the strength and links of the scene", Lights),
        ("a cone, a rectangle and a ball are told apart", Kinds),
        ("a lens is given in tenths of a meter", Lens),
        ("names can't break out of their quotes", Quotes),
        ("objects of the same name stay apart", SameNames),
        ("a material made of nodes is written with them, and with images for programs that don't know them", Nodes),
        ("a surface becomes images where it changes, and numbers where it doesn't", Bakes),
        ("a surface whose images are used twice has only its mean", LaidOut),
    ];

    private static UsdStage Empty { get; } = new("Test", 1.5f, [], [], null, [], null);

    private static UsdObject Pot { get; } = new("a", "Pot", "models/Pot.usda", Matrix4x4.CreateTranslation(1, 2, 3), [("Part_1", new UsdSurface { Colors = "textures/pot.png" })], Look.Unset);

    private static Task Identifiers()
    {
        Check.Equal("Cafe_1", UsdWriter.Identifier("Café 1"), "accents");
        Check.Equal("_3_pots", UsdWriter.Identifier("3 pots"), "digits first");
        Check.Equal("Unnamed", UsdWriter.Identifier("茶"), "nothing left");
        return Task.CompletedTask;
    }

    private static Task Turns()
    {
        var text = Model(new UsdMesh("Part", [Vector3.Zero, Vector3.UnitX, Vector3.UnitY], [], [new(0.25f, 0), new(1, 1), new(0, 0.75f)], [0, 1, 2]));
        Has(text, "faceVertexIndices = [0, 2, 1]");
        Has(text, "primvars:st = [(0.25, 1), (1, 0), (0, 0.25)]");
        Has(text, "extent = [(0, 0, 0), (1, 1, 0)]");
        return Task.CompletedTask;
    }

    private static Task Numbers()
    {
        var before = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = new CultureInfo("de-DE");
        try
        {
            Has(Model(new UsdMesh("Part", [new(1.5f, float.NaN, -0f), new(float.PositiveInfinity, 1e-9f, 2)], [], [], [])), "points = [(1.5, 0, 0), (0, ");
        }
        finally
        {
            CultureInfo.CurrentCulture = before;
        }

        return Task.CompletedTask;
    }

    private static Task Shines()
    {
        var plain = Of(new UsdSurface { Opacity = 0.25f, ShineColor = new Vector3(2, 0, 0) });
        Has(plain, "float inputs:opacity = 0.25");
        Has(plain, "color3f inputs:emissiveColor = (2, 0, 0)");
        Check.True(!plain.Contains("opacityThreshold", StringComparison.Ordinal), "glass has no holes");
        var leaf = Of(new UsdSurface { Colors = "leaf.png", IsCutOut = true, Cut = 0.3f, Shine = "glow.png", ShineColor = new Vector3(1, 1, 4) });
        foreach (var words in new[] { "inputs:opacity.connect", "float inputs:opacityThreshold = 0.3", "inputs:emissiveColor.connect", "glow.png@", "inputs:scale = (1, 1, 4, 1)" })
        {
            Has(leaf, words);
        }

        Check.True(leaf.Contains("Colors.outputs:a>", StringComparison.Ordinal) && !leaf.Contains("\"Holes\"", StringComparison.Ordinal), "one node is enough");
        Has(Of(new UsdSurface { Colors = "leaf.png", IsCutOut = true, Tint = new Vector3(1, 0.5f, 1), Opacity = 0.7f }), "Holes.outputs:a>");
        Check.True(!Of(new UsdSurface { Colors = "leaf.png", Tint = new Vector3(0.9999999f) }).Contains("inputs:scale", StringComparison.Ordinal), "nothing that does nothing");
        return Task.CompletedTask;

        static string Of(UsdSurface surface) => Scene(Empty with { Objects = [Pot with { Surfaces = [("Part_1", surface)] }] });
    }

    private static Task Paints()
    {
        var text = Scene(Empty with { Objects = [Pot with { Look = new Look { Paint = "ff0000", Cover = 0.25f, Varnish = 1, Gloss = 0.5f } }] });
        Has(text, "inputs:scale = (0.75, 0.75, 0.75, 1)");
        Has(text, "inputs:bias = (0.25, 0, 0, 0)");
        Has(text, "inputs:clearcoat = 1");
        Has(text, "inputs:roughness = 0.3");
        Has(Scene(Empty with { Objects = [Pot with { Surfaces = [("Part_1", new UsdSurface())], Look = new Look { Paint = "ff0000" } }] }), "inputs:diffuseColor = (1, 0, 0)");
        return Task.CompletedTask;
    }

    private static Task Nodes()
    {
        var snow = ReadyMade.All.Single(material => material.Name == "Snow on top");
        var pot = Pot with
        {
            Surfaces = [("Part_1", new UsdSurface { Colors = "textures/drawn.png", Coat = 0.5f, CoatRoughness = 0.3f })],
            Look = new Look { Material = snow },
            Nodes = new Dictionary<string, UsdNodes> { ["Part_1"] = new(snow, new UsdSurface(), Matrix4x4.CreateScale(0.5f) * Matrix4x4.CreateTranslation(0, 0.25f, 0)) },
        };
        var text = Scene(Empty with { Objects = [pot, pot with { Id = "b" }, pot with { Id = "c", Place = Matrix4x4.Identity }] });
        foreach (var words in new[]
        {
            "prepend apiSchemas = [\"MaterialXConfigAPI\"]", "outputs:mtlx:surface.connect = </Test/Materials/Pot_Part_1/MaterialX.outputs:surface>", "uniform string config:mtlx:version = \"1.39\"",
            "float3 inputs:object_x = (0.5, 0, 0)", "float3 inputs:object_shift = (0, 0.25, 0)", "ND_fractal3d_float", "@./textures/drawn.png@", "inputs:clearcoat = 0.5", "inputs:clearcoatRoughness = 0.3",
        })
        {
            Has(text, words);
        }

        Has(text, "float3 inputs:scene_nx = (1, 0, 0)");
        Check.Equal(1, text.Split("def Material").Length - 1, "all of them share it");
        return Task.CompletedTask;
    }

    private static Task Bakes()
    {
        // Left half with a surface, whose lower part is red, a hole, and metal.
        const int Size = 8;
        byte[] Draw(Func<int, Vector3> value) => MemoryMarshal.AsBytes<Half>(Enumerable.Range(0, Size * Size).SelectMany(at => value(at / Size) is var made && at % Size < Size / 2
            ? new[] { (Half)made.X, (Half)made.Y, (Half)made.Z, Half.One } : new Half[4]).ToArray()).ToArray();
        bool IsLow(int row) => row >= Size / 2;
        var facing = new Vector3(0.5f, 0.5f, 1);
        var drawn = new DrawnSurface(Draw(row => IsLow(row) ? Vector3.UnitX : Vector3.One), Draw(row => new Vector3(IsLow(row) ? 0 : 1, 0.25f, IsLow(row) ? 1 : 0)), Draw(row => IsLow(row) ? new Vector3(4, 0, 0) : Vector3.Zero), Draw(_ => new Vector3(1, 0.2f, 0)), Draw(_ => facing));
        var made = BakedSurface.Of(drawn, Size, true, 0.4f)!;
        int At(int x, int y) => ((y * Size) + x) * 4;
        Check.True(made.Colors!.AsSpan(At(0, 7), 4).SequenceEqual(new byte[] { 255, 0, 0, 0 }) && made.Colors.AsSpan(At(0, 0), 4).SequenceEqual(new byte[] { 255, 255, 255, 255 }), "colors and holes");
        Check.True(made.Colors.AsSpan(At(7, 7), 4).SequenceEqual(made.Colors.AsSpan(At(3, 7), 4)), "what is between parts is as the nearest");
        Check.True(made.Rough!.AsSpan(At(0, 7), 4).SequenceEqual(new byte[] { 0, 64, 255, 255 }), "roughness and metal");
        Check.Equal(new Vector3(4), made.Surface.ShineColor, "light can be brighter than an image");
        Check.Equal((byte)255, made.Shine![At(0, 7)], "which is as bright as it goes");
        Check.True(made.Bumps is null && made.Surface is { IsCutOut: true, Cut: 0.4f, Opacity: 1, Coat: 1 }, "no bumps, holes, a clear layer");

        var mean = BakedSurface.Of(drawn, Size, false, 0)!;
        Check.True(mean is { Colors: null, Rough: null, Shine: null, Bumps: null }, "no images");
        Check.True(Vector3.Distance(new Vector3(1, 0.5f, 0.5f), mean.Surface.Tint) < 0.001f && Math.Abs(mean.Surface.Opacity - 0.5f) < 0.001f && Math.Abs(mean.Surface.Metallic - 0.5f) < 0.001f, "the mean of all");
        var nothing = new byte[Size * Size * 8];
        Check.True(BakedSurface.Of(new DrawnSurface(nothing, nothing, nothing, nothing, nothing), Size, true, 0) is null, "nothing was drawn");
        return Task.CompletedTask;
    }

    private static Task LaidOut()
    {
        const int Size = 32;
        var half = MemoryMarshal.AsBytes<Half>(Enumerable.Range(0, Size * Size).SelectMany(at => new[] { Half.One, Half.One, Half.One, at % Size < Size / 2 ? Half.One : Half.Zero }).ToArray()).ToArray();
        var drawn = new DrawnSurface(half, half, half, half, half);
        Vector2[] places = [new(0, 0), new(0.5f, 0), new(0.5f, 1), new(0, 1)];
        int[] corners = [0, 1, 2, 0, 2, 3];
        Check.True(BakedSurface.IsLaidOut(places, corners, drawn), "each part once");
        Check.True(!BakedSurface.IsLaidOut(places, [.. corners, .. corners], drawn), "one part twice");
        Check.True(!BakedSurface.IsLaidOut([.. places.Select(place => place * 3)], corners, drawn), "beyond the rim, where images begin again");
        Check.True(!BakedSurface.IsLaidOut([], [], drawn), "no places at all");
        return Task.CompletedTask;
    }

    private static Task Lights()
    {
        var light = new UsdLight("Main", UsdLightKind.Sun, Matrix4x4.Identity, Vector3.One, 2, LightLink.Everything) { Size = 5 };
        var scene = Empty with { Objects = [Pot with { Group = "g" }, Pot with { Id = "b", Name = "Cup" }], Floor = Vector3.One, Lights = [light] };
        Has(Scene(scene), "inputs:intensity = 6.283");
        Check.True(!Scene(scene).Contains("collection:", StringComparison.Ordinal), "no link");
        var only = Scene(scene with { Lights = [light with { Link = new LightLink { Mode = LinkMode.Only, Names = ["g", LightLink.Floor, "gone"], ShadowsOfAll = false } }] });
        Has(only, "lightLink:includeRoot = 0");
        Has(only, "lightLink:includes = [</Test/Objects/Pot>, </Test/Objects/Floor>]");
        Has(only, "shadowLink:includes");
        var but = Scene(scene with { Lights = [light with { Link = new LightLink { Mode = LinkMode.Except, Names = ["b"], ShadowsOfAll = true } }] });
        Has(but, "lightLink:excludes = [</Test/Objects/Cup>]");
        Check.True(!but.Contains("shadowLink", StringComparison.Ordinal), "shadows of all");
        return Task.CompletedTask;
    }

    private static Task Kinds()
    {
        var light = new UsdLight("L", UsdLightKind.Ball, Matrix4x4.Identity, Vector3.One, 1, LightLink.Everything) { Size = 0.08f, Sides = new Vector2(2, 1) };
        Has(Scene(Empty with { Lights = [light with { Cone = 40, Edge = 0.5f }] }), "shaping:cone:angle = 20");
        Has(Scene(Empty with { Lights = [light with { Kind = UsdLightKind.Rectangle }] }), "inputs:width = 2");
        Check.True(!Scene(Empty with { Lights = [light] }).Contains("ShapingAPI", StringComparison.Ordinal), "a bulb has no cone");
        var plain = Scene(Empty with { Lights = [light] });
        Check.True(!plain.Contains("inputs:diffuse =", StringComparison.Ordinal) && !plain.Contains("ShadowAPI", StringComparison.Ordinal), "nothing is said that is usual");
        var disc = Scene(Empty with { Lights = [light with { Kind = UsdLightKind.Disc, Sides = Vector2.One, HasShadow = false, Diffuse = 0, Specular = 2 }] });
        Has(disc, "def DiskLight");
        Has(disc, "inputs:radius = 0.5");
        Has(disc, "\"ShadowAPI\"");
        Has(disc, "inputs:shadow:enable = 0");
        Has(disc, "inputs:diffuse = 0");
        Has(disc, "inputs:specular = 2");
        var tube = Scene(Empty with { Lights = [light with { Kind = UsdLightKind.Tube, Sides = new Vector2(2, 0.1f) }] });
        Has(tube, "def CylinderLight");
        Has(tube, "inputs:length = 2");
        Has(tube, "inputs:radius = 0.05");
        Has(Scene(Empty with { Lights = [light with { Kind = UsdLightKind.Rectangle, File = "textures/a.png" }] }), "inputs:texture:file = @./textures/a.png@");
        return Task.CompletedTask;
    }

    private static Task Lens()
    {
        var text = Scene(Empty with { Cameras = [new UsdCamera("View", Matrix4x4.Identity, Viewpoint.Default with { Lens = 50 })] });
        Has(text, "focalLength = 0.5\n");
        Has(text, "verticalAperture = 0.24\n");
        Has(text, "horizontalAperture = 0.36\n");
        return Task.CompletedTask;
    }

    private static Task Quotes()
    {
        Has(Scene(Empty with { Name = "a\"\n)\\", Objects = [] }), "displayName = \"a\\\" )\\\\\"");
        return Task.CompletedTask;
    }

    private static Task SameNames()
    {
        var text = Scene(Empty with { Objects = [Pot, Pot with { Id = "b", Look = new Look { Metal = 1 } }, Pot with { Id = "c" }] });
        Has(text, "def Xform \"Pot_2\"");
        Has(text, "def Xform \"Pot_3\"");
        Check.Equal(2, text.Split("def Material ").Length - 1, "objects that look the same share a material");
        return Task.CompletedTask;
    }

    private static void Has(string text, string part) => Check.True(text.Contains(part, StringComparison.Ordinal), $"{part} in\n{text}");

    private static string Model(UsdMesh mesh)
    {
        using var to = new StringWriter();
        UsdWriter.WriteModel(to, [mesh]);
        return to.ToString();
    }

    private static string Scene(UsdStage stage)
    {
        using var to = new StringWriter();
        UsdWriter.WriteScene(to, stage);
        return to.ToString();
    }
}
