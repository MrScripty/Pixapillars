using Godot;
using Pixapillars.Bridge;
using Pixapillars.Infrastructure;
using Pixapillars.Models;
using Pixapillars.Services;

namespace Pixapillars.Controllers;

public partial class MainController : Control
{
    private const int StatusPromptPreviewLength = 64;
    private const int StatusNamePreviewLength = 28;
    private const int ThumbnailIconSize = 96;
    private const int TileFontSize = 12;
    private const float LayoutMarginWidth = 48.0f;
    private const float ColumnGapWidth = 16.0f;
    private const float LeftColumnWidthRatio = 0.20f;
    private const float RightColumnWidthRatio = 0.24f;
    private const float LeftColumnMinWidth = 208.0f;
    private const float RightColumnMinWidth = 224.0f;
    private const float CenterColumnMinWidth = 360.0f;
    private const float ImageTileTargetWidth = 168.0f;
    private const float ImageGridGapWidth = 12.0f;

    private AppStateService? _appStateService;
    private AppBootstrapService? _appBootstrapService;
    private GenerationService? _generationService;
    private IPantographBridge? _pantographBridge;
    private PanelContainer? _leftPanel;
    private PanelContainer? _centerPanel;
    private PanelContainer? _rightPanel;
    private ItemList? _pageList;
    private ItemList? _jobList;
    private ItemList? _groupList;
    private GridContainer? _imageGrid;
    private Label? _emptyImageLabel;
    private Label? _currentPageLabel;
    private LineEdit? _promptInput;
    private LineEdit? _groupNameInput;
    private Button? _createPageButton;
    private Button? _queueButton;
    private Button? _refreshStatusButton;
    private Button? _heartImageButton;
    private Button? _createGroupButton;
    private Button? _assignGroupButton;
    private Label? _selectedImageLabel;
    private Button? _loadPreviewButton;
    private TextureRect? _imagePreview;
    private Label? _statusLabel;
    private readonly Dictionary<string, Texture2D> _thumbnailCache = new(StringComparer.Ordinal);
    private string _statusMessage = "Bootstrapping C# host...";
    private string? _selectedImageId;
    private string? _loadedPreviewImageId;
    private Vector2 _lastResponsiveLayoutSize = Vector2.Zero;
    private bool _isUpdatingPageList;
    private bool _isUpdatingGroupList;

