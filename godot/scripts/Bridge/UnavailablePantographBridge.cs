namespace Pixapillars.Bridge;

public sealed class UnavailablePantographBridge : IPantographBridge
{
    private readonly string _message;

    public UnavailablePantographBridge(string message)
    {
        _message = message ?? throw new ArgumentNullException(nameof(message));
    }

    public Task<PantographSessionResult> CreateSessionAsync(
        PantographSessionRequest request,
        CancellationToken cancellationToken)
    {
        return Task.FromResult(new PantographSessionResult(
            Success: false,
            SessionId: null,
            ErrorCode: "bridge_unavailable",
            ErrorMessage: _message));
    }

    public Task<PantographRunResult> QueueGenerationAsync(
        PantographRunRequest request,
        CancellationToken cancellationToken)
    {
        return Task.FromResult(new PantographRunResult(
            Success: false,
            RunId: null,
            Outputs: Array.Empty<PantographOutputBinding>(),
            ErrorCode: "bridge_unavailable",
            ErrorMessage: _message));
    }

    public Task<PantographSessionStatus> GetSessionStatusAsync(
        string sessionId,
        CancellationToken cancellationToken)
    {
        return Task.FromResult(new PantographSessionStatus(
            sessionId,
            PantographSessionState.Failed,
            QueuedRuns: 0,
            ActiveRunId: null));
    }

    public Task CloseSessionAsync(string sessionId, CancellationToken cancellationToken)
    {
        return Task.CompletedTask;
    }

    public ValueTask DisposeAsync()
    {
        return ValueTask.CompletedTask;
    }
}
