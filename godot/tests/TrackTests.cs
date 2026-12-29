using System.Text.Json;
using Pixapillars.Grading;
using Pixapillars.Library;
using Pixapillars.Scenes;
using Pixapillars.Tracking;

namespace Pixapillars.Tests;

/// <summary>Statuses, versions of shots and what they use.</summary>
public static class TrackTests
{
    private static readonly Author Person = new("p", "Someone", "ffb224");
    private static readonly Author Agent = new("a", "Claude", "8bd450", IsAgent: true);
    private static readonly DateTimeOffset Now = DateTimeOffset.UnixEpoch.AddDays(1);
    private static readonly ShotName Front = new("s", "1");

    public static IEnumerable<(string, Func<Task>)> All =>
    [
        ("a shot is still to do until someone says otherwise", Unset),
        ("only a person can approve", OnlyPeopleApprove),
        ("an approval is for what was approved", ApprovalOfState),
        ("an agent can't take an approval back", AgentKeepsApproval),
        ("versions are numbered for each shot", Numbers),
        ("a fingerprint notices what can be seen and nothing else", Prints),
        ("an approval from an earlier version of the app still holds", OldPrints),
        ("a shot with something of its own looks the same as one whose scene is like that", OwnIsSame),
        ("an earlier version comes back and nothing else changes", BringBack),
        ("whatever changed, a version comes back and nothing else changes", BringBackAnything),
        ("bringing versions back over and over adds nothing new", NoClutter),
        ("a version that has no room isn't brought back", NoRoom),
        ("the differences between two versions are said in words", Differences),
        ("a shot uses what it shows, and says what is outside the picture", Uses),
        ("a moving camera uses what it passes", UsesOverTime),
        ("versions of an image are one asset", AssetKeys),
        ("a note is about a spot, and has replies", Notes),
        ("people resolve notes, and agents only reply", NoteRights),
        ("only the author changes what they wrote", NoteAuthors),
        ("notes can be filtered", NoteFilters),
        ("a note can't be about nothing", NoteAnchors),
        ("notes are written as Fire Moss reads them", FireMossForm),
        ("tracking survives a restart", Restart),
        ("tracking that can't be read is left alone", Unreadable),
    ];

    private static Scene Two => new("s", "Courtyard", DateTimeOffset.UnixEpoch)
    {
        Pieces = [SceneTests.Shape("a", "g"), SceneTests.Shape("b"), LampPiece("l")],
        Shots = [new Shot("1", "Front", Viewpoint.Default), new Shot("2", "Side", Viewpoint.Default with { Turn = 90 }), new Shot("base", "Plain", Viewpoint.Default)],
    };

    private static Piece LampPiece(string id) =>
        new(id, id, PieceKind.Lamp, new Placement(new Triple(0, 1, 0), default, 0.1f)) { Lamp = Lamp.Default };

    private static string PrintOf(Scene scene, string shot) => ShotStill.Print(scene, scene.FindShot(shot)!);

    private static Task Unset()
    {
        Check.Equal((Progress.ToDo, false), Track.Empty.Of(Front, "x"), "nothing said");
        var track = Track.Empty.With(Front, Progress.InProgress, Agent, Now, "x");
        Check.Equal((Progress.InProgress, false), track.Of(Front, "y"), "a status stays whatever changes");
        Check.Equal((Progress.ToDo, false), track.Of(new ShotName("copy", "1"), "x"), "the shot of a copied scene");
        return Task.CompletedTask;
    }

    private static async Task OnlyPeopleApprove()
    {
        await Check.Throws<TrackingException>(() => Task.FromResult(Track.Empty.With(Front, Progress.Approved, Agent, Now, "x")), "a shot");
        await Check.Throws<TrackingException>(() => Task.FromResult(Track.Empty.WithAsset("a", Progress.Approved, Agent, Now, "x")), "an asset");
        Check.True(!new StatusRecord(Progress.Approved, Agent, Now, "x").IsValid, "nor can a file say so");
        Check.Equal((Progress.Approved, false), Track.Empty.With(Front, Progress.Approved, Person, Now, "x").Of(Front, "x"), "a person");
    }

