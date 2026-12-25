namespace Pixapillars.Pumas;

/// <summary>Makes pictures and 3D models.</summary>
public interface IGenerator
{
    Task<PumasOutcome> GenerateAsync(ImageRequest request, CancellationToken cancellationToken);

    Task<PumasOutcome> GenerateAsync(ShapeRequest request, IProgress<JobProgress> progress, CancellationToken cancellationToken);
}

/// <summary>Looks at pictures. Asking again about the same picture is harmless.</summary>
public interface IPictureReader
{
    Task<PumasOutcome> AskAsync(
        ReadingModel model, ReadOnlyMemory<byte> png, IReadOnlyList<ChoiceQuestion> questions, CancellationToken cancellationToken);

    Task<PumasOutcome> EmbedAsync(ReadingModel model, ReadOnlyMemory<byte> png, CancellationToken cancellationToken);
}
