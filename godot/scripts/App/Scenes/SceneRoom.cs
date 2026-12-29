using Godot;
using Pixapillars.Library;
using Pixapillars.Scenes;
using Pixapillars.Tracking;
using Pixapillars.Ui;

namespace Pixapillars.App;

/// <summary>
/// The place to put a scene together. It covers the walls while a scene is
/// open: objects at the left, the scene in the middle, the project's images
/// or the timeline below, and at the right everything that gives the scene its
/// look. The board takes the place of the scene to work on its shots.
/// </summary>
public sealed partial class SceneRoom : Control
{
    private const float ListWidth = 208;

    /// <summary>A hierarchy needs more room than groups.</summary>
    private const float TreeWidth = 272;
    private const int ShotPage = 4;
    private const int MaterialPage = 2;
    private const int PlaceScene = 0;
    private const int PlaceGuide = 1;
    private const int PlaceBoard = 2;
    private const int PlaceReview = 3;
    private const int GuidePage = -1;
    private const int ReviewPageIndex = -2;
    private const float PanelWidth = 350;
    private const int CompareEdge = 1600;
    private readonly Studio _studio;
    private readonly SceneDesk _desk;
    private readonly PopoverLayer _popovers;
    private readonly SceneAssets _assets;
    private readonly SceneStage _stage;
    private readonly SceneCanvas _canvas;
    private readonly SceneRenderer _renderer;
    private readonly RenderWork _work;
    private readonly RenderView _results;
    private readonly SceneTray _tray;
    private readonly UsdExport _usd;
    private readonly LightPanel _light;
    private readonly Label _title = Layouts.Text(string.Empty, 16, font: Fonts.Strong);
    private readonly Label _project = Layouts.Text(string.Empty, 13, Palette.Muted);
    private readonly Label _tip = Layouts.Text(string.Empty, 13, Palette.Muted);
    private readonly UiButton _undo = UiButton.OfIcon("undo", "Undo (Ctrl+Z)");
    private readonly UiButton _redo = UiButton.OfIcon("redo", "Redo (Ctrl+Shift+Z)");
    private readonly Segmented _tool = new("Tool", ("Move", "Drag an object, or an arrow to keep to its axis (G)"), ("Turn", "Drag an object, or a ring to turn around its axis (R)"), ("Size", "Drag an object, or a bar to stretch it (S)"));
    private readonly UiButton _alone = UiButton.OfIcon("target", "Show only the selected objects (/)");
    private readonly UiButton _compare = UiButton.OfIcon("compare", "Hold to see it without looks and grading (C)");
    private readonly UiButton _camera = new("Camera", "camera");
    private readonly UiButton _floor = new("Floor", "eye");
    private readonly UiButton _usdFile = new("USD", height: 28) { Visible = false };
    private readonly Dropdown _frame;
    private readonly UiButton _render = new("Render image", null, ButtonKind.Primary);
    private readonly ScrollContainer[] _pages;
    private readonly Segmented _tabs = new("Settings", ("Object", null), ("Look", null), ("Light", null), ("Color", "Color grading"), ("Shot", "The open shot"), ("Render", "Size, shots and finishing")) { Selected = 0 };
    private readonly Segmented _place = new("Work on", ("Scene", "The scene with its objects"), ("Guide", "Paint assets into the scene and have them made in place (Ctrl+G)"), ("Board", "The shots as pictures (Ctrl+B)"), ("Review", "Pin notes to shots and objects (Ctrl+R)")) { Selected = 0 };
    private readonly Segmented _bottom = new("Below the scene", ("Images", "The images of the project, to put in the scene"), ("Timeline", "The shots over time (T)"), ("Material", "The nodes of a material (N)"));
    private readonly ScenePlayer _player;
    private readonly ShotPictures _shotPictures;
    private readonly TimelinePanel _timeline;
    private readonly MaterialPanel _material;
    private readonly BoardView _board;
    private readonly BoardExport _boardExport;
    private readonly ShotPanel _shot;
    private readonly GuidePanel _guide;
    private readonly ScrollContainer _guidePage;
    private readonly ReviewPage _review;
    private readonly ScrollContainer _reviewPage;
    private readonly Control[] _onlyScene;
    private readonly Control _trayBox;
    private readonly Control _list;
    private readonly Label _placeTitle = Layouts.Text(string.Empty, 15, font: Fonts.Strong);
    private bool _framesAll;
    private bool _showsMaterial;
    private bool _wasBrushing;

