namespace Pixapillars.Pumas;

/// <summary>A Pumas backend that answered its own advertisement.</summary>
public sealed record PumasEndpoint(Uri BaseUri, string Version, string LibraryRoot, string Generation);

/// <summary>A numeric setting as the served model's descriptor declares it.</summary>
public sealed record NumericOption(double Minimum, double Maximum, double? MultipleOf, double? Default)
{
    /// <summary>What accepted values begin at, when they are this plus a multiple of the step.</summary>
    public double Offset { get; init; }

    public double Clamp(double value)
    {
        var clamped = Math.Clamp(value, Minimum, Maximum);
        if (MultipleOf is not { } step || step <= 0)
        {
            return clamped;
        }

        var snapped = Offset + (Math.Round((clamped - Offset) / step, MidpointRounding.AwayFromZero) * step);
        if (snapped > Maximum)
        {
            snapped = Offset + (Math.Floor((Maximum - Offset) / step) * step);
        }

        return snapped < Minimum ? Offset + (Math.Ceiling((Minimum - Offset) / step) * step) : snapped;
    }
}

/// <summary>A named-value setting. A null default means the runtime decides.</summary>
public sealed record ChoiceOption(IReadOnlyList<string> Values, string? Default)
{
    public bool Equals(ChoiceOption? other) => other is not null && Default == other.Default && Values.SequenceEqual(other.Values);

    public override int GetHashCode() => HashCode.Combine(Default, Values.Count);
}

/// <summary>What Pixapillars uses a model for. The user chooses a model for each.</summary>
public enum ModelJob
{
    /// <summary>Turns a prompt into a picture.</summary>
    Pictures,

    /// <summary>Turns a picture into a 3D model.</summary>
    Shapes,

    /// <summary>Answers questions about a picture with one of the user's labels.</summary>
    Labels,

    /// <summary>Turns pictures and words into vectors that can be compared.</summary>
    Search,

    /// <summary>Turns words, and mostly a first picture, into a video.</summary>
    Videos,
}

/// <summary>A model Pumas has loaded, as one of the jobs it can do.</summary>
public abstract record ServedModel(
    string Alias,
    string? Profile,
    string ModelId,
    string Provider,
    string DisplayName,
    bool Available,
    string? UnavailableReason)
{
    /// <summary>Identifies the served model: one alias can be served by several profiles.</summary>
    public string Key => Profile is null ? Alias : $"{Alias}@{Profile}";

    public abstract ModelJob Job { get; }
}

/// <summary>How the prompt is sent.</summary>
public enum PromptFormat
{
    Text,

    /// <summary>
    /// The parts form. Pumas 0.9.0 accepts steps, guidance, sampler and
    /// scheduler only with this form; with plain text it refuses them.
    /// </summary>
    Prompt,
}

/// <summary>
/// A served model that can turn text into images, with the settings it offers.
/// With a reference it can also change a picture as the text says.
/// </summary>
public sealed record ImageModel(
    string Alias,
    string? Profile,
    string ModelId,
    string Provider,
    string DisplayName,
    bool Available,
    string? UnavailableReason,
    PromptFormat PromptFormat,
    NumericOption Width,
    NumericOption Height,
    NumericOption? Steps,
    NumericOption? Guidance,
    NumericOption? Seed,
    ChoiceOption? Sampler,
    ChoiceOption? Scheduler,
    int? MaxPromptCharacters,
    PictureLimits? Reference)
    : ServedModel(Alias, Profile, ModelId, Provider, DisplayName, Available, UnavailableReason)
{
    public override ModelJob Job => ModelJob.Pictures;

    /// <summary>Whether it can be shown where a picture may change. Pumas has this from 0.10 on.</summary>
    public bool TakesMask { get; init; }

    /// <summary>How far it may go from a picture it changes, where that can be set.</summary>
    public NumericOption? Strength { get; init; }
}

/// <summary>The largest picture a model accepts.</summary>
public sealed record PictureLimits(long Bytes, long Pixels, int Edge)
{
    /// <summary>The limits of Pumas 0.9.0, used when a descriptor leaves one out.</summary>
    public static readonly PictureLimits Default = new(8 * 1024 * 1024, 4 * 1024 * 1024, 4096);

    public bool Accept(long bytes, int width, int height) =>
        bytes <= Bytes && (long)width * height <= Pixels && Math.Max(width, height) <= Edge;
}

/// <summary>A served model that can turn a picture into a 3D model, with the settings it offers.</summary>
public sealed record ShapeModel(
    string Alias,
    string? Profile,
    string ModelId,
    string Provider,
    string DisplayName,
    bool Available,
    string? UnavailableReason,
    NumericOption? Resolution,
    NumericOption? Seed,
    ChoiceOption? Background,
    ChoiceOption? Unwrap,
    ChoiceOption? TextureFormat,
    PictureLimits Limits)
    : ServedModel(Alias, Profile, ModelId, Provider, DisplayName, Available, UnavailableReason)
{
    public override ModelJob Job => ModelJob.Shapes;
}

