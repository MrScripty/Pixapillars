using System.Numerics;
using Pixapillars.Scenes;
using Pixapillars.Usd;

namespace Pixapillars.Tests;

public static class UsdArrivalTests
{
    private static readonly UsdArrival.Sizes Sizes = new(0.16f, 0.05f, 14);
    private static readonly float[] Origin = Places.Rows(Matrix4x4.Identity);

    public static IEnumerable<(string, Func<Task>)> All =>
    [
        ("angles and turns go into each other", Turns),
        ("an object stands where its file has it", Stands),
        ("a USD scene keeps names, paths, hidden objects and what lights fall on", Keeps),
        ("lights of a USD file point where they pointed", Points),
        ("a USD file without lights gets those of a new scene and says so", Dark),
        ("cameras of a USD file become shots that see the same", Sees),
        ("too many or impossible objects are listed, not lost silently", Limits),
        ("a camera that is out of reach doesn't make a scene that can't be read", OutOfReach),
        ("of several lights from all around, the one that is shown is always the same", Domes),
        ("objects are shown under what they are in", Hierarchy),
        ("what is known about a USD file is written and read", Remembers),
    ];

    private static UsdModel Box { get; } = new("Box", new string('a', 32), [0, 0, 0], [2, 4, 1], 8, 12, [0]);

    private static UsdFile Empty { get; } = new() { Version = 1, File = "a.usda", Models = [Box], Materials = [new UsdMaterial { Id = new string('b', 32) }] };

    private static UsdAssets Assets { get; } = new([new PictureName("wall", "image")], new Dictionary<string, PictureName> { ["image-1.png"] = new("wall", "light") }, "sky.png");

    private static (Scene Scene, UsdOrigin Origin) Make(UsdFile file) => UsdArrival.Make(new Scene("s", "Test", default), "/files/a.usda", file, Assets, Sizes);

    private static void Near(Vector3 expected, Vector3 actual, string what) =>
        Check.True((expected - actual).Length() < 1e-3f * Math.Max(1, expected.Length()), $"{what}: expected {expected}, got {actual}");

    private static Task OutOfReach()
    {
        var far = Places.Rows(Matrix4x4.CreateTranslation(0, 0, 2_000_000));
        var file = Empty with
        {
            Objects = [new UsdPiece("/A", "A", 0, Origin, 1, false)],
            Cameras = [new UsdView("/Far", "Far", far, 35, 16f / 9, 6, 2.8f), new UsdView("/Near", "Near", Places.Rows(Matrix4x4.CreateTranslation(0, 1, 9)), 35, 16f / 9, 6, 2.8f)],
        };
        var (scene, origin) = UsdArrival.Make(new Scene("s", "Test", default), "/files/.usda", file, Assets, Sizes);
        Check.True(scene.IsValid && scene.Name.Length > 0, "it can be read again");
        Check.Equal("Near", scene.Shots.Single().Name, "the shot that can be shown");
        Check.True(origin.Missing.Any(note => note.Path == "/Far"), "and the other one is listed");
        var square = file with { Cameras = [file.Cameras[0], file.Cameras[1] with { Aspect = 1 }] };
        var (seen, from) = UsdArrival.Make(new Scene("s", "Test", default), "/files/.usda", square, Assets, Sizes);
        Check.Equal(1f, seen.FrameShape.Aspect, "the proportions are those of the first one that is shown");
        Check.True(!new UsdEdits(seen, from, Sizes).Summary.Any(), "so nothing is changed");
        Check.True(Make(file with { Objects = [new UsdPiece("/A", "A", 0, far, 1, false)], Cameras = [] }).Scene.IsValid, "far objects");
        return Task.CompletedTask;
    }

    private static Task Domes()
    {
        UsdLamp Dome(string name, float strength, string? image = null, bool hidden = false) => new("/" + name, name, UsdLamp.Dome, [1, 1, 1], Origin, strength) { Image = image, Hidden = hidden };
        var file = Empty with
        {
            Objects = [new UsdPiece("/A", "A", 0, Origin, 1, false)],
            Lights = [Dome("Plain", 9), Dome("Weak", 1, "a.png"), Dome("Strong", 2, "b.png"), Dome("Hidden", 50, "c.png", true)],
        };
        Check.Equal("Strong Weak Plain", string.Join(' ', UsdArrival.DomesOf(file).Select(light => light.Name)), "with an image first");
        var (scene, origin) = Make(file);
        Check.Equal((2f, "/Strong"), (scene.Light.Surroundings, origin.Dome), "the light of the same one");
        return Task.CompletedTask;
    }

