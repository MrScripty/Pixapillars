using Godot;
using Pixapillars.Bridge;
using Pixapillars.Infrastructure;
using Pixapillars.Models;
using Pixapillars.Services;

namespace Pixapillars.Controllers;

public partial class MainController : Control
{
    private const int ThumbnailIconSize = 96;

    private AppStateService? _appStateService;
    private AppBootstrapService? _appBootstrapService;
    private GenerationService? _generationService;
    private ItemList? _pageList;
    private ItemList? _jobList;
    private ItemList? _imageList;
    private Label? _currentPageLabel;
    private LineEdit? _promptInput;
    private Button? _createPageButton;
    private Button? _queueButton;
    private Button? _refreshStatusButton;
    private Button? _heartImageButton;
    private Label? _selectedImageLabel;
    private Button? _loadPreviewButton;
    private TextureRect? _imagePreview;
    private Label? _statusLabel;
    private readonly Dictionary<string, Texture2D> _thumbnailCache = new(StringComparer.Ordinal);
    private string _statusMessage = "Bootstrapping C# host...";
    private string? _selectedImageId;
    private string? _loadedPreviewImageId;
    private bool _isUpdatingPageList;

    public override async void _Ready()
    {
        _pageList = GetNodeOrNull<ItemList>("MarginContainer/VBoxContainer/PageList");
        _jobList = GetNodeOrNull<ItemList>("MarginContainer/VBoxContainer/JobList");
        _imageList = GetNodeOrNull<ItemList>("MarginContainer/VBoxContainer/ImageList");
        if (_imageList != null)
        {
            _imageList.FixedIconSize = new Vector2i(ThumbnailIconSize, ThumbnailIconSize);
        }
        _currentPageLabel = GetNodeOrNull<Label>("MarginContainer/VBoxContainer/CurrentPageLabel");
        _promptInput = GetNodeOrNull<LineEdit>("MarginContainer/VBoxContainer/PromptInput");
        _createPageButton = GetNodeOrNull<Button>("MarginContainer/VBoxContainer/CreatePageButton");
        _queueButton = GetNodeOrNull<Button>("MarginContainer/VBoxContainer/QueueButton");
        _refreshStatusButton = GetNodeOrNull<Button>("MarginContainer/VBoxContainer/RefreshStatusButton");
        _heartImageButton = GetNodeOrNull<Button>("MarginContainer/VBoxContainer/HeartImageButton");
        _selectedImageLabel = GetNodeOrNull<Label>("MarginContainer/VBoxContainer/SelectedImageLabel");
        _loadPreviewButton = GetNodeOrNull<Button>("MarginContainer/VBoxContainer/LoadPreviewButton");
        _imagePreview = GetNodeOrNull<TextureRect>("MarginContainer/VBoxContainer/ImagePreview");
        _statusLabel = GetNodeOrNull<Label>("MarginContainer/VBoxContainer/StatusLabel");

        _appStateService = new AppStateService();
        var appPaths = AppPaths.BuildDefault();
        _generationService = new GenerationService(
            _appStateService,
            PantographBridgeFactory.CreateDefault(),
            new GeneratedImageStore(appPaths));
        var stateStore = new JsonFileAppStateStore(appPaths.StateFilePath);
        _appBootstrapService = new AppBootstrapService(_appStateService, stateStore);
        _appStateService.SnapshotChanged += HandleSnapshotChanged;
        if (_createPageButton != null)
        {
            _createPageButton.Pressed += HandleCreatePagePressed;
        }
        if (_queueButton != null)
        {
            _queueButton.Pressed += HandleQueuePressed;
        }
        if (_refreshStatusButton != null)
        {
            _refreshStatusButton.Pressed += HandleRefreshStatusPressed;
        }
        if (_heartImageButton != null)
        {
            _heartImageButton.Pressed += HandleHeartImagePressed;
        }
        if (_loadPreviewButton != null)
        {
            _loadPreviewButton.Pressed += HandleLoadPreviewPressed;
        }
        if (_pageList != null)
        {
            _pageList.ItemSelected += HandlePageSelected;
        }
        if (_imageList != null)
        {
            _imageList.ItemSelected += HandleImageSelected;
        }

        await _appBootstrapService.RestoreAsync(CancellationToken.None);

        if (_appStateService.CurrentSnapshot.Pages.Count == 0)
        {
            var initialPage = _appStateService.CreatePage("First prompt page");
            _appStateService.CreateGroup("Favorites");

            if (_statusLabel != null)
            {
                _statusMessage = $"Created initial page {initialPage.Id}.";
                _statusLabel.Text = BuildStatusText(_appStateService.CurrentSnapshot, _statusMessage);
            }
        }
        else if (_statusLabel != null)
        {
            _statusLabel.Text = BuildStatusText(_appStateService.CurrentSnapshot, _statusMessage);
        }
    }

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
        if (_heartImageButton != null)
        {
            _heartImageButton.Pressed -= HandleHeartImagePressed;
        }
        if (_loadPreviewButton != null)
        {
            _loadPreviewButton.Pressed -= HandleLoadPreviewPressed;
        }
        if (_pageList != null)
        {
            _pageList.ItemSelected -= HandlePageSelected;
        }
        if (_imageList != null)
        {
            _imageList.ItemSelected -= HandleImageSelected;
        }

