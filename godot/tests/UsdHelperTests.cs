using System.Diagnostics;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Pixapillars.Library;
using Pixapillars.Scenes;
using Pixapillars.Usd;

namespace Pixapillars.Tests;

public static class UsdHelperTests
{
    public static IEnumerable<(string, Func<Task>)> All => Always.Concat(UsdHelper.FindPython() is { } python ? With(python) : []);

    private static IEnumerable<(string, Func<Task>)> Always =>
    [
        ("what the USD helper says is told apart", Lines),
        ("a USD helper that fails, floods or ends early is understood", Failures),
        ("a USD helper is stopped when nobody waits for it", Stops),
        ("a USD helper that is stopped can clean up first", CleansUp),
        ("what was read from a USD file is checked", Checks),
    ];

    /// <summary>Only listed where OpenUSD is installed.</summary>
    private static IEnumerable<(string, Func<Task>)> With(string python) =>
    [
        ("the real OpenUSD: reads a scene with its objects, surfaces, lights and cameras", () => ReadsScene(python)),
        ("the real OpenUSD: writes edits that are there when the layer is read", () => WritesEdits(python)),
        ("the real OpenUSD: says why a file can't be read", () => InFolderAsync(async folder =>
        {
            var file = Path.Combine(folder, "not.usda");
            await File.WriteAllTextAsync(file, "nothing");
            var refusal = await Check.Throws<UsdException>(() => Helper(python).RunAsync(["read", file, folder], null, default), "not a scene");
            Check.True(refusal.Message.StartsWith("OpenUSD can't read this file.", StringComparison.Ordinal), refusal.Message);
        })),
    ];

    internal static UsdHelper Helper(string python) => new(python, Path.Combine(Here(), "..", "usd", "pixusd"));

    private static string Here([CallerFilePath] string path = "") => Path.GetDirectoryName(path)!;

