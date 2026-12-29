using Pixapillars.Grading;
using Pixapillars.Library;
using Pixapillars.Scenes;

namespace Pixapillars.Tests;

public static class ProjectTests
{
    public static IEnumerable<(string, Func<Task>)> All =>
    [
        ("projects survive a restart with their groups in order", RoundTrip),
        ("scenes and saved looks survive a restart", ScenesRoundTrip),
        ("a project from before there were scenes still opens", OlderProject),
        ("a scene from before there were kinds of lamps looks as it did", OlderScene),
        ("a picture on a wall that can't be read stays in its group", KeepsUnresolved),
        ("a damaged project is reported and left alone", DamagedProject),
        ("a project shows each picture once", Union),
        ("a group shows a picture as its wall has it now", Current),
        ("a changed version remembers what it was made from", RemembersChange),
        ("an export names files for good and copies only what is new", Exports),
    ];

    private static Task RoundTrip() => InProjects(async (root, _, walls, store) =>
    {
        var project = new Project("p1", "Castle game", DateTimeOffset.Now);
        var furniture = project.AddGroup("g1", "Furniture");
        project.AddGroup("g2", "Plants");
        Check.True(furniture.Add(walls[1].Id, "b2", walls[1]) && furniture.Add(walls[0].Id, "a1", walls[0]), "added");
        Check.True(!furniture.Add(walls[0].Id, "a1", walls[0]), "a picture joins once");
        await store.SaveAsync(project, default);
        var (projects, unreadable) = await new ProjectStore(root).LoadAsync(walls, default);
        Check.Equal(0, unreadable, "unreadable");
        var loaded = projects.Single();
        Check.Equal("Castle game", loaded.Name, "name");
        Check.Equal("Furniture:b2 a1,Plants:", string.Join(',', loaded.Groups.Select(group => $"{group.Name}:{Ids(group)}")), "groups");
        Check.Equal("Castle game / Furniture", loaded.Groups[0].Title, "title");
        Check.True(loaded.Groups[0].Images[0].Wall == walls[1], "a picture knows its wall");
    });

    private static Task ScenesRoundTrip() => InProjects(async (_, _, walls, store) =>
    {
        var project = new Project("p1", "Castle game", DateTimeOffset.Now);
        var scene = new Scene("s1", "Courtyard", DateTimeOffset.Now)
        {
            Pieces =
            [
                SceneTests.Shape("a", "g") with { Look = new Look { Paint = "ff8800", Grade = new Grade { Gain = new Wheel(0.1f, 0.2f, -0.3f) } }, Hidden = true },
                new Piece("l", "Lamp", PieceKind.Lamp, new Placement(new Triple(1, 2, 3), default, 0.2f)) { Lamp = Lamp.Of(LampKind.Spot) with { Link = new LightLink { Mode = LinkMode.Only, Names = ["a", LightLink.Floor] } } },
            ],
            Rules = [new LookRule("r", "teapot, kettle", new Look { Varnish = 1 }) { Where = RuleField.Group }],
            Light = Presets.Lights[2].Light with { Behind = Backdrop.Picture, BackdropPicture = new PictureName("w", "i") },
            View = Viewpoint.Default with { Lens = 85 },
            Shots = [new Shot("v", "Front", Viewpoint.Default) { Grade = new Grade { Contrast = 2 } }],
            Frame = "2.39:1",
            Grade = new Grade { Contrast = 1.2f, Grain = 0.4f },
        };
        scene = scene.WithGroupLook("g", new Look { Metal = 1 });
        project.Keep(scene with { Name = "Old name" });
        project.Keep(scene);
        project.Looks = [new SavedLook("k", "Brass", new Look { Metal = 1 })];
        await store.SaveAsync(project, default);
        var loaded = (await store.LoadAsync(walls, default)).Projects.Single();
        Check.Equal(project.Looks[0], loaded.Looks.Single(), "saved look");
        var again = loaded.Scenes.Single();
        Check.True(again.Pieces.SequenceEqual(scene.Pieces) && again.Shots.SequenceEqual(scene.Shots), "pieces and shots");
        Check.Equal(scene.GroupLooks["g"], again.GroupLooks.Single().Value, "group look");
        Check.Equal(scene.Rules.Single(), again.Rules.Single(), "rule");
        Check.Equal(scene with { Pieces = again.Pieces, Shots = again.Shots, Rules = again.Rules, GroupLooks = again.GroupLooks }, again, "the rest");
    });

