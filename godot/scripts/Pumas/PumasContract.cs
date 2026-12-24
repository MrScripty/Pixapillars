using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Pixapillars.Pumas;

/// <summary>
/// Encodes and decodes Pumas model-operation contract v1. Everything a server
/// sends is checked here; unknown added fields are ignored, as the contract asks.
/// </summary>
public static class PumasContract
{
    public const int ContractVersion = 1;
    private const int AdvertisementSchemaVersion = 1;
    private const long DefaultMaxResponseBytes = 32L * 1024 * 1024;
    private const long HardMaxResponseBytes = 256L * 1024 * 1024;
    private const long MaxArtifactBytes = 512L * 1024 * 1024;
    private const int MaxVectorLength = 8192;
    private const string MaskRole = "mask";

    public const string TextOnly = "Reads text only, not images";
    private static readonly byte[] PngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    public static PumasEndpoint ParseAdvertisement(ReadOnlySpan<byte> json)
    {
        var root = ParseObject(json, "Pumas's description");
        if (Number(root, "advertisement_schema_version") is not AdvertisementSchemaVersion)
        {
            throw new PumasException("This Pumas version describes itself in a way Pixapillars doesn't understand.");
        }

        var address = Text(root, "endpoint");
        if (!TryLoopbackUri(address, out var uri))
        {
            throw new PumasException("Pumas reported an address that isn't on this computer.");
        }

        var instance = root["instance"] as JsonObject;
        return new PumasEndpoint(
            uri,
            Text(instance, "pumas_version") ?? "unknown",
            Text(instance, "library_root") ?? string.Empty,
            Text(root, "service_generation") ?? string.Empty);
    }

    public static bool TryLoopbackUri(string? address, out Uri uri)
    {
        uri = null!;
        if (string.IsNullOrWhiteSpace(address))
        {
            return false;
        }

        var text = address.Trim();
        if (text.All(char.IsAsciiDigit))
        {
            text = $"127.0.0.1:{text}";
        }

        if (!text.Contains("://", StringComparison.Ordinal))
        {
            text = $"http://{text}";
        }

        if (!Uri.TryCreate(text, UriKind.Absolute, out var parsed)
            || parsed.Scheme != Uri.UriSchemeHttp
            || !parsed.IsLoopback
            || parsed.UserInfo.Length > 0)
        {
            return false;
        }

        uri = new Uri(parsed.GetLeftPart(UriPartial.Authority) + "/");
        return true;
    }

    public static ServedModels ParseServedModels(ReadOnlySpan<byte> json)
    {
        var root = ParseObject(json, "the list of loaded models");
        var versions = root["supported_contract_versions"] as JsonArray;
        if (versions is null || !versions.Any(node => AsDouble(node) is ContractVersion))
        {
            throw new PumasException("This Pumas version doesn't support the requests Pixapillars makes. Update to 0.9.0 or later.");
        }

        var models = (root["models"] as JsonArray ?? []).OfType<JsonObject>().SelectMany(ParseModel).ToArray();

        var limit = Number(root, "max_response_bytes") is { } bytes && bytes > 0
            ? (long)Math.Min(bytes, HardMaxResponseBytes)
            : DefaultMaxResponseBytes;
        return new ServedModels(models, limit);
    }

    public static byte[] EncodeRequest(ImageRequest request)
    {
        var options = new JsonObject
        {
            ["kind"] = "image_generation",
            ["width"] = request.Width,
            ["height"] = request.Height,
            ["seed"] = request.Seed,
        };
        AddIfPresent(options, "steps", request.Steps);
        AddIfPresent(options, "guidance", request.Guidance);
        AddIfPresent(options, "sampling_method", request.Sampler);
        AddIfPresent(options, "scheduler", request.Scheduler);
        AddIfPresent(options, "strength", request.Strength);

        var input = request.Model.PromptFormat == PromptFormat.Prompt ? Prompt(request.Prompt, request.Reference, request.Mask) : Words(request.Prompt);
        return Encode(request.RequestId, request.Model, "image_generation", input, "png_base64", options);
    }

