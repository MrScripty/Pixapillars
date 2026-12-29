using System.Text.Json;
using Pixapillars.Grading;
using Pixapillars.Scenes;
using Pixapillars.Tracking;

namespace Pixapillars.Tests;

public static class SceneTests
{
    public static IEnumerable<(string, Func<Task>)> All =>
    [
        ("the closest look that sets something wins", Cascade),
        ("a group's look goes when nothing is set in it", UnsetGroupLook),
        ("changes of one drag are undone together", Undo),
        ("moving something with the pointer is one step, however long it takes", HeldChange),
        ("what is taken back leaves no trace", TakenBack),
        ("the axes are those of Blender", BlenderAxes),
        ("a key holds to an axis, then to the object's own, then lets go", Holds),
        ("a number is typed key by key", TypesNumber),
        ("a scene from before stretching is not stretched", OldPlacement),
        ("a scene whose surroundings had no strength yet is lit as it was", OldSurroundings),
        ("the light of a scene has a part for each light", LightHasParts),
        ("a picture says how its lights were", MixIsWritten),
        ("a mix changes, turns off or singles out lights", MixCounts),
        ("a mix is given to the lights of the scene", MixIsApplied),
        ("a mix for a shot with its own light stays there", MixStaysInShot),
        ("undo leaves the camera where it is", UndoKeepsCamera),
        ("a change that makes a scene invalid is refused", RefusesInvalid),
        ("every preset is valid", PresetsAreValid),
        ("frames have even pixels in the right proportions", FramePixels),
        ("objects in rows are centered and keep their distance", Rows),
        ("a new object finds a free place", FreePlace),
        ("only what is in view asks for its color correction", SurfaceGrades),
        ("daylight is white and other temperatures are not", LightColors),
        ("a click goes through what is transparent", MaskShows),
        ("a cutout takes the background and leaves the same color inside", CutsOut),
    ];

    public static Piece Shape(string id, string? group = null) =>
        new(id, id, PieceKind.Shape, new Placement(default, default, 1)) { Picture = new PictureName("wall", "image"), Group = group };

    private static Scene Empty => new("s", "Courtyard", DateTimeOffset.UnixEpoch);

    private static Task OldSurroundings()
    {
        // It always was 1, whatever the file said.
        var old = JsonSerializer.Deserialize<Lighting>("""{"sun":3,"fill":0.08}""", ShotStill.Json)!;
        Check.Equal("3 1", $"{old.Sun:0} {old.Surroundings:0}", "as it looked");
        Check.True(JsonSerializer.Deserialize<Lighting>(JsonSerializer.Serialize(old with { Surroundings = 0.25f }, ShotStill.Json), ShotStill.Json)!.Surroundings == 0.25f, "kept");
        Check.Equal(old, old with { Surroundings = 0.5f } with { Surroundings = 1 }, "back to what it was is no change");
        return Task.CompletedTask;
    }

    private static Task LightHasParts()
    {
        Piece Bulb(string id, string name, float strength = 2, bool hidden = false) =>
            new(id, name, PieceKind.Lamp, new Placement(default, default, 0.2f)) { Lamp = Lamp.Default with { Strength = strength }, Hidden = hidden };
        var scene = Empty with { Pieces = [Shape("a"), Bulb("l", "Key"), Bulb("m", "Key"), Bulb("n", "Main light"), Bulb("o", "Off", 0), Bulb("p", "Hidden", 2, true)] };
        Check.Equal("Main light|Key|Key 2|Main light 2|Surroundings|Background and glow", string.Join('|', LightPart.Of(scene).Select(part => part.Name)), "what shines");
        Check.Equal("l m n", string.Join(' ', LightPart.Of(scene).Select(part => part.Lamp).OfType<string>()), "lamps are known by the object");
        Check.Equal("Background and glow", string.Join('|', LightPart.Of(Empty with { Light = new Lighting { Sun = 0, Surroundings = 0 } }).Select(part => part.Name)), "in the dark");
        return Task.CompletedTask;
    }