    private static Task ApprovalOfState()
    {
        var track = Track.Empty.With(Front, Progress.Approved, Person, Now, "x");
        Check.Equal((Progress.InProgress, true), track.Of(Front, "y"), "after a change");
        Check.Equal((Progress.Approved, false), track.Of(Front, "x"), "when it is taken back");
        return Task.CompletedTask;
    }

    private static async Task AgentKeepsApproval()
    {
        var track = Track.Empty.With(Front, Progress.Approved, Person, Now, "x");
        await Check.Throws<TrackingException>(() => Task.FromResult(track.With(Front, Progress.Review, Agent, Now, "x")), "still approved");
        Check.Equal(Progress.Review, track.With(Front, Progress.Review, Agent, Now, "y").Of(Front, "y").Progress, "changed since");
        Check.Equal(Progress.ToDo, track.With(Front, Progress.ToDo, Person, Now, "x").Of(Front, "x").Progress, "a person can");

        var said = track.With(Front, Progress.Review, Agent, Now, "y").With(Front, Progress.InProgress, Agent, Now, "z");
        Check.True(said.IsValid, "it can be saved");
        Check.Equal((Progress.InProgress, false), said.Of(Front, "z"), "what an agent said about a later state");
        Check.Equal((Progress.Approved, false), said.Of(Front, "x"), "the approval holds again when its state is back");
        await Check.Throws<TrackingException>(() => Task.FromResult(said.With(Front, Progress.Review, Agent, Now, "x")), "and an agent still can't take it back");
        Check.Equal(Progress.ToDo, said.With(Front, Progress.ToDo, Person, Now, "z").Of(Front, "x").Progress, "but a person can");
    }

    private static Task Numbers()
    {
        var track = Track.Empty.Keep(Front, "v1", "x", " First ", Person, Now).Keep(new ShotName("s", "2"), "v2", "x", "", Person, Now).Keep(Front, "v3", "y", "", Agent, Now);
        Check.Equal("1 2", string.Join(' ', track.VersionsOf(Front).Select(version => version.Number)), "front");
        Check.Equal("First", track.Versions[0].Words, "words");
        Check.True(track.IsValid, "valid");
        return Task.CompletedTask;
    }

    private static Task OldPrints()
    {
        // The files are as the app wrote them on 2026-12-29 and the fingerprints are from its code then. Never change them to make this pass:
        // where they differ, people lose the approvals they gave.
        foreach (var (light, print) in new[]
        {
            ("""{"sunTurn":-70,"sunHeight":32,"sun":2.6,"warmth":5200,"softness":0.35,"link":{"mode":"Everything","names":[],"shadowsOfAll":false},"fill":0.08,"surroundTurn":0,"bounce":1,"behind":"Color","backdropColor":"17181a","floor":true,"floorColor":"2c2d30","floorShine":0.45,"bloom":0,"exposure":0,"exactColors":false}""", "55190c1b7af636fc7cc9f05500778a48"),
            ("{}", "4c2196962f0e712954ccd4335ab111d0"),
        })
        {
            var scene = Two with { Light = JsonSerializer.Deserialize<Lighting>(light, ShotStill.Json)! };
            Check.Equal(print, PrintOf(scene, "1"), "as it was approved");
        }

        return Task.CompletedTask;
    }