    public static byte[] EncodeRequest(VideoRequest request)
    {
        var options = new JsonObject
        {
            ["kind"] = "video_generation",
            ["width"] = request.Width,
            ["height"] = request.Height,
            ["frames"] = request.Frames,
            ["fps"] = request.Fps,
            ["seed"] = request.Seed,
        };
        var input = request.Start is null ? Words(request.Prompt) : Prompt(request.Prompt, request.Start);
        return Encode(request.RequestId, request.Model, "video_generation", input, "video_artifact", options, stream: true);
    }

    public static byte[] EncodeRequest(ShapeRequest request)
    {
        var options = new JsonObject { ["kind"] = "mesh_generation", ["seed"] = request.Seed };
        AddIfPresent(options, "resolution", request.Resolution);
        AddIfPresent(options, "background_removal", request.Background);
        AddIfPresent(options, "uv_unwrap", request.Unwrap);
        AddIfPresent(options, "texture_format", request.TextureFormat);

        // Minutes of work: the stream says how far it is.
        return Encode(request.RequestId, request.Model, "mesh_generation", Picture(request.Png), "mesh_artifact", options, stream: true);
    }

    /// <summary>Asks every question about one picture. The picture itself is the whole state.</summary>
    public static byte[] EncodeQuestions(string requestId, ReadingModel model, ReadOnlyMemory<byte> png, IReadOnlyList<ChoiceQuestion> questions)
    {
        var asked = new JsonObject();
        for (var index = 0; index < questions.Count; index++)
        {
            var criteria = new JsonObject();
            foreach (var (label, description) in questions[index].Labels)
            {
                criteria[label] = description;
            }

            asked[QuestionId(index)] = new JsonObject
            {
                ["type"] = "choice",
                ["instructions"] = questions[index].Text,
                ["criteria"] = criteria,
            };
        }

        var picture = Picture(png);
        picture.Remove("kind");
        var input = new JsonObject
        {
            ["kind"] = "decision",
            ["state"] = null,
            ["questions"] = asked,
            ["images"] = new JsonArray(picture),
        };
        return Encode(requestId, model, "decision", input, "decisions", null);
    }

    public static byte[] EncodeEmbedding(string requestId, ReadingModel model, ReadOnlyMemory<byte> png) =>
        Encode(requestId, model, "multimodal_embedding", Picture(png), "embeddings_float32", null);

    public static byte[] EncodeEmbedding(string requestId, ReadingModel model, string text) =>
        Encode(requestId, model, "text_embedding", new JsonObject { ["kind"] = "text", ["text"] = text }, "embeddings_float32", null);

    public static PumasOutcome ParsePicture(ReadOnlySpan<byte> json, string requestId)
    {
        if (!TryReadResult(json, requestId, "image", out var result, out var failure))
        {
            return failure;
        }

        byte[] png;
        try
        {
            png = Convert.FromBase64String(Text(result, "png_base64") ?? string.Empty);
        }
        catch (FormatException)
        {
            return InvalidResult("Pumas returned an image that can't be read.");
        }

        if (!TryReadPngSize(png, out var width, out var height))
        {
            return InvalidResult("Pumas returned an image that isn't a PNG.");
        }

        return Seed(result) is { } seed
            ? new PictureResult(png, width, height, seed)
            : InvalidResult("Pumas returned an image without its seed.");
    }

    public static PumasOutcome ParseAnswers(ReadOnlySpan<byte> json, string requestId, IReadOnlyList<ChoiceQuestion> questions)
    {
        if (!TryReadResult(json, requestId, "decisions", out var result, out var failure))
        {
            return failure;
        }

        var answers = new List<ChoiceAnswer>();
        for (var index = 0; index < questions.Count; index++)
        {
            var answer = (result["answers"] as JsonObject)?[QuestionId(index)] as JsonObject;
            if (Text(answer, "choice") is not { } label
                || !questions[index].Labels.Any(item => item.Label == label)
                || Number(answer, "confidence") is not (>= 0 and <= 1 and var confidence))
            {
                return InvalidResult("Pumas answered with a label that wasn't offered.");
            }

            answers.Add(new ChoiceAnswer(label, confidence));
        }

        return new AnswersResult(answers);
    }