    private static Scene Lit => Empty with
    {
        Pieces = [new("l", "Key", PieceKind.Lamp, new Placement(default, default, 0.2f)) { Lamp = Lamp.Default with { Strength = 5, Color = "ff8000" } }, Shape("a")],
        Light = new Lighting { Sun = 2, Bloom = 0.5f },
        Shots = [new Shot("s", "One", Viewpoint.Default), new Shot("t", "Two", Viewpoint.Default)],
    };

    private static Task MixIsWritten()
    {
        var notes = MixNotes.Of(Lit with { OpenShot = "s" }, name => name);
        Check.Equal("Main light 2 ffffff|Key 5 ff8000|Surroundings 1 ffffff|Background and glow 1 ffffff", string.Join('|', notes.Lights.Select(light => $"{light.Name} {light.Strength} {light.Color}")), "the lights as they were");
        var read = MixNotes.Read(new Dictionary<string, string> { [MixNotes.Name] = notes.Write() })!;
        Check.Equal((notes.Scene, "s", 0.5f, notes.Write()), (read.Scene, read.Shot, read.Bloom, read.Write()), "back");
        Check.True(MixNotes.Read(new Dictionary<string, string>()) is null, "none");
        foreach (var wrong in new[] { "", "{}", "[1]", notes.Write().Replace("\"version\":1", "\"version\":2"), notes.Write().Replace("ff8000", "orange"), notes.Write().Replace("\"Key\"", "\"Main light\"") })
        {
            Check.True(MixNotes.Read(new Dictionary<string, string> { [MixNotes.Name] = wrong }) is null, wrong);
        }

        return Task.CompletedTask;
    }

    private static Task MixCounts()
    {
        var mix = LightMix.Usual.With("Key", gain => gain with { Brightness = 2, Color = "ff0000" }).With("Sun", gain => gain with { IsOff = true });
        Check.Equal((2f, 0f, 0f), mix.Counted("Key").Factor, "brighter and red");
        Check.Equal((0f, 0f, 0f), mix.Counted("Sun").Factor, "off");
        Check.Equal((1f, 1f, 1f), mix.Counted("Other").Factor, "as it was");
        Check.Equal((0f, 0f, 0f), (mix with { Alone = "Key" }).Counted("Other").Factor, "one alone");
        Check.True(mix.With("Key", _ => LightGain.Usual).With("Sun", _ => LightGain.Usual).IsUsual, "all back");
        return Task.CompletedTask;
    }

    private static Task MixIsApplied()
    {
        var notes = MixNotes.Of(Lit with { OpenShot = "s" });
        var mix = LightMix.Usual.With("Main light", gain => gain with { Brightness = 0.5f, Color = "8080ff" }).With("Key", gain => gain with { Brightness = 3 }).With("Surroundings", gain => gain with { IsOff = true });
        var (scene, count, left) = notes.Apply(Lit, mix);
        Check.Equal((3, 0), (count, left.Count), "all of them");
        Check.Equal((1f, "8080ff", 0f, 15f, "ff8000"), (scene.Light.Sun, scene.Light.SunColor, scene.Light.Surroundings, scene.Find("l")!.Lamp!.Strength, scene.Find("l")!.Lamp!.Color), "what they are now");
        Check.Equal(scene.Light, notes.Apply(scene, mix).Scene.Light, "twice is once");
        Check.Equal(15f, notes.Apply(scene, LightMix.Usual).Scene.Find("l")!.Lamp!.Strength, "what isn't mixed is left alone");
        Check.Equal(5f, notes.Apply(scene, LightMix.Usual, mix).Scene.Find("l")!.Lamp!.Strength, "what an earlier mix changed goes back");
        Check.Equal(Lit.Light, notes.Apply(scene, LightMix.Usual, mix).Scene.Light, "exactly");
        var touched = scene.With(piece => piece.Id == "l", piece => piece with { Lamp = piece.Lamp! with { Strength = 7 } });
        Check.Equal((2, 7f), notes.Apply(touched, LightMix.Usual, mix) is var back ? (back.Count, back.Scene.Find("l")!.Lamp!.Strength) : default, "but not what the user changed since");

        // Together they give the same light: ff8000 is 1 and 0.216, and the filter lets through 0.216 of its red.
        var blinding = Lit with { Pieces = Lit.Pieces.Select(piece => piece.Id == "l" ? piece with { Lamp = piece.Lamp! with { Strength = 5000 } } : piece).ToArray() };
        var strong = MixNotes.Of(blinding);
        Check.Equal(5000f, MixNotes.Read(new Dictionary<string, string> { [MixNotes.Name] = strong.Write() })!.Lights.Single(light => light.Lamp == "l").Strength, "a lamp of a USD file is read");
        Check.Equal(10000f, strong.Apply(blinding, LightMix.Usual.With("Key", gain => gain with { Brightness = 2 })).Scene.Find("l")!.Lamp!.Strength, "and can be made brighter still");

        var filtered = notes.Apply(Lit, LightMix.Usual.With("Key", gain => gain with { Color = "80ff00" })).Scene.Find("l")!.Lamp!;
        Check.Equal(("ffff00", 1.08f), (filtered.Color, MathF.Round(filtered.Strength, 2)), "a color as bright as it can be");

        var much = notes.Apply(Lit with { Light = Lit.Light }, LightMix.Usual.With("Surroundings", gain => gain with { Brightness = 4 }).With("Background and glow", gain => gain with { Brightness = 2 }));
        Check.Equal((1, 1, 4f), (much.Count, much.Left.Count, much.Scene.Light.Surroundings), "what is behind can't be changed");
        Check.Equal(40f, (notes with { Lights = [notes.Lights[1] with { Strength = 30 }] }).Apply(Lit, mix).Scene.Find("l")!.Lamp!.Strength, "no brighter than a lamp can be");
        Check.Equal(0, notes.Apply(Lit with { Shots = [] }, mix).Count, "without its shot");
        Check.Equal(0, notes.Apply(Lit with { Pieces = [] }, LightMix.Usual.With("Key", gain => gain with { Brightness = 3 })).Count, "without the lamp");
        return Task.CompletedTask;
    }