    private static Task Prints()
    {
        var print = PrintOf(Two, "1");
        void Same(string what, Scene scene) => Check.Equal(print, PrintOf(scene, "1"), what);
        void Other(string what, Scene scene) => Check.True(print != PrintOf(scene, "1"), what);
        Scene Change(Func<Shot, Shot> change) => Two with { Shots = Two.Shots.Select(shot => shot.Id == "1" ? change(shot) : shot).ToArray() };
        Same("words about it", Change(shot => shot with { Name = "Other", Action = "Runs", Dialogue = "Hi" }));
        Same("a new shot", Two with { Shots = [.. Two.Shots, new Shot("4", "More", Viewpoint.Default)] });
        Same("a hidden object", Two with { Pieces = [.. Two.Pieces, SceneTests.Shape("c") with { Hidden = true }] });
        Same("the name of an object", Two.With(piece => piece.Id == "a", piece => piece with { Name = "Teapot" }));
        Same("the order of objects", Two with { Pieces = Two.Pieces.Reverse().ToArray() });
        Same("another camera", Two with { View = Viewpoint.Default with { Turn = 3 }, OpenShot = "2", Playhead = 4 });
        Other("a moved object", Two.With(piece => piece.Id == "a", piece => piece with { Placement = piece.Placement with { Size = 2 } }));
        Other("a look", Two with { Look = new Look { Gloss = 0.2f } });
        Other("the light", Two with { Light = Two.Light with { Sun = 1 } });
        Check.Equal(PrintOf(Two, "1"), PrintOf(Two.With(piece => piece.Id == "l", piece => piece with { Lamp = piece.Lamp! with { Shine = Lamp.Unless(1, 1), Falloff = Lamp.Unless(Lamp.UsualFalloff, Lamp.UsualFalloff) } }), "1"), "a lamp that is set back to the usual");
        Other("a lamp's shadow", Two.With(piece => piece.Id == "l", piece => piece with { Lamp = piece.Lamp! with { Shadow = 0.5f } }));
        Other("a lamp", Two.With(piece => piece.Id == "l", piece => piece with { Lamp = piece.Lamp! with { Strength = 9 } }));
        Other("its view", Change(shot => shot with { View = shot.View with { Lens = 80 } }));
        Other("its length", Change(shot => shot with { Length = 10 }));
        Other("the color", Two with { Grade = new Grade { Contrast = 1.2f } });
        Other("a new object", Two with { Pieces = [.. Two.Pieces, SceneTests.Shape("c")] });
        return Task.CompletedTask;
    }

    private static Task OwnIsSame()
    {
        var shot = Two.Shots[0];
        var own = shot.WithOwnLight(Two, true).WithOwnLooks(Two, true).WithOwnGrade(Two, true).WithPlace("a", 0, Two.Pieces[0].Placement, false);
        Check.Equal(PrintOf(Two, "1"), PrintOf(Two with { Shots = [own, Two.Shots[1]] }, "1"), "own but equal");
        return Task.CompletedTask;
    }

    private static Task BringBack()
    {
        var before = Two;
        var kept = ShotStill.Of(before, before.Shots[0]);
        var after = before with
        {
            Pieces = [before.Pieces[0] with { Picture = new PictureName("w", "newer"), Look = new Look { Paint = "ff0000" } }, before.Pieces[2] with { Lamp = Lamp.Default with { Strength = 12 } }, SceneTests.Shape("c") with { Picture = new PictureName("w", "other") }],
            Light = before.Light with { Sun = 0.2f },
            Look = new Look { Metal = 1 },
            Shots = [before.Shots[0] with { Name = "Renamed", View = Viewpoint.Default with { Tilt = 60 } }, .. before.Shots.Skip(1)],
        };
        var back = Restore(after, "1", kept);
        Check.Equal(PrintOf(before, "1"), PrintOf(back, "1"), "the shot");
        Check.Equal(PrintOf(after, "2"), PrintOf(back, "2"), "another shot");
        Check.Equal("Renamed", back.Shots[0].Name, "its name");
        Check.Equal(5, back.Pieces.Count, "the changed and the deleted object as copies");
        Check.True(back.Pieces.Skip(3).All(piece => piece.Hidden), "which the scene doesn't show");

        var withPaths = before with { Pieces = before.Pieces.Select(piece => piece with { Prim = "/A/" + piece.Id }).ToArray() };
        var again = Restore(withPaths, "1", kept);
        Check.Equal(withPaths.Pieces.Count, again.Pieces.Count, "objects of a USD file aren't copied when nothing changed");

        var trimmed = after with { Shots = [after.Shots[0] with { Clip = new ShotClip("c", 48, 24), ClipSkip = 5 }, .. after.Shots.Skip(1)] };
        Check.Equal(5, Restore(trimmed, "1", kept).Shots[0].ClipSkip, "how a video that isn't shown was trimmed");
        return Task.CompletedTask;
    }

