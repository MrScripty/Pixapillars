using System.Numerics;
using System.Text;
using System.Text.Json.Nodes;
using Pixapillars.Generation;
using Pixapillars.Library;
using Pixapillars.Pumas;
using Pixapillars.Scenes;

namespace Pixapillars.Tests;

/// <summary>Assets that are painted in a scene and made in their place.</summary>
public static class GuideTests
{
    private const float Wide = 16 / 9f;
    private static readonly Viewpoint View = Viewpoint.Default;

    public static IEnumerable<(string, Func<Task>)> All =>
    [
        ("a part of a sheet is drawn as on the whole", DrawsWindow),
        ("a painted shape is found with a little room", FitsShape),
        ("a sheet fills the picture at any distance", FillsPicture),
        ("showing another part of a sheet leaves it in place", Reframes),
        ("sliding along the view looks the same", Slides),
        ("a ray finds the painted place on a turned sheet", MeetsSheet),
        ("the scene behind an asset is printed straight", PrintsBehind),
        ("a version stands where it was made for, at every key", ShowsVersion),
        ("what was cut out by hand returns with its version", KeepsCuts),
        ("painting shows until there is a picture", Paints),
        ("a picture that arrives is there in every undo step", ArrivesEverywhere),
        ("pictures of assets keep to sizes the model takes", PlansSize),
        ("a model is told the shape, the style and the view", SaysView),
        ("a mask is sent only to models that take one", SendsMask),
        ("assets and their versions are saved and read", SavesAssets),
    ];

    private static BrushStroke Stroke(float size, params (float X, float Y)[] points) =>
        new(true, size, false, points.Skip(1).Aggregate(StrokePath.From(points[0].X, points[0].Y), (path, point) => path.To(point.X, point.Y)));

    private static Scene With(IReadOnlyList<BrushStroke> strokes, float depth = 4)
    {
        var shown = Guiding.Fit(strokes, Wide)!.Value;
        return new Scene("s", "Yard", default)
        {
            Pieces = [new Piece("a", "Pot", PieceKind.Picture, Guiding.OnSheet(View, Wide, depth, shown)) { Block = new Block("k", "e5484d", Wide, shown) { Prompt = "a pot", Strokes = strokes } }],
        };
    }

    /// <summary>Where a place of the scene is in the picture, in fractions from the top left.</summary>
    private static Vector2 Seen(Vector3 place, Viewpoint view)
    {
        var turn = Guiding.FacingOf(view);
        var spin = Quaternion.CreateFromYawPitchRoll(turn.Y * MathF.PI / 180, turn.X * MathF.PI / 180, 0);
        var point = Vector3.Transform(place - Guiding.EyeOf(view), Quaternion.Conjugate(spin));
        var tall = MathF.Tan(view.FieldOfView * MathF.PI / 360);
        return new Vector2(0.5f + (point.X / -point.Z / tall / Wide / 2), 0.5f - (point.Y / -point.Z / tall / 2));
    }

    /// <summary>Where a place of the sheet is in the scene.</summary>
    private static Vector3 OnSheet(Placement placement, Block block, float x, float y) =>
        Guiding.PointAt(placement, block.ShownAspect, (x - block.Shown.Left) / block.Shown.Width, (y - block.Shown.Top) / block.Shown.Height);

    private static void Near(Vector3 expected, Vector3 actual, string what) => Check.True(Vector3.Distance(expected, actual) < 0.002f, $"{what}: {actual} instead of {expected}");

    private static Task DrawsWindow()
    {
        BrushStroke[] strokes = [Stroke(0.05f, (0.3f, 0.4f), (0.6f, 0.5f)), Stroke(0.03f, (0.45f, 0.45f)) with { Keeps = false }];
        var whole = Guiding.Matte(strokes, Bounds.All, 640, 360);
        var part = Guiding.Matte(strokes, new Bounds(0.25f, 0.25f, 0.75f, 0.75f), 320, 180);
        var differ = Enumerable.Range(0, 180).Sum(y => Enumerable.Range(0, 320).Count(x => Math.Abs(part.Values[(y * 320) + x] - whole.Values[((y + 90) * 640) + x + 160]) > 2));
        Check.True(differ < 20 && part.Values.Contains((byte)255), $"{differ} pixels differ");
        return Task.CompletedTask;
    }

