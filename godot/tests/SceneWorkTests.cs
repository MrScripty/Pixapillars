using System.Text;
using System.Text.Json.Nodes;
using Pixapillars.Generation;
using Pixapillars.Library;
using Pixapillars.Pumas;
using Pixapillars.Scenes;

namespace Pixapillars.Tests;

/// <summary>What models do for a scene: videos of shots, changed images, and 3D models in the place of images.</summary>
public static class SceneWorkTests
{
    private const string Served = """
        {"supported_contract_versions":[1],"models":[
          {"model":"ltx-2.3","model_id":"video/ltx","provider":"sd_cpp","load_state":"ready","capabilities":[
            {"capability":"video_generation","input_formats":["text","prompt"],"input_modalities":["text","image"],"availability":{"state":"available"},
             "option_bounds":[
               {"option":"width","minimum":64,"maximum":4096,"multiple_of":32,"default":768},
               {"option":"height","minimum":64,"maximum":4096,"multiple_of":32,"default":512},
               {"option":"frames","minimum":1,"maximum":4294967295,"multiple_of":8,"offset":1,"default":97},
               {"option":"fps","minimum":1,"maximum":4294967295,"default":24}]}]},
          {"model":"wan","model_id":"video/wan","provider":"torch","load_state":"ready","capabilities":[
            {"capability":"video_generation","input_formats":["text"],"input_modalities":["text"],"availability":{"state":"available"},"option_bounds":[]}]}]}
        """;

    public static IEnumerable<(string, Func<Task>)> All =>
    [
        ("video models are found with what they offer", FindsVideoModels),
        ("a video keeps to sizes and lengths the model takes", PlansVideo),
        ("a video request carries the first picture after the words", EncodesVideo),
        ("video events are checked before use", ChecksVideoEvents),
        ("a video is followed, fetched, checked and cleared away", MakesVideo),
        ("a change stays in the painted area", BlendsArea),
        ("a changed image keeps what is transparent", KeepsAlpha),
        ("an object is found in its mask", FindsBounds),
        ("a 3D model takes the place of its image", StandsInPlace),
        ("keys follow when a 3D model replaces an image", KeysFollow),
        ("versions of an image are found over several steps", FindsVersions),
    ];

    private static VideoModel[] Models => PumasContract.ParseServedModels(Encoding.UTF8.GetBytes(Served)).Models.Cast<VideoModel>().ToArray();

    private static Task FindsVideoModels()
    {
        Check.True(Models is [{ Job: ModelJob.Videos, Start: not null, Frames.Offset: 1, Fps.Default: 24 }, { Start: null, Fps: null }], "both");
        Check.True(PumasContract.ParseServedModels(Samples.ServedModels).Models.All(model => model is ImageModel), "an image model isn't one");
        return Task.CompletedTask;
    }

    private static Task PlansVideo()
    {
        var (ltx, wan) = (Models[0], Models[1]);
        Check.Equal(new VideoPlan(832, 480, 73, 24), VideoPlan.For(ltx, 16 / 9d, 3), "three seconds");
        Check.Equal(241, VideoPlan.For(ltx, 1, 60).Frames, "no longer than ten seconds");
        Check.Equal(1, VideoPlan.For(ltx, 1, 0.01).Frames, "at least one frame");
        Check.True(VideoPlan.For(wan, 9 / 16d, 2) is { Fps: 24, Frames: 49 } upright && upright.Height > upright.Width, "without bounds");
        return Task.CompletedTask;
    }

    private static VideoRequest Request(byte[]? start) => new("v1", Models[0], "she waves", 832, 480, 73, 24, 7) { Start = start is null ? default(ReadOnlyMemory<byte>?) : start };