    private static Task MixStaysInShot()
    {
        var own = Lit with { OpenShot = "s" };
        own = own with { Shots = own.Shots.Select(shot => shot.Id == "s" ? shot.WithOwnLight(own.Seen, true) : shot).ToArray() };
        var notes = MixNotes.Of(own.Seen);
        var changed = notes.Apply(own with { OpenShot = "t" }, LightMix.Usual.With("Main light", gain => gain with { Brightness = 2 })).Scene;
        Check.Equal((2f, 4f, "t"), (changed.Light.Sun, changed.In(changed.FindShot("s")!).Light.Sun, changed.OpenShot!), "a shot with its own light keeps it to itself");
        return Task.CompletedTask;
    }

    private static Task Cascade()
    {
        var scene = Empty with
        {
            Pieces = [Shape("own", "g") with { Look = new Look { Gloss = 0.5f } }, Shape("grouped", "g"), Shape("other")],
            Look = new Look { Gloss = -0.2f, Metal = 1, Paint = "ff0000" },
        };
        scene = scene.WithGroupLook("g", new Look { Gloss = 0.1f, Metal = 0 });
        Check.Equal(new Look { Gloss = 0.5f, Metal = 0, Paint = "ff0000" }, scene.LookOf(scene.Pieces[0]), "own, then group, then everything");
        Check.Equal(new Look { Gloss = 0.1f, Metal = 0, Paint = "ff0000" }, scene.LookOf(scene.Pieces[1]), "group, then everything");
        Check.Equal(scene.Look, scene.LookOf(scene.Pieces[2]), "everything");
        return Task.CompletedTask;
    }

    private static Task UnsetGroupLook()
    {
        var scene = Empty.WithGroupLook("g", new Look { Metal = 1 });
        Check.Equal(1, scene.GroupLooks.Count, "set");
        Check.Equal(0, scene.WithGroupLook("g", Look.Unset).GroupLooks.Count, "unset");
        return Task.CompletedTask;
    }

