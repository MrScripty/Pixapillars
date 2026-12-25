using System.Text;
using System.Text.Json.Nodes;
using Pixapillars.Generation;
using Pixapillars.Pumas;

namespace Pixapillars.Tests;

public static class ContractTests
{
    public static IEnumerable<(string, Func<Task>)> All =>
    [
        ("the real FLUX.3 descriptor gives every setting", RealDescriptor),
        ("requests carry every setting in the prompt form", EncodesPromptForm),
        ("a change carries the picture after the prompt", EncodesChange),
        ("models that only take text get no undeclared settings", TextOnlyModel),
        ("models that don't make images are left out", SkipsOtherModels),
        ("an unavailable image model is listed with its reason", UnavailableModel),
        ("real models are offered for the jobs they can do", RealJobs),
        ("3D requests carry the picture and every setting", EncodesShape),
        ("questions become a decision about one picture", EncodesQuestions),
        ("answers and vectors are checked before use", ChecksReadings),
        ("3D events are checked before use", ChecksShapeEvents),
        ("a model that failed to load isn't taken for a loaded one", IgnoresFailed),
        ("an old contract is refused with advice", OldContract),
        ("results are checked before use", ChecksResults),
        ("failures keep the outcome Pumas reported", ParsesFailures),
        ("only addresses on this computer are accepted", LoopbackOnly),
        ("settings are fitted to the model", FitsSettings),
        ("sizes follow shape, area and limits", Sizes),
        ("model names read well", Names),
        ("only ready libraries are considered", ReadyLibraries),
    ];

    private static Task RealDescriptor()
    {
        var model = Samples.Flux3;
        Check.Equal("flux-3-image-klein", model.Alias, "alias");
        Check.Equal("FLUX.3 Image Klein", model.DisplayName, "name");
        Check.Equal(PromptFormat.Prompt, model.PromptFormat, "prompt format");
        Check.Equal(new NumericOption(64, 4096, 16, 1024), model.Width, "width is the output bound, not the reference image's");
        Check.Equal(16d, model.Steps!.Default, "steps default");
        Check.Equal(1d, model.Guidance!.Default, "guidance default");
        Check.Equal("euler", model.Sampler!.Default, "sampler default");
        Check.True(model.Scheduler is { Default: null, Values.Count: > 10 }, "schedulers without a default");
        Check.Equal(4000, model.MaxPromptCharacters, "prompt limit");
        return Task.CompletedTask;
    }

    private static Task EncodesPromptForm()
    {
        var body = JsonNode.Parse(PumasContract.EncodeRequest(Samples.Request))!;
        Check.Equal("prompt", (string?)body["input"]!["kind"], "input kind");
        Check.Equal("a red kite", (string?)body["input"]!["parts"]![0]!["text"], "prompt");
        Check.Equal("""{"kind":"image_generation","width":1024,"height":768,"seed":7,"steps":8,"guidance":1,"sampling_method":"euler","scheduler":"simple"}""", body["options"]!.ToJsonString(), "options");
        Check.True(body["stream"] is null, "images don't stream");
        return Task.CompletedTask;
    }

    private static Task EncodesChange()
    {
        Check.Equal(4_194_304L, Samples.Flux3.Reference!.Pixels, "FLUX.3 takes a picture to change");
        var body = JsonNode.Parse(PumasContract.EncodeRequest(Samples.Request with { Reference = new byte[] { 1, 2, 3 } }))!;
        Check.Equal(
            """[{"kind":"text","text":"a red kite"},{"kind":"image","encoding":"png","data_base64":"AQID"}]""",
            body["input"]!["parts"]!.ToJsonString(),
            "parts");
        return Task.CompletedTask;
    }

    private static Task TextOnlyModel()
    {
        var model = Parse("""{"capability":"image_generation","input_formats":["text"],"availability":{"state":"available"},"option_bounds":[{"option":"width","minimum":256,"maximum":2048,"multiple_of":8}],"brand_new_field":1}""")!;
        Check.Equal(PromptFormat.Text, model.PromptFormat, "format");
        Check.True(model.Reference is null, "no pictures to change");
        var settings = GenerationSettings.DefaultsFor(model);
        Check.True(settings is { Steps: null, Guidance: null, Sampler: null, Scheduler: null }, "no undeclared settings");
        var request = Samples.Request with { Model = model, Steps = null, Guidance = null, Sampler = null, Scheduler = null };
        var body = JsonNode.Parse(PumasContract.EncodeRequest(request))!;
        Check.Equal("""{"kind":"image_generation","width":1024,"height":768,"seed":7}""", body["options"]!.ToJsonString(), "options");
        return Task.CompletedTask;
    }