    public SceneRoom(Studio studio, PopoverLayer popovers, StillMaker stills, VersionPictures versions, CompareView compare)
    {
        (_studio, _desk, _popovers) = (studio, studio.Desk, popovers);
        Visible = false;
        _assets = stills.Assets;
        _stage = new SceneStage(_assets, studio.Grader);
        _canvas = new SceneCanvas(studio, _stage).Grow(vertical: true);
        _renderer = new SceneRenderer(studio, _stage, _canvas);
        _frame = new Dropdown(popovers, "Frame") { CustomMinimumSize = new Vector2(92, 36), TooltipText = "The proportions of the picture" };
        AddChild(_renderer);
        _usd = new UsdExport(studio, _assets, _stage, _canvas);
        AddChild(_usd);
        _work = new RenderWork(studio, _renderer);

        _player = new ScenePlayer(_desk, studio.ShotFiles);
        _shotPictures = new ShotPictures(studio, stills);
        _boardExport = new BoardExport(studio, _renderer, _shotPictures, this);
        foreach (var node in new Node[] { _player, _shotPictures, _boardExport })
        {
            AddChild(node);
        }

        _timeline = new TimelinePanel(studio, _player, _shotPictures, popovers);
        _material = new MaterialPanel(studio, _assets, popovers) { Visible = false };
        _board = new BoardView(studio, _shotPictures, popovers).Grow(vertical: true);
        var work = new SceneWork(studio, _assets, _renderer);
        var track = new ShotTrackFields(studio, popovers, versions);
        track.CompareAsked += version => CompareVersions(compare, version);
        track.AssetAsked += image => AssetAsked?.Invoke(_desk.Project!, image);
        _shot = new ShotPanel(studio, track) { Extra = new VideoFields(studio, popovers, work) };
        AddChild(new ColorRect { Color = Palette.Wall }.Fill());
        var render = new RenderPanel(studio, popovers, _work);
        _light = new LightPanel(studio, popovers);
        var guide = new GuideWork(studio, _assets, _stage, _canvas, _renderer, work);
        _guide = new GuidePanel(studio, popovers, _canvas, guide, work);
        _guidePage = Page(_guide);
        _review = new ReviewPage(studio, popovers, _canvas, _stage);
        _review.CompareAsked += version => CompareVersions(compare, version);
        _reviewPage = Page(_review);
        _canvas.Cover(_review.Pins);
        var look = new LookPanel(_desk, popovers);
        look.NodesAsked += () => ShowBelow(MaterialPage);
        _pages =
        [
            Page(new ObjectPanel(studio, _canvas, popovers, new ImageFields(studio, popovers, work), new RedrawField(studio, guide, work))),
            Page(look),
            Page(_light),
            Page(new GradePanel(_desk, studio.Grader)),
            Page(_shot),
            Page(render),
        ];
        _tabs.Chosen += ShowPage;
        ShowPage(0);

        var lamp = new UiButton("Add lamp", "lamp");
        lamp.Pressed += () => Sections.OpenList(popovers, lamp, 220,
        [
            ("Bulb", "lamp", () => _desk.AddLamp(LampKind.Bulb)),
            ("Spot", "spot", () => _desk.AddLamp(LampKind.Spot)),
            ("Panel", "panel", () => _desk.AddLamp(LampKind.Panel)),
            ("Disc", "disc", () => _desk.AddLamp(LampKind.Disc)),
            ("Tube", "tube", () => _desk.AddLamp(LampKind.Tube)),
        ]);
        var listScroll = new ScrollContainer { HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled, FollowFocus = true }.Grow(vertical: true);
        listScroll.AddChild(Layouts.Pad(new SceneList(_desk), 0, 0, 8, 8).Grow());
        _usdFile.TooltipText = "The USD file of this scene, what you changed in it, and what of it isn't shown as it is there";
        _usdFile.Pressed += OpenSheet;
        studio.Usd.Saved += id =>
        {
            if (IsVisibleInTree() && _desk.Whole?.Id == id)
            {
                OpenSheet();
            }
        };
        var heading = new HBoxContainer().Gap(8).With(Layouts.Text("In the scene", 15, font: Fonts.Strong).Grow(), _usdFile);
        var left = Side(ListWidth, new VBoxContainer().Gap(10).With(new ShotList(studio, popovers), heading, listScroll, lamp), 16, 8);
        var right = Side(PanelWidth, new VBoxContainer().Gap(14).With(_placeTitle, Layouts.Pad(_tabs, 0, 0, 2, 0)).With(_pages).With(_guidePage).With(_reviewPage), 20, 8);

        var tray = new PanelContainer();
        tray.AddThemeStyleboxOverride("panel", Boxes.Round(Palette.Panel, 0, 16, 10));
        _tray = new SceneTray(studio, popovers);
        tray.AddChild(_tray);
        _tip.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        var keys = new UiButton("Keys") { TooltipText = "Everything the keys and the mouse do here" };
        keys.Pressed += () => popovers.Open(keys, SceneKeys.List(), null, SceneKeys.Width);
        var below = Layouts.Pad(new HBoxContainer().Gap(12).With(_bottom, _tip.Grow(), keys), 20, 0, 20, 8);
        var middle = new VBoxContainer().Gap(0).With(_canvas, below, tray, _board).Grow(vertical: true);
        _trayBox = tray;
        var bar = Bar();
        _list = left;
        _onlyScene = [_tool, _floor, _alone, _compare, _camera, left, _canvas, below];
        AddChild(new VBoxContainer().Gap(0).With(bar, new HBoxContainer().Gap(0).With(left, middle, right).Grow(vertical: true), _timeline, _material).Fill());

        var sketch = new SketchBar(_desk) { Position = new Vector2(14, 12) };
        _canvas.AddChild(sketch);
        _shotPictures.IsWanted = () => Visible && !IsBusy && !_results!.IsOpen && (_board.IsVisibleInTree() || _timeline.IsVisibleInTree());
        _player.Changed += () =>
        {
            if (_player.IsPlaying && IsOnBoard)
            {
                // What plays is seen there.
                ShowPlace(PlaceScene);
            }
        };
        _place.Chosen += ShowPlace;
        _bottom.Chosen += ShowBelow;
        _board.ProjectAsked += () => ProjectAsked?.Invoke(_desk.Project!);
        _board.SceneAsked += () => ShowPlace(PlaceScene);
        _board.ExportAsked += asPdf => _ = _boardExport.ExportAsync(asPdf);
        ShowPlace(PlaceScene);

        _results = new RenderView(studio, _work, popovers, path => OS.ShellShowInFileManager(path));
        AddChild(_results.Fill());
        _results.Closed += () => _canvas.GrabFocus(true);
        render.ResultsAsked += _results.Open;
        render.UsdAsked += () =>
        {
            studio.Say("Exporting the scene…");
            _ = _usd.ExportAsync(_desk.Project!, _desk.Whole!, _desk.Whole!.View);
        };
        _work.Arrived += () =>
        {
            if (Visible)
            {
                _results.Open();
            }
            else
            {
                studio.Say("The rendered images were saved in the renders folder.");
            }
        };
        _work.Changed += Refresh;
        studio.Changed += Refresh;
        _desk.Changed += Refresh;
        studio.WallChanged += LeaveIfDeleted;
    }