    /// <summary>Many scenes with many changes, always the same ones.</summary>
    private static Task BringBackAnything()
    {
        for (var seed = 0; seed < 1000; seed++)
        {
            var random = new Random(seed);
            var before = Enumerable.Range(0, random.Next(6)).Aggregate(Two, (scene, _) => AnyChange(scene, random));
            var kept = ShotStill.Of(before, before.Shots[0]);
            var after = Enumerable.Range(0, random.Next(8)).Aggregate(before, (scene, _) => AnyChange(scene, random));
            var back = Restore(after, "1", kept);
            Check.True(back.IsValid, $"valid {seed}");
            Check.Equal(ShotStill.Print(kept), PrintOf(back, "1"), $"the shot {seed}");
            foreach (var other in after.Shots.Skip(1))
            {
                Check.Equal(PrintOf(after, other.Id), PrintOf(back, other.Id), $"shot {other.Id} {seed}");
            }
        }

        return Task.CompletedTask;
    }

    private static Scene AnyChange(Scene scene, Random random)
    {
        var piece = scene.Pieces[random.Next(scene.Pieces.Count)];
        var shot = scene.Shots[random.Next(scene.Shots.Count - 1)];
        var place = piece.Placement with { Position = new Triple(random.Next(5), 0, random.Next(5)) };
        Scene Shots(Func<Shot, Shot> change) => scene with { Shots = scene.Shots.Select(other => other.Id == shot.Id ? change(other) : other).ToArray() };
        Scene Pieces(Func<Piece, Piece> change) => scene.With(other => other.Id == piece.Id, change);
        var seen = scene.In(shot, 0);
        return random.Next(16) switch
        {
            0 => Pieces(other => other with { Placement = place }),
            1 => Pieces(other => other with { Hidden = !other.Hidden }),
            2 => Pieces(other => other with { Look = new Look { Gloss = random.Next(3) * 0.3f } }),
            3 => piece.Lamp is null ? Pieces(other => other with { Picture = new PictureName("w", $"i{random.Next(3)}") }) : Pieces(other => other with { Lamp = other.Lamp! with { Strength = random.Next(5) } }),
            4 => scene.Pieces.Count > 2 ? scene with { Pieces = scene.Pieces.Where(other => other != piece).ToArray() } : scene,
            5 => scene with { Pieces = [.. scene.Pieces, SceneTests.Shape($"n{random.Next(100000)}", random.Next(2) == 0 ? "g" : null)] },
            6 => scene with { Light = scene.Light with { Sun = random.Next(4) } },
            7 => scene with { Look = new Look { Metal = random.Next(2) }, GroupLooks = new Dictionary<string, Look> { ["g"] = new() { Glow = random.Next(3) } } },
            8 => Shots(other => other.WithOwnLight(seen, random.Next(3) > 0)),
            9 => Shots(other => other.WithOwnLooks(seen, random.Next(3) > 0)),
            10 => Shots(other => other.WithOwnGrade(seen, random.Next(2) > 0)) with { Grade = new Grade { Contrast = 1 + (random.Next(3) * 0.1f) } },
            11 => Shots(other => other.WithPlace(piece.Id, random.Next(3) * 10, place, random.Next(4) == 0)),
            12 => Shots(other => other.WithView(random.Next(3) * 10, Viewpoint.Default with { Turn = random.Next(90) })),
            13 => scene with { Light = scene.Light with { Link = new LightLink { Mode = LinkMode.Except, Names = [piece.Id, "g"] } } },
            14 => Shots(other => other with { Shows = random.Next(3) == 0 ? ShotContent.Paper : ShotContent.Scene }),
            _ => scene with { Rules = random.Next(2) == 0 ? [] : [new LookRule("r", "a", new Look { Varnish = 1 })] },
        };
    }

    private static Task NoClutter()
    {
        var first = ShotStill.Of(Two, Two.Shots[0]);
        var changed = Two.With(piece => piece.Id == "a", piece => piece with { Picture = new PictureName("w", "newer") });
        var second = ShotStill.Of(changed, changed.Shots[0]);
        var scene = Restore(changed, "1", first);
        var size = scene.Pieces.Count;
        for (var round = 0; round < 3; round++)
        {
            scene = Restore(Restore(scene, "1", second), "1", first);
        }

        Check.Equal(size, scene.Pieces.Count, "objects");
        Check.Equal(PrintOf(Two, "1"), PrintOf(scene, "1"), "the shot");
        return Task.CompletedTask;
    }