    private static Task FitsShape()
    {
        var bounds = Guiding.Fit([Stroke(0.05f, (0.5f, 0.5f), (0.6f, 0.5f))], Wide)!.Value;
        Check.True(bounds.Left is < 0.45f and > 0.44f && bounds.Right is > 0.65f and < 0.66f, $"across {bounds}");
        Check.True(bounds.Top is < 0.411f and > 0.40f && bounds.Bottom is > 0.589f and < 0.60f, $"down {bounds}");
        Check.True(Guiding.Fit([Stroke(0.05f, (0.5f, 0.5f)), Stroke(0.2f, (0.5f, 0.5f)) with { Keeps = false }], Wide) is null, "all taken away");
        Check.True(Guiding.Fit([Stroke(0.05f, (1.2f, 0.5f))], Wide) is { Left: > 1 }, "beside the picture");
        var foot = Guiding.Foot([Stroke(0.05f, (0.5f, 0.3f), (0.7f, 0.6f))], Wide)!.Value;
        Check.True(MathF.Abs(foot.X - 0.7f) < 0.01f && MathF.Abs(foot.Y - (0.6f + (0.05f * Wide))) < 0.01f, $"foot {foot}");
        return Task.CompletedTask;
    }

    private static Task FillsPicture()
    {
        foreach (var depth in new[] { 1f, 4, 30 })
        {
            var placement = Guiding.OnSheet(View, Wide, depth, Bounds.All);
            var (left, right) = (Seen(Guiding.PointAt(placement, Wide, 0, 0), View), Seen(Guiding.PointAt(placement, Wide, 1, 1), View));
            Check.True(left.Length() < 1e-3f && (right - Vector2.One).Length() < 1e-3f, $"at {depth}: {left} {right}");
        }

        return Task.CompletedTask;
    }

    private static Task Reframes()
    {
        var shown = new Bounds(0.2f, 0.3f, 0.5f, 0.9f);
        var placement = Guiding.OnSheet(View, Wide, 4, shown) with { Turn = new Triple(20, 70, 5), Stretch = new Triple(1.5f, 0.8f, 1) };
        var before = new Block("k", "e5484d", Wide, shown);
        var after = before with { Shown = new Bounds(-0.1f, 0.1f, 0.9f, 0.6f) };
        var next = Guiding.Reframe(placement, Wide, before.Shown, after.Shown);
        foreach (var (x, y) in new[] { (0.2f, 0.3f), (0.7f, 0.1f), (0, 1) })
        {
            Near(OnSheet(placement, before, x, y), OnSheet(next, after, x, y), $"{x} {y}");
        }

        return Task.CompletedTask;
    }

    private static Task Slides()
    {
        var scene = With([Stroke(0.05f, (0.3f, 0.6f), (0.4f, 0.7f))]);
        var (placement, block) = (scene.Pieces[0].Placement, scene.Pieces[0].Block!);
        var huge = new Placement(new Triple(0, 0, 0), default, 900);
        Check.True(Math.Abs(Guiding.Slide(huge, 1, new Vector3(0, 0, 10), 1.01f).Size - 909) < 0.1f && huge.SizedBy(0.5f) == 450, "what a file made larger than usual doesn't jump");
        Check.Equal(Placement.Largest, (huge with { Size = 150 }).SizedBy(2), "what is set by hand ends there");
        var far = Guiding.Slide(placement, block.ShownAspect, Guiding.EyeOf(View), 2.5f);
        Check.True(MathF.Abs((far.Size / placement.Size) - 2.5f) < 1e-3f, "larger");
        foreach (var (x, y) in new[] { (0f, 0f), (1, 0.3f) })
        {
            var away = Seen(Guiding.PointAt(placement, block.ShownAspect, x, y), View) - Seen(Guiding.PointAt(far, block.ShownAspect, x, y), View);
            Check.True(away.Length() < 1e-3f, $"seen elsewhere by {away}");
        }

        return Task.CompletedTask;
    }

    private static Task MeetsSheet()
    {
        var scene = With([Stroke(0.05f, (0.3f, 0.6f), (0.4f, 0.7f))]);
        var block = scene.Pieces[0].Block!;
        var placement = scene.Pieces[0].Placement with { Turn = new Triple(10, 60, 0), Stretch = new Triple(1, 2, 1) };
        var eye = Guiding.EyeOf(View);
        var met = Guiding.Meet(placement, block, eye, OnSheet(placement, block, 0.35f, 0.55f) - eye);
        Check.True(met is { } place && MathF.Abs(place.X - 0.35f) < 1e-3f && MathF.Abs(place.Y - 0.55f) < 1e-3f, $"{met}");
        Check.True(Guiding.Meet(placement, block, eye, eye - OnSheet(placement, block, 0.35f, 0.55f)) is null, "behind the camera");
        return Task.CompletedTask;
    }

