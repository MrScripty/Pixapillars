using Godot;
using Pixapillars.Library;
using Pixapillars.Ui;

namespace Pixapillars.App;

/// <summary>Builds the window and connects its parts.</summary>
public partial class Main : Control
{
    private const float PanelWidth = 372;
    private const double SaveInterval = 1.5;
    private static readonly double[] ZoomSteps = [0.75, 0.9, 1, 1.15, 1.3, 1.5, 1.75, 2, 2.5];
    private Studio _studio = null!;
    private WallHeader _header = null!;
    private SettingsSheet _settings = null!;
    private WallView _wall = null!;
    private Viewer _viewer = null!;
    private SceneRoom _room = null!;
    private RunBar _runBar = null!;
    private SelectionBar _selection = null!;
    private Toasts _toasts = null!;
    private Control _wallArea = null!;
    private double _sinceSave;
    private bool _closing;

    public override async void _Ready()
    {
        GetTree().AutoAcceptQuit = false;
        GetWindow().MinSize = new Vector2I(1040, 640);
        RenderingServer.SetDefaultClearColor(Palette.Wall);
        Theme = AppTheme.Build();
        try
        {
            _studio = new Studio(AppPaths.Create());
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // Without its folder nothing could be saved, so say so instead of starting.
            var message = Layouts.Paragraph($"Pixapillars can't use its folder. {error.Message}", 16, Palette.Text);
            message.HorizontalAlignment = HorizontalAlignment.Center;
            AddChild(message.Fill());
            GetTree().AutoAcceptQuit = true;
            GD.PushError(error.Message);
            return;
        }

        Build();
        ApplyZoom();
        await _studio.OpenAsync();
        if (OS.GetCmdlineUserArgs().FirstOrDefault(UsdDesk.CanBe) is { } usd)
        {
            await _studio.Usd.OpenAsync(usd);
        }
        else if (OS.GetCmdlineUserArgs().FirstOrDefault(MaterialFiles.CanBe) is { } materials)
        {
            await _studio.MaterialFiles.OpenAsync(materials);
        }
    }

    public override void _Process(double delta)
    {
        if (_studio is null || _closing)
        {
            return;
        }

        _studio.Sorting.Advance();
        _studio.Tracker.Advance(delta);
        _toasts.Area = _room.IsOpen ? _room.PictureArea : new Rect2(_wallArea.GlobalPosition, _wallArea.Size - new Vector2(0, _viewer.IsOpen ? 0 : _selection.Covered));
        _sinceSave += delta;
        if (_sinceSave > SaveInterval)
        {
            _sinceSave = 0;
            _ = _studio.SavePreferencesAsync();
            _ = _studio.Book.SaveChangedAsync();
            _ = _studio.Tracker.SaveChangedAsync();
        }
    }

    public override void _Input(InputEvent @event)
    {
        if (@event is not InputEventKey { Pressed: true, Echo: false, CtrlPressed: true } key || _studio is null)
        {
            return;
        }

        switch (key.Keycode)
        {
            case Key.Enter or Key.KpEnter when GetViewport().GuiGetFocusOwner()?.IsInGroup(NotesPanel.Sends) == true:
                // The words of a note are sent with it.
                return;
            case Key.Enter or Key.KpEnter:
                _runBar.Toggle();
                break;
            case Key.F when !_settings.IsOpen && !_viewer.IsOpen && !_room.IsOpen:
                _header.FocusSearch();
                break;
            case Key.Comma when !_settings.IsOpen:
                _settings.Open();
                break;
            case Key.Equal or Key.Plus or Key.KpAdd:
                Zoom(1);
                break;
            case Key.Minus or Key.KpSubtract:
                Zoom(-1);
                break;
            case Key.Key0 or Key.Kp0:
                _studio.ChangePreferences(preferences => preferences with { Zoom = null });
                ApplyZoom();
                break;
            default:
                return;
        }

        GetViewport().SetInputAsHandled();
    }

    public override async void _Notification(int what)
    {
        if (what != NotificationWMCloseRequest || _closing || _studio is null)
        {
            return;
        }

        // Stop the image being made and save before leaving.
        _closing = true;
        await _studio.CloseAsync();
        _studio.Dispose();
        GetTree().Quit();
    }