    /// <summary>The user went in or out.</summary>
    public event Action<bool>? Toggled;

    /// <summary>The user wants to see the work on the whole project.</summary>
    public event Action<Project>? ProjectAsked;

    /// <summary>The user wants to see an asset large.</summary>
    public event Action<Project, GalleryImage>? AssetAsked;

    public bool IsOpen => Visible;

    /// <summary>Whether the stage is needed for something else than the user's work.</summary>
    private void OpenSheet() => UsdSheet.Open(_studio, _popovers, _usdFile, (project, scene, origin) => _ = _usd.SaveEditsAsync(project, scene, origin));

    private bool IsBusy => _renderer.IsBusy || _usd.IsBusy;

    private bool IsOnBoard => _place.Selected == PlaceBoard;

    private bool IsReviewing => _place.Selected == PlaceReview;

    /// <summary>Where messages can float.</summary>
    public Rect2 PictureArea => (IsOnBoard ? _board : (Control)_canvas).GetGlobalRect();

    /// <summary>Opens a scene and puts the images in it. If it was empty, the camera is set up to show all of them.</summary>
    public void Open(Project project, Scene scene, IReadOnlyList<(GalleryImage Image, PictureGroup? Group)> images)
    {
        if (IsBusy)
        {
            return;
        }

        _desk.Open(project, scene);
        _desk.Add(images);
        ShowPlace(PlaceScene);
        _framesAll = images.Count > 0 && scene.Pieces.Count == 0;
        Visible = true;
        Toggled?.Invoke(true);
        Refresh();
        _canvas.Refresh();
        _canvas.GrabFocus(true);
        _studio.Grader.Prepare();
        if (!_studio.Grader.IsAvailable && scene.SurfaceGrades(_desk.TextOf).Append(scene.Grade).Any(grade => !grade.IsNeutral))
        {
            _studio.Say("Crispen wasn't found, so this scene is shown without its color grading.");
        }
    }

    public void Close()
    {
        if (!Visible || IsBusy)
        {
            return;
        }

        _results.Close();
        _player.Stop();
        Visible = false;
        _desk.Close();
        _shotPictures.Clear();
        _studio.ShotFiles.Clear();

        // The graphics memory is needed by the models that make images.
        _stage.Clear();
        _stage.FrameSize = Vector2I.One;
        _assets.Clear();
        _ = _studio.Book.SaveChangedAsync();
        _ = _studio.Tracker.SaveChangedAsync();
        Toggled?.Invoke(false);
    }

