using System.Numerics;
using System.Text.Json;
using Pixapillars.Generation;
using Pixapillars.Library;
using Pixapillars.Scenes;
using Pixapillars.Shading;
using Pixapillars.Usd;

namespace Pixapillars.Tests;

/// <summary>What a scene is said to have other than its USD file.</summary>
public static class UsdEditsTests
{
    private static readonly UsdArrival.Sizes Sizes = new(0.16f, 0.05f, 14);
    private static readonly float[] Here = Places.Rows(Matrix4x4.Identity);

    public static IEnumerable<(string, Func<Task>)> All =>
    [
        ("a USD scene nobody touched has no edits", Nothing),
        ("edits say how things moved, what they look like and what is gone", Things),
        ("materials made of nodes are told where the object is", MadeOfNodes),
        ("materials for a layer are written as its writer knows them", MaterialsForHelper),
        ("what is new in a USD scene is told apart from what was there", New),
        ("edits of lights say only what changed", Lights),
        ("edits of the main light and that from all around", Around),
        ("a file without lights gets some once someone sets them", Dark),
        ("edits of cameras", Cameras),
        ("what USD has no words for is said", Unsaid),
        ("a light that falls on some objects says so again when there are more", Links),
        ("a floor that only catches shadows isn't written", Catcher),
        ("what came of saving edits is read", Saved),
    ];

    private static UsdModel Box { get; } = new("Box", new string('a', 32), [-1, 0, -1], [1, 4, 1], 8, 12, [0]);

    private static UsdFile File { get; } = new()
    {
        Version = 1,
        File = "a.usda",
        Models = [Box],
        Materials = [new UsdMaterial { Id = new string('b', 32) }],
        Objects = [new UsdPiece("/W/One", "One", 0, Here, 1, false), new UsdPiece("/W/Two", "Two", 0, Here, 1, true)],
        Lights =
        [
            new UsdLamp("/W/Ball", "Ball", UsdLamp.Ball, [1, 1, 1], Here, 3) { Radius = 0.08f },
            new UsdLamp("/W/Sheet", "Sheet", UsdLamp.Rectangle, [1, 1, 1], Here, 2) { Sides = [2, 1], Image = "a.png" },
            new UsdLamp("/W/Sun", "Sun", UsdLamp.Sun, [1, 0.8f, 0.6f], Places.Rows(Matrix4x4.CreateRotationX(-1)), 1.5f) { Angle = 7 },
            new UsdLamp("/W/Sky", "Sky", UsdLamp.Dome, [1, 1, 1], Here, 0.5f) { Image = "sky.png" },
        ],
        Cameras = [new UsdView("/W/Eye", "Eye", Places.Rows(Matrix4x4.CreateTranslation(0, 1, 9)), 35, 16f / 9, 6, 2.8f), new UsdView("/W/Far", "Far", Here, 50, 16f / 9, 3, 0)],
    };

    private static (Scene Scene, UsdOrigin Origin) Make(UsdFile file) => UsdArrival.Make(
        new Scene("s", "Test", default), "/files/a.usda", file, new UsdAssets([new PictureName("wall", "box")], new Dictionary<string, PictureName> { ["a.png"] = new("wall", "light") }, "sky.png"), Sizes);

    private static UsdEdits Edits(Scene scene, UsdOrigin origin) => new(scene, UsdOrigin.Read(origin.Write())!, Sizes);

    private static JsonElement Read(UsdEdits edits, UsdFresh? fresh = null) => JsonDocument.Parse(edits.Write(["/files"], fresh ?? UsdFresh.None)).RootElement;

    private static JsonElement Of(JsonElement edits, string kind, string path) => edits.GetProperty(kind).EnumerateArray().Single(entry => entry.TryGetProperty("path", out var found) && found.GetString() == path);

    /// <summary>What is said, without the path.</summary>
    private static string Said(JsonElement entry) => string.Join(' ', entry.EnumerateObject().Where(part => part.Name != "path").Select(part => part.Name));

    private static Scene With(Scene scene, string prim, Func<Piece, Piece> change) => scene with { Pieces = scene.Pieces.Select(piece => piece.Prim == prim ? change(piece) : piece).ToArray() };

