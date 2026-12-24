using Pixapillars.Library;
using Pixapillars.Scenes;

namespace Pixapillars.Tests;

public static class MotionTests
{
    public static IEnumerable<(string, Func<Task>)> All =>
    [
        ("a camera goes from key to key and stays at the ends", CameraMoves),
        ("a smooth move passes through its keys and never beyond them", SmoothStaysWithin),
        ("a camera turns the short way around", ShortWay),
        ("an object can spin around more than once", Spins),
        ("moving an object that moves sets a key at the frame", ChangesKey),
        ("recording starts a move from where the object was", Records),
        ("without recording, a still object moves for all shots", MovesForAll),
        ("a moving lamp keeps its place in shots with their own light", LampWithOwnLight),
        ("keys are moved, replaced and never leave the front", MovesKeys),
        ("keys of several tracks move and go together", ManyTracks),
        ("an eraser takes the strokes it touches", Erases),
        ("shots lie one after another and are found by frame", Places),
        ("times are written as hours, minutes, seconds and frames", Codes),
        ("shots change their order and their sounds go with them", Reorders),
        ("a divided shot looks as before", Splits),
        ("a sound that goes on stays when its shot is deleted", RemovesShot),
        ("another frame rate keeps the time", ChangesRate),
        ("fades and dissolves", Fades),
        ("undo goes back to how a move was and the playhead stays", UndoesKey),
        ("the camera follows the playhead unless looked from elsewhere", Follows),
        ("moves, sounds and boards survive a restart", RoundTrip),
        ("what can't be is refused", Refuses),
    ];

    private static Viewpoint View(float turn, float distance = 4) => new(default, turn, 10, distance, 50);

    private static Placement At(float x) => new(new Triple(x, 0, 0), default, 1);

    private static Shot Shot(string id, int length = 48) => new(id, id, View(0)) { Length = length };

    private static SoundClip Sound(string id, string shot, int at, int length) => new(id, id, "a.wav", shot, at, length) { Seconds = 60 };

    private static Scene Scene(params Shot[] shots) => new("s", "Yard", DateTimeOffset.Now)
    {
        Pieces = [SceneTests.Shape("a", "g"), SceneTests.Shape("b", "g")],
        Shots = shots,
    };

    private static Scene Place(Scene scene, string id, float x, bool records = false) =>
        scene.Edit(seen => seen.With(piece => piece.Id == id, piece => piece with { Placement = At(x) }), records);

    private static float X(Scene scene, string id = "a") => scene.Seen.Find(id)!.Placement.Position.X;

    private static bool Same(float left, float right) => Math.Abs(left - right) < 0.001f;

    private static Task CameraMoves()
    {
        var shot = Shot("1") with { Camera = [new CameraKey(10, View(0)) { Pace = Pace.Linear }, new CameraKey(20, View(90)) { Pace = Pace.Hold }, new CameraKey(30, View(45))] };
        Check.Equal((0f, 0f, 45f, 90f, 90f, 45f, 45f), (Turn(0), Turn(10), Turn(15), Turn(20), Turn(29), Turn(30), Turn(47)), "turns");
        Check.True(shot.IsMoving && !Shot("2").IsMoving, "moving");
        Check.Equal(View(0), Shot("2").ViewAt(30), "without keys");
        return Task.CompletedTask;

        float Turn(int frame) => shot.ViewAt(frame).Turn;
    }

    private static Task SmoothStaysWithin()
    {
        float[] places = [0, 5, 5.2f, 2, 9];
        IReadOnlyList<PlaceKey> keys = places.Select((x, index) => new PlaceKey(index * index * 3, At(x), false)).ToArray();
        var values = Enumerable.Range(0, 60).Select(frame => Keys.At(keys, frame).Placement.Position.X).ToArray();
        Check.True(keys.All(key => values[key.Frame] == key.Placement.Position.X), "through the keys");
        Check.True(values.Min() >= 0 && values.Max() <= 9 && values[3..12].Max() <= 5.2f, "never beyond");
        Check.True(values[1] - values[0] < values[2] - values[1], "starts gently");
        var straight = Enumerable.Range(0, 21).Select(frame => Keys.At((PlaceKey[])[new(0, At(0), false), new(10, At(10), false), new(20, At(20), false)], frame).Placement.Position.X).ToArray();
        Check.True(straight[10] - straight[9] > 0.9f, "doesn't stop at a key on the way");
        return Task.CompletedTask;
    }