    private void Build()
    {
        var popovers = new PopoverLayer();
        _wall = new WallView(_studio) { RowHeight = (float)_studio.Preferences.TileHeight };
        var versions = new VersionPictures(_studio.Tracker);
        var compare = new CompareView(popovers);
        _viewer = new Viewer(_studio, _wall, popovers, compare);
        _selection = new SelectionBar(_studio, popovers, _wall);
        _runBar = new RunBar(_studio);
        _toasts = new Toasts();
        var guide = new WallGuide(_studio);
        var setup = new SetupPanel(_studio, popovers);
        var projects = new ProjectsPanel(_studio, popovers);
        var history = new HistoryPanel(_studio);
        var sort = new SortPanel(_studio, popovers);
        _header = new WallHeader(_studio, _wall);
        _settings = new SettingsSheet(_studio, popovers);
        var painter = new ShapePainter();
        AddChild(painter);
        _studio.Thumbnails.Painter = painter;

        var setupPage = Page(setup);
        var sortPage = Page(sort);
        var projectsPage = Page(projects);
        var historyPage = Page(history);
        sortPage.Visible = projectsPage.Visible = historyPage.Visible = false;
        var tabs = new Segmented("Panel", ("Create", null), ("Sort", null), ("Projects", null), ("History", null)) { Selected = 0 };
        tabs.Chosen += ShowTab;
        var fresh = new UiButton("New");
        fresh.TooltipText = "Clear the prompt and start a new wall";
        fresh.Pressed += () =>
        {
            _studio.StartFresh();
            ShowTab(0);
            setup.FocusPrompt();
        };

        var brand = new Brand(_studio);
        var panel = new PanelContainer { CustomMinimumSize = new Vector2(PanelWidth, 0) };
        panel.AddThemeStyleboxOverride("panel", Boxes.Round(Palette.Panel, 0));
        panel.AddChild(new VBoxContainer().Gap(0).With(
            Layouts.Pad(brand, 24, 20, 24, 18),
            Layouts.Pad(new HBoxContainer().Gap(8).With(tabs.Grow(), fresh), 24, 0, 24, 14),
            setupPage,
            sortPage,
            projectsPage,
            historyPage,
            Layouts.Pad(_runBar, 24, 14, 24, 22)));

        _wallArea = new Control().Grow(vertical: true);
        _wallArea.AddChild(_wall.Fill());
        _wallArea.AddChild(guide.Fill());
        _wallArea.AddChild(_selection);
        var right = new VBoxContainer().Gap(0).With(Layouts.Pad(_header, 20, 14, 18, 10), _wallArea).Grow(vertical: true);
        var desk = new HBoxContainer().Gap(0).With(panel, right).Fill();
        AddChild(desk);
        var crawler = new CaterpillarLayer(_studio, _wall, brand, panel).Fill();
        AddChild(crawler);
        AddChild(_viewer.Fill());
        var stills = new StillMaker(_studio, this);
        AddChild(stills);
        _studio.Tracker.Stills = stills;
        _room = new SceneRoom(_studio, popovers, stills, versions, compare);
        AddChild(_room.Fill());
        var track = new TrackView(_studio, popovers, versions) { Current = shot => _room.PictureOf(shot) };
        AddChild(track.Fill());
        AddChild(compare.Fill());
        AddChild(_settings.Fill());
        AddChild(popovers.Fill());
        AddChild(new UsdCard(_studio.Usd).Fill());
        AddChild(_toasts.Fill());

        _wall.Opened += _viewer.Open;
        guide.PromptChosen += setup.FocusPrompt;
        _wall.GroupAsked += _selection.AskForGroup;
        _selection.ChangeAsked += AskForChange;
        projects.ChangeAsked += AskForChange;
        projects.Opened += () => _viewer.Close();
        projects.SceneOpened += OpenScene;
        _studio.Usd.Opened += (project, scene) =>
        {
            if (_settings.IsOpen || _viewer.IsOpen || track.Visible)
            {
                // The user is at something else meanwhile. The scene is in its project.
                return;
            }

            _room.Close();
            OpenScene(project, scene, []);
        };
        projects.TrackAsked += track.Open;
        _room.ProjectAsked += track.Open;
        _room.AssetAsked += ShowAsset;
        _viewer.ShotAsked += ShowShot;
        track.ShotAsked += ShowShot;
        track.AssetAsked += ShowAsset;
        track.NoteAsked += ShowNote;
        _header.LookDevAsked += anchor => LookDevMenu.Open(_studio, popovers, anchor, [], OpenScene);
        _viewer.LookDevAsked += (anchor, images) => LookDevMenu.Open(_studio, popovers, anchor, images, OpenScene);
        _selection.LookDevAsked += (anchor, images) => LookDevMenu.Open(_studio, popovers, anchor, images, (project, scene, chosen) =>
        {
            OpenScene(project, scene, chosen);
            _studio.Selection.Clear();
        });
        history.WallOpened += () => _viewer.Close();
        brand.SettingsAsked += _settings.Open;

        // Tab must not wander to controls that are covered.
        _settings.Toggled += open => desk.FocusBehaviorRecursive = _viewer.FocusBehaviorRecursive =
            open ? FocusBehaviorRecursiveEnum.Disabled : FocusBehaviorRecursiveEnum.Inherited;
        _room.Toggled += open =>
        {
            desk.FocusBehaviorRecursive = open ? FocusBehaviorRecursiveEnum.Disabled : FocusBehaviorRecursiveEnum.Inherited;

            // What is covered needn't be drawn.
            desk.Visible = crawler.Visible = !open;
        };
        _studio.Notice += _toasts.Say;
        GetWindow().FilesDropped += paths => _ = DropAsync(paths);

        void ShowTab(int index)
        {
            tabs.Selected = index;
            setupPage.Visible = index == 0;
            sortPage.Visible = index == 1;
            projectsPage.Visible = index == 2;
            historyPage.Visible = index == 3;
        }

        void OpenScene(Library.Project project, Scenes.Scene scene, IReadOnlyList<(GalleryImage Image, PictureGroup? Group)> images)
        {
            _viewer.Close();
            _room.Open(project, scene, images);
        }

        void ShowShot(Library.Project project, Scenes.Scene scene, Scenes.Shot shot)
        {
            track.Close();
            _viewer.Close();
            if (_studio.Desk.Whole?.Id != scene.Id)
            {
                _room.Close();
                _room.Open(project, scene, []);
            }

            _room.GoTo(shot.Id);
        }

        void ShowNote(Library.Project project, Tracking.Note note)
        {
            var scene = project.Scenes.FirstOrDefault(scene => scene.Id == note.Anchor.Scene);
            if (scene is not null && (note.Anchor.OfShot is not { } name || scene.FindShot(name.Shot) is not null))
            {
                track.Close();
                _viewer.Close();
                if (_studio.Desk.Whole?.Id != scene.Id)
                {
                    _room.Close();
                    _room.Open(project, scene, []);
                }

                _room.GoTo(note);
            }
            else if (note.Anchor.OfImage is { } id && _studio.Tracker.FindImage(id) is { } image)
            {
                ShowAsset(project, image);
                _viewer.Choose(note);
            }
            else
            {
                _studio.Say("What this note is about isn't there any more.");
            }
        }

        void ShowAsset(Library.Project project, GalleryImage image)
        {
            track.Close();
            _room.Close();
            _studio.Show(project.Find(image.Id) is null ? image.Wall : project);
            _viewer.Open(image);
        }

        void AskForChange()
        {
            ShowTab(0);
            setup.AskForChange();
        }
    }

