using Pixapillars.Bridge;
using Pixapillars.Models;

namespace Pixapillars.Services;

public sealed class GenerationService
{
    private const string DefaultWorkflowId = "pixapillars-text-to-image";
    private const string DefaultUsageProfile = "pixapillars-feed";

    private readonly AppStateService _appStateService;
    private readonly IPantographBridge _bridge;

    public GenerationService(AppStateService appStateService, IPantographBridge bridge)
    {
        _appStateService = appStateService ?? throw new ArgumentNullException(nameof(appStateService));
        _bridge = bridge ?? throw new ArgumentNullException(nameof(bridge));
    }

    public async Task<GenerationJob> QueuePageGenerationAsync(
        string pageId,
        string prompt,
        CancellationToken cancellationToken)
    {
        var session = await EnsureSessionAsync(pageId, cancellationToken);
        var runRequest = new PantographRunRequest(
            session.SessionId,
            pageId,
            prompt,
            priority: 0);

        var job = new GenerationJob(
            Guid.NewGuid().ToString("N"),
            pageId,
            session.SessionId,
            prompt,
            GenerationJobState.Queued,
            DateTimeOffset.UtcNow);

        _appStateService.UpsertJob(job);

        var runResult = await _bridge.QueueGenerationAsync(runRequest, cancellationToken);
        var finalState = runResult.Success
            ? GenerationJobState.Running
            : GenerationJobState.Failed;

        var updatedJob = job with
        {
            State = finalState,
        };

        _appStateService.UpsertJob(updatedJob);
        return updatedJob;
    }

    public async Task<PantographSessionStatus> RefreshSessionStatusAsync(
        string sessionId,
        CancellationToken cancellationToken)
    {
        return await _bridge.GetSessionStatusAsync(sessionId, cancellationToken);
    }

    public async Task ClosePageSessionAsync(string sessionId, CancellationToken cancellationToken)
    {
        await _bridge.CloseSessionAsync(sessionId, cancellationToken);
        _appStateService.RemoveSession(sessionId);
    }

    private async Task<SessionHandle> EnsureSessionAsync(string pageId, CancellationToken cancellationToken)
    {
        var existingJob = _appStateService.GetLatestJobForPage(pageId);
        if (existingJob != null)
        {
            var status = await _bridge.GetSessionStatusAsync(existingJob.SessionId, cancellationToken);
            if (status.State is PantographSessionState.Idle or PantographSessionState.Running or PantographSessionState.Queued)
            {
                return new SessionHandle(
                    existingJob.SessionId,
                    DefaultWorkflowId,
                    keepAlive: true,
                    DateTimeOffset.UtcNow);
            }
        }

        var createRequest = new PantographSessionRequest(
            DefaultWorkflowId,
            DefaultUsageProfile,
            keepAlive: true);

        var createResult = await _bridge.CreateSessionAsync(createRequest, cancellationToken);
        if (!createResult.Success || string.IsNullOrWhiteSpace(createResult.SessionId))
        {
            throw new InvalidOperationException(createResult.ErrorMessage ?? "Failed to create Pantograph session.");
        }

        var session = new SessionHandle(
            createResult.SessionId,
            DefaultWorkflowId,
            keepAlive: true,
            DateTimeOffset.UtcNow);

        _appStateService.UpsertSession(session);
        return session;
    }
}