    private static Task SkipsOtherModels()
    {
        Check.True(Parse("""{"capability":"image_generation","availability":{"state":"unavailable","reason":"model_task_mismatch"}}""") is null, "task mismatch");
        Check.True(Parse("""{"capability":"image_generation","availability":{"state":"unavailable","reason":"unsupported_adapter"}}""") is null, "no adapter");
        Check.True(Parse("""{"capability":"chat_generation","availability":{"state":"available"}}""") is null, "chat");
        return Task.CompletedTask;
    }

    private static Task UnavailableModel()
    {
        var model = Parse("""{"capability":"image_generation","availability":{"state":"unavailable","reason":"runtime_stopped","detail":"the runtime is stopped"}}""")!;
        Check.True(!model.Available, "not available");
        Check.Equal("the runtime is stopped", model.UnavailableReason, "reason");
        return Task.CompletedTask;
    }

    private static Task RealJobs()
    {
        var models = PumasContract.ParseServedModels(Samples.ServedJobs).Models;
        Check.Equal(
            "Labels d1 2B True,Search EmbeddingGemma 2 True,Labels Laya False,Shapes TRELLIS 2 True",
            string.Join(',', models.Select(model => $"{model.Job} {model.DisplayName} {model.Available}")),
            "jobs");
        Check.Equal(PumasContract.TextOnly, models.Single(model => !model.Available).UnavailableReason, "why Laya can't label pictures");
        var trellis = Samples.Trellis;
        Check.Equal(new NumericOption(512, 1536, 512, null), trellis.Resolution, "resolution");
        Check.Equal(new ChoiceOption(["auto", "matting", "threshold"], "auto"), trellis.Background, "background");
        Check.Equal(new PictureLimits(8388608, 4194304, 4096), trellis.Limits, "largest picture");
        Check.Equal(new ShapeSettings(1024, "auto", null, null), ShapeSettings.DefaultsFor(trellis), "defaults");
        Check.Equal(
            new ShapeSettings(1536, "matting", null, "png", false),
            new ShapeSettings(9999, "matting", "gone", "png", false).FitTo(trellis),
            "fitted");
        Check.True(models.SequenceEqual(PumasContract.ParseServedModels(Samples.ServedJobs).Models), "the same answer means no change");
        return Task.CompletedTask;
    }

    private static Task EncodesShape()
    {
        var body = JsonNode.Parse(PumasContract.EncodeRequest(
            new ShapeRequest("r1", Samples.Trellis, "png"u8.ToArray(), 7, 512, "auto", null, "webp")))!;
        Check.Equal("""{"kind":"image","encoding":"png","data_base64":"cG5n"}""", body["input"]!.ToJsonString(), "picture");
        Check.Equal(
            """{"kind":"mesh_generation","seed":7,"resolution":512,"background_removal":"auto","texture_format":"webp"}""",
            body["options"]!.ToJsonString(),
            "options");
        Check.True((bool)body["stream"]!, "progress is streamed");
        return Task.CompletedTask;
    }

    private static readonly ChoiceQuestion[] Questions = [new("What is it?", [("Teapot", "Any vessel for tea"), ("Flower", null)])];

    private static Task EncodesQuestions()
    {
        var body = JsonNode.Parse(PumasContract.EncodeQuestions("r1", Samples.Reader(ModelJob.Labels), "png"u8.ToArray(), Questions))!;
        Check.Equal(
            """{"kind":"decision","state":null,"questions":{"q1":{"type":"choice","instructions":"What is it?","criteria":{"Teapot":"Any vessel for tea","Flower":null}}},"images":[{"encoding":"png","data_base64":"cG5n"}]}""",
            body["input"]!.ToJsonString(),
            "input");
        return Task.CompletedTask;
    }

    private static Task ChecksReadings()
    {
        PumasOutcome Answer(string answers) => PumasContract.ParseAnswers(
            Encoding.UTF8.GetBytes($$$"""{"request_id":"r1","result":{"kind":"decisions","answers":{{{answers}}}}}"""), "r1", Questions);
        Check.True(
            Answer("""{"q1":{"type":"choice","choice":"Teapot","confidence":0.97}}""") is AnswersResult { Answers: [{ Label: "Teapot", Confidence: 0.97 }] },
            "answer");
        foreach (var bad in new[]
        {
            "{}", """{"q1":{"choice":"Kettle","confidence":0.9}}""", """{"q1":{"choice":"Teapot","confidence":7}}""", """{"q1":"Teapot"}""",
        })
        {
            Check.True(Answer(bad) is PumasFailure { Kind: FailureKind.Unknown }, $"rejects {bad}");
        }

        PumasOutcome Vector(string vectors) => PumasContract.ParseVector(
            Encoding.UTF8.GetBytes($$$"""{"request_id":"r1","result":{"kind":"embeddings","vectors":{{{vectors}}}}}"""), "r1");
        Check.True(Vector("[[0.5,-1]]") is VectorResult { Vector: [0.5f, -1f] }, "vector");
        foreach (var bad in new[] { "[]", "[[]]", """[["a"]]""", "null" })
        {
            Check.True(Vector(bad) is PumasFailure, $"rejects {bad}");
        }

        return Task.CompletedTask;
    }

