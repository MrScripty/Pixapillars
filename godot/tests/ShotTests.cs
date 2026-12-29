using Pixapillars.Grading;
using Pixapillars.Scenes;
using Pixapillars.Tracking;

namespace Pixapillars.Tests;

/// <summary>Lamps, light linking, look rules and shots.</summary>
public static class ShotTests
{
    public static IEnumerable<(string, Func<Task>)> All =>
    [
        ("a rule finds the words of an object", RuleWords),
        ("a rule can have several conditions, all or any of which must be met", RuleConditions),
        ("rules change lights without changing what is set on them", RulesLight),
        ("rules from before keep their written form and fingerprint", OldRules),
        ("a rule comes between an object's own look and its group's", RuleCascade),
        ("a new object follows the rules at once", RuleForNewObject),
        ("a light falls only on what it is linked to", Links),
        ("lights with the same link share a layer", SharesLayers),
        ("too many different links are noticed", TooManyLinks),
        ("a lamp is turned to what it is aimed at", Aims),
        ("a shot without anything of its own changes the scene", SharedShot),
        ("a shot with its own light leaves the others alone", OwnLight),
        ("a lamp added in a shot with its own light is off elsewhere", OwnLamp),
        ("a shot with its own looks leaves the others alone", OwnLooks),
        ("a shot with its own color leaves the others alone", OwnColor),
        ("undo leaves the shot open unless it takes the shot back", UndoInShot),
        ("a file name can't lead to another folder", FileNames),
    ];

    private static Scene Two => new("s", "Courtyard", DateTimeOffset.UnixEpoch)
    {
        Pieces = [SceneTests.Shape("a", "g"), SceneTests.Shape("b"), LampPiece("l", Lamp.Default)],
        Shots = [new Shot("1", "Front", Viewpoint.Default), new Shot("2", "Side", Viewpoint.Default with { Turn = 90 })],
    };

    private static Piece LampPiece(string id, Lamp lamp) =>
        new(id, id, PieceKind.Lamp, new Placement(new Triple(0, 1, 0), default, 0.1f)) { Lamp = lamp };

    private static Task RuleWords()
    {
        var text = new PieceText("Props 12", "Kitchen", "a cracked blue teapot, isolated on white", ["ceramic"]);
        foreach (var words in new[] { "teapot", "Blue TEAPOT", "kettle, teapot", "props", "kitch", "ceramic", "12" })
        {
            Check.True(Rule(words).Matches(text), words);
        }

        foreach (var words in new[] { "pot", "blue kettle", "", " , ", "red teapot" })
        {
            Check.True(!Rule(words).Matches(text), $"not {words}");
        }

        Check.True(!(Rule("teapot") with { Where = RuleField.Name }).Matches(text), "elsewhere only");
        Check.True((Rule("ceramic") with { Where = RuleField.Labels }).Matches(text), "label");
        Check.True(!(Rule("teapot") with { IsOff = true }).Matches(text), "off");
        return Task.CompletedTask;

        static LookRule Rule(string words) => new("r", words, Look.Unset);
    }

    private static Task RuleConditions()
    {
        var teapot = new PieceText("Old teapot", "Kitchen", null, ["ceramic"]) { Kind = "3D model object" };
        var picture = new PieceText("Teapot sketch", "Drawings") { Kind = "image object" };
        var rule = new LookRule("r", "teapot", Look.Unset).With([new RuleTest("teapot"), new RuleTest("model", RuleField.Kind)]);
        Check.Equal((true, false), (rule.Matches(teapot), rule.Matches(picture)), "all");
        Check.Equal((true, true), With(rule with { TakesAny = true }), "any");
        Check.Equal((false, true), With(rule.With([new RuleTest("teapot"), new RuleTest("kitchen", RuleField.Group, true)])), "not");
        Check.Equal((true, false), With(rule.With([new RuleTest("sketch", RuleField.Name, true)])), "only a not");
        Check.Equal((true, true), With(rule.With([new RuleTest("teapot"), new RuleTest(" , ")])), "empty ones are passed over");
        Check.Equal((false, false), With(rule.With([new RuleTest(string.Empty, IsNot: true)])), "nothing asked, nothing found");
        Check.True(!rule.With([new RuleTest("model")]).Matches(teapot), "the kind must be asked for");
        Check.Equal("teapot and not kitchen", rule.With([new RuleTest("teapot"), new RuleTest("kitchen", RuleField.Group, true)]).Title, "title");
        Check.True(rule.With([.. Enumerable.Repeat(new RuleTest("a"), LookRule.MostTests)]).IsValid, "most");
        Check.True(!rule.With([.. Enumerable.Repeat(new RuleTest("a"), LookRule.MostTests + 1)]).IsValid, "too many");
        Check.Equal(rule, rule.With([.. rule.Tests]), "same tests, same rule");
        return Task.CompletedTask;

        (bool, bool) With(LookRule rule) => (rule.Matches(teapot), rule.Matches(picture));
    }