    private static Task OlderProject() => InProjects(async (root, _, walls, store) =>
    {
        await File.WriteAllTextAsync(
            Path.Combine(root, "old.json"),
            "{\"schemaVersion\":1,\"name\":\"Old\",\"createdAt\":\"2026-12-23T08:00:00-07:00\",\"groups\":[{\"id\":\"g\",\"name\":\"y\",\"images\":[]}]}");
        var project = (await store.LoadAsync(walls, default)).Projects.Single();
        Check.Equal(("Old", 1, 0), (project.Name, project.Groups.Count, project.Scenes.Count), "opened");
        await store.SaveAsync(project, default);
        Check.Equal((1, 0), ((await store.LoadAsync(walls, default)) is var again ? (again.Projects.Count, again.Unreadable) : default), "and saved again");
    });

    private static Task OlderScene() => InProjects(async (root, _, walls, store) =>
    {
        const string Place = "\"placement\":{\"position\":{\"x\":1,\"y\":0,\"z\":0},\"turn\":{\"x\":0,\"y\":0,\"z\":0},\"size\":1}";
        await File.WriteAllTextAsync(
            Path.Combine(root, "old.json"),
            "{\"schemaVersion\":2,\"name\":\"Old\",\"createdAt\":\"2026-12-23T08:00:00-07:00\",\"groups\":[],\"looks\":[],\"scenes\":[{\"id\":\"s\",\"name\":\"Yard\","
            + "\"createdAt\":\"2026-12-23T08:00:00-07:00\",\"pieces\":[{\"id\":\"l\",\"name\":\"Lamp\",\"kind\":\"Lamp\"," + Place
            + ",\"lamp\":{\"color\":\"ffd9a8\",\"strength\":4,\"reach\":5}}],\"light\":{\"sun\":3,\"behind\":\"Sky\"},"
            + "\"shots\":[{\"id\":\"v\",\"name\":\"Front\",\"view\":{\"target\":{\"x\":0,\"y\":0,\"z\":0},\"turn\":0,\"tilt\":0,\"distance\":4,\"lens\":50}}]}]}");
        var project = (await store.LoadAsync(walls, default)).Projects.Single();
        var scene = project.Scenes.Single();
        Check.Equal(new Lighting { Sun = 3, Behind = Backdrop.Sky }, scene.Light, "light, without bounces");
        Check.Equal(Lamp.Default, scene.Pieces.Single().Lamp, "a bulb that lights everything");
        Check.True(scene.Shots.Single() is { Light: null, Looks: null, Grade: null } && scene.Rules.Count == 0 && scene.OpenShot is null, "nothing of its own");
        await store.SaveAsync(project, default);
        Check.Equal(1, (await store.LoadAsync(walls, default)).Projects.Single().Scenes.Count, "and saved again");
    });

    private static Task KeepsUnresolved() => InProjects(async (root, _, walls, store) =>
    {
        var project = new Project("p1", "Castle game", DateTimeOffset.Now);
        var group = project.AddGroup("g1", "Furniture");
        group.Add(walls[0].Id, "a1", walls[0]);
        group.Add(walls[1].Id, "b1", walls[1]);
        await store.SaveAsync(project, default);
        var partly = (await store.LoadAsync([walls[0]], default)).Projects.Single();
        Check.Equal("a1", Ids(partly), "only what can be shown");
        await store.SaveAsync(partly, default);
        Check.Equal("a1 b1", Ids((await store.LoadAsync(walls, default)).Projects.Single()), "nothing was lost by saving");
    });

    private static Task DamagedProject() => InProjects(async (root, _, walls, store) =>
    {
        await store.SaveAsync(new Project("good", "Castle game", DateTimeOffset.Now), default);
        string[] damaged = ["{\"schemaVersion\":1,\"na", "{\"schemaVersion\":7,\"name\":\"x\",\"groups\":[],\"scenes\":[],\"looks\":[]}", "{\"schemaVersion\":2,\"name\":\"x\",\"groups\":[]}", "{\"schemaVersion\":1,\"name\":\"x\",\"groups\":[{\"id\":\"g\",\"name\":\"y\",\"images\":[null]}]}",
            "{\"schemaVersion\":2,\"name\":\"x\",\"groups\":[],\"looks\":[],\"scenes\":[{\"id\":\"s\",\"name\":\"y\",\"frame\":\"7:5\"}]}"];
        for (var index = 0; index < damaged.Length; index++)
        {
            await File.WriteAllTextAsync(Path.Combine(root, $"bad{index}.json"), damaged[index]);
        }

        var (projects, unreadable) = await store.LoadAsync(walls, default);
        Check.Equal("good", projects.Single().Id, "the readable one");
        Check.Equal(damaged.Length, unreadable, "unreadable");
        Check.Equal(damaged[1], await File.ReadAllTextAsync(Path.Combine(root, "bad1.json")), "left alone");
    });

