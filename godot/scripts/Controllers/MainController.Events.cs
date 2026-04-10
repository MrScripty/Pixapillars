namespace Pixapillars.Controllers;

public partial class MainController
{
    private void HandlePageSelected(long index)
    {
        if (_isUpdatingPageList || _appStateService == null || _pageList == null)
        {
            return;
        }

        if (index < 0 || index >= _pageList.ItemCount)
        {
            return;
        }

        var pageId = _pageList.GetItemMetadata((int)index).AsString();
        if (string.IsNullOrWhiteSpace(pageId))
        {
            return;
        }

        if (_appStateService.SelectPage(pageId))
        {
            _feedGenerationCoordinator?.CancelActiveDemand();
            var page = _appStateService.GetCurrentPage();
            _statusMessage = page == null
                ? "Selected page."
                : $"Selected page: {page.Prompt}.";
            HandleSnapshotChanged(_appStateService.CurrentSnapshot);
        }
    }
}