    public static PumasOutcome ParseVector(ReadOnlySpan<byte> json, string requestId)
    {
        if (!TryReadResult(json, requestId, "embeddings", out var result, out var failure))
        {
            return failure;
        }

        var numbers = ((result["vectors"] as JsonArray)?.FirstOrDefault() as JsonArray ?? []).Select(AsDouble).ToArray();
        return numbers.Length is > 0 and <= MaxVectorLength && numbers.All(number => number is not null)
            ? new VectorResult(Array.ConvertAll(numbers, number => (float)number!.Value))
            : InvalidResult("Pumas returned a vector that can't be read.");
    }

    /// <summary>
    /// Reads one event of a streamed job: progress, or an outcome that ends it.
    /// Both are null for events that carry neither.
    /// </summary>
    public static (JobProgress? Progress, PumasOutcome? Outcome) ParseShapeEvent(ReadOnlySpan<byte> json, string requestId) =>
        ParseEvent(json, requestId, ParseShape);

    public static (JobProgress? Progress, PumasOutcome? Outcome) ParseVideoEvent(ReadOnlySpan<byte> json, string requestId) =>
        ParseEvent(json, requestId, ParseVideo);

    private static (JobProgress? Progress, PumasOutcome? Outcome) ParseEvent(
        ReadOnlySpan<byte> json, string requestId, Func<JsonObject, string, PumasOutcome> parseResult)
    {
        JsonObject root;
        try
        {
            root = ParseObject(json, "the progress");
        }
        catch (PumasException error)
        {
            return (null, InvalidResult(error.Message));
        }

        switch (Text(root, "kind"))
        {
            case "progress" when Text(root, "phase") is { } phase
                && Number(root, "step") is >= 0 and <= 100_000 and var step
                && Number(root, "total_steps") is > 0 and <= 100_000 and var total:
                return (new JobProgress(phase, (int)step, (int)total), null);
            case "failed":
                return (null, ParseFailure(json, 200, null));
            case "completed":
                return (null, parseResult(root, requestId));
            default:
                return (null, null);
        }
    }

    public static PumasFailure ParseFailure(ReadOnlySpan<byte> json, int status, TimeSpan? retryAfter)
    {
        JsonObject? error = null;
        try
        {
            error = ParseObject(json, "the error")["error"] as JsonObject;
        }
        catch (PumasException)
        {
            // The status alone still says that the request failed.
        }

        var code = Text(error, "code") ?? $"http_{status}";
        var message = code == "model_not_found"
            ? "Pumas no longer has this model loaded. Choose it again to load it."
            : Text(error, "message") ?? $"Pumas refused the request (HTTP {status}).";

        // Refusals from the gateway's own limits carry no outcome but happen before dispatch.
        var refused = Text(error, "outcome") is { } outcome
            ? outcome == "not_admitted"
            : code is "gateway_capacity" or "connection_capacity";
        return new PumasFailure(refused ? FailureKind.NotAdmitted : FailureKind.Unknown, code, message, retryAfter);
    }

    public static bool TryReadPngSize(ReadOnlySpan<byte> png, out int width, out int height)
    {
        width = height = 0;
        if (png.Length < 33 || !png[..8].SequenceEqual(PngSignature) || !png[12..16].SequenceEqual("IHDR"u8))
        {
            return false;
        }

        width = BinaryPrimitives.ReadInt32BigEndian(png[16..20]);
        height = BinaryPrimitives.ReadInt32BigEndian(png[20..24]);
        return width is > 0 and <= 16384 && height is > 0 and <= 16384;
    }