    /// <summary>Takes files that were dropped on the window: 3D models join the scene, and a panorama lights it.</summary>
    public void Drop(IReadOnlyList<string> paths)
    {
        if (IsBusy || _results.IsOpen)
        {
            return;
        }

        if (paths.FirstOrDefault(UsdDesk.CanBe) is { } usd)
        {
            _ = _studio.Usd.OpenAsync(usd, _desk.Project);
            return;
        }

        if (paths.FirstOrDefault(MaterialFiles.CanBe) is { } materials)
        {
            ShowBelow(MaterialPage);
            _ = _material.OpenAsync(materials);
            return;
        }

        if (_material.IsOver(GetGlobalMousePosition()) && paths.Where(Textures.CanBe).ToArray() is { Length: > 0 } images)
        {
            _ = _material.AddImagesAsync(images);
            return;
        }

        var models = paths.Where(ModelFile.CanBe).ToArray();
        var sounds = paths.Where(ShotFiles.IsSound).ToArray();
        if (IsOnBoard && paths.Any(path => ShotFiles.IsPicture(path) || ShotFiles.IsClip(path)))
        {
            _ = AddShotsAsync(paths);
        }
        else if (sounds.Length > 0)
        {
            ShowBelow(1);
            _ = _timeline.AddSoundsAsync(sounds);
        }
        else if (models.Length > 0)
        {
            _ = _tray.ImportAsync(models);
        }
        else if (paths.FirstOrDefault(Surrounds.CanBe) is { } panorama)
        {
            _ = _light.UsePanoramaAsync(panorama);
        }
        else
        {
            _studio.Say("Drop 3D models as GLB, glTF or FBX files here, a USD file to open it as a scene, a MaterialX file, a panorama to light the scene with, or sounds for the timeline.");
        }
    }

    /// <summary>Makes a shot of each image and video, in their order.</summary>
    private async Task AddShotsAsync(IReadOnlyList<string> paths)
    {
        var scene = _desk.Whole?.Id;
        foreach (var path in paths.Where(path => ShotFiles.IsPicture(path) || ShotFiles.IsClip(path)))
        {
            if (_desk.Whole?.Id != scene)
            {
                return;
            }

            _desk.KeepShot(_desk.NextName);
            await (ShotFiles.IsClip(path) ? _shot.UseClipAsync(path) : _shot.UsePictureAsync(path));
        }
    }

    private void ShowPlace(int place)
    {
        var board = place == PlaceBoard;
        if (IsReviewing && place != PlaceReview)
        {
            _review.End();
        }

        _place.Selected = place;
        if (_desk.IsGuiding != (place == PlaceGuide))
        {
            // First of all, since what follows is told to everyone and has to fit.
            _desk.Guide(place == PlaceGuide);
        }

        foreach (var control in _onlyScene)
        {
            control.Visible = !board;
        }

        _board.Visible = board;
        _placeTitle.Visible = place is PlaceBoard or PlaceGuide;
        _placeTitle.Text = board ? "Shot" : place == PlaceGuide ? "Guided generation" : string.Empty;
        _tabs.Visible = place == PlaceScene;
        _tool.Visible = place == PlaceScene;
        if (board)
        {
            // The pen needs the picture, which isn't there.
            _desk.Draw(false);
            _desk.ShowAlone(false);
        }

        ShowPage(place switch { PlaceBoard => ShotPage, PlaceGuide => GuidePage, PlaceReview => ReviewPageIndex, _ => _tabs.Selected });
        ShowTimeline(_studio.Preferences.ShowsTimeline);
        if (place == PlaceReview)
        {
            _review.Begin();
        }

        if (!board && IsInsideTree())
        {
            _canvas.GrabFocus(true);
        }
    }

    private void ShowBelow(int page)
    {
        _showsMaterial = page == MaterialPage;
        ShowTimeline(page == MaterialPage ? _studio.Preferences.ShowsTimeline : page == 1);
    }

    private void ShowTimeline(bool shows)
    {
        // The nodes are only shown while the scene is worked on. Then what was there before comes back.
        var nodes = _showsMaterial && _place.Selected == PlaceScene;
        _bottom.Selected = nodes ? MaterialPage : shows ? 1 : 0;
        _material.Visible = nodes;
        _timeline.Visible = (shows && !nodes) || IsOnBoard;
        _trayBox.Visible = !shows && !nodes && !IsOnBoard;
        if (shows != _studio.Preferences.ShowsTimeline)
        {
            _studio.ChangePreferences(preferences => preferences with { ShowsTimeline = shows });
        }
    }

