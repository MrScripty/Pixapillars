using System.Diagnostics;
using Pixapillars.Pumas;

namespace Pixapillars.Generation;

/// <summary>What came of one request for a picture, with the settings it was really made with.</summary>
public sealed record MadePicture(PumasOutcome Outcome, GenerationSettings Settings, TimeSpan Duration);

/// <summary>Asks for one picture, new or changed from another, as patiently as it takes.</summary>
public sealed class PictureMaker(IGenerator generator, Patience patience)
{
    /// <summary>Returns null when the reference isn't a picture.</summary>
    /// <param name="plan">The model, what to tell it and its settings.</param>
    /// <param name="seed">The same seed makes the same picture again.</param>
    /// <param name="reference">The PNG of a picture to change, which also gives the size, or null to make a new one.</param>
    /// <param name="started">Called with the settings before each attempt.</param>
    /// <param name="cancellationToken">Ends the wait.</param>
    public async Task<MadePicture?> MakeAsync(
        PicturePlan plan, uint seed, byte[]? reference, Action<GenerationSettings> started, CancellationToken cancellationToken)
    {
        var settings = plan.Settings;
        if (reference is not null)
        {
            if (!PumasContract.TryReadPngSize(reference, out var width, out var height))
            {
                return null;
            }

            // A changed picture keeps the shape of the one it was made from.
            settings = (settings with { Width = width, Height = height }).FitTo(plan.Model);
        }

        var startedAt = 0L;
        var outcome = await patience.AskAsync(
            () =>
            {
                started(settings);
                startedAt = Stopwatch.GetTimestamp();
                return generator.GenerateAsync(
                    new ImageRequest(
                        PumasClient.NewRequestId(),
                        plan.Model,
                        plan.Prompt,
                        settings.Width,
                        settings.Height,
                        seed,
                        settings.Steps,
                        settings.Guidance,
                        settings.Sampler,
                        settings.Scheduler)
                    {
                        Reference = reference is null ? default(ReadOnlyMemory<byte>?) : reference,
                    },
                    cancellationToken);
            },
            cancellationToken);
        return new MadePicture(outcome, settings, Stopwatch.GetElapsedTime(startedAt));
    }
}