    private static Task Turns()
    {
        var random = new Random(3);
        for (var number = 0; number < 300; number++)
        {
            var tilt = number % 10 == 0 ? 90 : number % 10 == 1 ? -90 : (random.NextSingle() * 180) - 90;
            var turn = Places.TurnOf(new Triple(tilt, (random.NextSingle() * 360) - 180, (random.NextSingle() * 360) - 180));
            var again = Places.TurnOf(Places.AnglesOf(turn));
            foreach (var axis in new[] { Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ })
            {
                Near(Vector3.Transform(axis, turn), Vector3.Transform(axis, again), $"turn {number}");
            }
        }

        // The engine turns about Y last: something that is tilted up and then turned to the left looks up to the left.
        Near(new Vector3(-1, 0, 0) * MathF.Sqrt(0.5f) + new Vector3(0, MathF.Sqrt(0.5f), 0), Vector3.Transform(-Vector3.UnitZ, Places.TurnOf(new Triple(45, 90, 0))), "the order");
        return Task.CompletedTask;
    }

    private static Task Stands()
    {
        var random = new Random(4);
        for (var number = 0; number < 100; number++)
        {
            var turn = Places.TurnOf(new Triple(random.NextSingle() * 80, random.NextSingle() * 300, random.NextSingle() * 200));
            var place = turn * Matrix4x4.CreateTranslation(random.NextSingle() * 9, random.NextSingle() * 9, random.NextSingle() * 9);
            var size = 0.1f + (random.NextSingle() * 3);
            var (low, high) = (new Triple(-1, 0.5f, 2), new Triple(random.NextSingle(), 3, 2.2f));
            var shown = Places.Of(Places.From(place, size, low, high), low, high);
            var point = new Vector3(0.3f, 0.6f, 2.1f);
            Near(Vector3.Transform(point * size, place), Vector3.Transform(point, shown), $"place {number}");
        }

        var placement = Places.From(Matrix4x4.Identity, 1, new Triple(0, 0, 0), new Triple(2, 4, 1));
        Check.Equal(new Placement(new Triple(1, 0, 0.5f), new Triple(0, 0, 0), 4), placement, "the middle of its foot and its longest edge");
        return Task.CompletedTask;
    }

    private static Task Keeps()
    {
        var file = Empty with
        {
            Objects = [new UsdPiece("/World/Box", "Box", 0, Origin, 1, false) { Parts = ["/World/Box/Mesh"] }, new UsdPiece("/World/Other", "Other", 0, Origin, 1, true)],
            Lights = [new UsdLamp("/World/Lamp", "Lamp", UsdLamp.Ball, [1, 1, 1], Origin, 3) { Radius = 0.1f, Only = ["/World/Other", "/World/Gone"] }],
            Missing = [new UsdNote("/World/Hair", "Curves", "left out")],
        };
        var (scene, origin) = Make(file);
        Check.True(scene.IsValid && origin.IsValid, "valid");
        Check.Equal("Box /World/Box False, Other /World/Other True, Lamp /World/Lamp False", string.Join(", ", scene.Pieces.Select(piece => $"{piece.Name} {piece.Prim} {piece.Hidden}")), "its objects");
        Check.Equal(scene.Pieces[1].Id, scene.Pieces[2].Lamp!.Link.Names.Single(), "what the lamp falls on");
        Check.Equal("/World/Box/Mesh", origin.Pieces[0].Parts.Single(), "its parts");
        Check.Equal("/World/Hair", origin.Missing.Single().Path, "what can't be shown");
        Check.True(scene.Pieces.All(piece => origin.Pieces.Single(original => original.Prim == piece.Prim) is var original
            && (original.Placement, original.Lamp, original.Picture, original.Hidden) == (piece.Placement, piece.Lamp, piece.Picture, piece.Hidden)), "the same as at first");
        return Task.CompletedTask;
    }

