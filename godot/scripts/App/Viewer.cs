using Godot;
using Pixapillars.Library;
using Pixapillars.Scenes;
using Pixapillars.Ui;

namespace Pixapillars.App;

/// <summary>
/// Shows one image large, or its 3D model to turn around. It grows out of its
/// tile and returns to it, so it is always clear which image is open.
/// </summary>
public partial class Viewer : Control
{
    private const float DetailsWidth = 340;
    private const float TurnPerPixel = 0.008f;
    private const float KeyTurn = 0.2f;
    private readonly Studio _studio;
    private readonly WallView _wallView;
    private readonly PopoverLayer _popovers;
    private readonly ColorRect _backdrop = new() { Color = new Color("191919"), MouseFilter = MouseFilterEnum.Ignore };
    private readonly Photo _photo = new();
    private readonly ShapeStage _stage = new();
    private readonly HBoxContainer _looks = new();
    private readonly PanelContainer _details = new();
    private readonly Label _prompt = Layouts.Paragraph(string.Empty, 15, Palette.Text);
    private readonly GridContainer _facts = new() { Columns = 2 };
    private readonly UiButton _favorite = new("Favorite", "heart");
    private readonly UiButton _similar = new("Find similar", "search");
    private readonly UiButton _shape = new("Make 3D model", "cube");
    private readonly UiButton _reuse = new("Use these settings", "reuse");
    private readonly UiButton _copy = new("Copy prompt", "copy");
    private readonly UiButton _group = new("Add to group", "plus");
    private readonly UiButton _lookDev = new("Look dev", "scene") { TooltipText = "Put it in a scene and work on its material, light and color" };
    private readonly UiButton _takeOut = new("Take out", "minus") { TooltipText = "Takes it out of what is open. The image stays on its wall." };
    private readonly AssetFields _asset;
    private readonly Label _hint = Layouts.Paragraph("Drag to turn it, scroll to come closer.", 13);
    private readonly UiButton _close = UiButton.OfIcon("close", "Close (Esc)", ButtonKind.Filled);
    private readonly UiButton _newer = UiButton.OfIcon("left", "Newer image (Left)", ButtonKind.Filled);
    private readonly UiButton _older = UiButton.OfIcon("right", "Older image (Right)", ButtonKind.Filled);
    private IPictureSet? _set;
    private GalleryImage? _image;
    private CancellationTokenSource? _loading;
    private Look _look = Look.Textured;
    private string? _staged;
    private float _shown;
    private bool _open;

    public Viewer(Studio studio, WallView wallView, PopoverLayer popovers, CompareView compare)
    {
        _studio = studio;
        _wallView = wallView;
        _popovers = popovers;
        _asset = new AssetFields(studio, popovers, compare);
        _asset.VersionAsked += Show;
        _asset.ShotAsked += (project, scene, shot) => ShotAsked?.Invoke(project, scene, shot);
        Visible = false;
        FocusMode = FocusModeEnum.All;
        AccessibilityName = "Image viewer";
        AddChild(_stage);
        AddChild(_backdrop.Fill());
        AddChild(_photo);
        BuildDetails();
        foreach (var button in new[] { _newer, _older, _close })
        {
            AddChild(button);
        }

        _close.Pressed += Close;
        _newer.Pressed += () => Step(1);
        _older.Pressed += () => Step(-1);
        Resized += Arrange;
        studio.WallChanged += Refresh;
        studio.Changed += RefreshShapeButton;
    }

    /// <summary>What is shown of an image that has a 3D model.</summary>
    private enum Look
    {
        Textured,
        Plain,
        Image,
    }

    public bool IsOpen => _open;

    private bool ShowsShape => _look != Look.Image && _image?.Shape is not null;

    private bool CanTurn => ShowsShape && _staged == _image!.Shape!.File;

    public void Open(GalleryImage image)
    {
        _set = _studio.Open;
        _open = true;
        Visible = true;
        MouseFilter = MouseFilterEnum.Stop;
        _photo.Start(_wallView.ScreenRect(image.Id) ?? new Rect2(Size / 2, Vector2.Zero));
        Show(image);
        Arrange();
        GrabFocus(true);
    }

