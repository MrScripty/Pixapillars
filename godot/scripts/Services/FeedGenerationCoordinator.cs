using Pixapillars.Models;

namespace Pixapillars.Services;

public sealed class FeedGenerationCoordinator : IDisposable
{
    private readonly AppStateService _appStateService;
    private readonly IGenerationRunner _generationRunner;
    private readonly FeedGenerationCoordinatorOptions _options;
    private readonly SemaphoreSlim _fillGate = new(1, 1);
    private readonly object _activeDemandLock = new();
    private CancellationTokenSource? _activeDemandCancellation;
    private FeedGenerationStatus _currentStatus = FeedGenerationStatus.IdleStatus;

    public event Action<FeedGenerationStatus>? StatusChanged;

    public FeedGenerationCoordinator(
        AppStateService appStateService,
        IGenerationRunner generationRunner,
        FeedGenerationCoordinatorOptions? options = null)
    {
        _appStateService = appStateService ?? throw new ArgumentNullException(nameof(appStateService));
        _generationRunner = generationRunner ?? throw new ArgumentNullException(nameof(generationRunner));
        _options = options ?? FeedGenerationCoordinatorOptions.Default;
    }

    public FeedGenerationStatus CurrentStatus => _currentStatus;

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
            PublishStatus(new FeedGenerationStatus(
                FeedGenerationState.Filling,
                pageId,
                $"Filling feed for page {pageId}."));
            var submitted = 0;
            while (NeedsMoreImages(pageId, targetImageCount)
                && submitted < _options.MaxRunsPerFillRequest)
            {
                activeCancellation.Token.ThrowIfCancellationRequested();

                var result = await _generationRunner.QueuePageGenerationAsync(
                    pageId,
                    prompt,
                    activeCancellation.Token);

                submitted++;
                if (!result.Success)
                {
                    PublishStatus(new FeedGenerationStatus(
                        FeedGenerationState.Failed,
                        pageId,
                        result.Message));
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
            PublishStatus(FeedGenerationStatus.IdleStatus);
            return new FeedFillResult(true, submitted, message);
        }
        catch (OperationCanceledException) when (activeCancellation.IsCancellationRequested)
        {
            _appStateService.CancelActiveJobsForPage(pageId, "Generation cancelled by user.");
            PublishStatus(new FeedGenerationStatus(
                FeedGenerationState.Cancelled,
                pageId,
                "Generation cancelled. No additional runs will be queued."));
            return new FeedFillResult(
                true,
                SubmittedRuns: 0,
                "Generation cancelled. Current native runs may finish before stopping.",
                Cancelled: true);
        }
        finally
        {
            ClearActiveDemandCancellation(activeCancellation);
            _fillGate.Release();
        }
    }

    public bool CancelActiveDemand()
    {
        CancellationTokenSource? activeCancellation;
        string? pageId;
        lock (_activeDemandLock)
        {
            activeCancellation = _activeDemandCancellation;
            pageId = _currentStatus.PageId;
        }

        if (activeCancellation == null)
        {
            return false;
        }

        PublishStatus(new FeedGenerationStatus(
            FeedGenerationState.Cancelling,
            pageId,
            "Cancel requested. The current native run may finish before stopping."));
        activeCancellation.Cancel();
        return true;
    }

    public void Dispose()
    {
        _ = CancelActiveDemand();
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

    private void PublishStatus(FeedGenerationStatus status)
    {
        _currentStatus = status;
        StatusChanged?.Invoke(status);
    }
}

public sealed record FeedFillResult(
    bool Success,
    int SubmittedRuns,
    string Message,
    bool Cancelled = false);

public sealed record FeedGenerationStatus(
    FeedGenerationState State,
    string? PageId,
    string Message)
{
    public static FeedGenerationStatus IdleStatus { get; } = new(
        FeedGenerationState.Idle,
        PageId: null,
        "No feed generation is running.");
}

public sealed record FeedGenerationCoordinatorOptions(
    int MaxRunsPerFillRequest)
{
    public static FeedGenerationCoordinatorOptions Default { get; } = new(
        MaxRunsPerFillRequest: 24);
}