    private static Task Undo()
    {
        var now = DateTimeOffset.UnixEpoch;
        var draft = new SceneDraft(Empty, () => now);
        for (var step = 1; step <= 5; step++)
        {
            Check.True(draft.Change(scene => scene with { Light = scene.Light with { Sun = step } }, "sun"), "changed");
            now += TimeSpan.FromMilliseconds(100);
        }

        Check.True(!draft.Change(scene => scene with { Light = scene.Light with { Sun = 5 } }, "sun"), "no change is no step");
        now += TimeSpan.FromSeconds(3);
        draft.Change(scene => scene with { Light = scene.Light with { Sun = 6 } }, "sun");
        draft.Settle();
        draft.Change(scene => scene with { Light = scene.Light with { Sun = 7 } }, "sun");
        Check.True(draft.Undo() && draft.Scene.Light.Sun == 6, "the last drag");
        Check.True(draft.Undo() && draft.Scene.Light.Sun == 5, "a later drag is its own step");
        Check.True(draft.Undo() && draft.Scene.Light == new Lighting(), "a whole drag");
        Check.True(!draft.Undo() && draft.Redo() && draft.Scene.Light.Sun == 5, "redo");
        draft.Change(scene => scene with { Name = "Yard" });
        Check.True(!draft.CanRedo, "a new change ends redo");
        return Task.CompletedTask;
    }

    private static Task HeldChange()
    {
        var now = DateTimeOffset.UnixEpoch;
        var draft = new SceneDraft(Empty, () => now);
        draft.Begin();
        foreach (var sun in new[] { 5f, 6f, 7f })
        {
            now += TimeSpan.FromSeconds(10);
            draft.Change(scene => scene with { Light = scene.Light with { Sun = sun } });
        }

        draft.Settle();
        draft.Change(scene => scene with { Name = "Yard" });
        Check.True(draft.Undo() && draft.Scene.Light.Sun == 7, "the next change is its own step");
        Check.True(draft.Undo() && draft.Scene.Light == new Lighting() && !draft.CanUndo, "all of it at once");
        Check.True(draft.Redo() && draft.Scene.Light.Sun == 7, "redo");
        return Task.CompletedTask;
    }

    private static Task TakenBack()
    {
        var draft = new SceneDraft(Empty);
        draft.Change(scene => scene with { Name = "Yard" });
        draft.Undo();
        var view = Viewpoint.Default with { Turn = 90 };
        draft.Begin();
        draft.Change(scene => scene with { Light = scene.Light with { Sun = 5 } });
        draft.Look(view);
        Check.True(draft.Cancel(), "taken back");
        Check.Equal((new Lighting(), view), (draft.Scene.Light, draft.Scene.View), "scene");
        Check.True(!draft.CanUndo && draft.CanRedo, "neither undo nor redo changed");
        Check.True(!draft.Cancel(), "nothing is left to take back");

        draft.Begin();
        draft.Settle();
        Check.True(!draft.CanUndo && draft.CanRedo, "holding something without moving it is no step");
        return Task.CompletedTask;
    }

    private static Task BlenderAxes()
    {
        // Stored are Y up and Z toward the viewer.
        Check.Equal(new Triple(1, -3, 2), Axes.Shown(new Triple(1, 2, 3)), "shown");
        Check.Equal(new Triple(1, 2, 3), Axes.Stored(Axes.Shown(new Triple(1, 2, 3))), "and back");
        Check.Equal(new Triple(1, 3, 2), Axes.Factors(new Triple(1, 2, 3)), "factors keep their sign");
        Check.Equal(new Triple(0, 1, 0), Axes.Direction(Axis.Z), "Z is up");
        return Task.CompletedTask;
    }

    private static Task Holds()
    {
        var hold = default(Hold).Press(Axis.X, others: false);
        Check.True(hold.Lets(Axis.X) && !hold.Lets(Axis.Y) && !hold.Own, "one axis");
        hold = hold.Press(Axis.X, others: false);
        Check.Equal((true, "its own X"), (hold.Own, hold.ToString()), "its own");
        Check.Equal(default, hold.Press(Axis.X, others: false), "free");
        hold = hold.Press(Axis.Z, others: true);
        Check.True(hold.Lets(Axis.X) && hold.Lets(Axis.Y) && !hold.Lets(Axis.Z) && !hold.Own, "a plane");
        Check.Equal("X and Y", hold.ToString(), "in words");
        Check.True(Enum.GetValues<Axis>().All(default(Hold).Lets), "no hold");
        return Task.CompletedTask;
    }