    private static Task RulesLight()
    {
        var spot = LampPiece("Rim left", Lamp.Of(LampKind.Spot) with { Strength = 2, Color = "ffffff" });
        var other = LampPiece("Rim right", Lamp.Of(LampKind.Panel) with { Strength = 30, Color = "ffffff", Shadow = 0.5f });
        var key = LampPiece("Key", Lamp.Of(LampKind.Spot) with { Strength = 2 });
        var scene = Two with
        {
            Pieces = [.. Two.Pieces, spot, other, key],
            Light = Two.Light with { Sun = 1 },
            Rules =
            [
                new LookRule("1", "left", Look.Unset) { Light = new LightChange { Brightness = 3 } },
                new LookRule("2", "rim", Look.Unset) { Light = new LightChange { Brightness = 2, Color = "ff0000", Shadow = 0, Falloff = Lamp.UsualFalloff } },
                new LookRule("3", "main", Look.Unset) { Where = RuleField.Kind, Light = new LightChange { TurnsOff = true } },
                new LookRule("4", "a", new Look { Gloss = 0.5f }),
            ],
        };
        Check.True(scene.IsValid, "valid");
        var lit = scene.Lit();
        Check.Equal((6f, "ff0000", 0f), Of("Rim left"), "the first rule that sets something wins, and the rest is filled in");
        Check.Equal((60f, "ff0000", 0.5f), Of("Rim right"), "what is set on the lamp wins");
        Check.True(lit.Find("Rim left")!.Lamp!.Falloff is null, "the usual isn't written");
        Check.True(ReferenceEquals(key, lit.Find("Key")), "others are left alone");
        Check.Equal(0f, lit.Light.Sun, "main light");
        Check.Equal("Rim left, Rim right", string.Join(", ", scene.About(scene.Rules[1]).Select(piece => piece.Name)), "lamps only");
        Check.Equal(2f, scene.Find("Rim left")!.Lamp!.Strength, "the scene stays as it is");
        Check.True(!(scene with { Rules = [new LookRule("1", "a", Look.Unset) { Light = new LightChange { Brightness = 5 } }] }).IsValid, "too bright");

        // A mix counts from the lamp itself, since the rule is asked again afterwards.
        var notes = MixNotes.Of(scene);
        Check.Equal("4, 2, 30, 2", string.Join(", ", notes.Lights.Where(light => light.Lamp is not null).Select(light => $"{light.Strength:0.#}")), "notes");
        var (mixed, count, _) = notes.Apply(scene, LightMix.Usual.With("Rim left", _ => new LightGain(0.5f, LightGain.White, false)), new HashSet<string>());
        Check.Equal((1, 3f), (count, mixed.Lit().Find("Rim left")!.Lamp!.Strength), "half of what was seen");
        return Task.CompletedTask;

        (float, string, float?) Of(string name) => lit.Find(name)!.Lamp is { } lamp ? (lamp.Strength, lamp.Color, lamp.Shadow) : default;
    }

    private static Task OldRules()
    {
        // Taken from the version before rules had more than one condition.
        var scene = Two with { Rules = [new LookRule("r", "a, b c", new Look { Gloss = 0.25f }) { Where = RuleField.Name }, new LookRule("s", "b", Look.Unset) { IsOff = true }] };
        Check.Equal("414cc2db7fb02b2da447880587cdc974", ShotStill.Print(scene, scene.Shots[0]), "an approved shot stays approved");
        return Task.CompletedTask;
    }

    private static Task RuleCascade()
    {
        var scene = Two with
        {
            Look = new Look { Paint = "000001" },
            Rules = [new LookRule("1", "a", new Look { Gloss = 0.1f }), new LookRule("2", "a", new Look { Gloss = 0.2f, Metal = 0.2f, Varnish = 0.2f })],
        };
        scene = scene.WithGroupLook("g", new Look { Varnish = 0.3f, Glow = 0.3f }).With(piece => piece.Id == "a", piece => piece with { Look = new Look { Metal = 0.4f } });
        Check.Equal(
            new Look { Paint = "000001", Gloss = 0.1f, Metal = 0.4f, Varnish = 0.2f, Glow = 0.3f },
            scene.LookOf(scene.Find("a")!),
            "own, first rule, second rule, group, everything");
        return Task.CompletedTask;
    }