    private static Task ShortWay()
    {
        CameraKey[] keys = [new(0, View(170)) { Pace = Pace.Linear }, new(10, View(-170))];
        Check.True(Same(Math.Abs(Keys.At(keys, 5).Turn), 180), "through the back");
        Check.True(Keys.At(keys, 7).IsValid, "valid");
        Check.True(Same(Keys.Near(-170, 170), 190) && Same(Keys.Near(10, 725), 730), "the closest angle");
        return Task.CompletedTask;
    }

    private static Task Spins()
    {
        PlaceKey[] keys = [new(0, At(0), false) { Pace = Pace.Linear }, new(10, At(0) with { Turn = new Triple(0, 720, 0) }, true)];
        Check.Equal(360f, Keys.At(keys, 5).Placement.Turn.Y, "one turn");
        Check.True(!Keys.At(keys, 9).Hidden && Keys.At(keys, 10).Hidden, "hidden from its key on");
        return Task.CompletedTask;
    }

    private static Task ChangesKey()
    {
        var moves = new Dictionary<string, IReadOnlyList<PlaceKey>> { ["a"] = [new PlaceKey(0, At(0), false) { Pace = Pace.Linear }, new PlaceKey(20, At(2), false)] };
        var scene = Scene(Shot("1") with { Moves = moves }, Shot("2")) with { OpenShot = "1", Playhead = 10 };
        var before = scene.Find("a")!.Placement;
        Check.Equal(1f, X(scene), "between");
        scene = Place(scene, "a", 5);
        Check.Equal((5f, 3), (X(scene), scene.Shots[0].Moves["a"].Count), "a key here");
        Check.Equal(Pace.Linear, scene.Shots[0].Moves["a"][1].Pace, "that goes on like the one before");
        Check.Equal(before, scene.Find("a")!.Placement, "its own place is as before");
        Check.Equal(before, scene.In(scene.Shots[1]).Find("a")!.Placement, "and in the other shot");
        return Task.CompletedTask;
    }

    private static Task Records()
    {
        var scene = Scene(Shot("1")) with { OpenShot = "1", Playhead = 24 };
        var from = X(scene);
        scene = Place(scene, "a", 5, records: true);
        Check.Equal("0 24", string.Join(' ', scene.Shots[0].Moves["a"].Select(key => key.Frame)), "keys");
        Check.Equal((from, 5f), (X(scene with { Playhead = 0 }), X(scene)), "from where it was");
        Check.True(!scene.Shots[0].Moves.ContainsKey("b"), "the other stays");
        var hidden = scene.Edit(seen => seen.With(piece => piece.Id == "b", piece => piece with { Hidden = true }), records: true);
        Check.True(!(hidden with { Playhead = 23 }).Seen.Find("b")!.Hidden && hidden.Seen.Find("b")!.Hidden, "and one can disappear");
        return Task.CompletedTask;
    }

    private static Task MovesForAll()
    {
        var scene = Place(Scene(Shot("1"), Shot("2")) with { OpenShot = "1", Playhead = 24 }, "a", 5);
        Check.Equal((5f, 0), (scene.In(scene.Shots[1]).Find("a")!.Placement.Position.X, scene.Shots[0].Moves.Count), "everywhere");
        return Task.CompletedTask;
    }

    private static Task LampWithOwnLight()
    {
        var lamp = new Piece("l", "Lamp", PieceKind.Lamp, At(0)) { Lamp = Lamp.Default };
        var scene = Scene(Shot("1"), Shot("2")) with { Pieces = [lamp], OpenShot = "1" };
        scene = scene with { Shots = [scene.Shots[0].WithOwnLight(scene, true), scene.Shots[1]], Playhead = 10 };
        scene = Place(scene, "l", 3, records: true);
        Check.Equal((3f, 0f), (X(scene, "l"), X(scene with { Playhead = 0 }, "l")), "moves");
        Check.Equal(0f, scene.Shots[0].Light!.Lamps["l"].Placement.Position.X, "its own place in the shot");
        Check.Equal(0f, scene.In(scene.Shots[1]).Find("l")!.Placement.Position.X, "elsewhere");
        return Task.CompletedTask;
    }

    private static Task MovesKeys()
    {
        IReadOnlyList<PlaceKey> keys = [new PlaceKey(2, At(0), false), new PlaceKey(5, At(1), false), new PlaceKey(9, At(2), false)];
        Check.Equal("0:0 3:1 9:2", Text(Keys.Move(keys, new HashSet<int> { 2, 5 }, -4)), "stops at the front");
        Check.Equal("2:0 9:1", Text(Keys.Move(keys, new HashSet<int> { 5 }, 4)), "replaces");
        Check.Equal("2:0 5:7 9:2", Text(Keys.Set(keys, new PlaceKey(5, At(7), false))), "set");
        Check.Equal("2:0", Text(Keys.Remove(keys, new HashSet<int> { 5, 9 })), "removed");
        return Task.CompletedTask;

        string Text(IReadOnlyList<PlaceKey> list) => string.Join(' ', list.Select(key => $"{key.Frame}:{key.Placement.Position.X}"));
    }

