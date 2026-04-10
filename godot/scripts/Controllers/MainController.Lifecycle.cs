using Godot;

namespace Pixapillars.Controllers;

public partial class MainController
{
    public override async void _ExitTree()
    {
        if (_appStateService != null)
        {
            _appStateService.SnapshotChanged -= HandleSnapshotChanged;
        }
        if (_createPageButton != null)
        {
            _createPageButton.Pressed -= HandleCreatePagePressed;
        }
        if (_queueButton != null)
        {
            _queueButton.Pressed -= HandleQueuePressed;
        }
        if (_refreshStatusButton != null)
        {
            _refreshStatusButton.Pressed -= HandleRefreshStatusPressed;
        }
        if (_cancelGenerationButton != null)
        {
            _cancelGenerationButton.Pressed -= HandleCancelGenerationPressed;
        }
        if (_seedModeOption != null)
        {
            _seedModeOption.ItemSelected -= HandleSeedModeSelected;
        }
        if (_seedInput != null)
        {
            _seedInput.ValueChanged -= HandleSeedInputValueChanged;
        }
        if (_heartImageButton != null)
        {
            _heartImageButton.Pressed -= HandleHeartImagePressed;
        }
        if (_createGroupButton != null)
        {
            _createGroupButton.Pressed -= HandleCreateGroupPressed;
        }
        if (_assignGroupButton != null)
        {
            _assignGroupButton.Pressed -= HandleAssignGroupPressed;
        }
        if (_loadPreviewButton != null)
        {
            _loadPreviewButton.Pressed -= HandleLoadPreviewPressed;
        }
        if (_pageList != null)
        {
            _pageList.ItemSelected -= HandlePageSelected;
        }
        if (_groupList != null)
        {
            _groupList.ItemSelected -= HandleGroupSelected;
        }
        if (_imageFeedScroll?.GetVScrollBar() is VScrollBar verticalScrollBar)
        {
            verticalScrollBar.ValueChanged -= HandleFeedScrollValueChanged;
        }

        _feedGenerationCoordinator?.CancelActiveDemand();
        if (_feedGenerationCoordinator != null)
        {
            _feedGenerationCoordinator.StatusChanged -= HandleFeedGenerationStatusChanged;
        }
        _feedGenerationCoordinator?.Dispose();
        if (_appBootstrapService != null)
        {
            await _appBootstrapService.PersistAsync(CancellationToken.None);
        }
        if (_pantographBridge != null)
        {
            await _pantographBridge.DisposeAsync();
        }
    }
}