/// <summary>A served model that makes videos, with the settings it offers.</summary>
/// <param name="Start">The limits of the picture a video can start from, or null when the model only reads words.</param>
public sealed record VideoModel(
    string Alias,
    string? Profile,
    string ModelId,
    string Provider,
    string DisplayName,
    bool Available,
    string? UnavailableReason,
    NumericOption Width,
    NumericOption Height,
    NumericOption Frames,
    NumericOption? Fps,
    NumericOption? Seed,
    int? MaxPromptCharacters,
    PictureLimits? Start)
    : ServedModel(Alias, Profile, ModelId, Provider, DisplayName, Available, UnavailableReason)
{
    public override ModelJob Job => ModelJob.Videos;
}

/// <summary>A served model that looks at pictures, to label them or to make them searchable.</summary>
public sealed record ReadingModel(
    string Alias,
    string? Profile,
    string ModelId,
    string Provider,
    string DisplayName,
    bool Available,
    string? UnavailableReason,
    ModelJob ReadsFor,
    PictureLimits Limits)
    : ServedModel(Alias, Profile, ModelId, Provider, DisplayName, Available, UnavailableReason)
{
    public override ModelJob Job => ReadsFor;
}

/// <summary>What one refresh of the gateway reported.</summary>
public sealed record ServedModels(IReadOnlyList<ServedModel> Models, long MaxResponseBytes);

/// <summary>An installed model that Pumas could load on request, as one of the jobs it can do.</summary>
public sealed record InstalledModel(
    ModelJob Job,
    string ModelId,
    string DisplayName,
    string Provider,
    long SizeBytes,
    bool NeedsFlux3Setup,
    string? Unsuitable = null);

public sealed record ImageRequest(
    string RequestId,
    ImageModel Model,
    string Prompt,
    int Width,
    int Height,
    uint Seed,
    int? Steps,
    double? Guidance,
    string? Sampler,
    string? Scheduler)
{
    /// <summary>The picture to change, or null to make a new one.</summary>
    public ReadOnlyMemory<byte>? Reference { get; init; }

    /// <summary>Of the same size as that picture: white where it may change, and black where it stays. Null to change all of it.</summary>
    public ReadOnlyMemory<byte>? Mask { get; init; }

    /// <summary>How far it may go from that picture, or null to leave it to the model.</summary>
    public double? Strength { get; init; }
}

public sealed record ShapeRequest(
    string RequestId,
    ShapeModel Model,
    ReadOnlyMemory<byte> Png,
    uint Seed,
    int? Resolution,
    string? Background,
    string? Unwrap,
    string? TextureFormat);

public sealed record VideoRequest(string RequestId, VideoModel Model, string Prompt, int Width, int Height, int Frames, double Fps, uint Seed)
{
    /// <summary>The picture it starts from, or null to make it from the words alone.</summary>
    public ReadOnlyMemory<byte>? Start { get; init; }
}

/// <summary>One question with the labels it can be answered with. A label's description is optional.</summary>
public sealed record ChoiceQuestion(string Text, IReadOnlyList<(string Label, string? Description)> Labels);

public abstract record PumasOutcome;

public sealed record PictureResult(byte[] Png, int Width, int Height, uint Seed) : PumasOutcome;

/// <summary>Something finished in Pumas's own store, waiting to be fetched.</summary>
public abstract record Artifact(string Id, long Bytes, string Sha256) : PumasOutcome;

public sealed record ShapeArtifact(string Id, long Bytes, string Sha256, int Vertices, int Faces, uint Seed) : Artifact(Id, Bytes, Sha256);

/// <param name="Extension">What the name of its file ends with.</param>
public sealed record VideoArtifact(string Id, long Bytes, string Sha256, string Extension, uint Seed) : Artifact(Id, Bytes, Sha256);

public sealed record VideoResult(byte[] File, string Extension, uint Seed) : PumasOutcome;

public sealed record ShapeResult(byte[] Glb, int Vertices, int Faces, uint Seed) : PumasOutcome;

public sealed record ChoiceAnswer(string Label, double Confidence);

/// <summary>One answer per question, in the order they were asked.</summary>
public sealed record AnswersResult(IReadOnlyList<ChoiceAnswer> Answers) : PumasOutcome;

public sealed record VectorResult(float[] Vector) : PumasOutcome;

/// <summary>How far a long job has come, as Pumas names it.</summary>
public sealed record JobProgress(string Phase, int Step, int TotalSteps);

public enum FailureKind
{
    /// <summary>Pumas refused before doing anything; the same request may be sent again.</summary>
    NotAdmitted,

    /// <summary>The job may have run. The same request must not be sent again.</summary>
    Unknown,

    /// <summary>Nothing answered at the address, so nothing was started.</summary>
    Unreachable,
}

public sealed record PumasFailure(
    FailureKind Kind,
    string Code,
    string Message,
    TimeSpan? RetryAfter = null) : PumasOutcome
{
    /// <summary>Whether waiting and asking again can help.</summary>
    public bool IsTemporary => Kind == FailureKind.Unreachable
        || (Kind == FailureKind.NotAdmitted
            && Code is "capability_unavailable" or "gateway_capacity" or "connection_capacity");

    /// <summary>Whether Pumas no longer serves the model that was asked for.</summary>
    public bool ModelIsGone => Code == "model_not_found";
}

public sealed class PumasException : Exception
{
    public PumasException(string message, Exception? inner = null)
        : base(message, inner)
    {
    }
}