    private static Task NoRoom()
    {
        var full = Two with { Pieces = Enumerable.Range(0, Scene.MostPieces).Select(index => SceneTests.Shape($"p{index}") with { Picture = new PictureName("w", $"{index}") }).ToArray() };
        Check.True(ShotStill.BringBack(full, "1", ShotStill.Of(Two, Two.Shots[0]), () => "n") is null, "no room");
        return Task.CompletedTask;
    }

    private static Task Uses()
    {
        var far = SceneTests.Shape("b") with { Picture = new PictureName("w", "far"), Placement = new Placement(new Triple(60, 0, 0), default, 1) };
        var hidden = SceneTests.Shape("c") with { Picture = new PictureName("w", "hidden"), Hidden = true };
        var scene = Two with { Pieces = [far, SceneTests.Shape("a") with { Picture = new PictureName("w", "near") }, hidden, LampPiece("l")] };
        Check.Equal("near True, far False", string.Join(", ", ShotUses.Of(scene, scene.Shots[0]).Select(use => $"{use.Picture.Image} {use.IsSeen}")), "scene");
        var around = scene with
        {
            Light = scene.Light with { Behind = Backdrop.Picture, BackdropPicture = new PictureName("w", "behind") },
            Pieces = [.. scene.Pieces, LampPiece("m") with { Lamp = Lamp.Default with { Picture = new PictureName("w", "thrown") } }, LampPiece("n") with { Lamp = Lamp.Default with { Strength = 0, Picture = new PictureName("w", "off") } }],
        };
        Check.Equal("behind far near thrown", string.Join(' ', ShotUses.Of(around, scene.Shots[0]).Select(use => use.Picture.Image).Order(StringComparer.Ordinal)), "the backdrop and what lamps shine with");
        around = around with { Shots = around.Shots.Select((shot, index) => index == 0 ? shot.WithOwnLight(around, true) : shot).ToArray() };
        var other = ShotUses.WithLights(around, picture => picture.Image == "far" ? picture : picture with { Image = picture.Image + "2" });
        Check.Equal("a: near, b: far, c: hidden", string.Join(", ", other.Pieces.Where(piece => piece.Picture is not null).OrderBy(piece => piece.Id, StringComparer.Ordinal).Select(piece => $"{piece.Id}: {piece.Picture!.Image}")), "objects keep theirs");
        Check.Equal("behind2 behind2 off2 off2 thrown2 thrown2", string.Join(' ', ShotUses.ByLights(other).Select(picture => picture.Image).Order(StringComparer.Ordinal)), "in the scene and in the shot with its own light");
        Check.True(other.IsValid, "valid");
        Check.Equal(0, ShotUses.Of(scene, scene.Shots[0] with { Shows = ShotContent.Paper }).Count, "paper");
        return Task.CompletedTask;
    }

    private static Task UsesOverTime()
    {
        var far = SceneTests.Shape("b") with { Picture = new PictureName("w", "far"), Placement = new Placement(new Triple(60, 0, 0), default, 1) };
        var scene = Two with { Pieces = [far] };
        var shot = scene.Shots[0].WithView(60, Viewpoint.Default with { Target = new Triple(60, 0.5f, 0) });
        Check.True(ShotUses.Of(scene, shot).Single().IsSeen, "at its end");
        return Task.CompletedTask;
    }