    private static Task TypesNumber()
    {
        var typed = "1,5.x2".Aggregate(default(TypedNumber), (number, key) => number.Press(key));
        Check.Equal(1.52f, typed.Value, "what doesn't fit is ignored");
        Check.Equal(-1.52f, typed.Press('-').Value, "a minus at the end");
        Check.Equal(1.52f, typed.Press('-').Press('-').Value, "and again");
        Check.Equal(1.5f, typed.Back().Value, "back");
        Check.True(default(TypedNumber).Press('-') is { Value: null, IsEmpty: false }, "not a number yet");
        Check.True(default(TypedNumber).Back().IsEmpty, "nothing to take away");
        return Task.CompletedTask;
    }

    private static Task OldPlacement()
    {
        const string Old = """{"Position":{"X":1,"Y":0,"Z":0},"Turn":{"X":0,"Y":0,"Z":0},"Size":2}""";
        var place = System.Text.Json.JsonSerializer.Deserialize<Placement>(Old)!;
        Check.True(place.IsValid, "valid");
        Check.Equal(new Triple(1, 1, 1), place.Stretch, "stretch");
        Check.True(!(place with { Stretch = new Triple(1, 0, 1) }).IsValid, "flat is refused");
        return Task.CompletedTask;
    }

    private static Task UndoKeepsCamera()
    {
        var draft = new SceneDraft(Empty);
        draft.Change(scene => scene with { Name = "Yard" });
        var view = Viewpoint.Default with { Turn = 90 };
        Check.True(draft.Look(view) && draft.Undo(), "looked and undone");
        Check.Equal(("Courtyard", view), (draft.Scene.Name, draft.Scene.View), "scene");
        return Task.CompletedTask;
    }

    private static async Task RefusesInvalid()
    {
        var draft = new SceneDraft(Empty);
        foreach (var broken in new Func<Scene, Scene>[]
        {
            scene => scene with { Pieces = [Shape("a") with { Placement = new Placement(new Triple(float.NaN, 0, 0), default, 1) }] },
            scene => scene with { Pieces = [Shape("a"), Shape("a")] },
            scene => scene with { Pieces = [Shape("a") with { Picture = null }] },
            scene => scene with { Look = new Look { Paint = "red" } },
            scene => scene with { Look = new Look { Grade = new Grade { Contrast = 9 } } },
            scene => scene with { Frame = "5:7" },
            scene => scene with { Light = scene.Light with { Behind = Backdrop.Picture } },
        })
        {
            await Check.Throws<ArgumentException>(() => Task.FromResult(draft.Change(broken)), "refused");
        }

        Check.True(!draft.CanUndo && draft.Scene.Pieces.Count == 0, "nothing changed");
    }

    private static Task PresetsAreValid()
    {
        Check.True(Presets.Lights.All(preset => preset.Light.IsValid), "lights");
        Check.True(Presets.Looks.All(preset => preset.Look.IsValid), "looks");
        return Task.CompletedTask;
    }

    private static Task FramePixels()
    {
        Check.Equal((1920, 1080), FrameShape.Find("16:9")!.Pixels(1920), "wide");
        Check.Equal((1080, 1920), FrameShape.Find("9:16")!.Pixels(1920), "tall");
        Check.True(FrameShape.All.Select(shape => shape.Pixels(3840)).All(size => size.Width % 2 == 0 && size.Height % 2 == 0), "even");
        return Task.CompletedTask;
    }

    private static Task Rows()
    {
        foreach (var count in new[] { 1, 2, 5, 12, 47 })
        {
            var places = Arrangement.Rows(count, 1);
            Check.Equal(count, places.Count, "places");
            Check.True(Math.Abs(places.Take((int)Math.Ceiling(Math.Sqrt(count * 1.6))).Average(place => place.X)) < 0.001, "a row is centered");
            Check.True(places.All(place => places.All(other => other == place || Distance(place, other) > 1.3)), "distance");
        }

        return Task.CompletedTask;
    }

    private static Task FreePlace()
    {
        var pieces = new List<Piece>();
        for (var index = 0; index < 30; index++)
        {
            var place = Arrangement.Free(pieces, 1);
            Check.True(pieces.All(piece => Distance(piece.Placement.Position, place) > 1.3), $"object {index} is free");
            pieces.Add(Shape($"{index}") with { Placement = new Placement(place, default, 1) });
        }

        Check.Equal(default, pieces[0].Placement.Position, "the first is in the middle");
        return Task.CompletedTask;
    }