        if (_appBootstrapService != null)
        {
            await _appBootstrapService.PersistAsync(CancellationToken.None);
        }
    }

    private void HandleSnapshotChanged(AppSnapshot snapshot)
    {
        SyncPageList(snapshot);
        SyncCurrentPage(snapshot);
        SyncJobList(snapshot);
        SyncImageList(snapshot);
        SyncSelectedImageDetails(snapshot);

        if (_statusLabel == null)
        {
            return;
        }

        _statusLabel.Text = BuildStatusText(snapshot, _statusMessage);
    }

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

        var result = await _generationService.QueuePageGenerationAsync(
            currentPage.Id,
            prompt,
            CancellationToken.None);

        _statusMessage = result.Success
            ? result.Message
            : $"Queue failed: {result.Message}";
        if (result.Success)
        {
            _promptInput!.Clear();
        }
        HandleSnapshotChanged(_appStateService.CurrentSnapshot);
    }

    private void HandleCreatePagePressed()
    {
        if (_appStateService == null || _promptInput == null)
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
        _statusMessage = $"Created page: {page.Prompt}.";
        _promptInput.Clear();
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

    private void HandleHeartImagePressed()
    {
        if (_appStateService == null || _imageList == null)
        {
            return;
        }

        var selectedItems = _imageList.GetSelectedItems();
        if (selectedItems.Length == 0)
        {
            _statusMessage = "Select an image before toggling its heart.";
            HandleSnapshotChanged(_appStateService.CurrentSnapshot);
            return;
        }

        var selectedIndex = (int)selectedItems[0];
        var imageId = _imageList.GetItemMetadata(selectedIndex).AsString();
        if (string.IsNullOrWhiteSpace(imageId))
        {
            _statusMessage = "Selected image is missing metadata.";
            HandleSnapshotChanged(_appStateService.CurrentSnapshot);
            return;
        }

        var image = _appStateService.GetImage(imageId);
        if (image == null)
        {
            _statusMessage = "Selected image could not be found in app state.";
            HandleSnapshotChanged(_appStateService.CurrentSnapshot);
            return;
        }

        var nextHeartedState = !image.IsHearted;
        _appStateService.SetHearted(image.Id, nextHeartedState);
        _statusMessage = nextHeartedState
            ? $"Hearted image {Path.GetFileName(image.LocalPath)}."
            : $"Removed heart from image {Path.GetFileName(image.LocalPath)}.";
        HandleSnapshotChanged(_appStateService.CurrentSnapshot);
    }

    private void HandleImageSelected(long index)
    {
        if (_imageList == null || index < 0 || index >= _imageList.ItemCount)
        {
            return;
        }

        var imageId = _imageList.GetItemMetadata((int)index).AsString();
        _selectedImageId = string.IsNullOrWhiteSpace(imageId) ? null : imageId;
        if (!string.Equals(_selectedImageId, _loadedPreviewImageId, StringComparison.Ordinal))
        {
            ClearLoadedPreview();
        }

        if (_appStateService != null)
        {
            HandleSnapshotChanged(_appStateService.CurrentSnapshot);
        }
    }

    private void HandleLoadPreviewPressed()
    {
        if (_appStateService == null)
        {
            return;
        }

        var image = GetSelectedImage();
        if (image == null)
        {
            _statusMessage = "Select an image before loading a full-resolution preview.";
            HandleSnapshotChanged(_appStateService.CurrentSnapshot);
            return;
        }

        var resolvedLocalPath = PathValidator.ResolveExistingFile(image.LocalPath);
        if (resolvedLocalPath == null)
        {
            _statusMessage = "The selected image file is missing from app storage.";
            HandleSnapshotChanged(_appStateService.CurrentSnapshot);
            return;
        }

        var previewImage = Image.LoadFromFile(resolvedLocalPath);
        if (previewImage == null || previewImage.IsEmpty())
        {
            _statusMessage = "Failed to load the selected full-resolution image.";
            HandleSnapshotChanged(_appStateService.CurrentSnapshot);
            return;
        }

        if (_imagePreview != null)
        {
            _imagePreview.Texture = ImageTexture.CreateFromImage(previewImage);
        }

        _loadedPreviewImageId = image.Id;
        _statusMessage = $"Loaded full-resolution preview for {Path.GetFileName(image.LocalPath)}.";
        HandleSnapshotChanged(_appStateService.CurrentSnapshot);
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
            : $"Current Page: {currentPage.Prompt}";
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
            var runIdSuffix = string.IsNullOrWhiteSpace(job.RunId)
                ? string.Empty
                : $" [{job.RunId}]";
            var statusMessage = string.IsNullOrWhiteSpace(job.StatusMessage)
                ? string.Empty
                : $" - {job.StatusMessage}";
            _jobList.AddItem($"{job.State}: {job.Prompt}{runIdSuffix}{statusMessage}");
        }
    }

    private void SyncImageList(AppSnapshot snapshot)
    {
        if (_imageList == null)
        {
            return;
        }

        _imageList.Clear();

        var images = snapshot.Images
            .Where(image => string.Equals(image.PageId, snapshot.CurrentPageId, StringComparison.Ordinal))
            .ToArray();

        if (images.Length == 0)
        {
            _imageList.AddItem("No images generated for this page yet.");
            return;
        }

        foreach (var image in images)
        {
            var heartSuffix = image.IsHearted ? " [hearted]" : string.Empty;
            var index = _imageList.ItemCount;
            _imageList.AddItem($"{Path.GetFileName(image.LocalPath)}{heartSuffix}");
            _imageList.SetItemMetadata(index, image.Id);

            var thumbnailTexture = LoadThumbnailTexture(image);
            if (thumbnailTexture != null)
            {
                _imageList.SetItemIcon(index, thumbnailTexture);
            }

            if (string.Equals(image.Id, _selectedImageId, StringComparison.Ordinal))
            {
                _imageList.Select(index);
            }
        }
    }

    private void SyncSelectedImageDetails(AppSnapshot snapshot)
    {
        var selectedImage = GetSelectedImage();
        if (selectedImage == null
            || !string.Equals(selectedImage.PageId, snapshot.CurrentPageId, StringComparison.Ordinal))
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
            _selectedImageLabel.Text = $"Selected Image: {Path.GetFileName(selectedImage.LocalPath)}{heartSuffix}{previewSuffix}";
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

    private static string BuildStatusText(AppSnapshot snapshot, string statusMessage)
    {
        var currentPageSuffix = string.IsNullOrWhiteSpace(snapshot.CurrentPageId)
            ? "No page selected."
            : $"Current page: {snapshot.CurrentPageId}.";
        return $"{statusMessage} Pages: {snapshot.Pages.Count}, Groups: {snapshot.Groups.Count}, Images: {snapshot.Images.Count}, Jobs: {snapshot.Jobs.Count}. {currentPageSuffix}";
    }
}