    private static async Task InFolderAsync(Func<string, Task> test)
    {
        var folder = Directory.CreateTempSubdirectory("pixapillars-usd").FullName;
        try
        {
            await test(folder);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private static Task Lines()
    {
        Check.True(UsdHelper.Read("{\"done\":3,\"total\":9,\"words\":\"Chair\"}") is UsdProgress { Done: 3, Total: 9, Words: "Chair" }, "progress");
        Check.True(UsdHelper.Read("{\"error\":\"It is gone.\"}") is "It is gone.", "a refusal");
        Check.True(UsdHelper.Read("{\"result\":{\"objects\":2}}") is JsonElement answer && answer.GetProperty("objects").GetInt32() == 2, "a result");
        foreach (var line in new[] { string.Empty, "Warning: something", "{", "{}", "{\"done\":\"x\",\"total\":1,\"words\":\"\"}", "[1]" })
        {
            Check.True(UsdHelper.Read(line) is null, line);
        }

        return Task.CompletedTask;
    }

    /// <summary>A stand-in for Python, which gets the same arguments.</summary>
    private static UsdHelper Pretend(string folder, string script)
    {
        var file = Path.Combine(folder, $"{Guid.NewGuid():N}.sh");
        File.WriteAllText(file, $"#!/bin/sh\n{script}\n");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        return new UsdHelper(file, "helper");
    }

    private static Task Failures() => InFolderAsync(async folder =>
    {
        var steps = new List<string>();
        var works = Pretend(folder, "echo '{\"done\":1,\"total\":2,\"words\":\"'$1 $2 $3 $4'\"}'; echo Warning; echo '{\"result\":7}'");
        Check.Equal(7, (await works.RunAsync(["read"], new Now(step => steps.Add(step.Words)), default)).GetInt32(), "the result");
        Check.Equal("-I -B helper read", string.Join('|', steps), "its arguments");

        async Task<string> SaysAsync(string script) =>
            (await Check.Throws<UsdException>(() => Pretend(folder, script).RunAsync([], null, default), script)).Message;
        Check.Equal("No such file.", await SaysAsync("echo '{\"error\":\"No such file.\"}'; exit 2"), "a refusal");
        Check.Equal("The program that reads USD stopped. Broken", await SaysAsync("echo First >&2; echo Broken >&2; exit 1"), "a crash");
        Check.Equal("The program that reads USD stopped.", await SaysAsync("exit 0"), "nothing said");
        Check.True((await SaysAsync("echo \"ModuleNotFoundError: No module named 'pxr'\" >&2; exit 1")).Contains("--get-usd", StringComparison.Ordinal), "not installed");
        var long_ = await SaysAsync("i=0; while [ $i -lt 4000 ]; do echo 'a line of complaints that nobody reads, again and again' >&2; i=$((i+1)); done; exit 1");
        Check.True(long_.Length < 400, "much to say");
        await Check.Throws<UsdException>(() => new UsdHelper(Path.Combine(folder, "none"), "x").RunAsync([], null, default), "no program");
    });

    private sealed class Now(Action<UsdProgress> then) : IProgress<UsdProgress>
    {
        public void Report(UsdProgress value) => then(value);
    }

    private static Task Stops() => InFolderAsync(async folder =>
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
        var mark = Path.Combine(folder, "pid");
        var clock = Stopwatch.StartNew();
        await Check.Throws<OperationCanceledException>(() => Pretend(folder, $"echo $$ > '{mark}'; exec sleep 20").RunAsync([], null, stop.Token), "stopped");
        Check.True(clock.Elapsed < TimeSpan.FromSeconds(10), "without waiting for it");
        var id = int.Parse((await File.ReadAllTextAsync(mark)).Trim(), System.Globalization.CultureInfo.InvariantCulture);
        for (var tries = 0; tries < 50 && IsRunning(id); tries++)
        {
            await Task.Delay(50);
        }

        Check.True(!IsRunning(id), "the program is gone");
    });

    /// <summary>Killed at once, it would leave files that aren't finished beside those of the user.</summary>
    private static Task CleansUp() => InFolderAsync(async folder =>
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));
        var (began, ended) = (Path.Combine(folder, "began"), Path.Combine(folder, "ended"));
        await Check.Throws<OperationCanceledException>(() => Pretend(folder, $"touch '{began}'; cat > /dev/null; sleep 0.2; rm '{began}'; touch '{ended}'").RunAsync([], null, stop.Token), "stopped");
        Check.True(File.Exists(ended) && !File.Exists(began), "it had the time for that");
    });

    private static bool IsRunning(int id)
    {
        try
        {
            using var process = Process.GetProcessById(id);
            return !process.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private const string Whole = """
        {"version":1,"file":"a.usda","up":"Z","meters":0.01,"frame":null,
         "models":[{"name":"A","key":"0123456789abcdef0123456789abcdef","low":[0,0,0],"high":[1,1,0],"points":3,"triangles":1,"materials":[0]}],
         "materials":[{"id":"0123456789abcdef0123456789abcdef","name":"Red","color":{"image":"image-1.png","channel":"rgb","scale":[1,1,1,1],"bias":[0,0,0,0],"space":"auto","wrap":["repeat","repeat"]},"roughness":{"value":0.5}}],
         "objects":[{"path":"/A","name":"A","model":0,"place":[1,0,0,0,0,1,0,0,0,0,1,0,0,0,0,1],"size":2,"hidden":false,"parts":["/A"]}],
         "lights":[],"cameras":[],"missing":[]}
        """;

    private static Task Checks() => InFolderAsync(async folder =>
    {
        var model = Path.Combine(folder, "0123456789abcdef0123456789abcdef.glb");
        await File.WriteAllBytesAsync(model, new byte[8]);
        async Task<UsdFile> ReadAsync(string scene)
        {
            await File.WriteAllTextAsync(Path.Combine(folder, UsdFile.SceneName), scene);
            return await UsdFile.ReadAsync(folder, default);
        }

        var whole = await ReadAsync(Whole);
        Check.Equal((2f, "image-1.png", 0.5f), (whole.Objects[0].Size, whole.Materials[0].Color!.Image, whole.Materials[0].Roughness!.Number), "what is in it");
        foreach (var (from, to) in new[]
        {
            ("\"version\":1", "\"version\":2"), ("\"materials\":[0]", "\"materials\":[1]"), ("\"key\":\"0", "\"key\":\"../"), ("\"key\":\"0", "\"key\":\"1"), ("\"id\":\"0", "\"id\":\"G"), ("\"model\":0", "\"model\":-1"),
            ("image-1.png", "../image.png"), ("\"size\":2", "\"size\":0"), ("\"triangles\":1", "\"triangles\":0"), ("[1,1,0]", "[1,1]"), ("\"missing\":[]", "\"missing\":null"),
            ("\"objects\":[{", "\"objects\":[null,{"), ("\"scale\":[1,1,1,1]", "\"scale\":[1]"), ("}],", "}"),
        })
        {
            Check.True(Whole.Contains(from, StringComparison.Ordinal), from);
            await Check.Throws<UsdException>(() => ReadAsync(Whole.Replace(from, to, StringComparison.Ordinal)), to);
        }

        var strange = await ReadAsync(Whole.Replace("\"name\":\"Red\"", """"
            "name":"Red","path":"/M","network":{"id":"a","name":"A","nodes":[{"id":"m","kind":"mix","inputs":[{"name":"mix","value":[1e20]}]}]}
            """".Trim(), StringComparison.Ordinal));
        Check.True(strange.Materials[0] is { Network: null, Color: not null } && strange.Missing.Single().Path == "/M", "strange nodes take nothing else with them");

        File.Delete(model);
        await Check.Throws<UsdException>(() => ReadAsync(Whole), "no shape");
    });

    private const string Room = """
        #usda 1.0
        (
            defaultPrim = "Room"
            metersPerUnit = 1
            upAxis = "Y"
        )
        def Xform "Room"
        {
            def Mesh "Board" (
                prepend apiSchemas = ["MaterialBindingAPI"]
            )
            {
                int[] faceVertexCounts = [4]
                int[] faceVertexIndices = [0, 1, 2, 3]
                point3f[] points = [(0, 0, 0), (2, 0, 0), (2, 1, 0), (0, 1, 0)]
                uniform token subdivisionScheme = "none"
                rel material:binding = </Room/Red>
                double3 xformOp:translate = (0, 3, 0)
                uniform token[] xformOpOrder = ["xformOp:translate"]
            }
            def Material "Red"
            {
                token outputs:surface.connect = </Room/Red/Surface.outputs:surface>
                def Shader "Surface"
                {
                    uniform token info:id = "UsdPreviewSurface"
                    color3f inputs:diffuseColor = (0.5, 0, 0)
                    token outputs:surface
                }
            }
            def SphereLight "Lamp"
            {
                float inputs:intensity = 12.566371
                bool inputs:normalize = 1
            }
            def Camera "Eye"
            {
                float focalLength = 24
                float verticalAperture = 12
                float horizontalAperture = 24
            }
            def BasisCurves "Hair"
            {
            }
        }
        """;

    private static Task ReadsScene(string python) => InFolderAsync(async folder =>
    {
        var file = Path.Combine(folder, "a room.usda");
        await File.WriteAllTextAsync(file, Room);
        var target = Directory.CreateDirectory(Path.Combine(folder, "out")).FullName;
        await Helper(python).RunAsync(["read", file, target], null, default);
        var scene = await UsdFile.ReadAsync(target, default);
        Check.Equal(("/Room/Board", "a room.usda"), (scene.Objects.Single().Path, scene.File), "the object");
        var model = scene.Models.Single();
        Check.Equal((2f, 1f, 4, 2), (model.High[0], model.High[1], model.Points, model.Triangles), "its shape");
        Check.True(ModelFile.Check(Path.Combine(target, $"{model.Key}.glb")), "a whole GLB file");
        Check.Equal(3f, scene.Objects[0].Place[13], "how high it is");
        Check.Equal(0.5f, scene.Materials[model.Materials.Single()].Color!.Color!.Value.X, "its color");
        Check.True(MathF.Abs(scene.Lights.Single().Strength - 1) < 1e-4f, "a light");
        Check.Equal((48f, 2f), (scene.Cameras.Single().Lens, scene.Cameras[0].Aspect), "a camera");
        Check.Equal("/Room/Hair", scene.Missing.Single().Path, "what can't be shown");
    });

    /// <summary>The whole way: a file becomes a scene, that is changed, and the layer becomes the changed scene again.</summary>
    private static Task WritesEdits(string python) => InFolderAsync(async folder =>
    {
        var file = Path.Combine(folder, "a room.usda");
        await File.WriteAllTextAsync(file, Room);
        var sizes = new UsdArrival.Sizes(0.16f, 0.05f, 14);
        async Task<(Scene Scene, UsdOrigin Origin, UsdFile File)> OpenAsync(string path, string name)
        {
            var target = Directory.CreateDirectory(Path.Combine(folder, name)).FullName;
            await Helper(python).RunAsync(["read", path, target], null, default);
            var read = await UsdFile.ReadAsync(target, default);
            var assets = new UsdAssets(read.Models.Select(model => (PictureName?)new PictureName("wall", model.Key)).ToArray(), new Dictionary<string, PictureName>(), "white.png");
            var (scene, origin) = UsdArrival.Make(new Scene("s", "Room", default), path, read, assets, sizes);
            return (scene, origin, read);
        }

        var (scene, origin, _) = await OpenAsync(file, "out");
        var board = scene.Pieces.Single(piece => piece.Lamp is null);
        var changed = scene with
        {
            Pieces = scene.Pieces.Select(piece => piece.Id == board.Id
                ? piece with { Placement = new Placement(new Triple(1, 2, 3), new Triple(0, 30, 0), 4), Look = new Look { Paint = "ffffff", Cover = 1 } }
                : piece with { Lamp = piece.Lamp! with { Strength = 5 } }).ToArray(),
            Light = scene.Light with { Sun = scene.Light.Sun * 2, SunTurn = 40, SunHeight = 50 },
            Shots = scene.Shots.Select(shot => shot with { View = new Viewpoint(new Triple(0, 1, 0), 30, 10, 5, 70) { Blur = 0.5f } }).ToArray(),
        };
        var edits = new UsdEdits(changed, origin, sizes);
        var description = Path.Combine(folder, "edits.json");
        await File.WriteAllTextAsync(description, edits.Write([folder], UsdFresh.None));
        var saved = UsdSaved.Read(await Helper(python).RunAsync(["write", description], null, default));
        Check.Equal(Path.Combine(folder, "a room edits.usda"), saved.File, "beside the file");
        Check.Equal(0, saved.Problems.Count + saved.Missed.Count, string.Join(' ', saved.Problems.Concat(saved.Missed.Select(note => note.Words))));
        Check.Equal(Room, await File.ReadAllTextAsync(file), "the file itself");

        var (again, _, after) = await OpenAsync(saved.File, "again");
        var there = again.Pieces.Single(piece => piece.Prim == board.Prim).Placement;
        Check.True((Places.Vector(there.Position) - new Vector3(1, 2, 3)).Length() < 1e-3f && MathF.Abs(there.Turn.Y - 30) < 0.01f && MathF.Abs(there.Size - 4) < 1e-3f, $"where it is: {there}");
        Check.Equal(1f, after.Materials[after.Models.Single().Materials.Single()].Color!.Color!.Value.X, "its color");
        Check.Equal(string.Join(' ', changed.Pieces.Where(piece => piece.Lamp is not null).Select(piece => piece.Lamp!.Strength)), string.Join(' ', again.Pieces.Where(piece => piece.Lamp is not null).Select(piece => MathF.Round(piece.Lamp!.Strength, 3))), "its lamps");
        Check.True(origin.Sun is null || (MathF.Abs(again.Light.Sun - changed.Light.Sun) < 1e-3f && MathF.Abs(again.Light.SunTurn - 40) < 0.01f && MathF.Abs(again.Light.SunHeight - 50) < 0.01f), "its main light");
        var view = again.Shots[0].View;
        Check.True(MathF.Abs(view.Lens - 70) < 1e-3f && MathF.Abs(view.Turn - 30) < 0.01f && MathF.Abs(view.Distance - 5) < 1e-3f && MathF.Abs(view.Blur - 0.5f) < 1e-3f, $"its camera: {view}");
    });
}