    public override void _Process(double delta)
    {
        if (!Visible)
        {
            return;
        }

        if (_framesAll && _assets.Loading == 0)
        {
            _framesAll = false;
            _canvas.FrameSelection();
        }

        // Asked each frame, so that it ends however the button or key is let go.
        _desk.ShowPlain(_compare.ButtonPressed || (_canvas.HasFocus() && Input.IsKeyPressed(Key.C) && !Input.IsKeyPressed(Key.Ctrl)));
        var isSelected = _desk.Selected.Count > 0;
        _tip.Text = _work.Doing is { } doing ? $"{doing}…"
            : _assets.Loading > 0 ? $"Loading {Words.Count(_assets.Loading, "file", "files")}…"
            : IsReviewing ? "Click to pin a note. Page Up and Page Down go through the shots, Space plays. The middle mouse button turns the camera."
            : _canvas.AwaitsBox ? "Drag a box around what to select. Shift adds to the selection, Ctrl takes out."
            : _canvas.IsGripping ? "Click to keep it, Esc to take it back. X, Y or Z hold it to an axis, and a typed number is exact."
            : _desk.IsPainting ? "Drag to paint, with Ctrl to erase. Shift+click picks an asset, N begins a new one. The middle mouse button turns the camera."
            : _desk.IsDrawing ? "Drag to draw on the shot, with Ctrl to erase. Esc when done."
            : MomentLayer.Covers(_desk.OpenShot) ? "This shot doesn't show the scene. What it shows is chosen in the Shot tab."
            : _desk.Records ? "Recording. What you place, and where you look from, becomes a key at this frame."
            : _desk.IsMarking ? "Drag to paint where the image may change, with Ctrl to take away. [ and ] change the size."
            : _desk.IsBrushing ? $"Drag to {(_desk.Brush.Keeps ? "bring back" : "cut away")}, with Ctrl the opposite. [ and ] change the size, the wheel zooms, the middle button moves. / when done."
            : _desk.IsGuiding ? "Turn the wheel over an asset to see its versions, beside it or with Ctrl to zoom. Drag moves it. Ctrl+Z goes back."
            : isSelected ? "G move, R turn, S size, Shift+D duplicate, X take out. The middle mouse button turns the camera."
            : "Click an object, or drag a box around several. The middle mouse button turns the camera.";
    }

    /// <summary>Keys belong to what the mouse is over: the scene, or the nodes of a material.</summary>
    public override void _Input(InputEvent @event)
    {
        if (@event is not InputEventMouseMotion { ButtonMask: 0 } motion || !_material.IsVisibleInTree() || _canvas.IsBusy || _popovers.IsOpen
            || MaterialPanel.IsTyping(GetViewport().GuiGetFocusOwner()))
        {
            return;
        }

        if (_material.IsOver(motion.GlobalPosition) && !_material.HasKeys)
        {
            _material.TakeKeys();
        }
        else if (_material.HasKeys && _canvas.GetGlobalRect().HasPoint(motion.GlobalPosition))
        {
            _canvas.GrabFocus(true);
        }
    }

