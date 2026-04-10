using Godot;
using Pixapillars.Models;
using Pixapillars.Services;

namespace Pixapillars.Controllers;

public partial class MainController
{
    private async void HandleQueuePressed()
    {
        if (_appStateService == null || _generationService == null || _promptInput == null)
        {
            return;
        }

        var currentPage = _appStateService.GetCurrentPage();
        if (currentPage == null)
        {
            _statusMessage = "Create or select a page before queueing generation.";
            HandleSnapshotChanged(_appStateService.CurrentSnapshot);
            return;
        }

        var promptOverride = _promptInput.Text?.Trim() ?? string.Empty;
        var prompt = string.IsNullOrWhiteSpace(promptOverride)
            ? currentPage.Prompt
            : promptOverride;

        if (string.IsNullOrWhiteSpace(prompt))
        {
            _statusMessage = "Enter a prompt or select a page with a saved prompt before queueing generation.";
            HandleSnapshotChanged(_appStateService.CurrentSnapshot);
            return;
        }

        if (!string.Equals(prompt, currentPage.Prompt, StringComparison.Ordinal))
        {
            currentPage = _appStateService.UpdatePagePrompt(currentPage.Id, prompt) ?? currentPage;
        }

        await FillFeedForPageAsync(currentPage, prompt, requestAdditionalRows: false, clearPromptInput: true);
        HandleSnapshotChanged(_appStateService.CurrentSnapshot);
    }

    private async void HandleCreatePagePressed()
    {
        if (_appStateService == null || _generationService == null || _promptInput == null)
        {
            return;
        }

        var prompt = _promptInput.Text?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(prompt))
        {
            _statusMessage = "Enter a prompt before creating a page.";
            HandleSnapshotChanged(_appStateService.CurrentSnapshot);
            return;
        }

        var page = _appStateService.CreatePage(prompt);
        _statusMessage = $"Created page: {BuildPreviewText(page.Prompt, StatusPromptPreviewLength)}.";
        await FillFeedForPageAsync(page, prompt, requestAdditionalRows: false, clearPromptInput: true);
        HandleSnapshotChanged(_appStateService.CurrentSnapshot);
    }

    private async void HandleRefreshStatusPressed()
    {
        if (_appStateService == null || _generationService == null)
        {
            return;
        }

        var currentPage = _appStateService.GetCurrentPage();
        if (currentPage == null)
        {
            _statusMessage = "Select a page before refreshing Pantograph status.";
            HandleSnapshotChanged(_appStateService.CurrentSnapshot);
            return;
        }

        _statusMessage = await _generationService.RefreshPageGenerationAsync(
            currentPage.Id,
            CancellationToken.None);
        HandleSnapshotChanged(_appStateService.CurrentSnapshot);
    }

    private void HandleCancelGenerationPressed()
    {
        if (_feedGenerationCoordinator == null || _appStateService == null)
        {
            return;
        }

        var cancelRequested = _feedGenerationCoordinator.CancelActiveDemand();
        _statusMessage = cancelRequested
            ? "Cancel requested. The current native run may finish, but no additional runs will be queued."
            : "No active feed generation is running.";
        HandleSnapshotChanged(_appStateService.CurrentSnapshot);
    }

    private void HandleFeedGenerationStatusChanged(FeedGenerationStatus status)
    {
        if (_cancelGenerationButton != null)
        {
            _cancelGenerationButton.Disabled = status.State is not FeedGenerationState.Filling
                and not FeedGenerationState.Cancelling;
        }

        _statusMessage = status.Message;
        if (_appStateService != null)
        {
            HandleSnapshotChanged(_appStateService.CurrentSnapshot);
        }
    }

    private async void HandleFeedScrollValueChanged(double _)
    {
        try
        {
            if (!IsFeedNearBottom())
            {
                return;
            }

            await EnsureSelectedPageFeedAsync(requestAdditionalRows: true, clearPromptInput: false);
        }
        catch (OperationCanceledException)
        {
            _statusMessage = "Feed generation was cancelled.";
        }
        catch (Exception exception)
        {
            _statusMessage = $"Feed generation failed: {exception.Message}";
            if (_appStateService != null)
            {
                HandleSnapshotChanged(_appStateService.CurrentSnapshot);
            }
        }
    }

    private async Task FillFeedForPageAsync(
        PromptPage page,
        string prompt,
        bool requestAdditionalRows,
        bool clearPromptInput)
    {
        if (_feedGenerationCoordinator == null || _feedDemandPlanner == null || _appStateService == null)
        {
            return;
        }

        var existingImageCount = _appStateService.GetImagesForPage(page.Id).Count;
        var demand = _feedDemandPlanner.Plan(
            MeasureFeedViewport(),
            existingImageCount,
            requestAdditionalRows);

        var promptPreview = BuildPreviewText(prompt, StatusPromptPreviewLength);
        FeedFillResult result;
        try
        {
            result = await _feedGenerationCoordinator.FillPageAsync(
                page.Id,
                prompt,
                demand.TargetImageCount,
                CancellationToken.None);
        }
        catch (OperationCanceledException)
        {
            _statusMessage = $"Feed generation cancelled for {promptPreview}.";
            return;
        }
        catch (Exception exception)
        {
            _statusMessage = $"Queue failed for {promptPreview}: {exception.Message}";
            return;
        }

        _statusMessage = result.Success
            ? result.Cancelled
                ? result.Message
                : $"Filled feed for {promptPreview}. {result.Message}"
            : $"Queue failed for {promptPreview}: {result.Message}";

        if (result.Success && result.SubmittedRuns > 0 && clearPromptInput)
        {
            _promptInput?.Clear();
        }
    }

    private async Task EnsureSelectedPageFeedAsync(bool requestAdditionalRows, bool clearPromptInput)
    {
        if (_appStateService == null)
        {
            return;
        }

        var currentPage = _appStateService.GetCurrentPage();
        if (currentPage == null)
        {
            return;
        }

        await FillFeedForPageAsync(
            currentPage,
            currentPage.Prompt,
            requestAdditionalRows,
            clearPromptInput);
        HandleSnapshotChanged(_appStateService.CurrentSnapshot);
    }

    private FeedViewportMeasurement MeasureFeedViewport()
    {
        var width = _imageFeedScroll?.Size.X ?? FeedLayout.TileWidth;
        var height = _imageFeedScroll?.Size.Y ?? FeedLayout.TileHeight;
        return new FeedViewportMeasurement(width, height);
    }

    private bool IsFeedNearBottom()
    {
        if (_imageFeedScroll?.GetVScrollBar() is not VScrollBar verticalScrollBar)
        {
            return false;
        }

        var distanceFromBottom = verticalScrollBar.MaxValue
            - verticalScrollBar.Page
            - verticalScrollBar.Value;
        return distanceFromBottom <= FeedLayout.ScrollThreshold;
    }
}