    private static Matrix4x4 Matrix(JsonElement entry, string name) => Places.Matrix(entry.GetProperty(name).EnumerateArray().Select(number => number.GetSingle()).ToArray());

    private static void Near(Vector3 expected, Vector3 actual, string what) => Check.True((expected - actual).Length() < 1e-4f, $"{what}: {actual} and not {expected}");

    private static Task Nothing()
    {
        var (scene, origin) = Make(File);
        var edits = Edits(scene, origin);
        Check.Equal(0, edits.Summary.Count, string.Join(", ", edits.Summary));
        Check.Equal(0, edits.Unsaid.Count, string.Join(", ", edits.Unsaid));
        Check.True(edits is { HasNewObjects: false, NeedsAround: false } && !edits.Pictures.Any(), "nothing new");
        var said = Read(edits);
        Check.Equal(("/files/a.usda", "s", "/files", 1), (said.GetProperty("source").GetString(), said.GetProperty("scene").GetString(), said.GetProperty("folders")[0].GetString(), said.GetProperty("version").GetInt32()), "the file");
        var all = new[] { "objects", "lights", "cameras" }.SelectMany(kind => said.GetProperty(kind).EnumerateArray()).ToArray();
        Check.Equal("/W/One /W/Two /W/Ball /W/Sheet /W/Sun /W/Sky /W/Eye /W/Far", string.Join(' ', all.Select(entry => entry.GetProperty("path").GetString())), "all is listed");
        Check.True(all.All(entry => Said(entry).Length == 0), string.Join(", ", all.Select(Said)));
        return Task.CompletedTask;
    }

    private static Task Things()
    {
        var (scene, origin) = Make(File);
        scene = With(scene, "/W/One", piece => piece with
        {
            Name = "First",
            Hidden = true,
            Placement = piece.Placement with { Position = new Triple(1, 2, 3), Turn = new Triple(0, 90, 0), Size = 8 },
            Look = new Look { Paint = "ff0000", Cover = 0.5f, Gloss = 0, Metal = 0.3f },
        });
        scene = scene with { Pieces = scene.Pieces.Where(piece => piece.Prim != "/W/Two").ToArray() };
        var edits = Edits(scene, origin);
        Check.Equal("1 moved, 1 with another look, 1 hidden or shown, 1 renamed, 1 taken out", string.Join(", ", edits.Summary), "in short");
        var said = Read(edits);
        var one = Of(said, "objects", "/W/One");
        Check.Equal("from to hidden name look", Said(one), "what is said");
        Check.True(Matrix4x4.Invert(Matrix(one, "from"), out var back), "a place");
        var by = back * Matrix(one, "to");

        // Twice as large, turned, and standing at its new place.
        Near(new Vector3(1, 2, 3), Vector3.Transform(Vector3.Zero, by), "its foot");
        Near(new Vector3(1, 10, 3), Vector3.Transform(new Vector3(0, 4, 0), by), "its top");
        Near(new Vector3(1, 2, 1), Vector3.Transform(new Vector3(1, 0, 0), by), "its side");
        var look = one.GetProperty("look");
        Check.Equal("paint cover metal", Said(look), "its look");
        Check.Equal((1f, 0f, 0.5f), (look.GetProperty("paint")[0].GetSingle(), look.GetProperty("paint")[1].GetSingle(), look.GetProperty("cover").GetSingle()), "its paint");
        Check.Equal("gone", Said(Of(said, "objects", "/W/Two")), "what was taken out");
        return Task.CompletedTask;
    }

    private static Task MadeOfNodes()
    {
        var (scene, origin) = Make(File);
        var marble = ReadyMade.All.Single(material => material.Name == "Marble");
        scene = With(scene, "/W/One", piece => piece with { Look = new Look { Material = marble, Glow = 0.5f }, Placement = piece.Placement with { Position = new Triple(1, 2, 3) } });
        var edits = Edits(scene, origin);
        var (piece, _) = edits.Materials.Single();
        Check.True(edits.Summary.Contains("1 with another look"), "in short");
        var fresh = new UsdFresh("new", null, new Dictionary<string, IReadOnlyList<string>>(), new Dictionary<PictureName, string>(), null)
        {
            Materials = new Dictionary<string, UsdFreshMaterial> { [piece.Id] = new("materials.usda", "/Pixapillars/Materials/Marble", false) },
        };
        var look = Of(Read(edits, fresh), "objects", "/W/One").GetProperty("look");
        Check.Equal("glow material", Said(look), "beside the rest of its look");
        var home = Matrix(look.GetProperty("material"), "home");
        Near(Vector3.Zero, Vector3.Transform(new Vector3(1, 2, 3), home), "its foot is the middle for nodes");
        return Task.CompletedTask;
    }

