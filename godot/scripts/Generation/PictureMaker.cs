using System.Diagnostics;
using Pixapillars.Pumas;

namespace Pixapillars.Generation;

/// <summary>What came of one request for a picture, with the settings it was really made with.</summary>
public sealed record MadePicture(PumasOutcome Outcome, GenerationSettings Settings, TimeSpan Duration);

/// <summary>A picture to change, which also gives the size.</summary>
/// <param name="Png">The picture.</param>
/// <param name="Mask">Where it may change, as a PNG of the same size, or null for everywhere. It is left out for a model that takes none.</param>
/// <param name="Redraws">Whether nothing of what was there is to be kept where the mask lets it change.</param>
public sealed record PictureSource(byte[] Png, byte[]? Mask = null, bool Redraws = false);

/// <summary>Asks for one picture, new or changed from another, as patiently as it takes.</summary>
public sealed class PictureMaker(IGenerator generator, Patience patience)
{
    /// <summary>Returns null when the reference isn't a picture.</summary>
    /// <param name="plan">The model, what to tell it and its settings.</param>
    /// <param name="seed">The same seed makes the same picture again.</param>
    /// <param name="source">The picture to change, or null to make a new one.</param>
    /// <param name="started">Called with the settings before each attempt.</param>
    /// <param name="cancellationToken">Ends the wait.</param>
    public async Task<MadePicture?> MakeAsync(
        PicturePlan plan, uint seed, PictureSource? source, Action<GenerationSettings> started, CancellationToken cancellationToken)
    {
        var settings = plan.Settings;
        if (source is not null)
        {
            if (!PumasContract.TryReadPngSize(source.Png, out var width, out var height))
            {
                return null;
            }

            // A changed picture keeps the shape of the one it was made from.
            settings = (settings with { Width = width, Height = height }).FitTo(plan.Model);
        }

        var mask = plan.Model.TakesMask ? source?.Mask : null;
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
                        Reference = source is null ? default(ReadOnlyMemory<byte>?) : source.Png,
                        Mask = mask is null ? default(ReadOnlyMemory<byte>?) : mask,
                        Strength = mask is not null && source!.Redraws ? plan.Model.Strength?.Maximum : null,
                    },
                    cancellationToken);
            },
            cancellationToken);
        return new MadePicture(outcome, settings, Stopwatch.GetElapsedTime(startedAt));
    }
}