    private static Task Points()
    {
        // A light that shines to the right, and lies 1, 2, 3 away.
        var place = Places.Rows(Matrix4x4.CreateRotationY(-MathF.PI / 2) * Matrix4x4.CreateTranslation(1, 2, 3));
        Near(Vector3.UnitX, Vector3.TransformNormal(-Vector3.UnitZ, Places.Matrix(place)), "the light itself");
        var file = Empty with
        {
            Objects = [new UsdPiece("/Box", "Box", 0, Origin, 1, false)],
            Lights =
            [
                new UsdLamp("/Spot", "Spot", UsdLamp.Ball, [1, 0.5f, 0], place, 7) { Radius = 0.08f, Cone = 30, Edge = 0.2f, Shadow = false },
                new UsdLamp("/Window", "Window", UsdLamp.Rectangle, [1, 1, 1], place, 2) { Sides = [0.5f, 2], Image = "image-1.png", Diffuse = 0.5f },
                new UsdLamp("/Tube", "Tube", UsdLamp.Tube, [1, 1, 1], place, 2) { Sides = [3, 0.06f] },
                new UsdLamp("/Sun", "Sun", UsdLamp.Sun, [1, 1, 1], place, 1.5f) { Angle = 14 },
                new UsdLamp("/Weak", "Weak", UsdLamp.Sun, [1, 1, 1], place, 1),
                new UsdLamp("/Sky", "Sky", UsdLamp.Dome, [1, 1, 1], place, 0.5f) { Image = "sky.png" },
            ],
        };
        var (scene, origin) = Make(file);
        var (spot, window, tube) = (scene.Pieces[1], scene.Pieces[2], scene.Pieces[3]);
        foreach (var piece in new[] { spot, window, tube })
        {
            var (low, high) = UsdArrival.BoxOf(piece.Lamp!.Kind, Sizes);
            var shown = Places.Of(piece.Placement, low, high);
            Near(new Vector3(1, 2, 3), Vector3.Transform(Vector3.Zero, shown), $"where {piece.Name} is");
            Near(Vector3.UnitX, Vector3.Normalize(Vector3.TransformNormal(-Vector3.UnitY, shown)), $"where {piece.Name} shines");
        }

        Check.Equal((LampKind.Spot, 30f, 7f, "ffbc00", (float?)0), (spot.Lamp!.Kind, spot.Lamp.Cone, spot.Lamp.Strength, spot.Lamp.Color, spot.Lamp.Shadow), "the spot");
        Check.Equal((2f, 0.25f, 1f, 0.5f), (window.Placement.Size, window.Placement.Stretch.X, window.Placement.Stretch.Z, window.Lamp!.Diffuse), "the window");
        Check.Equal(new PictureName("wall", "light"), window.Lamp.Picture, "its image");
        Check.True(MathF.Abs(tube.Placement.Stretch.Z - 0.4f) < 1e-4f && tube.Placement.Size == 3, "the tube");

        // The main light comes from the left, and is as wide as half of the softest.
        Check.True(MathF.Abs(MathF.Abs(scene.Light.SunTurn) - 90) < 0.01f && scene.Light.SunTurn < 0 && scene.Light.SunHeight == 1, $"the main light {scene.Light.SunTurn} {scene.Light.SunHeight}");
        Check.Equal((1.5f, 0.5f, "/Sun", "/Sky"), (scene.Light.Sun, scene.Light.Softness, origin.Sun, origin.Dome), "the main light");
        Check.Equal((0.5f, "sky.png", Backdrop.Surround), (scene.Light.Surroundings, scene.Light.Surround, scene.Light.Behind), "from all around");
        Check.True(origin.Missing.Any(note => note.Path == "/Weak") && origin.Missing.Any(note => note.Path == "/Sun"), "what differs is said");
        return Task.CompletedTask;
    }

    private static Task Dark()
    {
        var (scene, origin) = Make(Empty with { Objects = [new UsdPiece("/Box", "Box", 0, Origin, 1, false)] });
        Check.Equal(Presets.Start with { Floor = false }, scene.Light, "the light");
        Check.True(origin is { Sun: null, Dome: null } && origin.Missing.Count == 1, "what is said");
        return Task.CompletedTask;
    }