    private static Task ManyTracks()
    {
        var shot = Shot("1").WithView(10, View(30)).WithPlace("a", 4, At(1), false).WithPlace("a", 20, At(2), false);
        Check.Equal("0 10 4 20", string.Join(' ', shot.All().Select(key => key.Frame)), "keys");
        var some = new HashSet<KeyName> { new(null, 10), new("a", 4) };
        Check.Equal("0 6 0 20", string.Join(' ', shot.Move(some, -9).All().Select(key => key.Frame)), "stay together at the front");
        Check.Equal((4, 10, null), (shot.NextKey(0, true)!.Value, shot.NextKey(20, false)!.Value, shot.NextKey(20, true)), "next");
        var slow = shot.WithPace(some, Pace.Hold);
        Check.Equal((Pace.Hold, Pace.Smooth), (slow.Find(new KeyName("a", 4))!.Pace, slow.Find(new KeyName("a", 20))!.Pace), "pace");
        var gone = shot.Remove(shot.All().ToHashSet());
        Check.True(gone is { Camera.Count: 0, Moves.Count: 0 } && gone == Shot("1"), "all gone");
        return Task.CompletedTask;
    }

    private static Task Erases()
    {
        IReadOnlyList<SketchStroke> strokes = [new("ff0000", 0.01f, StrokePath.From(0.1f, 0.5f).To(0.9f, 0.5f)), new("ff0000", 0.01f, StrokePath.From(0.5f, 0.1f))];
        Check.Equal(1, Sketching.Erase(strokes, 0.5f, 0.52f, 0.03f, 1.78f).Count, "between its points");
        Check.True(ReferenceEquals(strokes, Sketching.Erase(strokes, 0.5f, 0.7f, 0.03f, 1.78f)), "nothing there");
        Check.Equal(0.1f, MathF.Round(Sketching.Erase(strokes, 0.2f, 0.5f, 0.01f, 1.78f).Single().Path[0].Y, 2), "the dot is left");
        return Task.CompletedTask;
    }

    private static Task Places()
    {
        var timeline = new Timeline(Scene(Shot("1", 10), Shot("2", 20), Shot("3", 5)) with { Sounds = [Sound("x", "2", 4, 50)] });
        Check.Equal(35, timeline.Length, "length");
        Check.Equal("1 1 2 2 3 3", string.Join(' ', new[] { -3, 9, 10, 29, 30, 99 }.Select(frame => timeline.At(frame)!.Shot.Id)), "found");
        Check.Equal(14, timeline.Sounds[0].Start, "sound");
        Check.Equal(("3", 2), (Cutting.Place(Sound("x", "1", 0, 1), timeline, 32).Shot, Cutting.Place(Sound("x", "1", 0, 1), timeline, 32).At), "put elsewhere");
        Check.True(new Timeline(Scene()).At(4) is null, "nothing");
        return Task.CompletedTask;
    }

    private static Task Codes()
    {
        Check.Equal(("00:02:03", "01:01:00", "01:00:00:12", "00:00:00:05"), (Timeline.Code(51, 24), Timeline.Code(61 * 24, 24), Timeline.Code((3600 * 24) + 12, 24), Timeline.Code(5, 24, hours: true)), "codes");
        return Task.CompletedTask;
    }

    private static Task Reorders()
    {
        var scene = Scene(Shot("1", 10), Shot("2", 20), Shot("3", 5)) with { Sounds = [Sound("x", "3", 1, 4)] };
        Check.Equal("3 1 2", Order(Cutting.Move(scene, "3", 0)), "to the front");
        Check.Equal("2 3 1", Order(Cutting.Move(scene, "1", 3)), "to the end");
        Check.Equal("2 1 3", Order(Cutting.Move(scene, "1", 2)), "one on");
        Check.True(ReferenceEquals(scene, Cutting.Move(scene, "2", 1)) && ReferenceEquals(scene, Cutting.Move(scene, "2", 2)), "in place");
        Check.Equal(1, new Timeline(Cutting.Move(scene, "3", 0)).Sounds[0].Start, "with its sound");
        Check.Equal("1 4 2 3", Order(Cutting.Duplicate(scene, "1", "4", "4")), "copied");
        return Task.CompletedTask;
    }

    private static string Order(Scene scene) => string.Join(' ', scene.Shots.Select(shot => shot.Id));