    /// <summary>Bumps that are mixed with a direction of the object.</summary>
    internal static ShaderNetwork Facing { get; } = new ShaderNetwork("facing", "Facing", [
        new ShaderNode("m", NodeKinds.Material) { Inputs = [new NodeInput("surfaceshader") { From = "s" }] },
        new ShaderNode("s", NodeKinds.Surface) { Inputs = [new NodeInput("normal") { From = "x" }, new NodeInput("metalness") { From = "c" }] },
        new ShaderNode("x", "mix") { Type = Wire.Vector, Inputs = [new NodeInput("fg") { From = "b" }, new NodeInput("bg") { From = "n" }, new NodeInput("mix") { Value = [0.25f] }] },
        new ShaderNode("b", "normalmap"),
        new ShaderNode("n", "normal"),
        new ShaderNode("c", "constant") { Type = Wire.Color, Inputs = [new NodeInput("value") { Value = [0.5f, 0.5f, 0.5f] }] },
    ]);

    /// <summary>The tests of the helper use it.</summary>
    private static Task MaterialsForHelper()
    {
        var by = ReadyMade.All.ToDictionary(material => material.Name);
        using var text = new StringWriter();
        var paths = UsdWriter.WriteMaterials(text,
        [
            (new UsdSurface { Tint = new Vector3(0.8f, 0.75f, 0.7f), Roughness = 0.25f }, Look.Unset, by["Marble"]),
            (new UsdSurface { Roughness = 0.5f }, new Look { Glow = 0.5f }, by["Snow on top"]),
            (new UsdSurface(), Look.Unset, Facing),
        ]);
        Check.Equal("/Pixapillars/Materials/Marble False, /Pixapillars/Materials/Snow_on_top True, /Pixapillars/Materials/Facing False", string.Join(", ", paths.Select(entry => $"{entry.Path} {entry.HasOwn}")), "where they are, and which build on the object");
        Check.Equal(System.IO.File.ReadAllText(Path.Combine(ShadingTests.Shaders(), "..", "usd", "tests", "materials.usda")), text.ToString(), "the file for the helper's tests");
        return Task.CompletedTask;
    }

    private static Task New()
    {
        var (scene, origin) = Make(File);
        var other = scene.Pieces[0] with { Id = "copy", Name = "Copy", Prim = null };
        var lamp = new Piece("lamp", "Desk lamp", PieceKind.Lamp, new Placement(new Triple(0, 1, 0), default, 0.32f)) { Lamp = Lamp.Default with { Kind = LampKind.Spot, Strength = 4, Link = new LightLink { Mode = LinkMode.Only, Names = ["copy", scene.Pieces[0].Id, LightLink.Floor] } } };
        scene = With(scene, "/W/Two", piece => piece with { Picture = new PictureName("wall", "another"), Hidden = false });
        scene = With(scene, "/W/Ball", piece => piece with { Lamp = piece.Lamp! with { Kind = LampKind.Tube } });
        scene = scene with { Pieces = [.. scene.Pieces, other, lamp, other with { Id = "unseen", Hidden = true }], Light = scene.Light with { Floor = true, Behind = Backdrop.Color } };
        var edits = Edits(scene, origin);
        Check.Equal($"copy {scene.Pieces[1].Id}", string.Join(' ', edits.NewObjects.Pieces.Select(piece => piece.Id).Order(StringComparer.Ordinal).Reverse().OrderBy(id => id != "copy")), "new objects");
        Check.True(edits.HasNewObjects && edits.NewObjects.Light is { Floor: true, Behind: Backdrop.Color }, "the floor");
        Check.Equal("2 taken out, 5 new", string.Join(", ", edits.Summary), "in short");
        var fresh = new UsdFresh("new", "objects.usda", new Dictionary<string, IReadOnlyList<string>> { ["copy"] = ["Objects/Copy"], [LightLink.Floor] = ["Objects/Floor"] }, new Dictionary<PictureName, string>(), null);
        var said = Read(edits, fresh);
        Check.Equal(("new", "objects.usda"), (said.GetProperty("files").GetString(), said.GetProperty("new").GetProperty("objects").GetString()), "its files");
        Check.Equal("gone gone", $"{Said(Of(said, "objects", "/W/Two"))} {Said(Of(said, "lights", "/W/Ball"))}", "what became something else");
        var lamps = said.GetProperty("new").GetProperty("lights").EnumerateArray().ToArray();
        Check.Equal("Ball Desk lamp", string.Join(' ', lamps.Select(entry => entry.GetProperty("name").GetString())), "new lamps");
        var light = lamps[1].GetProperty("light");
        Check.Equal((UsdLamp.Ball, 4f, 0.16f), (light.GetProperty("kind").GetString(), light.GetProperty("strength").GetSingle(), light.GetProperty("radius").GetSingle()), "a lamp");
        var link = light.GetProperty("link");
        Check.Equal(("only", "/W/One", "Objects/Copy", "Objects/Floor"), (link.GetProperty("mode").GetString(), link.GetProperty("prims")[0].GetString(), link.GetProperty("added")[0].GetString(), link.GetProperty("added")[1].GetString()), "what it falls on");
        Near(-Vector3.UnitY, Vector3.TransformNormal(-Vector3.UnitZ, Matrix(lamps[1], "place")), "it shines down");
        return Task.CompletedTask;
    }