    private static Task EncodesVideo()
    {
        var body = JsonNode.Parse(PumasContract.EncodeRequest(Request([1, 2, 3])))!;
        Check.Equal("video_generation video_artifact true", $"{body["capability"]} {body["output"]} {body["stream"]}", "what is asked");
        Check.Equal("""{"kind":"video_generation","width":832,"height":480,"frames":73,"fps":24,"seed":7}""", body["options"]!.ToJsonString(), "options");
        Check.Equal("text image AQID", $"{body["input"]!["parts"]![0]!["kind"]} {body["input"]!["parts"]![1]!["kind"]} {body["input"]!["parts"]![1]!["data_base64"]}", "parts");
        Check.Equal("""{"kind":"text","text":"she waves"}""", JsonNode.Parse(PumasContract.EncodeRequest(Request(null)))!["input"]!.ToJsonString(), "words alone");
        return Task.CompletedTask;
    }

    private static string Finished(byte[] file, string id = "v1") =>
        $$$"""{"kind":"completed","request_id":"{{{id}}}","result":{"kind":"video","artifact":{"id":"abc123","media_type":"video/webm","bytes":{{{file.Length}}},"sha256":"{{{Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(file))}}}"},"width":832,"height":480,"frames":73,"fps":24,"seed":7}}""";

    private static Task ChecksVideoEvents()
    {
        PumasOutcome? Outcome(string json) => PumasContract.ParseVideoEvent(Encoding.UTF8.GetBytes(json), "v1").Outcome;
        var good = Finished([1, 2, 3]);
        Check.True(Outcome(good) is VideoArtifact { Id: "abc123", Bytes: 3, Extension: ".webm", Seed: 7 }, "finished");
        foreach (var (from, to) in new[] { ("abc123", "../rpc"), ("v1", "v2"), ("video/webm", "text/html"), ("\"bytes\":3", "\"bytes\":0"), ("\"kind\":\"video\"", "\"kind\":\"mesh\"") })
        {
            Check.True(Outcome(good.Replace(from, to, StringComparison.Ordinal)) is PumasFailure, $"rejects {to}");
        }

        return Task.CompletedTask;
    }

    private static async Task MakesVideo()
    {
        using var server = new FakePumas();
        byte[] file = [9, 8, 7, 6];
        server.Artifact = file;
        server.OnGenerate = (context, _) => FakePumas.Stream(
            context, $"event: progress\ndata: {{\"kind\":\"progress\",\"phase\":\"sampling\",\"step\":2,\"total_steps\":8}}\n\nevent: completed\ndata: {Finished(file)}\n\n");
        using var client = new PumasClient();
        var steps = new List<JobProgress>();
        var outcome = await client.GenerateAsync(server.Endpoint, Request(null), new Report(steps), default);
        Check.True(outcome is VideoResult { Extension: ".webm", Seed: 7 } video && video.File.SequenceEqual(file), $"outcome {outcome}");
        Check.Equal(new JobProgress("sampling", 2, 8), steps.Single(), "progress");
        Check.True(server.Artifact is null, "Pumas's copy is removed");
    }

    private static byte[] Filled(int count, byte value, byte alpha) =>
        Enumerable.Range(0, count).SelectMany(_ => new[] { value, value, value, alpha }).ToArray();

    private static Task BlendsArea()
    {
        const int Edge = 100;
        var area = Retouch.AreaOf([new BrushStroke(true, 0.2f, false, StrokePath.From(0.5f, 0.5f)), new BrushStroke(false, 0.05f, false, StrokePath.From(0.5f, 0.5f))], Edge, Edge);
        var result = Retouch.Blend(Filled(Edge * Edge, 10, 255), Filled(Edge * Edge, 210, 255), Edge, Edge, area);
        byte At(int x, int y) => result[((y * Edge) + x) * 4];
        Check.Equal((10, 10, 210, 10), ((int)At(5, 50), (int)At(74, 50), (int)At(62, 50), (int)At(50, 50)), "outside, just outside, in it, taken away again");
        Check.True(At(70, 50) is > 10 and < 210, "a soft border");
        return Task.CompletedTask;
    }