    private static Task Splits()
    {
        foreach (var (pace, at) in new[] { (Pace.Linear, 17), (Pace.Hold, 17), (Pace.Smooth, 20), (Pace.Linear, 20) })
        {
            var moving = Shot("1", 40) with
            {
                Camera = [new CameraKey(0, View(0)) { Pace = pace }, new CameraKey(20, View(60)) { Pace = pace }, new CameraKey(39, View(20))],
                Moves = new Dictionary<string, IReadOnlyList<PlaceKey>> { ["a"] = [new PlaceKey(5, At(0), false) { Pace = pace }, new PlaceKey(30, At(3), true)] },
                Action = "Runs",
                FadeOut = 6,
            };
            var before = Scene(moving, Shot("2"));
            var after = Cutting.Split(before with { Sounds = [Sound("x", "1", 25, 9)] }, "1", at, "n", "New");
            Check.True(after.IsValid, "valid");
            Check.Equal("1 n 2", Order(after), "order");
            Check.Equal((at, 40 - at, "n", 25 - at), (after.Shots[0].Length, after.Shots[1].Length, after.Sounds[0].Shot, after.Sounds[0].At), "divided");
            var (old, now) = (new Timeline(before), new Timeline(after));
            Check.Equal(old.Length, now.Length, "length");
            for (var frame = 0; frame < 40 && pace != Pace.Smooth; frame++)
            {
                var (left, right) = (Seen(before, old, frame), Seen(after, now, frame));
                Check.True(Same(left.View.Turn, right.View.Turn), $"camera at {frame}");
                Check.True(Same(left.Find("a")!.Placement.Position.X, right.Find("a")!.Placement.Position.X) && left.Find("a")!.Hidden == right.Find("a")!.Hidden, $"object at {frame}");
            }
        }

        return Task.CompletedTask;

        static Scene Seen(Scene scene, Timeline timeline, int frame) => timeline.At(frame)! is var placed ? scene.In(placed.Shot, frame - placed.Start) : scene;
    }

    private static Task RemovesShot()
    {
        var scene = Scene(Shot("1", 10), Shot("2", 20)) with { OpenShot = "1", Playhead = 4, Sounds = [Sound("music", "1", 2, 25), Sound("bang", "1", 3, 4)] };
        var left = Cutting.Remove(scene, "1");
        Check.True(left.IsValid && left.OpenShot is null && left.Playhead == 0, "valid");
        Check.Equal(("music", 0, 8, 17), (left.Sounds.Single().Id, left.Sounds[0].At, left.Sounds[0].Skip, left.Sounds[0].Length), "the rest of the music");
        Check.Equal(0, Cutting.Remove(left, "2").Sounds.Count, "nothing to play it with");
        return Task.CompletedTask;
    }

    private static Task ChangesRate()
    {
        var scene = Scene(Shot("1", 48) with { Camera = [new CameraKey(0, View(0)), new CameraKey(1, View(5)), new CameraKey(24, View(9))] }) with { Sounds = [Sound("x", "1", 12, 24)] };
        var slow = Cutting.AtRate(scene, 12);
        Check.True(slow.IsValid, "valid");
        Check.Equal((24, 6, 12), (slow.Shots[0].Length, slow.Sounds[0].At, slow.Sounds[0].Length), "half as many");
        Check.Equal("0 12", string.Join(' ', slow.Shots[0].Camera.Select(key => key.Frame)), "keys that meet are one");
        Check.Equal(48, Cutting.AtRate(slow, 24).Shots[0].Length, "and back");
        return Task.CompletedTask;
    }

    private static Task Fades()
    {
        var shot = Shot("1", 20) with { Start = ShotStart.Black, StartFrames = 10, FadeOut = 5 };
        Check.Equal((0f, 0.5f, 1f, 0f), (shot.BrightnessAt(0), shot.BrightnessAt(5), shot.BrightnessAt(12), shot.BrightnessAt(19)), "black");
        var mixed = shot with { Start = ShotStart.Dissolve, StartFrames = 3 };
        Check.Equal((0.75f, 0.25f, 0f, 1f), (mixed.RemainderAt(0), mixed.RemainderAt(2), mixed.RemainderAt(3), mixed.BrightnessAt(0)), "dissolve");
        var sound = Sound("x", "1", 0, 10) with { FadeIn = 4, FadeOut = 5, Volume = 2 };
        Check.Equal((0f, 1f, 2f, 0.4f, 0f), (sound.VolumeAt(0), sound.VolumeAt(2), sound.VolumeAt(5), sound.VolumeAt(9), sound.VolumeAt(10)), "sound");
        return Task.CompletedTask;
    }