    private static Task PrintsBehind()
    {
        // A picture whose red grows to the right and whose green grows downwards says where each pixel came from.
        const int Width = 320, Height = 180;
        var rgb = new byte[Width * Height * 3];
        for (var at = 0; at < Width * Height; at++)
        {
            (rgb[at * 3], rgb[(at * 3) + 1]) = ((byte)(at % Width * 255 / (Width - 1)), (byte)(at / Width * 255 / (Height - 1)));
        }

        var scene = With([Stroke(0.05f, (0.4f, 0.4f), (0.6f, 0.6f))]);
        var block = scene.Pieces[0].Block!;
        foreach (var turn in new[] { scene.Pieces[0].Placement.Turn, new Triple(0, 50, 0) })
        {
            var placement = scene.Pieces[0].Placement with { Turn = turn };
            var window = new Bounds(0.35f, 0.35f, 0.65f, 0.65f);
            var print = Guiding.Behind(rgb, (Width, Height), View, Wide, placement, block, window, (30, 20));
            foreach (var (x, y) in new[] { (2, 3), (15, 10), (28, 17) })
            {
                var (sheetX, sheetY) = window.At((x + 0.5f) / 30, (y + 0.5f) / 20);
                var from = Seen(OnSheet(placement, block, sheetX, sheetY), View) * 255;
                var at = ((y * 30) + x) * 3;
                Check.True(MathF.Abs(print[at] - from.X) < 2.5f && MathF.Abs(print[at + 1] - from.Y) < 2.5f, $"{x} {y}: {print[at]} {print[at + 1]} instead of {from}");
            }
        }

        return Task.CompletedTask;
    }

    private static Task ShowsVersion()
    {
        var scene = With([Stroke(0.05f, (0.4f, 0.4f), (0.6f, 0.6f))]);
        var moved = scene.Pieces[0].Placement with { Position = new Triple(3, 1, 2) };
        scene = scene with { Shots = [new Shot("t", "Shot 1", View) { Moves = new Dictionary<string, IReadOnlyList<PlaceKey>> { ["a"] = [new PlaceKey(0, moved, false)] } }] };
        var guide = new PictureGuide("k", new Bounds(0.3f, 0.2f, 0.7f, 0.8f));
        var shown = Guiding.Show(scene, "a", new PictureName("w", "one"), guide);
        var (before, after) = (scene.Pieces[0], shown.Pieces[0]);
        Check.True(shown.IsValid && after is { Picture.Image: "one", Cutout: Guiding.UsualCutout, Unlit: false } && after.Block!.Shown == guide.Frame, "shown and cut out");
        Near(OnSheet(before.Placement, before.Block!, 0.5f, 0.5f), OnSheet(after.Placement, after.Block!, 0.5f, 0.5f), "in place");
        Near(OnSheet(moved, before.Block!, 0.1f, 0.9f), OnSheet(shown.Shots[0].Moves["a"][0].Placement, after.Block!, 0.1f, 0.9f), "at its key");
        Check.True(Guiding.Show(shown, "a", new PictureName("w", "two"), guide with { InScene = true }).Pieces[0] is { Cutout: 0, Unlit: true }, "made in the scene");
        var painted = Guiding.Show(shown, "a", null, null).Pieces[0];
        Check.True(painted is { Picture: null, IsValid: true } && painted.Block!.Shown == before.Block!.Shown, "back to what was painted");
        return Task.CompletedTask;
    }

    private static Task KeepsCuts()
    {
        var guide = new PictureGuide("k", new Bounds(0.3f, 0.2f, 0.7f, 0.8f));
        var (one, two) = (new PictureName("w", "one"), new PictureName("w", "two"));
        var scene = Guiding.Show(With([Stroke(0.05f, (0.4f, 0.4f))]), "a", one, guide);
        IReadOnlyList<BrushStroke> cut = [Stroke(0.1f, (0.2f, 0.2f)) with { Keeps = false }];
        scene = scene.With(_ => true, piece => piece with { Strokes = cut, Cutout = 0.4f });
        scene = Guiding.Show(scene, "a", two, guide);
        Check.True(scene.Pieces[0] is { Strokes.Count: 0, Cutout: Guiding.UsualCutout }, "the other isn't cut");
        scene = Guiding.Show(scene, "a", one, guide);
        Check.True(ReferenceEquals(cut, scene.Pieces[0].Strokes) && scene.Pieces[0].Cutout == 0.4f, "cut again");
        Check.Equal(1, scene.Pieces[0].Block!.Cuts.Count, "only what was changed by hand is kept");
        return Task.CompletedTask;
    }

