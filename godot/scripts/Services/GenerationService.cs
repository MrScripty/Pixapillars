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

    public async Task<GenerationSubmissionResult> QueuePageGenerationAsync(
        string pageId,
        string prompt,
        CancellationToken cancellationToken)
    {
        var sessionResult = await EnsureSessionAsync(pageId, cancellationToken);
        if (!sessionResult.Success || sessionResult.Session == null)
        {
            return new GenerationSubmissionResult(
                false,
                sessionResult.ErrorMessage ?? "Failed to prepare a Pantograph session.",
                null);
        }

        var session = sessionResult.Session;
        var runRequest = new PantographRunRequest(
            session.SessionId,
            pageId,
            prompt,
            priority: 0);

        var createdAt = DateTimeOffset.UtcNow;
        var job = new GenerationJob(
            Guid.NewGuid().ToString("N"),
            pageId,
            session.SessionId,
            RunId: null,
            prompt,
            GenerationJobState.Queued,
            "Preparing generation request.",
            createdAt,
            createdAt);

        _appStateService.UpsertJob(job);

        var runResult = await _bridge.QueueGenerationAsync(runRequest, cancellationToken);
        var finalState = runResult.Success
            ? GenerationJobState.Running
            : GenerationJobState.Failed;
        var finalMessage = runResult.Success
            ? BuildQueuedMessage(runResult.RunId)
            : runResult.ErrorMessage ?? "Pantograph rejected the generation request.";

        var updatedJob = job with
        {
            RunId = runResult.RunId,
            State = finalState,
            StatusMessage = finalMessage,
            UpdatedAt = DateTimeOffset.UtcNow,
        };

        _appStateService.UpsertJob(updatedJob);
        return new GenerationSubmissionResult(
            runResult.Success,
            finalMessage,
            updatedJob);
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

    private async Task<SessionResolutionResult> EnsureSessionAsync(
        string pageId,
        CancellationToken cancellationToken)
    {
        var existingJob = _appStateService.GetLatestJobForPage(pageId);
        if (existingJob != null)
        {
            var status = await _bridge.GetSessionStatusAsync(existingJob.SessionId, cancellationToken);
            if (status.State is PantographSessionState.Idle or PantographSessionState.Running or PantographSessionState.Queued)
            {
                return new SessionResolutionResult(
                    true,
                    new SessionHandle(
                        existingJob.SessionId,
                        DefaultWorkflowId,
                        keepAlive: true,
                        DateTimeOffset.UtcNow),
                    null);
            }
        }

        var createRequest = new PantographSessionRequest(
            DefaultWorkflowId,
            DefaultUsageProfile,
            keepAlive: true);

        var createResult = await _bridge.CreateSessionAsync(createRequest, cancellationToken);
        if (!createResult.Success || string.IsNullOrWhiteSpace(createResult.SessionId))
        {
            return new SessionResolutionResult(
                false,
                null,
                createResult.ErrorMessage ?? "Failed to create Pantograph session.");
        }

        var session = new SessionHandle(
            createResult.SessionId,
            DefaultWorkflowId,
            keepAlive: true,
            DateTimeOffset.UtcNow);

        _appStateService.UpsertSession(session);
        return new SessionResolutionResult(true, session, null);
    }

    private sealed record SessionResolutionResult(
        bool Success,
        SessionHandle? Session,
        string? ErrorMessage);

    private static string BuildQueuedMessage(string? runId)
    {
        return string.IsNullOrWhiteSpace(runId)
            ? "Queued generation request."
            : $"Queued generation request ({runId}).";
    }
}