    private static Task Differences()
    {
        var before = ShotStill.Of(Two, Two.Shots[0]);
        Check.Equal(0, ShotChanges.Between(before, before).Count, "none");
        Says("another camera view", Two with { Shots = [Two.Shots[0] with { View = Viewpoint.Default with { Turn = 40 } }] });
        Says("another lens", Two with { Shots = [Two.Shots[0] with { View = Viewpoint.Default with { Lens = 90 } }] });
        Says("another main light", Two with { Light = Two.Light with { Sun = 0.1f } });
        Says("another color grading", Two with { Grade = new Grade { Contrast = 1.5f } });
        Says("new: c", Two with { Pieces = [.. Two.Pieces, SceneTests.Shape("c")] });
        Says("gone: b", Two with { Pieces = Two.Pieces.Where(piece => piece.Id != "b").ToArray() });
        Says("a: moved, another look", Two.With(piece => piece.Id == "a", piece => piece with { Placement = piece.Placement with { Size = 3 }, Look = new Look { Metal = 1 } }));
        Says("l: shines differently", Two.With(piece => piece.Id == "l", piece => piece with { Lamp = piece.Lamp! with { Falloff = 2 } }));
        Says("l: shines differently", Two.With(piece => piece.Id == "l", piece => piece with { Lamp = piece.Lamp! with { Strength = 9 } }));
        return Task.CompletedTask;

        void Says(string words, Scene after) => Check.Equal(words, string.Join("; ", ShotChanges.Between(before, ShotStill.Of(after, after.Shots[0]))), words);
    }

    private static NoteAnchor AtFrame => new() { Kind = NoteAnchor.Time, Item = "1", Scene = "s", Seconds = 0.5, Frame = 12, Area = new NoteArea(0.25, 0.75), Print = "x" };

    private static NoteAnchor OnPicture => new() { Kind = NoteAnchor.Point, Item = "image1", Area = NoteArea.Whole };

    private static NoteAnchor OnObject => new() { Kind = NoteAnchor.Spot, Item = "image1", X = 0.1, Y = -0.2, Z = 3, View = new NoteView(0.3, 0.2, 1), Scene = "s", Shot = "1", Piece = "a" };

    private static Track Noted => Track.Empty.AddNote("n1", AtFrame, "Front, frame 12", " The spout is \r\n too long ", Person, Now)
        .AddNote("n2", OnPicture, "A teapot", "Warmer", Agent, Now).AddNote("n3", OnObject, "Teapot in Front", "A crack here", Person, Now);

    private static Task Notes()
    {
        var track = Noted.Reply("n1", "r1", "Shortened it", Agent, Now.AddMinutes(1));
        var note = track.Notes["n1"];
        Check.Equal("The spout is \n too long", note.Opening.Text, "words");
        Check.Equal("Shortened it", note.Latest.Text, "reply");
        Check.Equal("1 2 3", string.Join(' ', track.Notes.Values.Select(other => other.Number)), "numbers");
        Check.Equal(Front, note.Anchor.OfShot!.Value, "its shot");
        Check.Equal(Front, track.Notes["n3"].Anchor.OfShot!.Value, "the shot in which an object was pointed at");
        Check.True(note.Anchor.OfImage is null && track.Notes["n3"].Anchor.OfImage == "image1", "its image");
        Check.True(track.IsValid, "valid");
        return Task.CompletedTask;
    }

    private static async Task NoteRights()
    {
        await Check.Throws<TrackingException>(() => Task.FromResult(Noted.Resolve("n1", true, Agent, Now)), "an agent");
        var done = Noted.Resolve("n1", true, Person, Now);
        Check.Equal("Someone", done.Notes["n1"].Resolved!.Name, "resolved");
        Check.True(done.Reply("n1", "r", "Thanks", Agent, Now).Notes["n1"].Resolved is not null, "an agent's reply doesn't open it");
        Check.True(done.Reply("n1", "r", "Not yet", Person, Now).Notes["n1"].Resolved is null, "a person's does");
        Check.True(done.Resolve("n1", false, Person, Now).Notes["n1"].Resolved is null, "open again");
    }

