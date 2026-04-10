using Godot;
using Pixapillars.Infrastructure;
using Pixapillars.Models;

namespace Pixapillars.Controllers;

public partial class MainController
{
    private void HandleSnapshotChanged(AppSnapshot snapshot)
    {
        SyncPageList(snapshot);
        SyncCurrentPage(snapshot);
        SyncJobList(snapshot);
        SyncGroupList(snapshot);
        SyncImageList(snapshot);
        SyncSelectedImageDetails(snapshot);

        if (_statusLabel == null)
        {
            return;
        }

        _statusLabel.Text = BuildStatusText(snapshot, _statusMessage);
    }

    private void SyncPageList(AppSnapshot snapshot)
    {
        if (_pageList == null)
        {
            return;
        }

        _isUpdatingPageList = true;
        _pageList.Clear();

        var selectedIndex = -1;
        for (var index = 0; index < snapshot.Pages.Count; index++)
        {
            var page = snapshot.Pages[index];
            _pageList.AddItem(page.Prompt);
            _pageList.SetItemMetadata(index, page.Id);
            if (string.Equals(page.Id, snapshot.CurrentPageId, StringComparison.Ordinal))
            {
                selectedIndex = index;
            }
        }

        if (selectedIndex >= 0)
        {
            _pageList.Select(selectedIndex);
        }

        _isUpdatingPageList = false;
    }

    private void SyncCurrentPage(AppSnapshot snapshot)
    {
        if (_currentPageLabel == null)
        {
            return;
        }

        var currentPage = snapshot.Pages.FirstOrDefault(
            page => string.Equals(page.Id, snapshot.CurrentPageId, StringComparison.Ordinal));

        _currentPageLabel.Text = currentPage == null
            ? "Current Page: none"
            : $"Current Page: {BuildPreviewText(currentPage.Prompt, StatusPromptPreviewLength)}";
    }

    private void SyncJobList(AppSnapshot snapshot)
    {
        if (_jobList == null)
        {
            return;
        }

        _jobList.Clear();

        var jobs = snapshot.Jobs
            .Where(job => string.Equals(job.PageId, snapshot.CurrentPageId, StringComparison.Ordinal))
            .ToArray();

        if (jobs.Length == 0)
        {
            _jobList.AddItem("No generation jobs for this page.");
            return;
        }

        foreach (var job in jobs)
        {
            var statusMessage = string.IsNullOrWhiteSpace(job.StatusMessage)
                ? string.Empty
                : $" - {BuildPreviewText(job.StatusMessage, 56)}";
            _jobList.AddItem($"{job.State}: {BuildPreviewText(job.Prompt, 44)}{statusMessage}");
        }
    }

    private void SyncGroupList(AppSnapshot snapshot)
    {
        if (_groupList == null)
        {
            return;
        }

        _isUpdatingGroupList = true;
        _groupList.Clear();

        _groupList.AddItem("All Images");
        _groupList.SetItemMetadata(0, string.Empty);

        var selectedIndex = string.IsNullOrWhiteSpace(snapshot.CurrentGroupFilterId) ? 0 : -1;
        for (var index = 0; index < snapshot.Groups.Count; index++)
        {
            var group = snapshot.Groups[index];
            var itemIndex = index + 1;
            _groupList.AddItem(group.Name);
            _groupList.SetItemMetadata(itemIndex, group.Id);

            if (string.Equals(group.Id, snapshot.CurrentGroupFilterId, StringComparison.Ordinal))
            {
                selectedIndex = itemIndex;
            }
        }

        if (selectedIndex >= 0)
        {
            _groupList.Select(selectedIndex);
        }

        _isUpdatingGroupList = false;
    }

    private void SyncImageList(AppSnapshot snapshot)
    {
        if (_imageGrid == null)
        {
            return;
        }

        foreach (var child in _imageGrid.GetChildren())
        {
            if (child is Node node)
            {
                node.QueueFree();
            }
        }

        var images = snapshot.Images
            .Where(image => string.Equals(image.PageId, snapshot.CurrentPageId, StringComparison.Ordinal))
            .Where(image => MatchesCurrentGroupFilter(image, snapshot.CurrentGroupFilterId))
            .ToArray();

        if (_emptyImageLabel != null)
        {
            _emptyImageLabel.Visible = images.Length == 0;
        }

        if (images.Length == 0)
        {
            return;
        }

        foreach (var image in images)
        {
            var tileButton = BuildImageTileButton(image);
            if (tileButton != null)
            {
                _imageGrid.AddChild(tileButton);
            }
        }
    }