    private static Task Lights()
    {
        var (scene, origin) = Make(File);
        scene = With(scene, "/W/Ball", piece => piece with { Placement = piece.Placement with { Size = piece.Placement.Size * 2 } });
        scene = With(scene, "/W/Sheet", piece => piece with { Lamp = piece.Lamp! with { Color = "ff0000", Diffuse = 0.5f, Shadow = 0, Picture = new PictureName("wall", "other") } });
        var edits = Edits(scene, origin);
        Check.Equal("1 moved, 2 lights changed", string.Join(", ", edits.Summary), "in short");
        Check.Equal("other", edits.Pictures.Single().Image, "its image");
        var said = Read(edits, UsdFresh.None with { Pictures = new Dictionary<PictureName, string> { [new PictureName("wall", "other")] = "textures/other.png" } });
        Check.Equal("strength", Said(Of(said, "lights", "/W/Ball").GetProperty("light")), "a larger ball");
        var sheet = Of(said, "lights", "/W/Sheet").GetProperty("light");
        Check.Equal("strength color diffuse shadow image", Said(sheet), "the sheet");
        Check.Equal(("textures/other.png", false), (sheet.GetProperty("image").GetString(), sheet.GetProperty("shadow").GetBoolean()), "its image");

        scene = With(Make(File).Scene, "/W/Ball", piece => piece with { Lamp = piece.Lamp! with { Kind = LampKind.Spot, Cone = 40, Edge = 0.3f } });
        Check.Equal("strength cone edge", Said(Of(Read(Edits(scene, origin)), "lights", "/W/Ball").GetProperty("light")), "a spot is still that lamp");
        return Task.CompletedTask;
    }

    private static Task Around()
    {
        var (scene, origin) = Make(File);
        var turned = scene with { Light = scene.Light with { SunTurn = 90, SunHeight = 30, Sun = 2, Surroundings = 0.7f, SurroundTurn = 45 } };
        var edits = Edits(turned, origin);
        Check.Equal("2 lights changed", string.Join(", ", edits.Summary), "in short");
        var said = Read(edits);
        var sun = Of(said, "lights", "/W/Sun");
        Check.Equal("place turns light | strength", $"{Said(sun)} | {Said(sun.GetProperty("light"))}", "the main light");
        Near(new Vector3(MathF.Cos(MathF.PI / 6), 0.5f, 0), Vector3.TransformNormal(Vector3.UnitZ, Matrix(sun, "place")), "where it comes from");
        var sky = Of(said, "lights", "/W/Sky");
        Check.Equal("from to light | strength", $"{Said(sky)} | {Said(sky.GetProperty("light"))}", "all around");
        Check.Equal(0.7f, sky.GetProperty("light").GetProperty("strength").GetSingle(), "its strength");

        // The sky of the app is a picture of itself, which has its strength in it.
        edits = Edits(scene with { Light = scene.Light with { Behind = Backdrop.Sky } }, origin);
        Check.True(edits.NeedsAround, "a sky has to be drawn");
        sky = Of(Read(edits, UsdFresh.None with { Around = "textures/sky.exr" }), "lights", "/W/Sky").GetProperty("light");
        Check.Equal((1f, "textures/sky.exr"), (sky.GetProperty("strength").GetSingle(), sky.GetProperty("image").GetString()), "a sky");

        // Turned off, it needs no picture.
        edits = Edits(scene with { Light = scene.Light with { Surroundings = 0 } }, origin);
        Check.True(!edits.NeedsAround && Of(Read(edits), "lights", "/W/Sky").GetProperty("light").GetProperty("strength").GetSingle() == 0, "dark");
        return Task.CompletedTask;
    }