    internal static JsonObject ParseObject(ReadOnlySpan<byte> json, string what)
    {
        try
        {
            if (JsonNode.Parse(json) is JsonObject value)
            {
                return value;
            }
        }
        catch (JsonException error)
        {
            throw new PumasException($"Pixapillars couldn't read {what} from Pumas.", error);
        }

        throw new PumasException($"Pixapillars couldn't read {what} from Pumas.");
    }

    internal static string? Text(JsonObject? source, string name) =>
        source?[name] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    internal static double? Number(JsonObject? source, string name) => AsDouble(source?[name]);

    internal static bool Flag(JsonObject? source, string name) =>
        source?[name] is JsonValue value && value.TryGetValue<bool>(out var flag) && flag;

    internal static IEnumerable<string> Texts(JsonNode? node) =>
        (node as JsonArray ?? [])
            .Select(item => item is JsonValue value && value.TryGetValue<string>(out var text) ? text : null)
            .OfType<string>();

    /// <summary>
    /// Every served model lists every capability, so a model appears once for
    /// each job it can do, and not at all when it can do none.
    /// </summary>
    private static IEnumerable<ServedModel> ParseModel(JsonObject model)
    {
        var alias = Text(model, "model");
        if (string.IsNullOrWhiteSpace(alias) || Text(model, "load_state") == "failed")
        {
            // Pumas goes on listing a model whose loading failed. It isn't there
            // to use, and it must be offered for loading again.
            yield break;
        }

        var profile = Text(model, "profile");
        var modelId = Text(model, "model_id") ?? alias;
        var provider = Text(model, "provider") ?? string.Empty;
        var name = ModelNames.Friendly(alias);
        foreach (var capability in (model["capabilities"] as JsonArray ?? []).OfType<JsonObject>())
        {
            var availability = capability["availability"] as JsonObject;
            var available = Text(availability, "state") == "available";
            var reason = available ? null : Text(availability, "reason");
            if (reason is "unsupported_adapter" or "model_task_mismatch")
            {
                // The model isn't made for this capability.
                continue;
            }

            var problem = available ? null : Text(availability, "detail") ?? reason ?? "unavailable";
            var formats = Texts(capability["input_formats"]).ToHashSet();
            var seesPictures = Texts(capability["input_modalities"]).Contains("image");
            switch (Text(capability, "capability"))
            {
                case "image_generation" when formats.Count == 0 || formats.Overlaps(["text", "prompt"]):
                    yield return new ImageModel(
                        alias,
                        profile,
                        modelId,
                        provider,
                        name,
                        available,
                        problem,
                        formats.Contains("prompt") ? PromptFormat.Prompt : PromptFormat.Text,
                        Bound(capability, "width") ?? new NumericOption(64, 2048, 16, 1024),
                        Bound(capability, "height") ?? new NumericOption(64, 2048, 16, 1024),
                        Bound(capability, "steps"),
                        Bound(capability, "guidance"),
                        Bound(capability, "seed"),
                        Choice(capability, "sampling_method"),
                        Choice(capability, "scheduler"),
                        Bound(capability, "input_characters") is { } characters ? (int)Math.Min(characters.Maximum, int.MaxValue) : null,
                        seesPictures && formats.Contains("prompt") ? Limits(capability) : null)
                    {
                        Strength = Bound(capability, "strength"),
                        TakesMask = seesPictures && Texts(capability["image_roles"]).Contains(MaskRole),
                    };
                    break;

                case "mesh_generation" when formats.Contains("png_base64"):
                    yield return new ShapeModel(
                        alias,
                        profile,
                        modelId,
                        provider,
                        name,
                        available,
                        problem,
                        Bound(capability, "resolution"),
                        Bound(capability, "seed"),
                        Choice(capability, "background_removal"),
                        Choice(capability, "uv_unwrap"),
                        Choice(capability, "texture_format"),
                        Limits(capability));
                    break;

                case "video_generation" when formats.Count == 0 || formats.Overlaps(["text", "prompt"]):
                    yield return new VideoModel(
                        alias,
                        profile,
                        modelId,
                        provider,
                        name,
                        available,
                        problem,
                        Bound(capability, "width") ?? new NumericOption(256, 1280, 32, 768),
                        Bound(capability, "height") ?? new NumericOption(256, 1280, 32, 512),
                        Bound(capability, "frames") ?? new NumericOption(1, 121, 8, 97) { Offset = 1 },
                        Bound(capability, "fps"),
                        Bound(capability, "seed"),
                        Bound(capability, "input_characters") is { } words ? (int)Math.Min(words.Maximum, int.MaxValue) : null,
                        seesPictures && formats.Contains("prompt") ? Limits(capability) : null);
                    break;

                case "decision":
                    yield return new ReadingModel(
                        alias,
                        profile,
                        modelId,
                        provider,
                        name,
                        available && seesPictures,
                        available && !seesPictures ? TextOnly : problem,
                        ModelJob.Labels,
                        Limits(capability));
                    break;

                case "multimodal_embedding" when seesPictures || !available:
                    yield return new ReadingModel(
                        alias, profile, modelId, provider, name, available, problem, ModelJob.Search, Limits(capability));
                    break;
            }
        }
    }

