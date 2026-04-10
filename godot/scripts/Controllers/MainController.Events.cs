using Pixapillars.Models;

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

        await QueueGenerationForPageAsync(currentPage, prompt, clearPromptInput: true);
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
        await QueueGenerationForPageAsync(page, prompt, clearPromptInput: true);
        HandleSnapshotChanged(_appStateService.CurrentSnapshot);
    }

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
            var page = _appStateService.GetCurrentPage();
            _statusMessage = page == null
                ? "Selected page."
                : $"Selected page: {page.Prompt}.";
            HandleSnapshotChanged(_appStateService.CurrentSnapshot);
        }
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


    private async Task QueueGenerationForPageAsync(
        PromptPage page,
        string prompt,
        bool clearPromptInput)
    {
        if (_generationService == null)
        {
            return;
        }

        var result = await _generationService.QueuePageGenerationAsync(
            page.Id,
            prompt,
            CancellationToken.None);

        var promptPreview = BuildPreviewText(prompt, StatusPromptPreviewLength);
        _statusMessage = result.Success
            ? $"Queued generation for {promptPreview}. {result.Message}"
            : $"Queue failed for {promptPreview}: {result.Message}";

        if (result.Success && clearPromptInput)
        {
            _promptInput?.Clear();
        }
    }
}