    public void Close()
    {
        if (!_open)
        {
            return;
        }

        _open = false;
        _loading?.Cancel();
        MouseFilter = MouseFilterEnum.Ignore;
        if (_image is not null)
        {
            _wallView.FocusOn(_image.Id);
            _photo.LeaveTo(_wallView.ScreenRect(_image.Id));
        }

        _wallView.GrabFocus(true);
    }

    public override void _Process(double delta)
    {
        if (!Visible)
        {
            return;
        }

        _shown = Motion.Approach(_shown, _open ? 1 : 0, delta, _open ? Motion.Smooth : Motion.Quick);
        _backdrop.Modulate = new Color(1, 1, 1, _shown);
        _details.Modulate = new Color(1, 1, 1, _shown);
        _details.Position = new Vector2(Size.X - (DetailsWidth * Mathf.Lerp(0.85f, 1, _shown)), 0);
        foreach (var button in new[] { _newer, _older, _close })
        {
            button.Modulate = new Color(1, 1, 1, _shown);
        }

        if (CanTurn && _open)
        {
            // The stage is drawn at exactly the pixels it covers on screen.
            var size = _photo.FittedSize * GetTree().Root.ContentScaleFactor;
            var pixels = new Vector2I(Math.Max(1, (int)MathF.Round(size.X)), Math.Max(1, (int)MathF.Round(size.Y)));
            if (_stage.Size != pixels)
            {
                _stage.Size = pixels;
                _stage.Redraw();
            }
        }

        if (!_open && _photo.Settled)
        {
            _stage.Clear();
            _staged = null;
            Visible = false;
            _shown = 0;
        }
    }

    /// <summary>The user wants to go to a shot that uses the image.</summary>
    public event Action<Project, Scene, Shot>? ShotAsked;

    /// <summary>The user wants the image in a scene. Comes with the button, to open a list at.</summary>
    public event Action<Control, IReadOnlyList<GalleryImage>>? LookDevAsked;

    public override void _UnhandledKeyInput(InputEvent @event)
    {
        if (!_open || @event is not InputEventKey { Pressed: true } key || key.CtrlPressed)
        {
            return;
        }

        switch (key.Keycode)
        {
            case Key.Escape:
                Close();
                break;
            case Key.Left or Key.Right or Key.Up or Key.Down when key.ShiftPressed && CanTurn:
                _stage.Turn(new Vector2(
                    key.Keycode == Key.Left ? -KeyTurn : key.Keycode == Key.Right ? KeyTurn : 0,
                    key.Keycode == Key.Up ? KeyTurn : key.Keycode == Key.Down ? -KeyTurn : 0));
                break;
            case Key.Left:
                Step(1);
                break;
            case Key.Right:
                Step(-1);
                break;
            case Key.F when !key.Echo:
                ToggleFavorite();
                break;
            case Key.Delete when !key.Echo:
                Leave(image => _studio.RemoveAsync([image]));
                break;
            case Key.G when !key.Echo:
                AskForGroup();
                break;
            default:
                return;
        }

        GetViewport().SetInputAsHandled();
    }