    public override void _UnhandledKeyInput(InputEvent @event)
    {
        if (!Visible || _results.IsOpen || IsBusy || @event is not InputEventKey { Pressed: true } key)
        {
            return;
        }

        switch (key.Keycode)
        {
            case Key.Space when !key.Echo:
                _player.Toggle();
                break;
            case Key.Escape when _player.IsPlaying:
                _player.Stop();
                break;
            case Key.Escape when _desk.IsDrawing && !_canvas.Stop():
                _desk.Draw(false);
                break;
            case Key.Pageup or Key.Pagedown:
                EnterNext(key.Keycode == Key.Pagedown);
                break;
            case Key.B when key.CtrlPressed && !key.Echo:
                ShowPlace(IsOnBoard ? PlaceScene : PlaceBoard);
                break;
            case Key.Z when key is { CtrlPressed: true, ShiftPressed: true }:
            case Key.Y when key.CtrlPressed:
                _desk.Redo();
                break;
            case Key.Z when key.CtrlPressed:
                _desk.Undo();
                break;
            case Key.G when key.CtrlPressed && !key.Echo:
                ShowPlace(_desk.IsGuiding ? PlaceScene : PlaceGuide);
                break;
            case Key.R when key.CtrlPressed && !key.Echo:
                ShowPlace(IsReviewing ? PlaceScene : PlaceReview);
                break;
            case Key.Escape when IsOnBoard || IsReviewing:
                ShowPlace(PlaceScene);
                break;
            case var _ when IsOnBoard || IsReviewing:
                return;
            case Key.T when key is { CtrlPressed: false, AltPressed: false, Echo: false }:
                ShowBelow(_bottom.Selected == 1 ? 0 : 1);
                break;
            case Key.N when _place.Selected == PlaceScene && key is { CtrlPressed: false, AltPressed: false, Echo: false }:
                ShowBelow(_showsMaterial ? (_studio.Preferences.ShowsTimeline ? 1 : 0) : MaterialPage);
                break;
            case Key.I when key is { CtrlPressed: false, AltPressed: false, Echo: false }:
                _timeline.Key();
                break;
            case Key.D when key is { CtrlPressed: false, AltPressed: false, ShiftPressed: false, Echo: false } && _desk.OpenShot is not null:
                _desk.Draw(!_desk.IsDrawing);
                break;
            case Key.P or Key.E or Key.V when _desk.IsGuiding && key is { CtrlPressed: false, AltPressed: false, Echo: false }:
                _desk.Use(key.Keycode switch { Key.P => GuideTool.Paint, Key.E => GuideTool.Erase, _ => GuideTool.Choose });
                break;
            case Key.N when _desk.IsGuiding && key is { CtrlPressed: false, AltPressed: false, Echo: false }:
                _guide.StartNew();
                break;
            case Key.Bracketleft or Key.Bracketright when _desk.IsPainting:
                _desk.SizePaint(key.Keycode == Key.Bracketleft ? Math.Min(_desk.PaintSize - 1, _desk.PaintSize / 1.15f) : Math.Max(_desk.PaintSize + 1, _desk.PaintSize * 1.15f));
                break;
            case Key.X when _desk.IsBrushing && key is { CtrlPressed: false, AltPressed: false, Echo: false }:
                _desk.UseBrush(brush => brush with { Keeps = !brush.Keeps });
                break;
            case Key.Bracketleft or Key.Bracketright when _desk.IsBrushing:
                _desk.UseBrush(brush => brush.Sized(key.Keycode == Key.Bracketleft ? Math.Min(brush.Size - 1, brush.Size / 1.15f) : Math.Max(brush.Size + 1, brush.Size * 1.15f)));
                break;
            case Key.D when key.CtrlPressed && !key.Echo:
                _desk.Duplicate();
                break;
            case Key.A when key.CtrlPressed:
                _desk.SelectAll();
                break;
            case Key.I when key.CtrlPressed && !key.Echo:
                _desk.SelectOthers();
                break;
            case Key.G when key.AltPressed:
                Put(place => place with { Position = default });
                break;
            case Key.R when key.AltPressed:
                Put(place => place with { Turn = default });
                break;
            case Key.S when key.AltPressed:
                Put(place => place with { Stretch = new Triple(1, 1, 1) });
                break;
            case Key.A when key.AltPressed:
                _desk.Select(null);
                break;
            case Key.H when key.AltPressed:
                _desk.ShowHidden();
                break;
            case Key.Key1 or Key.Kp1 when !key.AltPressed:
                _canvas.LookFrom(Axis.Y, isFar: !key.CtrlPressed);
                break;
            case Key.Key3 or Key.Kp3 when !key.AltPressed:
                _canvas.LookFrom(Axis.X, isFar: key.CtrlPressed);
                break;
            case Key.Key7 or Key.Kp7 when !key.AltPressed:
                _canvas.LookFrom(Axis.Z, isFar: key.CtrlPressed);
                break;
            case var _ when key.CtrlPressed || key.AltPressed:
                return;
            case Key.Key9 or Key.Kp9 when !key.Echo:
                _canvas.LookFromOpposite();
                break;
            case Key.Key0 or Key.Kp0:
                _canvas.LookBack();
                break;
            case Key.G when !key.Echo:
                _canvas.Grab(SceneTool.Move);
                break;
            case Key.R when !key.Echo:
                _canvas.Grab(SceneTool.Turn);
                break;
            case Key.S when !key.Echo:
                _canvas.Grab(SceneTool.Size);
                break;
            case Key.D when key.ShiftPressed && !key.Echo:
                _canvas.DuplicateAndGrab();
                break;
            case Key.B:
                _canvas.SelectWithBox();
                break;
            case Key.H when !key.Echo:
                _desk.Hide(others: key.ShiftPressed);
                break;
            case Key.F or Key.KpPeriod or Key.Period:
                _canvas.FrameSelection();
                break;
            case Key.Home:
                _canvas.FrameSelection(all: true);
                break;
            case Key.KpAdd or Key.Equal or Key.Plus:
                _canvas.Zoom(1 / 1.12f);
                break;
            case Key.KpSubtract or Key.Minus:
                _canvas.Zoom(1.12f);
                break;
            case Key.A:
                _desk.SelectAll();
                break;
            case Key.Slash or Key.KpDivide when !key.Echo:
                _desk.ShowAlone(!_desk.IsAlone);
                break;
            case Key.Delete or Key.X when !key.Echo:
                _desk.Delete();
                break;
            case Key.Escape when _canvas.Stop():
                break;
            case Key.Escape when _desk.Selected.Count > 0:
                _desk.Select(null);
                break;
            case Key.Escape when _desk.IsGuiding:
                ShowPlace(PlaceScene);
                break;
            case Key.Escape:
                Close();
                break;
            default:
                return;
        }

        GetViewport().SetInputAsHandled();
    }