    private static Task SurfaceGrades()
    {
        var warm = Grade.Neutral with { Temperature = 0.4f };
        var cold = Grade.Neutral with { Temperature = -0.4f };
        var place = new Placement(default, default, 1);
        var scene = new Scene("s", "Scene", DateTimeOffset.UnixEpoch)
        {
            GroupLooks = new Dictionary<string, Look> { ["g"] = Look.Unset with { Grade = warm } },
            Pieces =
            [
                new Piece("a", "A", PieceKind.Shape, place) { Group = "g" },
                new Piece("b", "B", PieceKind.Shape, place) { Group = "g", Look = Look.Unset with { Grade = cold } },
                new Piece("c", "C", PieceKind.Shape, place) { Hidden = true, Look = Look.Unset with { Grade = Grade.Neutral with { Hue = 90 } } },
                new Piece("d", "D", PieceKind.Shape, place),
            ],
        };
        Check.True(scene.SurfaceGrades().SequenceEqual([warm, cold]), "group's, own, not the hidden one's");
        return Task.CompletedTask;
    }

    private static Task LightColors()
    {
        var (warmRed, _, warmBlue) = Kelvin.ToRgb(2700);
        var (coldRed, _, coldBlue) = Kelvin.ToRgb(9000);
        Check.True(warmRed > warmBlue * 1.5f, "a bulb is orange");
        Check.True(coldBlue > coldRed, "shade is blue");
        return Task.CompletedTask;
    }

    private static Task MaskShows()
    {
        // The left half is opaque. Only the one in the middle row is wider by a pixel.
        var mask = new Mask([255, 255, 0, 0, 255, 255, 255, 0, 255, 255, 0, 0], 4, 3);
        Check.True(mask.Shows(0, 0) && mask.Shows(0.3f, 0.1f), "opaque");
        Check.True(!mask.Shows(0.7f, 0.1f) && !mask.Shows(1, 1), "transparent");
        Check.True(mask.Shows(0.62f, 0.5f) && !mask.Shows(0.62f, 0.95f), "row by row, from the top");
        Check.True(mask.Shows(0.45f, 0.05f) && !mask.Shows(0.55f, 0.05f), "the edge is where it is drawn");
        return Task.CompletedTask;
    }

    private static Task CutsOut()
    {
        // A grey background that gets lighter, a dark ring with the same grey inside, and a speck of dust.
        const int Size = 60;
        var pixels = new byte[Size * Size * 3];
        for (var y = 0; y < Size; y++)
        {
            for (var x = 0; x < Size; x++)
            {
                var away = Math.Sqrt(Math.Pow(x - 30, 2) + Math.Pow(y - 30, 2));
                var shade = away is > 12 and < 16 || (x, y) == (5, 5) ? 30 : 150 + (y / 2);
                pixels.AsSpan(((y * Size) + x) * 3, 3).Fill((byte)shade);
            }
        }

        // The mask is soft at its border. The shader shows what is above 0.6.
        var stays = Cutout.Find(pixels, Size, Size, 0.25f);
        bool Shows(int x, int y) => stays[(y * Size) + x] > 0.6f * 255;
        Check.True(!Shows(0, 0) && !Shows(30, 59), "background");
        Check.True(Shows(16, 30) && Shows(30, 30), "ring and what is inside");
        Check.True(!Shows(12, 30), "just outside the ring");
        Check.True(!Shows(5, 5), "dust");
        return Task.CompletedTask;
    }

    private static double Distance(Triple left, Triple right) => Math.Sqrt(Math.Pow(left.X - right.X, 2) + Math.Pow(left.Z - right.Z, 2));
}

public static class GradingTests
{
    public static IEnumerable<(string, Func<Task>)> All => Always.Concat(CrispenClient.Find() is { } program ? With(program) : []);

    private static IEnumerable<(string, Func<Task>)> Always =>
    [
        ("a grade names every setting for Crispen", NamesEverything),
        ("a wheel's color adds up to nothing", WheelBalance),
        ("a color table is read in the right order", ReadsTable),
        ("a damaged color table is refused", RefusesTable),
        ("Crispen's answers are checked", ChecksAnswers),
    ];