    public override async void _Ready()
    {
        _leftPanel = GetNodeOrNull<PanelContainer>("MarginContainer/RootColumns/LeftPanel");
        _centerPanel = GetNodeOrNull<PanelContainer>("MarginContainer/RootColumns/CenterPanel");
        _rightPanel = GetNodeOrNull<PanelContainer>("MarginContainer/RootColumns/RightPanel");
        _pageList = GetNodeOrNull<ItemList>("MarginContainer/RootColumns/LeftPanel/LeftPadding/LeftColumn/PageList");
        _jobList = GetNodeOrNull<ItemList>("MarginContainer/RootColumns/RightPanel/RightPadding/RightColumn/JobList");
        _groupList = GetNodeOrNull<ItemList>("MarginContainer/RootColumns/LeftPanel/LeftPadding/LeftColumn/GroupList");
        _emptyImageLabel = GetNodeOrNull<Label>("MarginContainer/RootColumns/CenterPanel/CenterPadding/CenterColumn/ImageFeedScroll/ImageFeedVBox/EmptyImageLabel");
        _imageGrid = GetNodeOrNull<GridContainer>("MarginContainer/RootColumns/CenterPanel/CenterPadding/CenterColumn/ImageFeedScroll/ImageFeedVBox/ImageGrid");
        _currentPageLabel = GetNodeOrNull<Label>("MarginContainer/RootColumns/LeftPanel/LeftPadding/LeftColumn/CurrentPageLabel");
        _promptInput = GetNodeOrNull<LineEdit>("MarginContainer/RootColumns/LeftPanel/LeftPadding/LeftColumn/PromptInput");
        _groupNameInput = GetNodeOrNull<LineEdit>("MarginContainer/RootColumns/LeftPanel/LeftPadding/LeftColumn/GroupNameInput");
        _createPageButton = GetNodeOrNull<Button>("MarginContainer/RootColumns/LeftPanel/LeftPadding/LeftColumn/PageButtonRow/CreatePageButton");
        _queueButton = GetNodeOrNull<Button>("MarginContainer/RootColumns/LeftPanel/LeftPadding/LeftColumn/PageButtonRow/QueueButton");
        _refreshStatusButton = GetNodeOrNull<Button>("MarginContainer/RootColumns/LeftPanel/LeftPadding/LeftColumn/RefreshStatusButton");
        _heartImageButton = GetNodeOrNull<Button>("MarginContainer/RootColumns/RightPanel/RightPadding/RightColumn/InspectorButtonRow/HeartImageButton");
        _createGroupButton = GetNodeOrNull<Button>("MarginContainer/RootColumns/LeftPanel/LeftPadding/LeftColumn/GroupButtonRow/CreateGroupButton");
        _assignGroupButton = GetNodeOrNull<Button>("MarginContainer/RootColumns/LeftPanel/LeftPadding/LeftColumn/GroupButtonRow/AssignGroupButton");
        _selectedImageLabel = GetNodeOrNull<Label>("MarginContainer/RootColumns/RightPanel/RightPadding/RightColumn/SelectedImageLabel");
        _loadPreviewButton = GetNodeOrNull<Button>("MarginContainer/RootColumns/RightPanel/RightPadding/RightColumn/InspectorButtonRow/LoadPreviewButton");
        _imagePreview = GetNodeOrNull<TextureRect>("MarginContainer/RootColumns/RightPanel/RightPadding/RightColumn/ImagePreview");
        _statusLabel = GetNodeOrNull<Label>("MarginContainer/RootColumns/CenterPanel/CenterPadding/CenterColumn/StatusLabel");

        _appStateService = new AppStateService();
        var appPaths = AppPaths.BuildDefault();
        _pantographBridge = PantographBridgeFactory.CreateDefault(appPaths);
        _generationService = new GenerationService(
            _appStateService,
            _pantographBridge,
            new GeneratedImageStore(appPaths),
            GenerationService.GenerationServiceOptions.CreateDefault(appPaths));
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
        if (_createGroupButton != null)
        {
            _createGroupButton.Pressed += HandleCreateGroupPressed;
        }
        if (_assignGroupButton != null)
        {
            _assignGroupButton.Pressed += HandleAssignGroupPressed;
        }
        if (_loadPreviewButton != null)
        {
            _loadPreviewButton.Pressed += HandleLoadPreviewPressed;
        }
        if (_pageList != null)
        {
            _pageList.ItemSelected += HandlePageSelected;
        }
        if (_groupList != null)
        {
            _groupList.ItemSelected += HandleGroupSelected;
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

        ApplyResponsiveLayout();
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

        if (_appBootstrapService != null)
        {
            await _appBootstrapService.PersistAsync(CancellationToken.None);
        }
        if (_pantographBridge != null)
        {
            await _pantographBridge.DisposeAsync();
        }
    }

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

    private void HandleCreateGroupPressed()
    {
        if (_appStateService == null || _groupNameInput == null)
        {
            return;
        }

        var groupName = _groupNameInput.Text?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(groupName))
        {
            _statusMessage = "Enter a group name before creating a group.";
            HandleSnapshotChanged(_appStateService.CurrentSnapshot);
            return;
        }

        var group = _appStateService.CreateGroup(groupName);
        _appStateService.SelectGroupFilter(group.Id);
        _groupNameInput.Clear();
        _statusMessage = $"Created group: {group.Name}.";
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

    private void HandleGroupSelected(long index)
    {
        if (_isUpdatingGroupList || _appStateService == null || _groupList == null)
        {
            return;
        }

        if (index < 0 || index >= _groupList.ItemCount)
        {
            return;
        }

        var groupId = _groupList.GetItemMetadata((int)index).AsString();
        if (_appStateService.SelectGroupFilter(string.IsNullOrWhiteSpace(groupId) ? null : groupId))
        {
            if (string.IsNullOrWhiteSpace(groupId))
            {
                _statusMessage = "Showing all images for the current page.";
            }
            else
            {
                var group = _appStateService.GetGroup(groupId);
                _statusMessage = group == null
                    ? "Updated image filter."
                    : $"Filtering images by group: {group.Name}.";
            }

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

    private void HandleHeartImagePressed()
    {
        if (_appStateService == null)
        {
            return;
        }

        var image = GetSelectedImage();
        if (image == null)
        {
            _statusMessage = "Select an image before toggling its heart.";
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

    private void HandleAssignGroupPressed()
    {
        if (_appStateService == null)
        {
            return;
        }

        var selectedImage = GetSelectedImage();
        if (selectedImage == null)
        {
            _statusMessage = "Select an image before assigning it to a group.";
            HandleSnapshotChanged(_appStateService.CurrentSnapshot);
            return;
        }

        var groupId = _appStateService.CurrentSnapshot.CurrentGroupFilterId;
        if (string.IsNullOrWhiteSpace(groupId))
        {
            _statusMessage = "Select a group filter before toggling group membership.";
            HandleSnapshotChanged(_appStateService.CurrentSnapshot);
            return;
        }

        var group = _appStateService.GetGroup(groupId);
        if (group == null)
        {
            _statusMessage = "Selected group filter is no longer available.";
            HandleSnapshotChanged(_appStateService.CurrentSnapshot);
            return;
        }

        var wasAssigned = selectedImage.GroupIds.Contains(groupId, StringComparer.Ordinal);
        if (!_appStateService.ToggleImageGroupMembership(selectedImage.Id, groupId))
        {
            _statusMessage = "Failed to update group membership.";
            HandleSnapshotChanged(_appStateService.CurrentSnapshot);
            return;
        }

        _statusMessage = wasAssigned
            ? $"Removed {Path.GetFileName(selectedImage.LocalPath)} from group {group.Name}."
            : $"Added {Path.GetFileName(selectedImage.LocalPath)} to group {group.Name}.";
        HandleSnapshotChanged(_appStateService.CurrentSnapshot);
    }

    private void HandleImageSelected(string imageId)
    {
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

    public override void _Notification(int what)
    {
        if (what == NotificationResized)
        {
            ApplyResponsiveLayout();
        }
    }

    private static bool MatchesCurrentGroupFilter(ImageRecord image, string? currentGroupFilterId)
    {
        return string.IsNullOrWhiteSpace(currentGroupFilterId)
            || image.GroupIds.Contains(currentGroupFilterId, StringComparer.Ordinal);
    }

    private void ApplyResponsiveLayout()
    {
        var viewportSize = GetViewportRect().Size;
        if (viewportSize == _lastResponsiveLayoutSize)
        {
            return;
        }

        _lastResponsiveLayoutSize = viewportSize;

        var availableWidth = Math.Max(
            CenterColumnMinWidth,
            viewportSize.X - LayoutMarginWidth - (ColumnGapWidth * 2.0f));

        var leftWidth = availableWidth * LeftColumnWidthRatio;
        var rightWidth = availableWidth * RightColumnWidthRatio;
        var centerWidth = availableWidth - leftWidth - rightWidth;

        if (centerWidth < CenterColumnMinWidth)
        {
            var overflow = CenterColumnMinWidth - centerWidth;
            var leftReducible = Math.Max(0.0f, leftWidth - LeftColumnMinWidth);
            var rightReducible = Math.Max(0.0f, rightWidth - RightColumnMinWidth);
            var reducibleTotal = leftReducible + rightReducible;

            if (reducibleTotal > 0.0f)
            {
                var leftReduction = overflow * (leftReducible / reducibleTotal);
                var rightReduction = overflow * (rightReducible / reducibleTotal);
                leftWidth = Math.Max(LeftColumnMinWidth, leftWidth - leftReduction);
                rightWidth = Math.Max(RightColumnMinWidth, rightWidth - rightReduction);
                centerWidth = availableWidth - leftWidth - rightWidth;
            }
        }

        if (_leftPanel != null)
        {
            _leftPanel.CustomMinimumSize = new Vector2(leftWidth, 0.0f);
        }

        if (_rightPanel != null)
        {
            _rightPanel.CustomMinimumSize = new Vector2(rightWidth, 0.0f);
        }

        if (_imageGrid != null)
        {
            var imageFeedWidth = Math.Max(
                ImageTileTargetWidth,
                centerWidth - 24.0f);
            var columns = Math.Max(
                1,
                (int)Math.Floor((imageFeedWidth + ImageGridGapWidth) / (ImageTileTargetWidth + ImageGridGapWidth)));
            _imageGrid.Columns = columns;
        }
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
