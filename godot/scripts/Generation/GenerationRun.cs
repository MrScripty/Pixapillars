using System.Diagnostics;
using Pixapillars.Pumas;

namespace Pixapillars.Generation;

public enum RunEnd
{
    Stopped,

    /// <summary>Everything that was asked for has been tried.</summary>
    Finished,
    Failed,
}

/// <summary>What a run did. Made counts 3D models when the run makes them, otherwise pictures.</summary>
public sealed record RunSummary(RunEnd End, int Made, int Skipped, string? Problem);

public interface IRunSink
{
    /// <summary>A picture is being made, by changing the source when there is one.</summary>
    void PictureStarted(uint seed, GenerationSettings settings, string? source);

    /// <summary>Stores a finished picture and returns its id. A failure here ends the run.</summary>
    Task<string> SavePictureAsync(
        PictureResult picture, GenerationSettings settings, string? source, TimeSpan duration, CancellationToken cancellationToken);

    /// <summary>A picture's file, made small enough for the model; null when it no longer exists.</summary>
    Task<byte[]?> ReadPictureAsync(string pictureId, PictureLimits limits, CancellationToken cancellationToken);

    /// <summary>A picture is being turned into a 3D model.</summary>
    void ShapeStarted(string pictureId);

    void ShapeAdvanced(JobProgress progress);

    /// <summary>Stores a finished 3D model with its picture. A failure here ends the run.</summary>
    Task SaveShapeAsync(string pictureId, ShapeResult shape, TimeSpan duration, CancellationToken cancellationToken);

    /// <summary>One failed and the run went on without it.</summary>
    void Skipped(string problem);

    /// <summary>Pumas can't take the request yet, or isn't there.</summary>
    void Waiting(PumasFailure failure, TimeSpan delay);
}

/// <summary>
/// Makes pictures, 3D models or both, one after another, until stopped, done,
/// or it is clear that no more will succeed.
/// </summary>
public sealed class GenerationRun(
    IGenerator generator,
    IRunSink sink,
    Func<TimeSpan, CancellationToken, Task>? delay = null)
{
    /// <summary>Failures in a row that end a run.</summary>
    public const int MaxConsecutiveFailures = 3;

    private readonly Patience _patience = new(sink.Waiting, delay);

    public async Task<RunSummary> RunAsync(RunPlan plan, CancellationToken cancellationToken)
    {
        var seeds = plan.Pictures is { } first ? new SeedPlan(first.SeedMode, first.FirstSeed, first.Model.Seed) : null;
        var waiting = plan.Sources is { } sources ? new Queue<string>(sources) : null;
        var made = 0;
        var skipped = 0;
        var failuresInARow = 0;
        try
        {
            while (waiting is null ? plan.Limit is not { } limit || made < limit : waiting.Count > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                PumasFailure? failure = null;
                var picture = waiting?.Dequeue();
                uint? seed = null;
                if (plan.Pictures is { } pictures)
                {
                    seed = seeds!.Next();
                    (picture, failure) = await MakePictureAsync(pictures, seed.Value, picture, cancellationToken);
                    if (picture is null && failure is null)
                    {
                        // The source was removed while it waited for its turn.
                        continue;
                    }
                }

                if (failure is null && plan.Shapes is { } shapes)
                {
                    (var saved, failure) = await MakeShapeAsync(shapes, picture!, seed, cancellationToken);
                    if (!saved && failure is null)
                    {
                        // The picture was removed while it waited for its turn.
                        continue;
                    }
                }

                if (failure is null)
                {
                    made++;
                    failuresInARow = 0;
                }
                else if (++failuresInARow < MaxConsecutiveFailures && CanContinue(failure, isAboutOne: picture is not null || waiting is not null))
                {
                    // Its result is lost and it isn't asked for again; the next one is a new request.
                    skipped++;
                    sink.Skipped(failure.Message);
                }
                else
                {
                    return new RunSummary(RunEnd.Failed, made, skipped, failure.Message);
                }
            }

            return new RunSummary(RunEnd.Finished, made, skipped, null);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return new RunSummary(RunEnd.Stopped, made, skipped, null);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return new RunSummary(RunEnd.Failed, made, skipped, $"The result couldn't be saved. {error.Message}");
        }
    }

    /// <summary>
    /// Refused settings for new pictures are refused every time. When a picture
    /// is changed or turned into a 3D model, the refusal can be about that one
    /// picture, so the others are still tried.
    /// </summary>
    private static bool CanContinue(PumasFailure failure, bool isAboutOne) =>
        failure.Kind == FailureKind.Unknown || (isAboutOne && failure is { IsTemporary: false, ModelIsGone: false });

    private async Task<(string? Picture, PumasFailure? Failure)> MakePictureAsync(
        PicturePlan plan, uint seed, string? source, CancellationToken cancellationToken)
    {
        byte[]? reference = null;
        if (source is not null)
        {
            reference = await sink.ReadPictureAsync(source, plan.Model.Reference ?? PictureLimits.Default, cancellationToken);
            if (reference is null)
            {
                return (null, null);
            }
        }

        var made = await new PictureMaker(generator, _patience).MakeAsync(
            plan, seed, reference is null ? null : new PictureSource(reference), settings => sink.PictureStarted(seed, settings, source), cancellationToken);

        // A finished picture is kept even if Stop arrives while it is being saved.
        return made is null ? (null, null)
            : made.Outcome is PictureResult picture ? (await sink.SavePictureAsync(picture, made.Settings, source, made.Duration, CancellationToken.None), null)
            : (null, (PumasFailure)made.Outcome);
    }

    private async Task<(bool Saved, PumasFailure? Failure)> MakeShapeAsync(
        ShapePlan plan, string picture, uint? seed, CancellationToken cancellationToken)
    {
        if (await sink.ReadPictureAsync(picture, plan.Model.Limits, cancellationToken) is not { } png)
        {
            return (false, null);
        }

        var settings = plan.Settings;
        var chosen = seed ?? new SeedPlan(SeedMode.Random, 0, plan.Model.Seed).Next();
        var progress = new Progress<JobProgress>(sink.ShapeAdvanced);
        var started = 0L;
        var outcome = await _patience.AskAsync(
            () =>
            {
                sink.ShapeStarted(picture);
                started = Stopwatch.GetTimestamp();
                return generator.GenerateAsync(
                    new ShapeRequest(
                        PumasClient.NewRequestId(),
                        plan.Model,
                        png,
                        chosen,
                        settings.Resolution,
                        settings.Background,
                        settings.Unwrap,
                        settings.TextureFormat),
                    progress,
                    cancellationToken);
            },
            cancellationToken);
        if (outcome is not ShapeResult shape)
        {
            return (false, (PumasFailure)outcome);
        }

        await sink.SaveShapeAsync(picture, shape, Stopwatch.GetElapsedTime(started), CancellationToken.None);
        return (true, null);
    }
}