    private static Task RuleForNewObject()
    {
        var glaze = new Look { Varnish = 1 };
        var scene = Two with { Rules = [new LookRule("1", "teapot", glaze)] };
        scene = scene with { Pieces = [.. scene.Pieces, SceneTests.Shape("new")] };
        PieceText TextOf(Piece piece) => new(piece.Name, Prompt: piece.Id == "new" ? "a teapot" : "a chair");
        Check.Equal(glaze, scene.LookOf(scene.Find("new")!, TextOf), "teapot");
        Check.Equal(Look.Unset, scene.LookOf(scene.Find("b")!, TextOf), "chair");
        return Task.CompletedTask;
    }

    private static Task Links()
    {
        var only = new LightLink { Mode = LinkMode.Only, Names = ["g"] };
        var except = new LightLink { Mode = LinkMode.Except, Names = ["b"], ShadowsOfAll = true };
        var scene = Two with { Light = new Lighting { Link = except } };
        scene = scene.With(piece => piece.Id == "l", piece => piece with { Lamp = piece.Lamp! with { Link = only } });
        var layers = new LightLayers(scene);
        Check.True(Meet(only, "a") && !Meet(only, "b"), "only the group");
        Check.True(Meet(except, "a") && !Meet(except, "b"), "all but one");
        Check.True(Meet(LightLink.Everything, "a") && Meet(LightLink.Everything, "b"), "everything");
        Check.True((layers.LitBy(only) & layers.OfFloor()) == 0 && (layers.LitBy(except) & layers.OfFloor()) != 0, "floor");
        Check.Equal((layers.LitBy(only), LightLayers.All), (layers.ShadowsIn(only), layers.ShadowsIn(except)), "shadows");
        return Task.CompletedTask;

        bool Meet(LightLink link, string id) => (layers.LitBy(link) & layers.Of(scene.Find(id)!)) != 0;
    }

    private static Task SharesLayers()
    {
        var link = new LightLink { Mode = LinkMode.Only, Names = ["a", "b"] };
        var scene = Two with { Pieces = [.. Two.Pieces, LampPiece("m", Lamp.Default with { Link = link }), LampPiece("n", Lamp.Default with { Link = link with { Names = ["b", "a"] } })] };
        var layers = new LightLayers(scene);
        Check.Equal(layers.LitBy(scene.Find("m")!.Lamp!.Link), layers.LitBy(scene.Find("n")!.Lamp!.Link), "same link");
        return Task.CompletedTask;
    }

    private static Task TooManyLinks()
    {
        Scene With(int count) => Two with
        {
            Pieces = Enumerable.Range(0, count).Select(index => LampPiece($"{index}", Lamp.Default with { Link = new LightLink { Mode = LinkMode.Only, Names = [$"{index}"] } })).ToArray(),
        };
        Check.True(!LightLayers.AreTooMany(With(LightLayers.MostLinks)), "fits");
        Check.True(LightLayers.AreTooMany(With(LightLayers.MostLinks + 1)), "doesn't");
        var layers = new LightLayers(With(LightLayers.MostLinks));
        Check.Equal(1u << 19, layers.LitBy(new LightLink { Mode = LinkMode.Only, Names = ["18"] }), "the last of 20 layers");
        return Task.CompletedTask;
    }

    private static Task Aims()
    {
        foreach (var (from, to) in new[]
        {
            (new Triple(0, 2, 0), new Triple(0, 0, 0)), (new Triple(2, 2, 1), new Triple(0, 0.5f, 0)),
            (new Triple(-3, 1, 2), new Triple(1, 1, 1)), (new Triple(0, 0, 0), new Triple(0, 5, 0)),
        })
        {
            var (x, y, z) = (to.X - from.X, to.Y - from.Y, to.Z - from.Z);
            var length = MathF.Sqrt((x * x) + (y * y) + (z * z));
            var direction = Aim.Direction(Aim.From(from, to));
            Check.True(
                MathF.Abs(direction.X - (x / length)) < 1e-4f && MathF.Abs(direction.Y - (y / length)) < 1e-4f && MathF.Abs(direction.Z - (z / length)) < 1e-4f,
                $"{from} to {to} went {direction}");
        }

        Check.Equal(default, Aim.From(default, default), "nowhere to aim at");
        return Task.CompletedTask;
    }

    private static Task SharedShot()
    {
        var scene = (Two with { OpenShot = "1" }).Edit(scene => scene with { Light = scene.Light with { Sun = 5 } });
        Check.Equal(5, scene.Light.Sun, "in the scene");
        Check.True(scene.Shots.SequenceEqual(Two.Shots) || scene.Shots.All(shot => shot.Light is null), "not in the shot");
        Check.Equal(5, scene.In(scene.Shots[1]).Light.Sun, "in the other shot");
        return Task.CompletedTask;
    }

    private static Scene Owning(Func<Shot, Scene, Shot> own)
    {
        var scene = Two with { OpenShot = "1" };
        return scene with { Shots = [own(scene.Shots[0], scene.Seen), scene.Shots[1]] };
    }