    private static async Task NoteAuthors()
    {
        var track = Noted.Reply("n1", "r1", "Done", Agent, Now);
        var other = Person with { Id = "q" };
        Check.True(track.Edit("n1", "n1", "Shorter", Person).Notes["n1"].Opening is { Text: "Shorter", Edited: true }, "their own");
        Check.True(!track.Edit("n1", "n1", "The spout is \n too long", Person).Notes["n1"].Opening.Edited, "the same words");
        await Check.Throws<TrackingException>(() => Task.FromResult(track.Edit("n1", "n1", "x", other)), "someone else's");
        await Check.Throws<TrackingException>(() => Task.FromResult(track.Delete("n1", "n1", other)), "deleting someone else's");
        await Check.Throws<TrackingException>(() => Task.FromResult(track.Delete("n1", "n1", Agent)), "an agent deleting a person's");
        var left = track.Delete("n1", "n1", Person);
        Check.Equal("Done", left.Notes["n1"].Opening.Text, "a reply stays");
        Check.True(left.IsValid, "valid");
        Check.True(!left.Delete("n1", "r1", Person).Notes.ContainsKey("n1"), "gone with the last message, which a person can delete though an agent wrote it");
        foreach (var text in new[] { "  ", new string('x', NoteMessage.LongestText + 1) })
        {
            await Check.Throws<TrackingException>(() => Task.FromResult(track.Reply("n1", "r2", text, Person, Now)), "words");
        }

        await Check.Throws<TrackingException>(() => Task.FromResult(track.Reply("gone", "r2", "x", Person, Now)), "a deleted note");
    }

    private static Task NoteFilters()
    {
        var track = Noted.Reply("n1", "r1", "Done", Agent, Now).Resolve("n3", true, Person, Now);
        Shows("n1 n2", new NoteFilter(), "open");
        Shows("n3", new NoteFilter { Resolved = true }, "resolved");
        Shows("n1 n2", new NoteFilter { Resolved = null, LastByAgent = true }, "an agent had the last word");
        Shows("n3", new NoteFilter { Resolved = null, LastByAgent = false }, "a person had");
        Shows("n1", new NoteFilter { Text = "SPOUT long" }, "words");
        Shows("n2", new NoteFilter { Text = "#2" }, "a number");
        return Task.CompletedTask;

        void Shows(string ids, NoteFilter filter, string what) => Check.Equal(ids, string.Join(' ', track.Notes.Values.Where(filter.Has).Select(note => note.Id)), what);
    }

    private static async Task NoteAnchors()
    {
        foreach (var anchor in new[]
        {
            AtFrame with { Kind = "cell" }, AtFrame with { Scene = null }, AtFrame with { Seconds = null }, AtFrame with { Seconds = double.NaN }, AtFrame with { Area = new NoteArea(2, 0) }, AtFrame with { Frame = -1 },
            AtFrame with { Item = new string('x', 65) }, OnPicture with { Area = null }, OnObject with { X = null }, OnObject with { Y = double.PositiveInfinity }, OnObject with { View = null }, OnObject with { View = new NoteView(0, 2, 1) },
        })
        {
            await Check.Throws<TrackingException>(() => Task.FromResult(Track.Empty.AddNote("n", anchor, string.Empty, "x", Person, Now)), anchor.ToString());
        }
    }

    /// <summary>The names and units that its thread.ts asks for.</summary>
    private static Task FireMossForm() => InFolder(async folder =>
    {
        var store = new TrackStore(folder);
        var track = Noted.Resolve("n3", true, Person, Now);
        await store.SaveAsync("p", track, CancellationToken.None);
        using var json = System.Text.Json.JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(store.FolderOf("p"), "track.json")));
        var notes = json.RootElement.GetProperty("track").GetProperty("comments");
        var note = notes.GetProperty("n1");
        Check.Equal("time 1 0.5 0.25 0.75 0 0", Values(note.GetProperty("anchor"), "kind", "item", "time") + " " + Values(note.GetProperty("anchor").GetProperty("area"), "x", "y", "w", "h"), "a frame");
        Check.Equal("0 0", Values(note.GetProperty("place"), "x", "y"), "place");
        Check.Equal("Front, frame 12", note.GetProperty("about").GetString()!, "about");
        Check.Equal("n1 p Someone #ffb224 86400000 False False", Values(note.GetProperty("messages")[0], "id", "by", "name", "color", "at", "edited", "deleted"), "message");
        Check.Equal("spot 0.1 -0.2 3", Values(notes.GetProperty("n3").GetProperty("anchor"), "kind", "x", "y", "z"), "an object");
        Check.Equal("0.3 0.2 1", Values(notes.GetProperty("n3").GetProperty("anchor").GetProperty("view"), "yaw", "pitch", "distance"), "its view");
        Check.Equal("Someone 86400000", Values(notes.GetProperty("n3").GetProperty("resolved"), "name", "at"), "resolved");
        var again = (await store.LoadAsync("p", CancellationToken.None))!;
        Check.Equal(track.Notes["n3"].Anchor, again.Notes["n3"].Anchor, "read again");
        Check.Equal(track.Notes["n1"].Opening, again.Notes["n1"].Opening, "read again");

