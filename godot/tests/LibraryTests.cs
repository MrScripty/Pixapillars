using System.Text.Json.Nodes;
using Pixapillars.Library;
using Pixapillars.Pumas;
using Pixapillars.Reading;

namespace Pixapillars.Tests;

public static class LibraryTests
{
    public static IEnumerable<(string, Func<Task>)> All =>
    [
        ("walls survive a restart with favorites and removals", RoundTrip),
        ("3D models and labels survive a restart", ShapesAndLabels),
        ("an untextured copy keeps only the shape", PlainGlb),
        ("a half-written log line loses only itself", TornLog),
        ("file names in the log can't leave the wall", UnsafeNames),
        ("a damaged wall is reported and left alone", DamagedWall),
        ("thousands of images load quickly", ManyImages),
        ("unreadable preferences are set aside", PreferencesSetAside),
    ];

    private static Task RoundTrip() => InGallery(async (root, store) =>
    {
        var wall = await store.CreateWallAsync("A red kite, over \"dunes\"\n(dusk)", default);
        for (var number = 1; number <= 3; number++)
        {
            await store.AddAsync(wall, Samples.Image(number), Samples.Png(64, 32), default);
        }

        await store.SetFavoriteAsync(wall, "image2", true, default);
        await store.RemoveAsync(wall, "image1", default);
        var (walls, unreadable) = await new GalleryStore(root).LoadAsync(default);
        Check.Equal(0, unreadable, "unreadable walls");
        var loaded = walls.Single();
        Check.Equal(wall.Prompt, loaded.Prompt, "prompt");
        Check.Equal("image2,image3", string.Join(',', loaded.Images.Select(image => image.Id)), "images");
        Check.True(loaded.Images[0].Favorite && !loaded.Images[1].Favorite, "favorite");
        Check.Equal(4, loaded.NextNumber, "numbers continue");
        Check.Equal(0, Directory.GetFiles(root, "*.tmp", SearchOption.AllDirectories).Length, "temporary files");
    });

    private static Task TornLog() => InGallery(async (root, store) =>
    {
        var wall = await store.CreateWallAsync("kite", default);
        await store.AddAsync(wall, Samples.Image(1), Samples.Png(64, 32), default);
        await File.AppendAllTextAsync(Path.Combine(store.WallsRoot, wall.Id, "images.jsonl"), "{\"action\":\"add\",\"id\":\"ima");
        await store.AddAsync(wall, Samples.Image(2), Samples.Png(64, 32), default);
        var loaded = (await new GalleryStore(root).LoadAsync(default)).Walls.Single();
        Check.Equal(2, loaded.Images.Count, "images around the torn line");
        Check.Equal(1, loaded.UnreadableEntries, "torn line counted");
    });

    private static Task UnsafeNames() => InGallery(async (root, store) =>
    {
        var wall = await store.CreateWallAsync("kite", default);
        await File.WriteAllBytesAsync(Path.Combine(store.WallsRoot, wall.Id, "outside.png"), Samples.Png(1, 1));
        await store.AddAsync(wall, Samples.Image(1), Samples.Png(64, 32), default);
        var log = Path.Combine(store.WallsRoot, wall.Id, "images.jsonl");
        var line = await File.ReadAllTextAsync(log);
        await File.AppendAllTextAsync(log, line.Replace("00001-1.png", "../outside.png"));
        await File.AppendAllTextAsync(log, line.Replace("\"id\":\"image1\"", "\"id\":\"../x\""));
        var loaded = (await new GalleryStore(root).LoadAsync(default)).Walls.Single();
        Check.Equal(1, loaded.Images.Count, "only the safe entry");
        Check.Equal(2, loaded.UnreadableEntries, "unsafe entries counted");
        await File.AppendAllTextAsync(
            log, """{"action":"shape","id":"image1","shape":{"file":"../../x.glb","vertices":3,"faces":1,"model":"m","settings":{}}}""" + "\n");
        loaded = (await new GalleryStore(root).LoadAsync(default)).Walls.Single();
        Check.True(loaded.Images[0].Shape is null && loaded.UnreadableEntries == 3, "nor a 3D model outside the wall");
    });