    public override void _GuiInput(InputEvent @event)
    {
        switch (@event)
        {
            case InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.WheelUp } when CanTurn:
                _stage.Zoom(1.15f);
                break;
            case InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.WheelDown } when CanTurn:
                _stage.Zoom(1 / 1.15f);
                break;
            case InputEventMouseButton { Pressed: true, DoubleClick: true, ButtonIndex: MouseButton.Left } when CanTurn:
                _stage.Rest();
                break;
            case InputEventMouseButton { ButtonIndex: MouseButton.Left } press when CanTurn && press.Pressed:
                _stage.Hold();
                break;
            case InputEventMouseButton { ButtonIndex: MouseButton.Left, Pressed: false } when CanTurn:
                _stage.Release();
                break;
            case InputEventMouseMotion { ButtonMask: MouseButtonMask.Left } motion when CanTurn:
                _stage.Turn(motion.Relative * TurnPerPixel);
                break;
            case InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.WheelUp } wheel:
                _photo.ZoomAt(wheel.Position, 1.2f);
                break;
            case InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.WheelDown } wheel:
                _photo.ZoomAt(wheel.Position, 1 / 1.2f);
                break;
            case InputEventMouseButton { Pressed: true, DoubleClick: true, ButtonIndex: MouseButton.Left } click:
                _photo.ToggleZoom(click.Position);
                break;
            case InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left } click when !_photo.Covers(click.Position):
                Close();
                break;
            case InputEventMouseMotion { ButtonMask: MouseButtonMask.Left } motion:
                _photo.Pan(motion.Relative);
                break;
            default:
                return;
        }

        AcceptEvent();
    }

    private void BuildDetails()
    {
        _details.AddThemeStyleboxOverride("panel", Boxes.Round(Palette.Panel, 0, 24, 24));
        _facts.AddThemeConstantOverride("h_separation", 18);
        _facts.AddThemeConstantOverride("v_separation", 9);

        _reuse.Pressed += () =>
        {
            _studio.Reuse(_image!);
            Close();
        };
        _copy.Pressed += () =>
        {
            DisplayServer.ClipboardSet(_image!.Prompt);
            _copy.Show("Copied", "check", ButtonKind.Filled);
            GetTree().CreateTimer(1.4).Timeout += () => _copy.Show("Copy prompt", "copy", ButtonKind.Filled);
        };
        var folder = new UiButton("Show file", "folder") { TooltipText = "Show it in its folder" };
        folder.Pressed += () => OS.ShellShowInFileManager(
            ShowsShape ? _studio.Store.ShapePath(_image!.Wall, _image.Shape!) : _studio.Store.ImagePath(_image!.Wall, _image),
            openFolder: true);
        var trash = new UiButton("Move to trash", "trash", ButtonKind.Danger);
        trash.Pressed += () => Leave(image => _studio.TrashAsync([image]));
        _takeOut.Pressed += () => Leave(image => _studio.RemoveAsync([image]));
        _group.Pressed += AskForGroup;
        _favorite.Pressed += ToggleFavorite;
        _similar.Pressed += () =>
        {
            _ = _studio.Sorting.SearchLikeAsync(_image!);
            Close();
        };
        _lookDev.Pressed += () => LookDevAsked?.Invoke(_lookDev, [_image!]);
        _shape.Pressed += () => _ = _studio.MakeShapesAsync([_image!]);

        var promptScroll = new ScrollContainer
        {
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
        }.Grow(vertical: true);
        promptScroll.AddChild(new VBoxContainer().Gap(22).With(new VBoxContainer().Gap(8).With(_looks, _hint), _prompt.Grow(), _asset, _facts).Grow());
        _details.AddChild(new VBoxContainer().Gap(8).With(
            Layouts.Pad(new Control(), 0, 32, 0, 0),
            promptScroll,
            new HBoxContainer().Gap(8).With(_favorite.Grow(), _similar.Grow()),
            new HBoxContainer().Gap(8).With(_copy.Grow(), folder.Grow()),
            new HBoxContainer().Gap(8).With(_lookDev.Grow(), _group.Grow()),
            _shape,
            _reuse,
            new HBoxContainer().Gap(8).With(_takeOut.Grow(), trash.Grow())));
        AddChild(_details);
    }

    private void Arrange()
    {
        _photo.Position = Vector2.Zero;
        _photo.Size = Size;
        _photo.Area = new Rect2(28, 28, Math.Max(100, Size.X - DetailsWidth - 56), Math.Max(100, Size.Y - 56));
        _details.Size = new Vector2(DetailsWidth, Size.Y);
        _close.Position = new Vector2(Size.X - 24 - 36, 20);
        _newer.Position = new Vector2(16, (Size.Y / 2) - 18);
        _older.Position = new Vector2(Size.X - DetailsWidth - 52, (Size.Y / 2) - 18);
    }

    private void Refresh()
    {
        if (!_open || _set is null || _image is null)
        {
            return;
        }

        if (_set != _studio.Open)
        {
            Close();
        }
        else if (_set.Find(_image.Id) is { } current)
        {
            var before = _image;
            _image = current;
            if (before.Shape != current.Shape || !before.Labels.SequenceEqual(current.Labels))
            {
                Show(current);
            }
            else
            {
                ShowState();
            }
        }
    }

    private void Step(int direction)
    {
        var images = _wallView.Images;
        var index = IndexOfCurrent(images) + direction;
        if (index >= 0 && index < images.Count)
        {
            Show(images[index]);
        }
    }

    private int IndexOfCurrent(IReadOnlyList<GalleryImage> images)
    {
        for (var index = 0; index < images.Count; index++)
        {
            if (images[index].Id == _image?.Id)
            {
                return index;
            }
        }

        return -1;
    }

    private void Show(GalleryImage image)
    {
        _image = image;
        var thumbnails = _studio.Thumbnails;
        _photo.Show(
            ShowsShape ? thumbnails.GetShape(image.Wall, image, image.Shape!, IsStillShown) : thumbnails.GetImage(image.Wall, image, IsStillShown),
            image.Width,
            image.Height);
        // What came from a file has no prompt or settings, and a 3D model made here would replace it.
        _copy.Visible = _reuse.Visible = _shape.Visible = image.Name is null;
        _prompt.Text = image.Name is { } name ? name : image.Change is { } change ? $"{change.Prompt}\n\nChanged from: {image.Wall.Prompt}" : image.Wall.Prompt;
        ShowLooks();
        ShowState();
        _ = ShowsShape ? LoadShapeAsync(image.Shape!) : LoadFullAsync(image);

        bool IsStillShown() => _image?.Id == image.Id;
    }

    /// <summary>The choice between the 3D model and the image it came from.</summary>
    private void ShowLooks()
    {
        foreach (var child in _looks.GetChildren())
        {
            _looks.RemoveChild(child);
            child.QueueFree();
        }

        _looks.Visible = _image!.Shape is not null;
        _hint.Visible = ShowsShape;
        if (_image.Shape is not { } shape)
        {
            return;
        }

        (string Name, Look Look)[] looks = shape.Settings.Textured
            ? [("Textured", Look.Textured), ("Plain", Look.Plain), ("Image", Look.Image)]
            : [("3D model", Look.Plain), ("Image", Look.Image)];
        var choice = new Segmented("Show", looks.Select(item => (item.Name, (string?)null)).ToArray());
        choice.Selected = Math.Max(0, Array.FindIndex(looks, item => item.Look == _look));
        choice.Chosen += index =>
        {
            _look = looks[index].Look;
            Show(_image);
        };
        _looks.AddChild(choice.Grow());
    }

    private void ShowFacts()
    {
        foreach (var child in _facts.GetChildren())
        {
            _facts.RemoveChild(child);
            child.QueueFree();
        }

        var culture = System.Globalization.CultureInfo.CurrentCulture;
        var image = _image!;
        if (ShowsShape && image.Shape is { } shape)
        {
            Fact("Model", shape.Model);
            Fact("Detail", shape.Settings.Resolution?.ToString(culture));
            Fact("Faces", shape.Faces.ToString("N0", culture));
            Fact("Vertices", shape.Vertices.ToString("N0", culture));
            Fact("Seed", image.Name is null ? shape.Seed.ToString(System.Globalization.CultureInfo.InvariantCulture) : null);
            Fact("File", shape.Bytes < 1e6 ? $"{(shape.Bytes / 1e3).ToString("0", culture)} KB" : $"{(shape.Bytes / 1e6).ToString("0.#", culture)} MB");
            Fact("Took", image.Name is null ? Words.Duration(shape.Seconds) : null);
            Fact("Made", Words.When(shape.MadeAt));
        }
        else
        {
            var settings = image.Settings;
            Fact("Model", image.Model);
            Fact("Size", $"{image.Width} × {image.Height}");
            Fact("Seed", image.Name is null ? image.Seed.ToString(System.Globalization.CultureInfo.InvariantCulture) : null);
            Fact("Steps", settings.Steps?.ToString(culture));
            Fact("Guidance", settings.Guidance?.ToString("0.##", culture));
            Fact("Sampler", settings.Sampler);
            Fact("Scheduler", settings.Scheduler);
            Fact("Took", image.Name is null ? Words.Duration(image.Seconds) : null);
            Fact("Made", Words.When(image.MadeAt));
        }

        var groups = _studio.Book.GroupsOf(image).Select(group => group.Title).ToArray();
        Fact("Groups", groups.Length == 0 ? null : string.Join(", ", groups));
        foreach (var (key, question) in _studio.Sorting.Questions)
        {
            if (image.Answer(key) is { } answer)
            {
                Fact(question.Text, $"{answer.Label}, {answer.Confidence.ToString("P0", culture)} sure");
            }
        }

        void Fact(string name, string? value)
        {
            if (value is null)
            {
                return;
            }

            // A question is longer than the other names, so it wraps.
            var label = name.Length > 12 ? Layouts.Paragraph(name, 13) : Layouts.Text(name, 13, Palette.Muted);
            label.CustomMinimumSize = new Vector2(96, 0);
            label.SizeFlagsVertical = SizeFlags.ShrinkBegin;
            _facts.AddChild(label);
            var text = Layouts.Text(value, 13).Grow();
            text.MouseFilter = MouseFilterEnum.Pass;
            text.TooltipText = value.Length > 24 ? value : string.Empty;
            text.SizeFlagsVertical = SizeFlags.ShrinkBegin;
            text.ClipText = true;
            text.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
            _facts.AddChild(text);
        }
    }

    private void ShowState()
    {
        var favorite = _image!.Favorite;
        _favorite.Show(favorite ? "Favorited" : "Favorite", favorite ? "heart-full" : "heart", ButtonKind.Filled);
        _favorite.IconColor = favorite ? Palette.Safelight : null;
        var index = IndexOfCurrent(_wallView.Images);
        _newer.Disabled = index < 0 || index >= _wallView.Images.Count - 1;
        _older.Disabled = index <= 0;
        _takeOut.Visible = _set is not Wall;
        ShowFacts();
        _asset.Show(_image);
        RefreshShapeButton();
    }

    private void RefreshShapeButton()
    {
        if (!_open || _image is null)
        {
            return;
        }

        var search = _studio.Models.Missing(Pumas.ModelJob.Search);
        _similar.Disabled = search is not null;
        _similar.TooltipText = search ?? "Order the images by how much each resembles this one";
        var isMaking = _studio.Run is { Shape: not null, Source: { } source } && source.Id == _image.Id;
        var reason = _studio.CannotMakeShape;
        _shape.Disabled = reason is not null;
        _shape.TooltipText = reason ?? "Uses the 3D settings of the Create panel";
        _shape.Show(
            isMaking ? _studio.Run!.Shape!.Stage
            : _studio.Models.LoadingFor == Pumas.ModelJob.Shapes ? "Loading the 3D model maker"
            : _image.Shape is null ? "Make 3D model" : "Make 3D model again",
            "cube",
            ButtonKind.Filled);
    }

    private async Task LoadShapeAsync(GalleryShape shape)
    {
        _loading?.Cancel();
        if (_staged != shape.File)
        {
            var model = await ShapeStage.ReadAsync(_studio.Store.ShapePath(_image!.Wall, shape));
            if (!IsInstanceValid(this) || !_open || !ShowsShape || _image!.Shape!.File != shape.File || model is null)
            {
                model?.QueueFree();
                return;
            }

            _stage.Place(model);
            _staged = shape.File;
        }

        _stage.ShowTextures(_look == Look.Textured);

        // Only a drawn stage replaces the preview, so nothing flashes.
        for (var frame = 0; frame < 2; frame++)
        {
            _stage.Redraw();
            await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
        }

        if (_open && CanTurn && _staged == shape.File)
        {
            _photo.Sharpen(_stage.GetTexture());
        }
    }

    private async Task LoadFullAsync(GalleryImage image)
    {
        _loading?.Cancel();
        var loading = _loading = new CancellationTokenSource();
        var path = _studio.Store.ImagePath(image.Wall, image);
        var full = await Task.Run(() =>
        {
            var decoded = new Image();
            if (loading.IsCancellationRequested || !File.Exists(path) || decoded.LoadPngFromBuffer(File.ReadAllBytes(path)) != Error.Ok)
            {
                decoded.Dispose();
                return null;
            }

            decoded.GenerateMipmaps();
            return decoded;
        });
        if (!loading.IsCancellationRequested && IsInstanceValid(this) && full is not null)
        {
            _photo.Sharpen(ImageTexture.CreateFromImage(full));
        }

        full?.Dispose();
        if (_loading == loading)
        {
            _loading = null;
        }

        loading.Dispose();
    }

    private void ToggleFavorite()
    {
        if (_image is not null)
        {
            _ = _studio.SetFavoriteAsync([_image], !_image.Favorite);
        }
    }

    private void AskForGroup()
    {
        if (_image is not null)
        {
            GroupMenu.Open(_studio, _popovers, _group, [_image]);
        }
    }

    /// <summary>Takes the image away from here and moves on to its neighbour.</summary>
    private void Leave(Func<GalleryImage, Task> remove)
    {
        if (_image is null)
        {
            return;
        }

        var removed = _image;
        var images = _wallView.Images;
        var index = IndexOfCurrent(images);
        var next = index > 0 ? images[index - 1] : images.Count > index + 1 ? images[index + 1] : null;
        _ = remove(removed);
        if (next is null)
        {
            Close();
        }
        else
        {
            Show(next);
        }
    }

    /// <summary>The image itself: fits its area, zooms toward the pointer, and flies from and to its tile.</summary>
    private sealed partial class Photo : Control
    {
        private Texture2D? _texture;
        private Rect2 _rect;
        private Rect2? _leaving;
        private Vector2 _pixels = Vector2.One;
        private Vector2 _offset;
        private float _zoom = 1;
        private float _fade = 1;

        public Photo()
        {
            MouseFilter = MouseFilterEnum.Ignore;
            TextureFilter = TextureFilterEnum.LinearWithMipmaps;
        }

        public Rect2 Area { get; set; }

        public bool Settled => _leaving is null || _rect == _leaving || _fade == 0;

        private Rect2 Fitted
        {
            get
            {
                var scale = Math.Min(Area.Size.X / _pixels.X, Area.Size.Y / _pixels.Y);
                var size = _pixels * Math.Min(scale, 2) * _zoom;
                return new Rect2(Area.GetCenter() + _offset - (size / 2), size);
            }
        }

        public void Start(Rect2 from)
        {
            _rect = from;
            _leaving = null;
            _fade = 1;
            _texture = null;
        }

        public void LeaveTo(Rect2? tile)
        {
            // Without a visible tile to return to, it fades where it is.
            _leaving = tile ?? new Rect2(-1, -1, 0, 0);
            if (tile is null)
            {
                _fade = 0.99f;
            }
        }

        public void Show(Texture2D? texture, int width, int height)
        {
            _pixels = new Vector2(width, height);
            _texture = texture ?? _texture;
            (_zoom, _offset) = (1, Vector2.Zero);
        }

        public void Sharpen(Texture2D texture)
        {
            _texture = texture;
            QueueRedraw();
        }

        /// <summary>How large the whole image is when nothing is zoomed.</summary>
        public Vector2 FittedSize => Fitted.Size / _zoom;

        public bool Covers(Vector2 point) => _rect.HasPoint(point);

        public void ToggleZoom(Vector2 point)
        {
            var fitted = Math.Min(Area.Size.X / _pixels.X, Area.Size.Y / _pixels.Y);
            ZoomAt(point, _zoom > 1 ? 1 / _zoom : Math.Max(2, 1 / fitted));
        }

        public void ZoomAt(Vector2 point, float factor)
        {
            var next = Math.Clamp(_zoom * factor, 1, 12);
            var applied = next / _zoom;
            var center = Area.GetCenter() + _offset;
            _offset += (point - center) * (1 - applied);
            _zoom = next;
            Limit();
        }

        public void Pan(Vector2 distance)
        {
            if (_zoom > 1)
            {
                _offset += distance;
                Limit();
                _rect = Fitted;
                QueueRedraw();
            }
        }

        public override void _Process(double delta)
        {
            var target = _leaving is { } tile && _fade == 1 ? tile : _leaving is null ? Fitted : _rect;
            var next = Motion.Approach(_rect, target, delta, Motion.Smooth);
            var fade = _fade < 1 ? Motion.Approach(_fade, 0, delta, Motion.Quick) : 1;
            if (next != _rect || fade != _fade)
            {
                (_rect, _fade) = (next, fade);
                QueueRedraw();
            }
        }

        public override void _Draw()
        {
            if (_texture is not null)
            {
                DrawTextureRect(_texture, _rect, false, new Color(1, 1, 1, _fade));
            }
        }

        private void Limit()
        {
            var size = Fitted.Size;
            var reach = ((size - Area.Size) / 2).Max(Vector2.Zero);
            _offset = _offset.Clamp(-reach, reach);
        }
    }
}