    private static Task Paints()
    {
        var scene = With([Stroke(0.05f, (0.4f, 0.4f))]);
        IReadOnlyList<BrushStroke> more = [.. scene.Pieces[0].Block!.Strokes, Stroke(0.05f, (0.7f, 0.8f))];
        var wider = Guiding.Paint(scene, "a", more);
        Check.True(wider.IsValid && wider.Pieces[0].Block!.Shown.Right > 0.74f, "it grows");
        Near(OnSheet(scene.Pieces[0].Placement, scene.Pieces[0].Block!, 0.4f, 0.4f), OnSheet(wider.Pieces[0].Placement, wider.Pieces[0].Block!, 0.4f, 0.4f), "and stays");
        var nearer = Guiding.Paint(scene, "a", more, shown => Guiding.OnSheet(View, Wide, 2, shown));
        Check.True(nearer.Pieces[0].Placement.Size < wider.Pieces[0].Placement.Size * 0.51f, "it stands nearer when asked to");
        var shown = Guiding.Show(scene, "a", new PictureName("w", "one"), new PictureGuide("k", Bounds.All));
        var painted = Guiding.Paint(shown, "a", more);
        Check.True(painted.Pieces[0].Block!.Shown == Bounds.All && painted.Pieces[0].Block!.Strokes.Count == 2, "a picture stays as it is");
        Check.True(!scene.With(_ => true, piece => piece with { Block = null }).IsValid, "without either it is nothing");
        Check.Equal("3e7bfa", Guiding.NextColor(scene), "the next color is another");
        Check.Equal("a very old wooden table with carved…", Guiding.TitleOf("a very old wooden table with carved legs, and a drawer"), "title");
        return Task.CompletedTask;
    }

    private static Task ArrivesEverywhere()
    {
        var draft = new SceneDraft(With([Stroke(0.05f, (0.4f, 0.4f))]));
        draft.Change(scene => scene with { Style = "clay" });
        draft.Change(scene => scene with { Style = "ink" });
        draft.Undo();
        Check.True(draft.Amend(scene => Guiding.Show(scene, "a", new PictureName("w", "one"), new PictureGuide("k", Bounds.All))), "changed");
        Check.True(draft.Scene is { Style: "clay" } && draft.Scene.Pieces[0].Picture is not null, "now");
        draft.Undo();
        Check.True(draft.Scene is { Style: "" } && draft.Scene.Pieces[0].Picture is not null && !draft.CanUndo, "before");
        draft.Redo();
        draft.Redo();
        Check.True(draft.Scene is { Style: "ink" } && draft.Scene.Pieces[0].Picture is not null && !draft.CanRedo, "after");
        return Task.CompletedTask;
    }

    private static Task PlansSize()
    {
        var model = (ImageModel)PumasContract.ParseServedModels(Samples.ServedModels).Models[0];
        foreach (var shape in new[] { new Bounds(0.4f, 0.1f, 0.5f, 0.9f), new Bounds(0, 0.4f, 1, 0.45f), new Bounds(0.5f, 0.5f, 0.501f, 0.501f) })
        {
            var plan = GuidePlan.For(model, 1024 * 1024, shape, Wide, 0.1f);
            Check.True(plan.Width == model.Width.Clamp(plan.Width) && plan.Height == model.Height.Clamp(plan.Height), $"size {plan}");
            Check.True(plan.Width * plan.Height is > 700_000 and < 1_200_000 && Math.Max(plan.Width, plan.Height) <= 3.2 * Math.Min(plan.Width, plan.Height), $"pixels {plan}");
            Check.True(MathF.Abs((plan.Frame.Width * Wide / plan.Frame.Height) - (plan.Width / (float)plan.Height)) < 0.01f, $"proportions {plan}");
            Check.True(plan.Frame.Left < shape.Left && plan.Frame.Top < shape.Top && plan.Frame.Right > shape.Right && plan.Frame.Bottom > shape.Bottom, $"around {plan}");
            var made = GuidePlan.Fitted(plan.Frame, Wide, 1000, 500);
            Check.True(MathF.Abs((made.Width * Wide / made.Height) - 2) < 0.01f, "fitted to what was made");
        }

        return Task.CompletedTask;
    }