    /// <summary>Only listed where Crispen is installed.</summary>
    private static IEnumerable<(string, Func<Task>)> With(string program) =>
    [
        ("the real Crispen: a neutral grade changes nothing", () => InCrispen(program, async (client, _) =>
        {
            var table = await client.BakeAsync(Grade.Neutral, default);
            Check.True(Worst(table, (r, g, b) => (r, g, b)) < 0.0001, "neutral");
        })),
        ("the real Crispen: every slider and wheel does what its name says", () => InCrispen(program, async (client, _) =>
        {
            Check.True((await Middle(new Grade { Temperature = 1500 })) is var warm && warm.R > warm.B + 0.02, "temperature warms");
            Check.True((await Middle(new Grade { Tint = 40 })) is var tint && tint.G < tint.R - 0.01, "tint adds magenta");
            Check.True((await Middle(new Grade { Gain = new Wheel(0, 0, 0.5f) })).G > 0.55, "gain brightens");
            Check.True((await Middle(new Grade { Gamma = new Wheel(1, 0, 0) })) is var red && red.R > red.G + 0.02 && red.R > red.B + 0.02, "right is red");
            Check.True((await Middle(new Grade { Gamma = new Wheel(-0.5f, 0.866f, 0) })) is var green && green.G > green.R + 0.02 && green.G > green.B + 0.02, "upper left is green");
            Check.True((await Middle(new Grade { Gamma = new Wheel(-0.5f, -0.866f, 0) })) is var blue && blue.B > blue.R + 0.02 && blue.B > blue.G + 0.02, "lower left is blue");
            Check.True((await Middle(Grade.Neutral)) is var grey && Math.Abs(grey.R - 0.5) < 0.001, "settings don't stay from the grade before");

            async Task<(float R, float G, float B)> Middle(Grade grade)
            {
                var table = await client.BakeAsync(grade, default);
                var at = (table.Size / 2 * ((table.Size * table.Size) + table.Size + 1)) * 3;
                return (table.Values[at], table.Values[at + 1], table.Values[at + 2]);
            }
        })),
        ("the real Crispen: finishes a file and never replaces one", () => InCrispen(program, async (client, folder) =>
        {
            await client.BakeAsync(Grade.Neutral, default);
            var target = Path.Combine(folder, "finished.png");
            await client.FinishAsync(Path.Combine(folder, "sample.png"), new Grade { Grain = 0.5f, Detail = 0.3f }, target, default);
            Check.True(new FileInfo(target).Length > 60, "written");
            await Check.Throws<CrispenException>(() => client.FinishAsync(Path.Combine(folder, "sample.png"), Grade.Neutral, target, default), "a second time");
            await client.BakeAsync(Grade.Neutral, default);
        })),
        ("the real Crispen: comes back after it was lost", () => InCrispen(program, async (client, _) =>
        {
            await client.BakeAsync(Grade.Neutral, default);
            using var stop = new CancellationTokenSource();
            var working = client.BakeAsync(new Grade { Contrast = 1.5f }, stop.Token);
            stop.Cancel();
            await Check.Throws<OperationCanceledException>(() => working, "stopped");
            Check.Equal(33, (await client.BakeAsync(Grade.Neutral, default)).Size, "works again");
        })),
    ];