    private void EnterNext(bool forward)
    {
        if (_desk.Whole is { Shots: { Count: > 0 } shots })
        {
            var index = _desk.OpenShot is { Id: var id } ? _desk.Timeline.Find(id)!.Index + (forward ? 1 : -1) : forward ? 0 : shots.Count - 1;
            if (index >= 0 && index < shots.Count)
            {
                _desk.Enter(shots[index].Id);
            }
        }
    }

    /// <summary>A picture of a shot of the open scene, or null.</summary>
    public Texture2D? PictureOf(string shot) => _shotPictures.Find(shot);

    /// <summary>Goes to a note about the open scene.</summary>
    public void GoTo(Note note)
    {
        ShowPlace(PlaceReview);
        _review.Choose(note);
    }

    /// <summary>Goes to a shot of the open scene, on the board.</summary>
    public void GoTo(string shot)
    {
        ShowPlace(PlaceBoard);
        _desk.Enter(shot);
    }

    private void CompareVersions(CompareView compare, ShotVersion version)
    {
        if (_desk is not { Project: { } project, Whole: { } scene, OpenShot: { } shot })
        {
            return;
        }

        var tracker = _studio.Tracker;
        var versions = tracker.Of(project).VersionsOf(version.Of);
        var now = ShotStill.Of(scene, shot);
        var items = versions.Select(kept => new Comparable($"Version {kept.Number}", async () => await tracker.PictureOfAsync(project, kept) is { } path ? await RenderView.ReadAsync(path, 4096) : null))
            .Append(new Comparable("Now", () => tracker.DrawAsync(project, now, now.Shots[0], null, CompareEdge))).ToArray();
        compare.Open(
            shot.Name,
            items,
            versions.ToList().FindIndex(kept => kept.Id == version.Id),
            versions.Count,
            async (left, right) =>
            {
                var (before, after) = (await SceneOf(left), await SceneOf(right));
                return before is null || after is null ? "What one of them shows can't be read."
                    : ShotChanges.Between(before, after) is { Count: > 0 } changes ? $"From the left to the right: {string.Join("; ", changes)}."
                    : "Both show the same.";
            },
            index => index == versions.Count ? null : ($"Bring back version {versions[index].Number}", () => tracker.Try(async () =>
            {
                await tracker.BringBackAsync(project, versions[index]);
                _studio.Say($"The shot is like version {versions[index].Number} again.");
            })));

        Task<Scene?> SceneOf(int index) => index == versions.Count ? Task.FromResult<Scene?>(now) : tracker.LoadAsync(project, versions[index]);
    }

    private static Control Side(float width, Control content, int left, int right)
    {
        var side = new PanelContainer { CustomMinimumSize = new Vector2(width, 0) };
        side.AddThemeStyleboxOverride("panel", Boxes.Round(Palette.Panel, 0));
        side.AddChild(Layouts.Pad(content, left, 16, right, 14));
        return side;
    }

    private static ScrollContainer Page(Control content)
    {
        var scroll = new ScrollContainer
        {
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
            VerticalScrollMode = ScrollContainer.ScrollMode.Reserve,
            FollowFocus = true,
        }.Grow(vertical: true);
        scroll.AddChild(Layouts.Pad(content, 0, 4, 10, 20).Grow());
        return scroll;
    }

    private void Put(Func<Placement, Placement> change) => _desk.ChangeSelected(piece => piece with { Placement = change(piece.Placement) });

    private PanelContainer Bar()
    {
        var back = UiButton.OfIcon("left", "Back to the images (Esc)");
        back.Pressed += Close;
        _undo.Pressed += _desk.Undo;
        _redo.Pressed += _desk.Redo;
        _tool.Chosen += index => _desk.Use((SceneTool)index);
        _alone.Pressed += () => _desk.ShowAlone(!_desk.IsAlone);
        _floor.Pressed += () => _desk.ChangeLight(light => light with { Floor = !light.Floor }, "floor");
        _frame.Chosen += id => _desk.Change(scene => scene with { Frame = id });
        _camera.Pressed += () => OpenCamera(_camera);
        _render.Pressed += () =>
        {
            if (_work.Doing is null)
            {
                _ = _work.StartAsync();
            }
            else
            {
                _work.Stop();
            }
        };

        _title.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        _project.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        var names = new VBoxContainer { Alignment = BoxContainer.AlignmentMode.Center }.Gap(0).With(_title, _project).Grow();
        var bar = new PanelContainer();
        var box = Boxes.Round(Palette.Panel, 0, 14, 10);
        box.BorderColor = Palette.Wall;
        box.BorderWidthBottom = 1;
        bar.AddThemeStyleboxOverride("panel", box);
        bar.AddChild(new HBoxContainer().Gap(8).With(back, _place, names, _undo, _redo, _tool, _floor, _alone, _compare, _camera, _frame, _render));
        return bar;
    }