    private static PictureLimits Limits(JsonObject capability)
    {
        var edge = Math.Min(
            Bound(capability, "width")?.Maximum ?? PictureLimits.Default.Edge,
            Bound(capability, "height")?.Maximum ?? PictureLimits.Default.Edge);
        return new PictureLimits(
            (long)(Bound(capability, "image_bytes")?.Maximum ?? PictureLimits.Default.Bytes),
            (long)(Bound(capability, "image_pixels")?.Maximum ?? PictureLimits.Default.Pixels),
            (int)Math.Min(edge, PictureLimits.Default.Edge));
    }

    private static NumericOption? Bound(JsonObject capability, string option)
    {
        // Pumas lists width and height twice when reference images are accepted:
        // first for the output, then for the reference. The output comes first.
        foreach (var bound in (capability["option_bounds"] as JsonArray ?? []).OfType<JsonObject>())
        {
            if (Text(bound, "option") == option
                && Number(bound, "minimum") is { } minimum
                && Number(bound, "maximum") is { } maximum
                && minimum <= maximum)
            {
                return new NumericOption(minimum, maximum, Number(bound, "multiple_of"), Number(bound, "default")) { Offset = Number(bound, "offset") ?? 0 };
            }
        }

        return null;
    }

    private static ChoiceOption? Choice(JsonObject capability, string option)
    {
        foreach (var choice in (capability["option_choices"] as JsonArray ?? []).OfType<JsonObject>())
        {
            var values = Texts(choice["values"]).ToArray();
            if (Text(choice, "option") == option && values.Length > 0)
            {
                return new ChoiceOption(values, Text(choice, "default"));
            }
        }

        return null;
    }