    private static Task SaysView()
    {
        var scene = With([Stroke(0.05f, (0.5f, 0.5f))]);
        var sight = Guiding.SightOf(scene.Pieces[0].Placement, scene.Pieces[0].Block!, View);
        Check.True(MathF.Abs(sight.Down - View.Tilt) < 1 && sight.Angle is > 2 and < 12, $"{sight}");
        var words = GuideWords.For(GuideWay.Scene, "a red pot", "watercolor", "blue", new Sight(32, 60));
        Check.True(words.StartsWith("Replace the flat blue shape in this scene with this: a red pot. watercolor.", StringComparison.Ordinal)
            && words.Contains("looking down at about 30 degrees, from very near", StringComparison.Ordinal) && !words.Contains("light grey", StringComparison.Ordinal), words);
        words = GuideWords.For(GuideWay.Words, "a pot!", " ", "blue", new Sight(-80, 5));
        Check.True(words.StartsWith("a pot! A single whole object", StringComparison.Ordinal) && words.Contains("straight below, from far away", StringComparison.Ordinal) && words.Contains("light grey", StringComparison.Ordinal), words);
        return Task.CompletedTask;
    }

    private static Task SendsMask()
    {
        const string Capability = "\"capability\":\"image_generation\",\"input_formats\":[\"text\",\"prompt\"],\"input_modalities\":[\"text\",\"image\"],\"availability\":{\"state\":\"available\"}";
        ImageModel Model(string more) => (ImageModel)PumasContract.ParseServedModels(Encoding.UTF8.GetBytes(
            $"{{\"supported_contract_versions\":[1],\"models\":[{{\"model\":\"m\",\"model_id\":\"x/m\",\"provider\":\"sd_cpp\",\"capabilities\":[{{{Capability}{more}}}]}}]}}")).Models[0];
        var (with, without) = (Model(",\"image_roles\":[\"mask\"],\"option_bounds\":[{\"option\":\"strength\",\"minimum\":0,\"maximum\":1}]"), Model(string.Empty));
        Check.True(with is { TakesMask: true, Strength.Maximum: 1 } && without is { TakesMask: false, Reference: not null, Strength: null }, "found");
        var requests = new List<ImageRequest>();
        var generator = new RunTests.Generator(request =>
        {
            requests.Add(request);
            return new PumasFailure(FailureKind.Unknown, "no", "No");
        });
        foreach (var model in new[] { with, without })
        {
            new PictureMaker(generator, new Patience((_, _) => { })).MakeAsync(
                new PicturePlan(model, "a pot", GenerationSettings.DefaultsFor(model), SeedMode.Random, 0), 1, new PictureSource(Samples.Png(64, 64), Samples.Png(64, 64), Redraws: true), _ => { }, default).Wait();
        }

        Check.True(requests is [{ Mask: not null, Strength: 1 }, { Mask: null, Strength: null, Reference: not null }], "sent");
        var parts = JsonNode.Parse(PumasContract.EncodeRequest(requests[0]))!["input"]!["parts"]!.AsArray();
        Check.Equal("text image image mask", $"{parts[0]!["kind"]} {parts[1]!["kind"]} {parts[2]!["kind"]} {parts[2]!["role"]}", "parts");
        Check.True(parts[1]!["role"] is null, "the picture has no role");
        return Task.CompletedTask;
    }

    private static Task SavesAssets() => ProjectTests.InProjects(async (root, _, _, projects) =>
    {
        var store = new GalleryStore(root);
        var wall = await store.CreateWallAsync("a pot", default);
        var guide = new PictureGuide("k", new Bounds(-0.1f, 0.2f, 0.7f, 0.8f), InScene: true);
        await store.AddAsync(wall, Samples.Image(1) with { Guide = guide }, Samples.Png(8, 8), default);
        var (walls, _) = await new GalleryStore(root).LoadAsync(default);
        Check.Equal(guide, walls[0].Images[0].Guide!, "what a picture was made for");

        var scene = With([Stroke(0.05f, (0.4f, 0.4f), (0.5f, 0.6f))]) with { Style = "ink" };
        scene = Guiding.Show(scene, "a", new PictureName(wall.Id, walls[0].Images[0].Id), guide)
            .With(_ => true, piece => piece with { Block = piece.Block! with { Source = new PictureName("w", "i"), IsKept = true, Cuts = new Dictionary<string, Cut> { ["i"] = new(0.3f, piece.Block.Strokes) } } });
        var project = new Project("p", "Yard", default);
        project.Keep(scene);
        await projects.SaveAsync(project, default);
        var read = (await projects.LoadAsync(walls, default)).Projects.Single(saved => saved.Id == "p").Scenes[0].Pieces[0];
        Check.True(read.Block is { Prompt: "a pot", Source.Image: "i", IsKept: true } && read.Block.Shown == guide.Frame && read.Placement == scene.Pieces[0].Placement, "the asset");
        Check.True(read.Block!.Strokes[0].Path.ToString() == scene.Pieces[0].Block!.Strokes[0].Path.ToString() && read.Block.Cuts["i"].Strokes.Count == 1, "its strokes");
    });
}