    private static Task ChecksShapeEvents()
    {
        (JobProgress? Progress, PumasOutcome? Outcome) Event(string json) => PumasContract.ParseShapeEvent(Encoding.UTF8.GetBytes(json), "r1");
        Check.Equal(new JobProgress("write", 7, 7), Event("""{"kind":"progress","phase":"write","step":7,"total_steps":7}""").Progress, "progress");
        Check.True(Event("""{"kind":"started"}""") is (null, null), "nothing to say");
        Check.True(
            Event("""{"kind":"failed","error":{"code":"provider_failure","outcome":"unknown","message":"out of memory"}}""").Outcome
                is PumasFailure { Message: "out of memory", Kind: FailureKind.Unknown },
            "failure");
        var good = """{"kind":"completed","request_id":"r1","result":{"kind":"mesh","artifact":{"id":"ab12","media_type":"model/gltf-binary","bytes":80,"sha256":"HASH"},"vertices":3,"faces":1,"seed":7}}"""
            .Replace("HASH", new string('a', 64), StringComparison.Ordinal);
        Check.True(Event(good).Outcome is ShapeArtifact { Id: "ab12", Bytes: 80, Faces: 1, Seed: 7 }, "finished");
        foreach (var (from, to) in new[]
        {
            ("ab12", "../rpc"), ("r1", "r2"), ("model/gltf-binary", "text/html"), ("\"bytes\":80", "\"bytes\":99999999999"), ("\"faces\":1,", string.Empty),
        })
        {
            Check.True(Event(good.Replace(from, to, StringComparison.Ordinal)).Outcome is PumasFailure, $"rejects {to}");
        }

        return Task.CompletedTask;
    }

    private static async Task OldContract() => await Check.Throws<PumasException>(
        () => Task.FromResult(PumasContract.ParseServedModels("""{"supported_contract_versions":[2],"models":[]}"""u8)),
        "unsupported contract");

    private static Task ChecksResults()
    {
        PumasOutcome Result(string body) => PumasContract.ParsePicture(Encoding.UTF8.GetBytes(body), "r1");
        var png = Convert.ToBase64String(Samples.Png(64, 32));
        var good = Result($$$"""{"contract_version":1,"request_id":"r1","result":{"kind":"image","png_base64":"{{{png}}}","seed":9}}""");
        Check.True(good is PictureResult { Width: 64, Height: 32, Seed: 9 }, "good result");
        foreach (var bad in new[]
        {
            $$$"""{"request_id":"other","result":{"kind":"image","png_base64":"{{{png}}}","seed":9}}""",
            """{"request_id":"r1","result":{"kind":"image","png_base64":"bm90IGEgcG5n","seed":9}}""",
            """{"request_id":"r1","result":{"kind":"image","png_base64":"***","seed":9}}""",
            $$$"""{"request_id":"r1","result":{"kind":"image","png_base64":"{{{png}}}"}}""",
            """{"request_id":"r1"}""",
            "not json",
        })
        {
            Check.True(Result(bad) is PumasFailure { Kind: FailureKind.Unknown }, $"rejects {bad}");
        }

        return Task.CompletedTask;
    }

    private static Task ParsesFailures()
    {
        var busy = PumasContract.ParseFailure("""{"error":{"code":"gateway_capacity","message":"busy"}}"""u8, 503, TimeSpan.FromSeconds(3));
        Check.True(busy is { Kind: FailureKind.NotAdmitted, IsTemporary: true, RetryAfter.TotalSeconds: 3 }, "busy");
        var invalid = PumasContract.ParseFailure("""{"error":{"code":"invalid_request","outcome":"not_admitted","message":"no"}}"""u8, 400, null);
        Check.True(invalid is { Kind: FailureKind.NotAdmitted, IsTemporary: false, Message: "no" }, "invalid");
        var lost = PumasContract.ParseFailure("""{"error":{"code":"provider_failure","outcome":"unknown","message":"crashed"}}"""u8, 502, null);
        Check.True(lost is { Kind: FailureKind.Unknown, IsTemporary: false }, "unknown outcome");
        var gone = PumasContract.ParseFailure("""{"error":{"code":"model_not_found","outcome":"not_admitted","message":"GET /v1/served-models"}}"""u8, 404, null);
        Check.True(!gone.IsTemporary && !gone.Message.Contains("GET", StringComparison.Ordinal), "an unloaded model is explained plainly");
        Check.True(PumasContract.ParseFailure("<html>"u8, 500, null).Kind == FailureKind.Unknown, "unreadable error");
        return Task.CompletedTask;
    }