    private static Task Union() => InProjects((_, _, walls, _) =>
    {
        var project = new Project("p1", "Castle game", DateTimeOffset.Now);
        var (first, second) = (project.AddGroup("g1", "Furniture"), project.AddGroup("g2", "Wood"));
        first.Add(walls[0].Id, "a1", walls[0]);
        first.Add(walls[0].Id, "a2", walls[0]);
        second.Add(walls[0].Id, "a2", walls[0]);
        second.Add(walls[1].Id, "b1", walls[1]);
        Check.Equal("a1 a2 b1", Ids(project), "pictures");
        first.Remove("a2");
        Check.Equal("a1 a2 b1", Ids(project), "still in the other group");
        second.Remove("a2");
        Check.True(project.Find("a2") is null && project.Find("b1") is not null, "find");
        return Task.CompletedTask;
    });

    private static Task Current() => InProjects((_, _, walls, _) =>
    {
        var group = new Project("p1", "Castle game", DateTimeOffset.Now).AddGroup("g1", "Furniture");
        group.Add(walls[0].Id, "a1", walls[0]);
        walls[0].Change("a1", image => image with { Favorite = true, Shape = Samples.Shape("1.glb") });
        Check.True(group.Images.Single() is { Favorite: true, Shape: not null }, "changes on the wall show in the group");
        walls[0].Remove("a1");
        Check.Equal(0, group.Images.Count, "a removed picture is gone");
        return Task.CompletedTask;
    });

    private static Task RemembersChange() => InProjects(async (_, gallery, walls, _) =>
    {
        await gallery.AddAsync(walls[0], Samples.Image(9) with { Change = new PictureChange("a1", "make it rusty") }, Samples.Png(64, 32), default);
        var wall = (await gallery.LoadAsync(default)).Walls.Single(wall => wall.Id == walls[0].Id);
        Check.Equal("make it rusty", wall.Find("image9")!.Prompt, "prompt of the version");
        Check.Equal("a1", wall.Find("image9")!.Change!.Of, "source");
        Check.Equal(wall.Prompt, wall.Find("a1")!.Prompt, "prompt of the source");
    });

    private static Task Exports() => InProjects(async (root, gallery, walls, _) =>
    {
        var project = new Project("p1", "Castle: \"game\"", DateTimeOffset.Now);
        var group = project.AddGroup("g1", "..");
        group.Add(walls[0].Id, "a1", walls[0]);
        group.Add(walls[1].Id, "b1", walls[1]);
        var target = Path.Combine(root, "exports");
        var summary = await AssetExport.CopyAsync(gallery, [group], target, default);
        Check.Equal(new ExportSummary(Path.Combine(target, "Castle- -game-", "unnamed"), 2, 0), summary, "first export stays inside its folder");
        var names = Files();
        Check.Equal(2, names.Length, "two pictures with the same number");
        await gallery.AddShapeAsync(walls[0], "a1", Samples.Shape("1.glb"), Samples.Glb(), default);
        walls[0].Change("a1", image => image with { Shape = Samples.Shape("1.glb") });
        summary = await AssetExport.CopyAsync(gallery, [group], target, default);
        Check.Equal((1, 2), (summary.Copied, summary.Unchanged), "only the new 3D model");
        Check.True(names.All(Files().Contains) && Files().Count(name => name.EndsWith(".glb")) == 1, string.Join(',', Files()));

        // One without its materials is of no use elsewhere, so they are put in.
        var shape = Samples.Shape($"2{AssetExport.SharesMaterials}");
        await gallery.AddShapeAsync(walls[1], "b1", shape, Samples.Glb(), default);
        walls[1].Change("b1", image => image with { Shape = shape });
        for (var time = 0; time < 2; time++)
        {
            summary = await AssetExport.CopyAsync(gallery, [group], target, default, _ => Task.FromResult<byte[]>([1, 2, 3]));
            Check.Equal(time == 0 ? 1 : 0, summary.Copied, "packed once");
        }

        Check.Equal(1, Directory.GetFiles(summary.Folder, "*.glb").Count(file => new FileInfo(file).Length == 3), "with what was packed");

        string[] Files() => Directory.GetFiles(summary.Folder).Select(path => Path.GetFileName(path)).Order().ToArray();
    });

    private static string Ids(IPictureSet set) => string.Join(' ', set.Images.Select(image => image.Id));

    /// <summary>Two walls with two pictures each, a1 and a2, b1 and b2, and an empty place for projects.</summary>
    internal static Task InProjects(Func<string, GalleryStore, IReadOnlyList<Wall>, ProjectStore, Task> test) => LibraryTests.InGallery(async (gallery, store) =>
    {
        foreach (var letter in "ab")
        {
            var wall = await store.CreateWallAsync($"wall {letter}", default);
            for (var number = 1; number <= 2; number++)
            {
                await store.AddAsync(wall, Samples.Image(number) with { Id = $"{letter}{number}" }, Samples.Png(64, 32), default);
            }
        }

        var root = Samples.TemporaryDirectory();
        try
        {
            var walls = (await store.LoadAsync(default)).Walls.OrderBy(wall => wall.Prompt).ToArray();
            await test(root, store, walls, new ProjectStore(root));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    });
}