    private static Task Dark()
    {
        var (scene, origin) = Make(File with { Lights = [] });
        Check.Equal(0, Edits(scene, origin).Summary.Count, "how new scenes are lit isn't an edit");
        var edits = Edits(scene with { Light = scene.Light with { SunTurn = 77 } }, origin);
        Check.True(edits.NeedsAround, "all of the light is written");
        var said = Read(edits, UsdFresh.None with { Around = "sky.exr" }).GetProperty("new").GetProperty("lights").EnumerateArray().ToArray();
        Check.Equal("Main light, Around", string.Join(", ", said.Select(entry => entry.GetProperty("name").GetString())), "both of them");
        Check.Equal((UsdLamp.Sun, UsdLamp.Dome), (said[0].GetProperty("light").GetProperty("kind").GetString(), said[1].GetProperty("light").GetProperty("kind").GetString()), "their kinds");

        // A file that has only a lamp stays without the rest.
        (scene, origin) = Make(File with { Lights = [File.Lights[0]] });
        Check.True(scene.Light is { Sun: 0, Surroundings: 0 }, "only the lamp");
        edits = Edits(scene with { Light = scene.Light with { Sun = 1 } }, origin);
        Check.Equal("Main light", Read(edits).GetProperty("new").GetProperty("lights").EnumerateArray().Single().GetProperty("name").GetString(), "only the main light");
        return Task.CompletedTask;
    }

    private static Task Cameras()
    {
        var (scene, origin) = Make(File);
        var eye = scene.Shots[0];
        var fresh = eye with { Id = "fresh", Name = "Fresh", View = new Viewpoint(new Triple(0, 1, 0), 90, 0, 5, 85) { Blur = 0.5f } };
        var edits = Edits(scene with { Shots = [eye with { View = eye.View with { Lens = 70, Blur = 0 } }, fresh] }, origin);
        Check.Equal("3 cameras", string.Join(", ", edits.Summary), "in short");
        var said = Read(edits);
        var known = Of(said, "cameras", "/W/Eye");
        Check.Equal(("lens stop", 70f, 0f), (Said(known), known.GetProperty("lens").GetSingle(), known.GetProperty("stop").GetSingle()), "one that changed");
        Check.Equal("gone", Said(Of(said, "cameras", "/W/Far")), "one that is gone");
        var added = said.GetProperty("new").GetProperty("cameras").EnumerateArray().Single();
        Near(new Vector3(5, 1, 0), Vector3.Transform(Vector3.Zero, Matrix(added, "place")), "where a new one is");
        Near(-Vector3.UnitX, Vector3.TransformNormal(-Vector3.UnitZ, Matrix(added, "place")), "where it looks");
        Check.Equal(("Fresh", 85f, 5f, 2.8f), (added.GetProperty("name").GetString(), added.GetProperty("lens").GetSingle(), added.GetProperty("focus").GetSingle(), added.GetProperty("stop").GetSingle()), "its lens");
        Check.Equal("aspect", Said(Of(Read(Edits(scene with { Frame = "1:1" }, origin)), "cameras", "/W/Far")), "other proportions");
        return Task.CompletedTask;
    }

