using Godot;
using Pixapillars.Bridge;
using Pixapillars.Infrastructure;
using Pixapillars.Models;
using Pixapillars.Services;

namespace Pixapillars.Controllers;

public partial class MainController : Control
{
    private AppStateService? _appStateService;
    private AppBootstrapService? _appBootstrapService;
    private GenerationService? _generationService;
    private LineEdit? _promptInput;
    private Button? _queueButton;
    private Label? _statusLabel;
    private string _statusMessage = "Bootstrapping C# host...";

    public override async void _Ready()
    {
        _promptInput = GetNodeOrNull<LineEdit>("MarginContainer/VBoxContainer/PromptInput");
        _queueButton = GetNodeOrNull<Button>("MarginContainer/VBoxContainer/QueueButton");
        _statusLabel = GetNodeOrNull<Label>("MarginContainer/VBoxContainer/StatusLabel");

        _appStateService = new AppStateService();
        _generationService = new GenerationService(
            _appStateService,
            PantographBridgeFactory.CreateDefault());
        var appPaths = AppPaths.BuildDefault();
        var stateStore = new JsonFileAppStateStore(appPaths.StateFilePath);
        _appBootstrapService = new AppBootstrapService(_appStateService, stateStore);
        _appStateService.SnapshotChanged += HandleSnapshotChanged;
        if (_queueButton != null)
        {
            _queueButton.Pressed += HandleQueuePressed;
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
        if (_queueButton != null)
        {
            _queueButton.Pressed -= HandleQueuePressed;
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

        _statusLabel.Text = BuildStatusText(snapshot, _statusMessage);
    }

    private async void HandleQueuePressed()
    {
        if (_appStateService == null || _generationService == null || _promptInput == null)
        {
            return;
        }

        var prompt = _promptInput.Text?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(prompt))
        {
            _statusMessage = "Enter a prompt before queueing generation.";
            HandleSnapshotChanged(_appStateService.CurrentSnapshot);
            return;
        }

        var page = _appStateService.CreatePage(prompt);
        var result = await _generationService.QueuePageGenerationAsync(
            page.Id,
            prompt,
            CancellationToken.None);

        _statusMessage = result.Success
            ? result.Message
            : $"Queue failed: {result.Message}";
        HandleSnapshotChanged(_appStateService.CurrentSnapshot);
    }

    private static string BuildStatusText(AppSnapshot snapshot, string statusMessage)
    {
        return $"{statusMessage} Pages: {snapshot.Pages.Count}, Groups: {snapshot.Groups.Count}, Images: {snapshot.Images.Count}.";
    }
}
