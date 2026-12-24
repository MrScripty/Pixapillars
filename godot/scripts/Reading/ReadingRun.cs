using Pixapillars.Pumas;

namespace Pixapillars.Reading;

/// <summary>One picture to look at: with questions it is labelled, without them it is made searchable.</summary>
public sealed record ReadingJob(string WallId, string PictureId, ReadingModel Model, IReadOnlyList<ChoiceQuestion>? Questions);

public interface IReadingSink
{
    /// <summary>
    /// The next picture, or null when none is left. Loading the model it needs
    /// can happen here; a <see cref="PumasException"/> ends the run.
    /// </summary>
    Task<ReadingJob?> NextAsync(CancellationToken cancellationToken);

    /// <summary>The picture's file, made small enough for the model; null when it is gone.</summary>
    Task<byte[]?> ReadPictureAsync(ReadingJob job, CancellationToken cancellationToken);

    /// <summary>Stores what the model said. A failure here ends the run.</summary>
    Task SaveAsync(ReadingJob job, PumasOutcome result, CancellationToken cancellationToken);

    /// <summary>This picture couldn't be read, and the run goes on.</summary>
    void Skipped(ReadingJob job, string problem);

    void Waiting(PumasFailure failure, TimeSpan delay);
}

/// <summary>Shows pictures to models one by one until none is left, it is stopped, or it is clear that no more will succeed.</summary>
public sealed class ReadingRun(IPictureReader reader, IReadingSink sink, Func<TimeSpan, CancellationToken, Task>? delay = null)
{
    public const int MaxConsecutiveFailures = 3;
    private readonly Patience _patience = new(sink.Waiting, delay);

    /// <summary>Returns why it ended early, or null.</summary>
    public async Task<string?> RunAsync(CancellationToken cancellationToken)
    {
        var failuresInARow = 0;
        try
        {
            while (await sink.NextAsync(cancellationToken) is { } job)
            {
                if (await sink.ReadPictureAsync(job, cancellationToken) is not { } png)
                {
                    sink.Skipped(job, "The image is gone.");
                    continue;
                }

                var outcome = await _patience.AskAsync(
                    () => job.Questions is { } questions
                        ? reader.AskAsync(job.Model, png, questions, cancellationToken)
                        : reader.EmbedAsync(job.Model, png, cancellationToken),
                    cancellationToken);
                if (outcome is not PumasFailure failure)
                {
                    await sink.SaveAsync(job, outcome, CancellationToken.None);
                    failuresInARow = 0;
                }
                else if (failure.IsTemporary || failure.ModelIsGone || ++failuresInARow >= MaxConsecutiveFailures)
                {
                    return failure.Message;
                }
                else
                {
                    sink.Skipped(job, failure.Message);
                }
            }

            return null;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return null;
        }
        catch (Exception error) when (error is PumasException or IOException or UnauthorizedAccessException)
        {
            return error.Message;
        }
    }
}