    private static Task Unsaid()
    {
        var (scene, origin) = Make(File);
        scene = With(scene, "/W/Ball", piece => piece with { Lamp = piece.Lamp! with { Falloff = 1, Shadow = 0.5f, Picture = new PictureName("wall", "other") } });
        var edits = Edits(scene with { Light = scene.Light with { Exposure = 1.5f } }, origin);
        Check.Equal(4, edits.Unsaid.Count, string.Join("; ", edits.Unsaid));
        var graded = Edits(scene with { Shots = [scene.Shots[0] with { Grade = new Grading.Grade { Contrast = 1.2f } }, .. scene.Shots.Skip(1)] }, origin);
        Check.True(graded.Unsaid.Any(words => words.Contains("single shots", StringComparison.Ordinal)), "colors of a shot");
        var reaching = With(scene, "/W/Sheet", piece => piece with { Lamp = piece.Lamp! with { Reach = 3 } });
        Check.True(Edits(reaching, origin).Unsaid.Any(words => words.Contains("reach", StringComparison.Ordinal)), "how far a lamp reaches");
        Check.True(!edits.Pictures.Any(), "such an image isn't copied");
        return Task.CompletedTask;
    }

    private static Task Links()
    {
        var (scene, origin) = Make(File with { Lights = [File.Lights[0] with { Only = ["/W/One"] }, .. File.Lights.Skip(1)] });
        Check.Equal(string.Empty, Said(Of(Read(Edits(scene, origin)), "lights", "/W/Ball")), "nothing changed");
        var more = scene with { Pieces = [.. scene.Pieces, scene.Pieces[0] with { Id = "copy", Name = "Copy", Prim = null }] };
        var fresh = new UsdFresh("new", "objects.usda", new Dictionary<string, IReadOnlyList<string>> { ["copy"] = ["Objects/Copy"] }, new Dictionary<PictureName, string>(), null);
        var link = Of(Read(Edits(more, origin), fresh), "lights", "/W/Ball").GetProperty("light").GetProperty("link");
        Check.Equal(("only", "/W/One", 1), (link.GetProperty("mode").GetString(), link.GetProperty("prims")[0].GetString(), link.GetProperty("prims").GetArrayLength()), "and not on the new one");
        Check.Equal((true, "Objects/Copy", 0), (link.GetProperty("isAsBefore").GetBoolean(), link.GetProperty("others")[0].GetString(), link.GetProperty("added").GetArrayLength()), "which is all that is new about it");
        var lamp = more.Pieces.First(piece => piece.Prim == "/W/Ball");
        var onAll = more.With(piece => piece == lamp, piece => piece with { Lamp = piece.Lamp! with { Link = piece.Lamp.Link with { Names = [.. piece.Lamp.Link.Names, "copy"] } } });
        link = Of(Read(Edits(onAll, origin), fresh), "lights", "/W/Ball").GetProperty("light").GetProperty("link");
        Check.Equal((false, "Objects/Copy"), (link.TryGetProperty("isAsBefore", out _), link.GetProperty("added")[0].GetString()), "a link that the user changed is told as a whole");
        return Task.CompletedTask;
    }

    private static Task Catcher()
    {
        var (scene, origin) = Make(File);
        var edits = Edits(scene with { Light = scene.Light with { Floor = true, Behind = Backdrop.Surround } }, origin);
        Check.True(!edits.NewObjects.Light.Floor, "before a panorama");
        Check.True(edits.Unsaid.Any(words => words.Contains("floor", StringComparison.Ordinal)), "which is said");
        return Task.CompletedTask;
    }

    private static async Task Saved()
    {
        var good = UsdSaved.Read(JsonDocument.Parse("{\"file\":\"/a edits.usda\",\"missed\":[{\"path\":\"/A\",\"words\":\"No\"}],\"problems\":[\"x\"],\"old\":3,\"checks\":30}").RootElement);
        Check.Equal(("/a edits.usda", "/A", "x", 3, 30), (good.File, good.Missed.Single().Path, good.Problems.Single(), good.Old, good.Checks), "all of it");
        foreach (var bad in new[] { "{}", "[]", "{\"file\":\"\",\"missed\":[],\"problems\":[],\"old\":0,\"checks\":1}", "{\"file\":7,\"missed\":[],\"problems\":[],\"old\":0,\"checks\":1}" })
        {
            await Check.Throws<UsdException>(() => Task.FromResult(UsdSaved.Read(JsonDocument.Parse(bad).RootElement)), bad);
        }
    }
}