        static string Values(System.Text.Json.JsonElement element, params string[] names) => string.Join(' ', names.Select(name => element.GetProperty(name).ToString()));
    });

    private static Task AssetKeys() => InFolder(async folder =>
    {
        var store = new GalleryStore(folder);
        var wall = await store.CreateWallAsync("a teapot", CancellationToken.None);
        wall.Add(Samples.Image(1));
        wall.Add(Samples.Image(2) with { Change = new PictureChange("image1", "red") });
        wall.Add(Samples.Image(3) with { Change = new PictureChange("image2", "blue") });
        wall.Add(Samples.Image(4));
        Check.Equal("image1 image1 image1 image4", string.Join(' ', wall.Images.Select(ShotUses.KeyOf)), "keys");
        wall.Add(Samples.Image(5) with { Change = new PictureChange("image3", "green") { First = "image1" } });
        wall.Remove("image1");
        Check.Equal("image1", ShotUses.KeyOf(wall.Find("image2")!), "after the first was deleted");
        wall.Remove("image3");
        Check.Equal("image1", ShotUses.KeyOf(wall.Find("image5")!), "after one between was deleted");
        Check.True(ShotUses.PrintOf(wall.Images[0]) != ShotUses.PrintOf(wall.Images[0] with { Shape = Samples.Shape("x.glb") }), "a new 3D model is something else");
    });

    private static Task Restart() => InFolder(async folder =>
    {
        var store = new TrackStore(folder);
        Check.Equal(0, (await store.LoadAsync("p", CancellationToken.None))!.Versions.Count, "nothing yet");
        var alone = ShotStill.Of(Two, Two.Shots[0]);
        var track = Track.Empty.Keep(Front, "v1", ShotStill.Print(alone), "Start", Person, Now).With(Front, Progress.Approved, Person, Now, ShotStill.Print(alone)).WithAsset("a", Progress.Review, Agent, Now, "i");
        await store.SaveVersionAsync("p", "v1", alone, CancellationToken.None);
        await store.SaveAsync("p", track, CancellationToken.None);
        var again = (await new TrackStore(folder).LoadAsync("p", CancellationToken.None))!;
        Check.Equal(track.Versions[0], again.Versions[0], "version");
        Check.Equal(track.Shots["s/1"], again.Shots["s/1"], "status");
        Check.Equal(track.Assets["a"], again.Assets["a"], "asset");
        Check.Equal(track.Versions[0].Print, ShotStill.Print((await store.LoadVersionAsync("p", "v1", CancellationToken.None))!), "what it shows");
        Check.True(await store.LoadVersionAsync("p", "v2", CancellationToken.None) is null, "a version that isn't there");
    });

    private static Task Unreadable() => InFolder(async folder =>
    {
        var store = new TrackStore(folder);
        Directory.CreateDirectory(store.FolderOf("p"));
        foreach (var content in new[] { "{", "{}", """{"schemaVersion":2,"track":{}}""", """{"schemaVersion":1,"track":{"shots":{"s/1":{"progress":"Approved","by":{"id":"a","name":"x","color":"ffffff","isAgent":true},"at":"2026-01-01T00:00:00Z","of":"x"}}}}""" })
        {
            var path = Path.Combine(store.FolderOf("p"), "track.json");
            await File.WriteAllTextAsync(path, content);
            Check.True(await store.LoadAsync("p", CancellationToken.None) is null, content);
            Check.Equal(content, await File.ReadAllTextAsync(path), "left alone");
        }
    });

    private static async Task InFolder(Func<string, Task> test)
    {
        var folder = Samples.TemporaryDirectory();
        try
        {
            await test(folder);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private static Scene Restore(Scene scene, string shot, Scene kept)
    {
        var count = 0;
        return ShotStill.BringBack(scene, shot, kept, () => $"copy{scene.Pieces.Count}-{count++}")!;
    }
}