    private static double? AsDouble(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue<double>(out var number) && double.IsFinite(number) ? number : null;

    private static void AddIfPresent<T>(JsonObject target, string name, T? value)
    {
        if (value is not null)
        {
            target[name] = JsonValue.Create(value);
        }
    }

    private static string QuestionId(int index) => $"q{index + 1}";

    private static uint? Seed(JsonObject result) =>
        Number(result, "seed") is >= 0 and <= uint.MaxValue and var seed ? (uint)seed : null;

    private static JsonObject Words(string text) => new() { ["kind"] = "text", ["text"] = text };

    private static JsonObject Prompt(string text, ReadOnlyMemory<byte>? picture, ReadOnlyMemory<byte>? mask = null)
    {
        var parts = new JsonArray(Words(text));
        if (picture is { } png)
        {
            parts.Add(Picture(png));
            if (mask is { } where)
            {
                var part = Picture(where);
                part["role"] = MaskRole;
                parts.Add(part);
            }
        }

        return new JsonObject { ["kind"] = "prompt", ["parts"] = parts };
    }

    private static JsonObject Picture(ReadOnlyMemory<byte> png) => new()
    {
        ["kind"] = "image",
        ["encoding"] = "png",
        ["data_base64"] = Convert.ToBase64String(png.Span),
    };

    private static byte[] Encode(
        string requestId,
        ServedModel model,
        string capability,
        JsonObject input,
        string output,
        JsonObject? options,
        bool stream = false)
    {
        var body = new JsonObject
        {
            ["contract_version"] = ContractVersion,
            ["request_id"] = requestId,
            ["model"] = model.Alias,
            ["capability"] = capability,
            ["input"] = input,
            ["output"] = output,
        };
        AddIfPresent(body, "profile", model.Profile);
        if (options is not null)
        {
            body["options"] = options;
        }

        if (stream)
        {
            body["stream"] = true;
        }

        return JsonSerializer.SerializeToUtf8Bytes(body);
    }

    private static bool TryReadResult(
        ReadOnlySpan<byte> json,
        string requestId,
        string kind,
        [NotNullWhen(true)] out JsonObject? result,
        [NotNullWhen(false)] out PumasFailure? failure)
    {
        result = null;
        failure = null;
        try
        {
            var root = ParseObject(json, "the answer");
            if (Text(root, "request_id") != requestId)
            {
                failure = InvalidResult("Pumas answered a different request.");
            }
            else if (root["result"] is JsonObject found && Text(found, "kind") == kind)
            {
                result = found;
            }
            else
            {
                failure = InvalidResult("Pumas finished without a result.");
            }
        }
        catch (PumasException error)
        {
            failure = InvalidResult(error.Message);
        }

        return result is not null;
    }

    private static PumasOutcome ParseShape(JsonObject root, string requestId)
    {
        var result = root["result"] as JsonObject;
        var artifact = result?["artifact"] as JsonObject;
        if (Text(root, "request_id") != requestId || Text(result, "kind") != "mesh")
        {
            return InvalidResult("Pumas finished without a 3D model.");
        }

        // The id becomes part of an address, so only the plain form is accepted.
        return Text(artifact, "id") is { Length: > 0 and <= 128 } id && id.All(char.IsAsciiLetterOrDigit)
            && Text(artifact, "media_type") == "model/gltf-binary"
            && Text(artifact, "sha256") is { Length: 64 } sha256
            && Number(artifact, "bytes") is > 0 and <= MaxArtifactBytes and var bytes
            && Number(result, "vertices") is > 0 and <= int.MaxValue and var vertices
            && Number(result, "faces") is > 0 and <= int.MaxValue and var faces
            && Seed(result!) is { } seed
                ? new ShapeArtifact(id, (long)bytes, sha256, (int)vertices, (int)faces, seed)
                : InvalidResult("Pumas described a 3D model in a way that can't be read.");
    }

    private static PumasOutcome ParseVideo(JsonObject root, string requestId)
    {
        var result = root["result"] as JsonObject;
        var artifact = result?["artifact"] as JsonObject;
        if (Text(root, "request_id") != requestId || Text(result, "kind") != "video")
        {
            return InvalidResult("Pumas finished without a video.");
        }

        var extension = Text(artifact, "media_type") switch { "video/mp4" => ".mp4", "video/webm" => ".webm", _ => null };
        return extension is not null
            && Text(artifact, "id") is { Length: > 0 and <= 128 } id && id.All(char.IsAsciiLetterOrDigit)
            && Text(artifact, "sha256") is { Length: 64 } sha256
            && Number(artifact, "bytes") is > 0 and <= MaxArtifactBytes and var bytes
            && Seed(result!) is { } seed
                ? new VideoArtifact(id, (long)bytes, sha256, extension, seed)
                : InvalidResult("Pumas described a video in a way that can't be read.");
    }

    private static PumasFailure InvalidResult(string message) =>
        new(FailureKind.Unknown, "invalid_result", message);
}