    private void ShowPage(int index)
    {
        for (var page = 0; page < _pages.Length; page++)
        {
            _pages[page].Visible = page == index;
        }

        _guidePage.Visible = index == GuidePage;
        _reviewPage.Visible = index == ReviewPageIndex;
    }

    private void Refresh()
    {
        if (!Visible || _desk.Scene is not { } scene)
        {
            return;
        }

        if ((IsOnBoard && _desk.IsDrawing) || (_place.Selected == PlaceGuide && !_desk.IsGuiding))
        {
            ShowPlace(PlaceScene);
        }
        else if (_desk.IsGuiding && _place.Selected != PlaceGuide)
        {
            ShowPlace(PlaceGuide);
        }

        _title.Text = scene.Name;
        _project.Text = _desk.Project!.Name;
        _usdFile.Visible = scene.Usd is not null;
        _list.CustomMinimumSize = new Vector2(scene.Usd is null ? ListWidth : TreeWidth, 0);
        _undo.Disabled = !_desk.CanUndo;
        _redo.Disabled = !_desk.CanRedo;
        _tool.Selected = _desk.IsBrushing ? -1 : (int)_desk.Tool;
        if (_desk.IsBrushing && !_wasBrushing)
        {
            // The brush has its controls there.
            _tabs.Selected = 0;
            ShowPage(0);
        }

        _wasBrushing = _desk.IsBrushing;
        _alone.Disabled = _desk.Selected.Count == 0;
        _alone.IconColor = _desk.IsAlone ? Palette.Safelight : null;
        _alone.QueueRedraw();
        _floor.Show("Floor", scene.Light.Floor ? "eye" : "eye-off", ButtonKind.Quiet);
        _floor.TooltipText = scene.Light.Floor ? "Hide the floor" : "Show the floor";
        _frame.Show(FrameShape.All.Select(shape => new Choice(shape.Id, shape.Id)).ToArray(), scene.Frame, string.Empty);
        _render.Show(
            _work.Doing is not null ? "Stop" : _studio.Preferences.RendersAllShots && scene.Shots.Count > 0 ? $"Render {Words.Count(scene.Shots.Count, "shot", "shots")}" : "Render image",
            _work.Doing is null ? null : "stop",
            _work.Doing is null ? ButtonKind.Primary : ButtonKind.Filled);
        _render.Disabled = _work.Doing is null && (scene.Pieces.Count == 0 || _usd.IsBusy);
    }

    private void LeaveIfDeleted()
    {
        if (Visible && _desk.Project is { } project && !_studio.Book.Projects.Contains(project))
        {
            Close();
        }
    }

    private void OpenCamera(Control anchor)
    {
        // The sliders are made anew with each opening, since the floating list lets go of what it showed.
        var lens = new SliderSet<Viewpoint>((change, _) => _desk.Look(change), () => { });
        var list = new VBoxContainer().Gap(10).With(
            lens.Add("Lens", "In millimeters. Short lenses show more, long ones flatten.", (Viewpoint.ShortestLens, Viewpoint.LongestLens), 1, 0, view => view.Lens, Zoomed),
            lens.Add("Blur", "Blurs what is nearer or farther than what the camera turns around.", (0, 1), 0.01, 2, view => view.Blur, (view, value) => view with { Blur = value }));
        lens.Show(_desk.Scene!.View, Viewpoint.Default);
        void Follow()
        {
            if (_desk.Scene is { } scene)
            {
                lens.Show(scene.View, Viewpoint.Default);
            }
        }

        _desk.Changed += Follow;
        list.TreeExited += () => _desk.Changed -= Follow;

        _popovers.Open(anchor, Layouts.Pad(list, 10, 8, 10, 8), null, GroupMenu.Width);

        // Another lens keeps the object as large as it was, which is what makes lenses differ.
        static Viewpoint Zoomed(Viewpoint view, float value) =>
            view with { Lens = value, Distance = Math.Clamp(view.Distance * value / view.Lens, 0.05f, 2000) };
    }
}