    private static Task KeepsAlpha()
    {
        var result = Retouch.Blend([.. Filled(1, 10, 0), .. Filled(1, 10, 255)], Filled(2, 90, 255), 2, 1, null);
        Check.Equal("90 90 90 0 90 90 90 255", string.Join(' ', result), "all changed but the transparency");
        return Task.CompletedTask;
    }

    private static Task FindsBounds()
    {
        var mask = new Mask(new byte[100], 10, 10);
        Check.Equal(Bounds.All, Bounds.Of(mask), "an empty mask");
        (mask.Values[23], mask.Values[57]) = (255, 200);
        Check.Equal(new Bounds(0.3f, 0.2f, 0.8f, 0.6f), Bounds.Of(mask), "from corner to corner");
        return Task.CompletedTask;
    }

    private static Task StandsInPlace()
    {
        // An image 2 wide and 1 high; the object covers its right half, from a tenth above its foot to a tenth below its top.
        var image = new Placement(new Triple(1, 0, 0), default, 2);
        var covers = new Bounds(0.5f, 0.1f, 1, 0.9f);
        var box = new Triple(1, 2, 1);
        var standing = Standing.For(image, 2, covers, box);
        Check.True(Math.Abs(standing.Size - 0.8f) < 1e-5 && standing.Position == new Triple(1.5f, 0, 0), $"as high as in the image, on the floor {standing}");

        var raised = Standing.For(image with { Position = new Triple(1, 3, 0), Turn = new Triple(0, 90, 0) }, 2, covers, box);
        Check.True(Math.Abs(raised.Position.X - 1) < 1e-5 && Math.Abs(raised.Position.Y - 3.1f) < 1e-5 && Math.Abs(raised.Position.Z + 0.5f) < 1e-5, $"turned and in the air {raised.Position}");
        return Task.CompletedTask;
    }

    private static Task KeysFollow()
    {
        var piece = SceneTests.Shape("a") with { Kind = PieceKind.Picture, Cutout = 0.3f, Placement = new Placement(default, default, 1) };
        var shot = new Shot("1", "1", new Viewpoint(default, 0, 0, 4, 50)).WithPlace("a", 5, new Placement(new Triple(2, 0, 0), default, 1), false);
        var scene = new Scene("s", "Yard", DateTimeOffset.Now) { Pieces = [piece, SceneTests.Shape("b")], Shots = [shot] };
        var next = Standing.Replace(scene, "a", new PictureName("w", "cut"), 1, new Bounds(0, 0.5f, 1, 1), new Triple(1, 1, 1));
        Check.True(next.Find("a") is { Kind: PieceKind.Shape, IsCut: false, Placement.Size: 0.5f, Picture.Image: "cut" }, "the object");
        Check.True(next.Shots[0].Moves["a"][0].Placement is { Size: 0.5f, Position.X: 2 }, "its key");
        Check.Equal(scene.Find("b"), next.Find("b"), "others stay");
        return Task.CompletedTask;
    }

    private static Task FindsVersions()
    {
        var wall = new Wall("w", "pots", DateTimeOffset.Now);
        GalleryImage Made(int number, int? of) => Samples.Image(number) with { Change = of is null ? null : new PictureChange($"image{of}", "blue") };
        foreach (var image in new[] { Made(1, null), Made(2, 1), Made(3, null), Made(4, 2), Made(5, 99) })
        {
            wall.Add(image);
        }

        string Versions(int number) => string.Join(' ', Library.Versions.Of(wall.Find($"image{number}")!).Select(image => image.Number));
        Check.Equal(("1 2 4", "1 2 4", "3", "5"), (Versions(4), Versions(1), Versions(3), Versions(5)), "families");
        return Task.CompletedTask;
    }

    private sealed class Report(List<JobProgress> seen) : IProgress<JobProgress>
    {
        void IProgress<JobProgress>.Report(JobProgress value) => seen.Add(value);
    }
}