    private static Task Sees()
    {
        var eye = Matrix4x4.CreateRotationX(-0.3f) * Matrix4x4.CreateRotationY(0.8f) * Matrix4x4.CreateTranslation(5, 3, 4);
        var file = Empty with
        {
            Objects = [new UsdPiece("/Box", "Box", 0, Origin, 1, false)],
            Cameras = [new UsdView("/Eye", "Eye", Places.Rows(eye), 35, 16f / 9, 6, 2.8f), new UsdView("/Tele", "Tele", Places.Rows(eye), 900, 1, 0, 0)],
        };
        var (scene, origin) = Make(file);
        var view = scene.Shots[0].View;
        var away = new Vector3(MathF.Sin(view.Turn * MathF.PI / 180) * MathF.Cos(view.Tilt * MathF.PI / 180), MathF.Sin(view.Tilt * MathF.PI / 180), MathF.Cos(view.Turn * MathF.PI / 180) * MathF.Cos(view.Tilt * MathF.PI / 180));
        Near(new Vector3(5, 3, 4), Places.Vector(view.Target) + (away * view.Distance), "where the camera is");
        Near(Vector3.TransformNormal(Vector3.UnitZ, eye), away, "where it looks");
        Check.Equal((6f, 35f, 0.5f, "16:9"), (view.Distance, view.Lens, view.Blur, scene.Frame), "its lens");
        Check.Equal(view, scene.View, "the scene is seen from the first one");
        Check.Equal(2, origin.Missing.Count(note => note.Path == "/Tele"), "what differs");
        Check.Equal(scene.Shots[1].Id, origin.Views[1].Shot, "its shot");
        return Task.CompletedTask;
    }

    private static Task Limits()
    {
        var many = Enumerable.Range(0, Scene.MostPieces + 5).Select(number => new UsdPiece($"/Box{number}", "Box", 0, Origin, 1, false)).ToArray();
        var (full, first) = Make(Empty with { Objects = many, Lights = [new UsdLamp("/Lamp", "Lamp", UsdLamp.Ball, [1, 1, 1], Origin, 1)] });
        Check.True(full.IsValid && full.Pieces.Count == Scene.MostPieces && first.Missing.Count == 2, "too many");
        var far = Places.Rows(Matrix4x4.CreateTranslation(1e9f, 0, 0));
        var (scene, origin) = Make(Empty with { Objects = [new UsdPiece("/Far", "Far", 0, far, 1, false), new UsdPiece("/Box", "Box", 0, Origin, 1, false)] });
        Check.True(scene.IsValid && scene.Pieces.Single().Prim == "/Box" && origin.Missing.Any(note => note.Path == "/Far"), "too far away");
        return Task.CompletedTask;
    }

    private static Task Hierarchy()
    {
        Piece[] pieces = new[] { "/World/Room/Chair", "/World/Room/Lamp", "/World/Room/Lamp/Light", "/World/Far/Away/Tree", "/Alone" }
            .Select(path => new Piece(path, path.Split('/')[^1], PieceKind.Shape, new Placement(default, default, 1)) { Prim = path }).ToArray();
        string Show(Func<string, int, bool> isOpen) => string.Join("; ", PrimTree.Lines(pieces, isOpen).Select(line => $"{new string('>', line.Depth)}{line.Title}{(line.HasInner ? $" {line.Pieces.Count}" : string.Empty)}"));
        Check.Equal("World 4; >Room 3; >>Chair; >>Lamp 2; >>>Light; >Tree; Alone", Show((_, _) => true), "all of it");
        Check.Equal("World 4; >Room 3; >Tree; Alone", Show((_, depth) => depth == 0), "closed below");
        Check.Equal("World 4; Alone", Show((path, _) => path != "/World"), "closed at the top");
        Check.Equal("A / B 2; >C; >D", string.Join("; ", PrimTree.Lines([pieces[0] with { Prim = "/A/B/C", Name = "C" }, pieces[0] with { Prim = "/A/B/D", Name = "D" }], (_, _) => true)
            .Select(line => $"{new string('>', line.Depth)}{line.Title}{(line.HasInner ? $" {line.Pieces.Count}" : string.Empty)}")), "one in another");
        return Task.CompletedTask;
    }

    private static Task Remembers()
    {
        var (_, origin) = Make(Empty with
        {
            Objects = [new UsdPiece("/Box", "Box", 0, Origin, 1, false)],
            Lights = [new UsdLamp("/Lamp", "Lamp", UsdLamp.Ball, [1, 1, 1], Origin, 3) { Radius = 0.1f }],
            Cameras = [new UsdView("/Eye", "Eye", Origin, 35, 1.5f, 6, 0)],
        });
        var again = UsdOrigin.Read(origin.Write())!;
        Check.Equal(origin.Write(), again.Write(), "all of it");
        Check.True(again.Pieces.Zip(origin.Pieces).All(pair => (pair.First.Placement, pair.First.Lamp) == (pair.Second.Placement, pair.Second.Lamp)), "numbers stay exactly the same");
        Check.True(UsdOrigin.Read("{}") is null && UsdOrigin.Read("{") is null && UsdOrigin.Read(origin.Write().Replace("\"version\":1", "\"version\":3", StringComparison.Ordinal)) is null, "what isn't one");
        return Task.CompletedTask;
    }
}
