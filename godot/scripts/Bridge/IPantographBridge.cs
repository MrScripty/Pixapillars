using Pixapillars.Models;

namespace Pixapillars.Bridge;

public interface IPantographBridge : IAsyncDisposable
{
    Task<PantographSessionResult> CreateSessionAsync(
        PantographSessionRequest request,
        CancellationToken cancellationToken);

    Task<PantographRunResult> QueueGenerationAsync(
        PantographRunRequest request,
        CancellationToken cancellationToken);

    Task<PantographSessionStatus> GetSessionStatusAsync(
        string sessionId,
        CancellationToken cancellationToken);

    Task CloseSessionAsync(string sessionId, CancellationToken cancellationToken);
}
