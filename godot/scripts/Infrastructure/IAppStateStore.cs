using Pixapillars.Models;

namespace Pixapillars.Infrastructure;

public interface IAppStateStore
{
    Task<AppStateDocument?> LoadAsync(CancellationToken cancellationToken);

    Task SaveAsync(AppStateDocument document, CancellationToken cancellationToken);
}

