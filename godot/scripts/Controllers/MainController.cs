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
    private const int TileFontSize = 12;
    private const int ImageTileNamePreviewLength = 24;
    private static readonly FeedLayoutOptions FeedLayout = FeedLayoutOptions.Default;
    private const float LayoutMarginWidth = 48.0f;
    private const float ColumnGapWidth = 16.0f;
    private const float LeftColumnWidthRatio = 0.20f;
    private const float RightColumnWidthRatio = 0.24f;
    private const float LeftColumnMinWidth = 208.0f;
    private const float RightColumnMinWidth = 224.0f;
    private const float CenterColumnMinWidth = 360.0f;
    private const int ImageTileContentGap = 8;

    private AppStateService? _appStateService;
    private AppBootstrapService? _appBootstrapService;
    private GenerationService? _generationService;
    private FeedDemandPlanner? _feedDemandPlanner;
    private FeedGenerationCoordinator? _feedGenerationCoordinator;
    private IPantographBridge? _pantographBridge;
    private PanelContainer? _leftPanel;
    private PanelContainer? _centerPanel;
    private PanelContainer? _rightPanel;
    private ItemList? _pageList;
    private ItemList? _jobList;
    private ItemList? _groupList;
    private ScrollContainer? _imageFeedScroll;
    private GridContainer? _imageGrid;
    private RichTextLabel? _emptyImageLabel;
    private RichTextLabel? _currentPageLabel;
    private LineEdit? _promptInput;
    private LineEdit? _groupNameInput;
    private Button? _createPageButton;
    private Button? _queueButton;
    private Button? _refreshStatusButton;
    private Button? _cancelGenerationButton;
    private Button? _heartImageButton;
    private Button? _createGroupButton;
    private Button? _assignGroupButton;
    private RichTextLabel? _selectedImageLabel;
    private Button? _loadPreviewButton;
    private TextureRect? _imagePreview;
    private RichTextLabel? _statusLabel;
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
        _emptyImageLabel = GetNodeOrNull<RichTextLabel>("MarginContainer/RootColumns/CenterPanel/CenterPadding/CenterColumn/ImageFeedScroll/ImageFeedVBox/EmptyImageLabel");
        _imageFeedScroll = GetNodeOrNull<ScrollContainer>("MarginContainer/RootColumns/CenterPanel/CenterPadding/CenterColumn/ImageFeedScroll");
        _imageGrid = GetNodeOrNull<GridContainer>("MarginContainer/RootColumns/CenterPanel/CenterPadding/CenterColumn/ImageFeedScroll/ImageFeedVBox/ImageGrid");
        _currentPageLabel = GetNodeOrNull<RichTextLabel>("MarginContainer/RootColumns/LeftPanel/LeftPadding/LeftColumn/CurrentPageLabel");
        _promptInput = GetNodeOrNull<LineEdit>("MarginContainer/RootColumns/LeftPanel/LeftPadding/LeftColumn/PromptInput");
        _groupNameInput = GetNodeOrNull<LineEdit>("MarginContainer/RootColumns/LeftPanel/LeftPadding/LeftColumn/GroupNameInput");
        _createPageButton = GetNodeOrNull<Button>("MarginContainer/RootColumns/LeftPanel/LeftPadding/LeftColumn/PageButtonRow/CreatePageButton");
        _queueButton = GetNodeOrNull<Button>("MarginContainer/RootColumns/LeftPanel/LeftPadding/LeftColumn/PageButtonRow/QueueButton");
        _refreshStatusButton = GetNodeOrNull<Button>("MarginContainer/RootColumns/LeftPanel/LeftPadding/LeftColumn/RefreshStatusButton");
        _cancelGenerationButton = GetNodeOrNull<Button>("MarginContainer/RootColumns/LeftPanel/LeftPadding/LeftColumn/CancelGenerationButton");
        _heartImageButton = GetNodeOrNull<Button>("MarginContainer/RootColumns/RightPanel/RightPadding/RightColumn/InspectorButtonRow/HeartImageButton");
        _createGroupButton = GetNodeOrNull<Button>("MarginContainer/RootColumns/LeftPanel/LeftPadding/LeftColumn/GroupButtonRow/CreateGroupButton");
        _assignGroupButton = GetNodeOrNull<Button>("MarginContainer/RootColumns/LeftPanel/LeftPadding/LeftColumn/GroupButtonRow/AssignGroupButton");
        _selectedImageLabel = GetNodeOrNull<RichTextLabel>("MarginContainer/RootColumns/RightPanel/RightPadding/RightColumn/SelectedImageLabel");
        _loadPreviewButton = GetNodeOrNull<Button>("MarginContainer/RootColumns/RightPanel/RightPadding/RightColumn/InspectorButtonRow/LoadPreviewButton");
        _imagePreview = GetNodeOrNull<TextureRect>("MarginContainer/RootColumns/RightPanel/RightPadding/RightColumn/ImagePreview");
        _statusLabel = GetNodeOrNull<RichTextLabel>("MarginContainer/RootColumns/CenterPanel/CenterPadding/CenterColumn/StatusLabel");

        _appStateService = new AppStateService();
        var appPaths = AppPaths.BuildDefault();
        _pantographBridge = PantographBridgeFactory.CreateDefault(appPaths);
        _generationService = new GenerationService(
            _appStateService,
            _pantographBridge,
            new GeneratedImageStore(appPaths),
            new GenerationSeedService(_appStateService),
            GenerationService.GenerationServiceOptions.CreateDefault(appPaths));
        _feedDemandPlanner = new FeedDemandPlanner(FeedLayout);
        _feedGenerationCoordinator = new FeedGenerationCoordinator(_appStateService, _generationService);
        _feedGenerationCoordinator.StatusChanged += HandleFeedGenerationStatusChanged;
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
        if (_cancelGenerationButton != null)
        {
            _cancelGenerationButton.Disabled = true;
            _cancelGenerationButton.Pressed += HandleCancelGenerationPressed;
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
        if (_imageFeedScroll?.GetVScrollBar() is VScrollBar verticalScrollBar)
        {
            verticalScrollBar.ValueChanged += HandleFeedScrollValueChanged;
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
        if (_cancelGenerationButton != null)
        {
            _cancelGenerationButton.Pressed -= HandleCancelGenerationPressed;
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