    private static Task ShapesAndLabels() => InGallery(async (root, store) =>
    {
        var wall = await store.CreateWallAsync("kite", default);
        for (var number = 1; number <= 3; number++)
        {
            await store.AddAsync(wall, Samples.Image(number), Samples.Png(64, 32), default);
        }

        await store.AddShapeAsync(wall, "image1", Samples.Shape("1.glb"), Samples.Glb(), default);
        await store.AddShapeAsync(wall, "image1", Samples.Shape("1b.glb"), Samples.Glb(), default);
        await store.AddShapeAsync(wall, "image2", Samples.Shape("2.glb"), Samples.Glb(), default);
        File.Delete(store.ShapePath(wall, Samples.Shape("2.glb")));
        await store.SetLabelsAsync(wall, "image3", [new("q1", "cat", 0.5), new("q2", "good", 0.9)], default);
        await store.SetLabelsAsync(wall, "image3", [new("q1", "dog", 0.8)], default);
        var loaded = (await new GalleryStore(root).LoadAsync(default)).Walls.Single();
        Check.Equal(0, loaded.UnreadableEntries, "every line read");
        Check.Equal("1b.glb", loaded.Images[0].Shape?.File, "the newest 3D model");
        Check.Equal(1024, loaded.Images[0].Shape!.Settings.Resolution, "its settings");
        Check.True(loaded.Images[1].Shape is null, "a file removed by hand isn't shown");
        Check.Equal("dog", loaded.Images[2].Answer("q1")?.Label, "a newer answer replaces the old one");
        Check.Equal("good", loaded.Images[2].Answer("q2")?.Label, "and leaves the others");
    });

    private static async Task PlainGlb()
    {
        var plain = Glb.WithoutTextures(Samples.Glb());
        var jsonLength = BitConverter.ToInt32(plain, 12);
        var document = JsonNode.Parse(plain.AsSpan(20, jsonLength))!;
        Check.Equal(plain.Length, BitConverter.ToInt32(plain, 8), "declared length");
        Check.True(document["images"] is null && document["textures"] is null && document["extensionsUsed"] is null, "no texture left");
        Check.Equal(72, (int)document["buffers"]![0]!["byteLength"]!, "the image's bytes are gone");
        Check.Equal("0,1,2", string.Join(',', document["accessors"]!.AsArray().Select(item => (int)item!["bufferView"]!)), "renumbered");
        var binary = plain[(20 + jsonLength + 8)..];
        Check.True(binary[0] == 0 && binary[36] == 44 && binary[60] == 68, "positions, texture coordinates and indices moved intact");
        await Check.Throws<InvalidDataException>(() => Task.FromResult(Glb.WithoutTextures("not a model at all, really"u8)), "other files");
        await Check.Throws<InvalidDataException>(() => Task.FromResult(Glb.WithoutTextures(Samples.Glb().AsSpan(0, 500))), "a cut file");
    }

    private static Task DamagedWall() => InGallery(async (root, store) =>
    {
        var wall = await store.CreateWallAsync("kite", default);
        var file = Path.Combine(store.WallsRoot, wall.Id, "wall.json");
        await File.WriteAllTextAsync(file, "{broken");
        var (walls, unreadable) = await new GalleryStore(root).LoadAsync(default);
        Check.Equal((0, 1), (walls.Count, unreadable), "reported");
        Check.Equal("{broken", await File.ReadAllTextAsync(file), "untouched");
    });

    private static Task ManyImages() => InGallery(async (root, store) =>
    {
        var wall = await store.CreateWallAsync("kite", default);
        for (var number = 1; number <= 3000; number++)
        {
            await store.AddAsync(wall, Samples.Image(number), Samples.Png(64, 32), default);
        }

        var clock = System.Diagnostics.Stopwatch.StartNew();
        var loaded = (await new GalleryStore(root).LoadAsync(default)).Walls.Single();
        Check.Equal(3000, loaded.Images.Count, "images");
        Check.True(clock.Elapsed < TimeSpan.FromSeconds(5), $"took {clock.Elapsed}");
    });

    private static Task PreferencesSetAside() => InGallery(async (root, _) =>
    {
        var path = Path.Combine(root, "preferences.json");
        var store = new PreferencesStore(path);
        await store.SaveAsync(new Preferences { Prompt = "kite", Limit = 25, Questions = [new("q", "Which?", "a, b")] }
            .WithModel(ModelJob.Search, "embedding/x"));
        var saved = store.Load().Value;
        Check.Equal(25, saved.Limit, "saved");
        Check.Equal("a, b", saved.Questions.Single().Labels, "questions");
        Check.Equal("embedding/x", saved.ModelIdFor(ModelJob.Search), "a model for each job");
        await File.WriteAllTextAsync(path, """{"schemaVersion":1,"prompt":"old","modelId":"diffusion/x","settingsByModel":{}}""");
        saved = store.Load().Value;
        Check.True(saved is { ModelId: "diffusion/x", Questions.Count: 1, Making: MakeMode.Pictures }, "preferences from before this version");
        await File.WriteAllTextAsync(path, "{broken");
        var (value, setAside) = store.Load();
        Check.True(setAside && value.Prompt.Length == 0, "defaults used");
        Check.Equal("{broken", await File.ReadAllTextAsync(Directory.GetFiles(root, "*.unreadable-*").Single()), "original kept");
    });

    public static async Task InGallery(Func<string, GalleryStore, Task> body)
    {
        var root = Samples.TemporaryDirectory();
        try
        {
            await body(root, new GalleryStore(root));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