    /// <summary>Files from elsewhere go into the open scene, or else to the wall of imported models.</summary>
    private async Task DropAsync(string[] paths)
    {
        if (_settings.IsOpen)
        {
            return;
        }

        if (_room.IsOpen)
        {
            _room.Drop(paths);
            return;
        }

        if (paths.FirstOrDefault(UsdDesk.CanBe) is { } usd)
        {
            await _studio.Usd.OpenAsync(usd);
            return;
        }

        if (paths.FirstOrDefault(MaterialFiles.CanBe) is { } materials)
        {
            await _studio.MaterialFiles.OpenAsync(materials);
            return;
        }

        var models = paths.Where(ModelFile.CanBe).ToArray();
        if (models.Length == 0)
        {
            _studio.Say("3D models can be dropped here as GLB, glTF or FBX files, scenes as USD files, and materials as MaterialX files.");
        }
        else if (await _studio.Imports.AddAsync(models) is { Count: > 0 } added && !_viewer.IsOpen && !_room.IsOpen)
        {
            _studio.Show(added[0].Wall);
        }
    }

    private static ScrollContainer Page(Control content)
    {
        var scroll = new ScrollContainer
        {
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
            VerticalScrollMode = ScrollContainer.ScrollMode.Reserve,
            FollowFocus = true,
        }
            .Grow(vertical: true);
        scroll.AddChild(Layouts.Pad(content, 24, 6, 18, 20).Grow());
        return scroll;
    }

    private void Zoom(int direction)
    {
        var current = GetWindow().ContentScaleFactor;
        var next = direction > 0
            ? ZoomSteps.FirstOrDefault(step => step > current + 0.01, ZoomSteps[^1])
            : ZoomSteps.LastOrDefault(step => step < current - 0.01, ZoomSteps[0]);
        _studio.ChangePreferences(preferences => preferences with { Zoom = next });
        ApplyZoom();
    }

    private void ApplyZoom()
    {
        var zoom = _studio.Preferences.Zoom is { } chosen ? Math.Clamp(chosen, 0.5, 3) : Math.Max(1, DisplayServer.ScreenGetScale());
        GetWindow().ContentScaleFactor = (float)zoom;
    }
}
