using Godot;
using Pixapillars.Infrastructure;
using Pixapillars.Models;
using Pixapillars.Services;

namespace Pixapillars.Controllers;

public partial class MainController : Control
{
    private AppStateService? _appStateService;
    private AppBootstrapService? _appBootstrapService;
    private Label? _statusLabel;

    public override async void _Ready()
    {
        _statusLabel = GetNodeOrNull<Label>("MarginContainer/VBoxContainer/StatusLabel");

        _appStateService = new AppStateService();
        var appPaths = AppPaths.BuildDefault();
        var stateStore = new JsonFileAppStateStore(appPaths.StateFilePath);
        _appBootstrapService = new AppBootstrapService(_appStateService, stateStore);
        _appStateService.SnapshotChanged += HandleSnapshotChanged;

        await _appBootstrapService.RestoreAsync(CancellationToken.None);

        if (_appStateService.CurrentSnapshot.Pages.Count == 0)
        {
            var initialPage = _appStateService.CreatePage("First prompt page");
            _appStateService.CreateGroup("Favorites");

            if (_statusLabel != null)
            {
                _statusLabel.Text = BuildStatusText(_appStateService.CurrentSnapshot, initialPage.Id);
            }
        }
        else if (_statusLabel != null)
        {
            _statusLabel.Text = BuildStatusText(_appStateService.CurrentSnapshot, null);
        }
    }

    public override async void _ExitTree()
    {
        if (_appStateService != null)
        {
            _appStateService.SnapshotChanged -= HandleSnapshotChanged;
        }

        if (_appBootstrapService != null)
        {
            await _appBootstrapService.PersistAsync(CancellationToken.None);
        }
    }

    private void HandleSnapshotChanged(AppSnapshot snapshot)
    {
        if (_statusLabel == null)
        {
            return;
        }

        _statusLabel.Text = BuildStatusText(snapshot, null);
    }

    private static string BuildStatusText(AppSnapshot snapshot, string? newPageId)
    {
        var pageSuffix = newPageId is null ? string.Empty : $" New page: {newPageId}.";
        return $"Scaffold ready. Pages: {snapshot.Pages.Count}, Groups: {snapshot.Groups.Count}.{pageSuffix}";
    }
}
