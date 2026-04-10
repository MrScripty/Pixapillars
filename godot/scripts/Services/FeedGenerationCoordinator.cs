using Pixapillars.Models;

namespace Pixapillars.Services;

public sealed class FeedGenerationCoordinator : IDisposable
{
    private readonly AppStateService _appStateService;
    private readonly GenerationService _generationService;
    private readonly FeedGenerationCoordinatorOptions _options;
    private readonly SemaphoreSlim _fillGate = new(1, 1);
    private readonly object _activeDemandLock = new();
    private CancellationTokenSource? _activeDemandCancellation;

    public FeedGenerationCoordinator(
        AppStateService appStateService,
        GenerationService generationService,
        FeedGenerationCoordinatorOptions? options = null)
    {
        _appStateService = appStateService ?? throw new ArgumentNullException(nameof(appStateService));
        _generationService = generationService ?? throw new ArgumentNullException(nameof(generationService));
        _options = options ?? FeedGenerationCoordinatorOptions.Default;
    }

    public async Task<FeedFillResult> FillPageAsync(
        string pageId,
        string prompt,
        int targetImageCount,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pageId);
        ArgumentException.ThrowIfNullOrWhiteSpace(prompt);

        if (targetImageCount <= 0)
        {
            return new FeedFillResult(true, 0, "No feed fill work was needed.");
        }

        if (!await _fillGate.WaitAsync(0, cancellationToken))
        {
            return new FeedFillResult(true, 0, "Feed generation is already running.");
        }

        using var activeCancellation = CreateActiveDemandCancellation(cancellationToken);
        try
        {
            var submitted = 0;
            while (NeedsMoreImages(pageId, targetImageCount)
                && submitted < _options.MaxRunsPerFillRequest)
            {
                activeCancellation.Token.ThrowIfCancellationRequested();

                var result = await _generationService.QueuePageGenerationAsync(
                    pageId,
                    prompt,
                    activeCancellation.Token);

                submitted++;
                if (!result.Success)
                {
                    return new FeedFillResult(
                        false,
                        submitted,
                        result.Message);
                }
            }

            var completedImages = _appStateService.GetImagesForPage(pageId).Count;
            var message = completedImages >= targetImageCount
                ? $"Feed filled with {completedImages} image(s)."
                : $"Queued {submitted} generation run(s); feed has {completedImages} image(s).";
            return new FeedFillResult(true, submitted, message);
        }
        finally
        {
            ClearActiveDemandCancellation(activeCancellation);
            _fillGate.Release();
        }
    }

    public void CancelActiveDemand()
    {
        lock (_activeDemandLock)
        {
            _activeDemandCancellation?.Cancel();
        }
    }

    public void Dispose()
    {
        CancelActiveDemand();
        lock (_activeDemandLock)
        {
            _activeDemandCancellation?.Dispose();
            _activeDemandCancellation = null;
        }
    }

    private bool NeedsMoreImages(string pageId, int targetImageCount)
    {
        var completedImages = _appStateService.GetImagesForPage(pageId).Count;
        var activeJobs = _appStateService.GetJobsForPage(pageId)
            .Count(job => !IsTerminal(job.State));
        return completedImages + activeJobs < targetImageCount;
    }

    private CancellationTokenSource CreateActiveDemandCancellation(CancellationToken cancellationToken)
    {
        var nextCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        lock (_activeDemandLock)
        {
            _activeDemandCancellation?.Cancel();
            _activeDemandCancellation?.Dispose();
            _activeDemandCancellation = nextCancellation;
        }

        return nextCancellation;
    }

    private void ClearActiveDemandCancellation(CancellationTokenSource cancellationTokenSource)
    {
        lock (_activeDemandLock)
        {
            if (ReferenceEquals(_activeDemandCancellation, cancellationTokenSource))
            {
                _activeDemandCancellation = null;
            }
        }
    }

    private static bool IsTerminal(GenerationJobState state)
    {
        return state is GenerationJobState.Completed or GenerationJobState.Failed or GenerationJobState.Cancelled;
    }
}

public sealed record FeedFillResult(
    bool Success,
    int SubmittedRuns,
    string Message);

public sealed record FeedGenerationCoordinatorOptions(
    int MaxRunsPerFillRequest)
{
    public static FeedGenerationCoordinatorOptions Default { get; } = new(
        MaxRunsPerFillRequest: 24);
}
