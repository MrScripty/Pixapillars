using Pixapillars.Models;

namespace Pixapillars.Services;

public interface IGenerationRunner
{
    Task<GenerationSubmissionResult> QueuePageGenerationAsync(
        string pageId,
        string prompt,
        CancellationToken cancellationToken);
}