    private void SyncSelectedImageDetails(AppSnapshot snapshot)
    {
        var selectedImage = GetSelectedImage();
        if (selectedImage == null
            || !string.Equals(selectedImage.PageId, snapshot.CurrentPageId, StringComparison.Ordinal)
            || !MatchesCurrentGroupFilter(selectedImage, snapshot.CurrentGroupFilterId))
        {
            _selectedImageId = null;
            ClearLoadedPreview();
            if (_selectedImageLabel != null)
            {
                _selectedImageLabel.Text = "Selected Image: none";
            }
            if (_loadPreviewButton != null)
            {
                _loadPreviewButton.Disabled = true;
            }
            return;
        }

        if (_selectedImageLabel != null)
        {
            var heartSuffix = selectedImage.IsHearted ? " [hearted]" : string.Empty;
            var previewSuffix = string.Equals(selectedImage.Id, _loadedPreviewImageId, StringComparison.Ordinal)
                ? " [preview loaded]"
                : string.Empty;
            var groupNames = selectedImage.GroupIds
                .Select(groupId => _appStateService?.GetGroup(groupId)?.Name)
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .Cast<string>()
                .OrderBy(name => name, StringComparer.Ordinal)
                .ToArray();
            var groupSuffix = groupNames.Length == 0
                ? string.Empty
                : $" Groups: {string.Join(", ", groupNames)}.";
            _selectedImageLabel.Text = $"Selected Image: {Path.GetFileName(selectedImage.LocalPath)}{heartSuffix}{previewSuffix}{groupSuffix}";
        }

        if (_loadPreviewButton != null)
        {
            _loadPreviewButton.Disabled = string.Equals(
                selectedImage.Id,
                _loadedPreviewImageId,
                StringComparison.Ordinal);
        }
    }

    private Texture2D? LoadThumbnailTexture(ImageRecord image)
    {
        var resolvedThumbnailPath = PathValidator.ResolveExistingFile(image.ThumbnailPath);
        if (resolvedThumbnailPath == null)
        {
            return null;
        }

        if (_thumbnailCache.TryGetValue(resolvedThumbnailPath, out var cachedTexture))
        {
            return cachedTexture;
        }

        var thumbnailImage = Image.LoadFromFile(resolvedThumbnailPath);
        if (thumbnailImage == null || thumbnailImage.IsEmpty())
        {
            return null;
        }

        var texture = ImageTexture.CreateFromImage(thumbnailImage);
        _thumbnailCache[resolvedThumbnailPath] = texture;
        return texture;
    }

    private Button? BuildImageTileButton(ImageRecord image)
    {
        var button = new Button
        {
            CustomMinimumSize = new Vector2(156, 140),
            ToggleMode = true,
            ButtonPressed = string.Equals(image.Id, _selectedImageId, StringComparison.Ordinal),
            Text = BuildImageTileText(image),
            TooltipText = image.LocalPath,
        };
        button.AddThemeFontSizeOverride("font_size", TileFontSize);

        var thumbnailTexture = LoadThumbnailTexture(image);
        if (thumbnailTexture != null)
        {
            button.Icon = thumbnailTexture;
            button.ExpandIcon = true;
        }

        button.Pressed += () => HandleImageSelected(image.Id);
        return button;
    }

    private static string BuildImageTileText(ImageRecord image)
    {
        var displayName = BuildPreviewText(Path.GetFileName(image.LocalPath), 24);
        var heartSuffix = image.IsHearted ? "\nhearted" : string.Empty;
        var groupSuffix = image.GroupIds.Count == 0
            ? string.Empty
            : $"\n{image.GroupIds.Count} group(s)";
        return $"{displayName}{heartSuffix}{groupSuffix}";
    }

    private ImageRecord? GetSelectedImage()
    {
        return _appStateService == null || string.IsNullOrWhiteSpace(_selectedImageId)
            ? null
            : _appStateService.GetImage(_selectedImageId);
    }

    private void ClearLoadedPreview()
    {
        if (_imagePreview != null)
        {
            _imagePreview.Texture = null;
        }

        _loadedPreviewImageId = null;
    }

    private string BuildStatusText(AppSnapshot snapshot, string statusMessage)
    {
        var currentPage = string.IsNullOrWhiteSpace(snapshot.CurrentPageId)
            ? null
            : snapshot.Pages.FirstOrDefault(page => string.Equals(page.Id, snapshot.CurrentPageId, StringComparison.Ordinal));
        var currentPageSuffix = currentPage == null
            ? "Current page: none."
            : $"Current page: {BuildPreviewText(currentPage.Prompt, StatusPromptPreviewLength)}.";
        var groupFilterName = string.IsNullOrWhiteSpace(snapshot.CurrentGroupFilterId)
            ? "all"
            : _appStateService?.GetGroup(snapshot.CurrentGroupFilterId)?.Name ?? snapshot.CurrentGroupFilterId;
        var groupFilterSuffix = $"Group filter: {BuildPreviewText(groupFilterName, StatusNamePreviewLength)}.";
        var countsLine = $"Pages: {snapshot.Pages.Count}  Groups: {snapshot.Groups.Count}  Images: {snapshot.Images.Count}  Jobs: {snapshot.Jobs.Count}";
        return string.Join(
            "\n",
            BuildPreviewText(statusMessage, 120),
            countsLine,
            $"{currentPageSuffix} {groupFilterSuffix}");
    }

    private static string BuildPreviewText(string? value, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        var normalized = value.Trim().ReplaceLineEndings(" ");
        if (normalized.Length <= maxLength)
        {
            return normalized;
        }

        return $"{normalized[..(maxLength - 1)]}…";
    }
}
