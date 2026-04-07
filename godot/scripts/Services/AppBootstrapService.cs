using Pixapillars.Infrastructure;

namespace Pixapillars.Services;

public sealed class AppBootstrapService
{
    private readonly AppStateService _appStateService;
    private readonly IAppStateStore _stateStore;

    public AppBootstrapService(AppStateService appStateService, IAppStateStore stateStore)
    {
        _appStateService = appStateService ?? throw new ArgumentNullException(nameof(appStateService));
        _stateStore = stateStore ?? throw new ArgumentNullException(nameof(stateStore));
    }

    public async Task RestoreAsync(CancellationToken cancellationToken)
    {
        var document = await _stateStore.LoadAsync(cancellationToken);
        _appStateService.Restore(document);
    }

    public async Task PersistAsync(CancellationToken cancellationToken)
    {
        await _stateStore.SaveAsync(_appStateService.ExportDocument(), cancellationToken);
    }
}

