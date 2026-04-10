using Pixapillars.Models;
using System.Security.Cryptography;

namespace Pixapillars.Services;

public sealed class GenerationSeedService
{
    public const int MaxSeed = int.MaxValue - 1;
    private readonly AppStateService _appStateService;

    public GenerationSeedService(AppStateService appStateService)
    {
        _appStateService = appStateService ?? throw new ArgumentNullException(nameof(appStateService));
    }

    public SeedReservation ReserveNextSeed(string pageId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pageId);

        var settings = _appStateService.GetGenerationSettingsForPage(pageId);
        var seed = settings.SeedMode switch
        {
            SeedMode.Fixed => ClampSeed(settings.BaseSeed),
            SeedMode.Randomize => RandomNumberGenerator.GetInt32(0, MaxSeed + 1),
            _ => CalculateAutoSeed(settings.BaseSeed, settings.NextSeedOffset),
        };

        var nextSettings = settings.SeedMode == SeedMode.Fixed
            ? settings
            : settings with
            {
                NextSeedOffset = settings.NextSeedOffset + 1,
                UpdatedAt = DateTimeOffset.UtcNow,
            };
        _appStateService.UpsertGenerationSettings(nextSettings);
        return new SeedReservation(seed, nextSettings);
    }

    public PageGenerationSettings ConfigureSeedMode(
        string pageId,
        SeedMode seedMode,
        int baseSeed)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pageId);

        var settings = new PageGenerationSettings(
            pageId,
            seedMode,
            ClampSeed(baseSeed),
            NextSeedOffset: 0,
            DateTimeOffset.UtcNow);
        return _appStateService.UpsertGenerationSettings(settings);
    }

    private static int CalculateAutoSeed(int baseSeed, int offset)
    {
        var normalizedBase = ClampSeed(baseSeed);
        var normalizedOffset = Math.Max(0, offset);
        return (normalizedBase + normalizedOffset) % (MaxSeed + 1);
    }

    private static int ClampSeed(int seed)
    {
        return Math.Clamp(seed, 0, MaxSeed);
    }
}

public sealed record SeedReservation(
    int Seed,
    PageGenerationSettings UpdatedSettings);