    private static Task UndoesKey()
    {
        var draft = new SceneDraft(Scene(Shot("1"), Shot("2")));
        draft.Enter(draft.Scene.Shots[0]);
        draft.Seek(24);
        draft.Change(scene => Place(scene, "a", 5, records: true));
        draft.Seek(30);
        Check.True(draft.Undo(), "undone");
        Check.Equal((0, 30, "1"), (draft.Scene.Shots[0].Moves.Count, draft.Scene.Playhead, draft.Scene.OpenShot), "no moves");
        Check.True(draft.Redo() && draft.Scene.Shots[0].Moves["a"].Count == 2, "redone");
        draft.Begin();
        draft.Seek(3);
        draft.Settle();
        Check.True(draft.Undo() && !draft.CanUndo, "looking at another frame is no step");
        return Task.CompletedTask;
    }

    private static Task Follows()
    {
        var draft = new SceneDraft(Scene(Shot("1") with { Camera = [new CameraKey(0, View(0)) { Pace = Pace.Linear }, new CameraKey(40, View(40))] }));
        Check.True(!draft.Seek(4), "nowhere without a shot");
        draft.Enter(draft.Scene.Shots[0]);
        draft.Seek(20);
        Check.Equal(20f, draft.Scene.View.Turn, "through the camera");
        draft.Look(View(77));
        draft.Seek(30);
        Check.Equal((77f, 30), (draft.Scene.View.Turn, draft.Scene.Playhead), "from elsewhere");
        draft.Seek(999);
        Check.Equal(47, draft.Scene.Playhead, "stays in the shot");
        return Task.CompletedTask;
    }

    private static Task RoundTrip() => ProjectTests.InProjects(async (root, _, walls, store) =>
    {
        var project = new Project("p1", "Castle game", DateTimeOffset.Now);
        var shot = Shot("1", 30) with
        {
            Camera = [new CameraKey(0, View(0)), new CameraKey(12, View(20)) { Pace = Pace.Hold }],
            Moves = new Dictionary<string, IReadOnlyList<PlaceKey>> { ["a"] = [new PlaceKey(3, At(2), true)] },
            Action = "She runs",
            Dialogue = "Stop!",
            Start = ShotStart.Dissolve,
            StartFrames = 8,
            Shows = ShotContent.Clip,
            Clip = new ShotClip("c1", 24, 24),
            Picture = "p.png",
        };
        var scene = Scene(shot, Shot("2")) with { FrameRate = 25, OpenShot = "1", Playhead = 7, Sounds = [Sound("x", "2", 1, 9) with { FadeIn = 2 }] };
        project.Keep(scene);
        await store.SaveAsync(project, default);
        var again = (await store.LoadAsync(walls, default)).Projects.Single().Scenes.Single();
        Check.True(again.Shots[0].Camera.SequenceEqual(shot.Camera) && again.Shots[0].Moves["a"].SequenceEqual(shot.Moves["a"]), "keys");
        Check.Equal(shot with { Camera = again.Shots[0].Camera, Moves = again.Shots[0].Moves }, again.Shots[0], "the shot");
        Check.Equal(scene.Shots[1], again.Shots[1], "one without moves");
        Check.Equal((25, 0, scene.Sounds[0]), (again.FrameRate, again.Playhead, again.Sounds.Single()), "sound and rate");
    });

    private static Task Refuses()
    {
        var shot = Shot("1");
        Shot[] damaged =
        [
            shot with { Length = 0 },
            shot with { Camera = [new CameraKey(4, View(0)), new CameraKey(4, View(1))] },
            shot with { Camera = [new CameraKey(-1, View(0))] },
            shot with { Moves = new Dictionary<string, IReadOnlyList<PlaceKey>> { ["a"] = [new PlaceKey(0, null!, false)] } },
            shot with { Picture = "../x.png" },
            shot with { Shows = ShotContent.Clip },
            shot with { Clip = new ShotClip("c", 0, 24) },
            shot with { Action = new string('a', 2001) },
        ];
        for (var index = 0; index < damaged.Length; index++)
        {
            Check.True(!Scene(damaged[index]).IsValid, $"shot {index}");
        }

        Check.True(!(Scene(shot) with { Sounds = [Sound("x", "gone", 0, 1)] }).IsValid, "a sound of no shot");
        Check.True(!(Scene(shot) with { Sounds = [Sound("x", "1", 0, 1) with { File = "/etc/a" }] }).IsValid, "a file elsewhere");
        Check.True(!(Scene(shot) with { FrameRate = 23 }).IsValid && Scene(shot).IsValid, "rate");
        return Task.CompletedTask;
    }
}