    private static async Task InCrispen(string program, Func<CrispenClient, string, Task> test)
    {
        var folder = Samples.TemporaryDirectory();
        try
        {
            using var client = new CrispenClient(program, folder);
            await test(client, folder);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private static Task NamesEverything()
    {
        var plain = Grade.Neutral.ToParams();
        var primaries = plain["primaries"]!.AsObject();
        Check.Equal(13, primaries.Count, "settings");
        Check.Equal(1f, (float)primaries["gain"]!["r"]!, "neutral gain");
        Check.Equal(0f, (float)primaries["lift"]!["master"]!, "neutral lift");
        var grade = new Grade { Grain = 1, Contrast = 1.2f };
        Check.True(grade.HasFinish && !grade.Colors.HasFinish && grade.Colors.Contrast == 1.2f, "only colors go into a table");
        Check.True(!new Grade { Lift = new Wheel(1, 1, 0) }.IsValid && !new Grade { Hue = float.NaN }.IsValid, "limits");
        return Task.CompletedTask;
    }

    private static Task WheelBalance()
    {
        foreach (var wheel in new[] { new Wheel(1, 0, 0), new Wheel(0.3f, -0.8f, 1), new Wheel(-0.5f, 0.5f, 0) })
        {
            var (r, g, b) = wheel.Balance;
            Check.True(Math.Abs(r + g + b) < 0.0001, "sum");
        }

        return Task.CompletedTask;
    }

    private static Task ReadsTable()
    {
        var table = ColorTable.Parse("TITLE \"a 1 2 3\"\nLUT_3D_SIZE 2\nDOMAIN_MIN 0 0 0\nDOMAIN_MAX 1 1 1\n0 0 0\n1 0 0\n0 1 0\n1 1 0\n0 0 1\n1 0 1\n0 1 1\n1 1 1\n");
        Check.Equal(0f, Worst(table, (r, g, b) => (r, g, b)), "red runs fastest");
        return Task.CompletedTask;
    }

    private static async Task RefusesTable()
    {
        const string Rows = "0 0 0\n1 0 0\n0 1 0\n1 1 0\n0 0 1\n1 0 1\n0 1 1\n";
        foreach (var broken in new[]
        {
            "", "0 0 0", "LUT_3D_SIZE 1\n0 0 0", "LUT_3D_SIZE 900\n", $"LUT_3D_SIZE 2\n{Rows}", $"LUT_3D_SIZE 2\n{Rows}1 1 1\n1 1 1",
            $"LUT_3D_SIZE 2\n{Rows}1 1 nan", $"LUT_3D_SIZE 2\n{Rows}1 1", $"LUT_3D_SIZE 2\nDOMAIN_MAX 2 2 2\n{Rows}1 1 1",
        })
        {
            await Check.Throws<CrispenException>(() => Task.FromResult(ColorTable.Parse(broken)), broken);
        }
    }

    private static async Task ChecksAnswers()
    {
        // The refusal is what Crispen 0.2.0 really answers.
        const string Refusal = "{\"id\":8,\"jsonrpc\":\"2.0\",\"result\":{\"content\":[{\"text\":\"`primaries.contrast` goes from 0 to 2, not 9\",\"type\":\"text\"}],\"isError\":true}}";
        Check.True(CrispenContract.ReadResult(Refusal, 7) is null && CrispenContract.ReadResult(" ", 7) is null, "another request's answer");
        Check.True(CrispenContract.ReadResult("{\"jsonrpc\":\"2.0\",\"method\":\"notifications/progress\"}", 7) is null, "a notification");
        var refused = await Check.Throws<CrispenException>(() => Task.FromResult(CrispenContract.ReadToolAnswer(CrispenContract.ReadResult(Refusal, 8)!)), "refused");
        Check.True(refused.Message.Contains("goes from 0 to 2"), refused.Message);
        await Check.Throws<CrispenException>(() => Task.FromResult(CrispenContract.ReadResult("{\"id\":8,\"error\":{\"code\":-1,\"message\":\"no\"}}", 8)), "an error");
        await Check.Throws<JsonException>(() => Task.FromResult(CrispenContract.ReadResult("{\"id\":8}", 8)), "no result");
        await Check.Throws<JsonException>(() => Task.FromResult(CrispenContract.ReadResult("[]", 8)), "not an answer");
    }

    private static float Worst(ColorTable table, Func<float, float, float, (float R, float G, float B)> expected)
    {
        var worst = 0f;
        var last = table.Size - 1f;
        for (var index = 0; index < table.Values.Length / 3; index++)
        {
            var (r, g, b) = expected(index % table.Size / last, index / table.Size % table.Size / last, index / (table.Size * table.Size) / last);
            worst = Math.Max(worst, Math.Abs(table.Values[index * 3] - r));
            worst = Math.Max(worst, Math.Abs(table.Values[(index * 3) + 1] - g));
            worst = Math.Max(worst, Math.Abs(table.Values[(index * 3) + 2] - b));
        }

        return worst;
    }
}