    private static Task OwnLight()
    {
        var scene = Owning((shot, seen) => shot.WithOwnLight(seen, true));
        scene = scene.Edit(scene => scene with { Light = scene.Light with { Sun = 5 } });
        scene = scene.Edit(scene => scene.With(piece => piece.Id == "l", piece => piece with { Lamp = piece.Lamp! with { Strength = 9 }, Hidden = true }));
        scene = scene.Edit(scene => scene with { Look = new Look { Metal = 1 } });
        Check.True(scene.IsValid, "valid");
        Check.Equal((5f, 9f, true), Light(scene.Seen), "here");
        Check.Equal((new Lighting().Sun, Lamp.Default.Strength, false), Light(scene.In(scene.Shots[1])), "elsewhere");
        Check.Equal((new Lighting().Sun, Lamp.Default.Strength, false), Light(scene with { OpenShot = null }), "without a shot");
        Check.Equal(1f, scene.In(scene.Shots[1]).Look.Metal, "looks are still shared");
        Check.Equal(90f, scene.In(scene.Shots[1]).View.Turn, "seen from there");
        return Task.CompletedTask;

        static (float, float, bool) Light(Scene scene) => (scene.Light.Sun, scene.Find("l")!.Lamp!.Strength, scene.Find("l")!.Hidden);
    }

    private static Task OwnLamp()
    {
        var scene = Owning((shot, seen) => shot.WithOwnLight(seen, true)).Edit(scene => scene with { Pieces = [.. scene.Pieces, LampPiece("new", Lamp.Default)] });
        Check.Equal((false, true), (scene.Seen.Find("new")!.Hidden, scene.In(scene.Shots[1]).Find("new")!.Hidden), "on here, off there");
        scene = scene.Edit(scene => scene with { Pieces = scene.Pieces.Where(piece => piece.Id != "new").ToArray() });
        Check.True(scene.Find("new") is null && scene.Seen.Find("new") is null && scene.IsValid, "taken out everywhere");
        return Task.CompletedTask;
    }

    private static Task OwnLooks()
    {
        var gold = new Look { Metal = 1 };
        var scene = Owning((shot, seen) => shot.WithOwnLooks(seen, true));
        scene = scene.Edit(scene => scene.With(piece => piece.Id == "a", piece => piece with { Look = gold }));
        scene = scene.Edit(scene => scene with { Rules = [new LookRule("r", "b", gold)] });
        scene = scene.Edit(scene => scene.With(piece => piece.Id == "a", piece => piece with { Placement = piece.Placement with { Size = 3 } }));
        var other = scene.In(scene.Shots[1]);
        Check.Equal((gold, gold), (scene.Seen.LookOf(scene.Seen.Find("a")!), scene.Seen.LookOf(scene.Seen.Find("b")!)), "here");
        Check.Equal((Look.Unset, Look.Unset), (other.LookOf(other.Find("a")!), other.LookOf(other.Find("b")!)), "elsewhere");
        Check.Equal(3f, other.Find("a")!.Placement.Size, "where things stand is shared");
        return Task.CompletedTask;
    }

    private static Task OwnColor()
    {
        var scene = Owning((shot, seen) => shot.WithOwnGrade(seen, true)).Edit(scene => scene with { Grade = new Grade { Contrast = 2 } });
        Check.Equal((2f, 1f), (scene.Seen.Grade.Contrast, scene.In(scene.Shots[1]).Grade.Contrast), "contrast");
        scene = scene with { Shots = [scene.Shots[0].WithOwnGrade(scene.Seen, false), scene.Shots[1]] };
        Check.Equal(1f, scene.Seen.Grade.Contrast, "that of the scene again");
        return Task.CompletedTask;
    }

    private static Task UndoInShot()
    {
        var draft = new SceneDraft(Two with { Shots = [] });
        draft.Change(scene => scene with { Shots = Two.Shots });
        draft.Enter(Two.Shots[1]);
        draft.Change(scene => scene with { Look = new Look { Metal = 1 } });
        Check.True(draft.Undo() && draft.Scene is { OpenShot: "2", View.Turn: 90 }, "still open");
        Check.True(draft.Undo() && draft.Scene is { OpenShot: null, IsValid: true }, "gone with the shot");
        Check.True(draft.Redo() && draft.Scene.Shots.Count == 2, "back");
        return Task.CompletedTask;
    }

    private static Task FileNames()
    {
        Check.True(Sound.IsFileName("Old hall 2k.hdr"), "a file");
        foreach (var name in new[] { "", "..", "../a.hdr", "a/b.hdr", "a\\b.hdr", ".hidden", "c:x", "a\nb" })
        {
            Check.True(!Sound.IsFileName(name), name);
        }

        Check.True(!(new Lighting { Behind = Backdrop.Surround }).IsValid, "nothing to show behind");
        return Task.CompletedTask;
    }
}