    private static Task LoopbackOnly()
    {
        foreach (var (typed, expected) in new[]
        {
            ("8080", "http://127.0.0.1:8080/"), ("127.0.0.1:81", "http://127.0.0.1:81/"), (" http://localhost:9/v1 ", "http://localhost:9/"),
        })
        {
            Check.True(PumasContract.TryLoopbackUri(typed, out var uri), typed);
            Check.Equal(expected, uri.AbsoluteUri, typed);
        }

        foreach (var typed in new[] { "", "example.com:80", "http://10.0.0.2:80", "https://127.0.0.1:1", "http://me@localhost:1", "file:///etc" })
        {
            Check.True(!PumasContract.TryLoopbackUri(typed, out _), $"refuses {typed}");
        }

        return Task.CompletedTask;
    }

    private static Task FitsSettings()
    {
        var model = Samples.Flux3;
        var fitted = new GenerationSettings(1001, 99999, 0, -3, "removed-sampler", "karras").FitTo(model);
        Check.Equal(new GenerationSettings(1008, 4096, 1, 0, "euler", "karras"), fitted, "fitted settings");
        Check.Equal(16, new GenerationSettings(512, 512, null, null, null, null).FitTo(model).Steps, "missing steps take the default");
        return Task.CompletedTask;
    }

    private static Task Sizes()
    {
        var model = Samples.Flux3;
        Check.Equal((1024, 1024), ImageSize.For(model, AspectRatio.Common[0], SizePreset.Common[2]), "square");
        foreach (var aspect in AspectRatio.Common)
        {
            foreach (var preset in SizePreset.Common)
            {
                var (width, height) = ImageSize.For(model, aspect, preset);
                Check.True(width % 16 == 0 && height % 16 == 0 && width <= 4096 && height <= 4096, $"{aspect} {preset}: {width}x{height}");
                Check.True(Math.Abs(((double)width / height / aspect.Value) - 1) < 0.05, $"{aspect} {preset} keeps its shape");
                Check.Equal((aspect, preset), ImageSize.Match(model, width, height), "round trip");
            }
        }

        var small = model with { Width = model.Width with { Maximum = 1024 }, Height = model.Height with { Maximum = 1024 } };
        var (limitedWidth, limitedHeight) = ImageSize.For(small, AspectRatio.Common[3], SizePreset.Common[4]);
        Check.True(limitedWidth == 1024 && limitedHeight == 576, $"limited: {limitedWidth}x{limitedHeight}");
        return Task.CompletedTask;
    }

    private static Task Names()
    {
        foreach (var (id, name) in new[]
        {
            ("diffusion/flux/unsloth--flux-3-image-klein-gguf__files_8e79c3a101fd", "FLUX.3 Image Klein"),
            ("flux.3-image-klein", "FLUX.3 Image Klein"),
            ("diffusion/tongyi-mai/tongyi-mai--z-image-turbo__bundle_3af3fa2de99a", "Z Image Turbo"),
            ("diffusion/cc-nms/tiny-sd-turbo", "Tiny SD Turbo"),
        })
        {
            Check.Equal(name, ModelNames.Friendly(id), id);
        }

        return Task.CompletedTask;
    }

    private static Task IgnoresFailed()
    {
        var served = JsonNode.Parse(Samples.ServedModels)!;
        var failed = served["models"]![0]!.DeepClone();
        failed["load_state"] = "failed";
        failed["profile"] = "other";
        served["models"]!.AsArray().Add(failed);
        Check.Equal(1, PumasContract.ParseServedModels(Encoding.UTF8.GetBytes(served.ToJsonString())).Models.Count, "loaded models");
        return Task.CompletedTask;
    }

    private static Task ReadyLibraries()
    {
        var listing = """{"registry_state":"observed","libraries":[{"library_root":"/a","owner":{"status":"ready"}},{"library_root":"/b","owner":{"status":"claiming"}},{"library_root":"/c"}]}"""u8.ToArray();
        Check.Equal("/a", PumasLocator.ReadyLibraries(listing).Single(), "ready library");
        Check.Equal(0, PumasLocator.ReadyLibraries("""{"registry_state":"unavailable"}"""u8.ToArray()).Count, "no registry");
        return Task.CompletedTask;
    }

    private static ImageModel? Parse(string capability) => PumasContract.ParseServedModels(Encoding.UTF8.GetBytes(
        $$"""{"supported_contract_versions":[1],"models":[{"model":"m","model_id":"diffusion/m","provider":"torch","capabilities":[{{capability}}]}]}"""))
        .Models.OfType<ImageModel>().SingleOrDefault();
}
