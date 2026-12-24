using Godot;
using Pixapillars.Ui;

namespace Pixapillars.App;

/// <summary>
/// Shows the images that were just made. A finished one can be compared with
/// the render it was made from by dragging across it.
/// </summary>
public sealed partial class RenderView : Control
{
    private const int LargestShown = 2560;
    private const int SmallEdge = 220;
    private const float TileHeight = 64;
    private const float Margin = 24;
    private readonly RenderWork _work;
    private readonly Wipe _wipe = new();
    private readonly HBoxContainer _tiles = new HBoxContainer().Gap(8);
    private readonly ScrollContainer _strip = new() { VerticalScrollMode = ScrollContainer.ScrollMode.Disabled, FollowFocus = true };
    private readonly Label _name = Layouts.Text(string.Empty, 14);
    private readonly Label _doing = Layouts.Text(string.Empty, 13, Palette.Muted);
    private readonly Dictionary<string, Texture2D> _small = [];
    private int _index;
    private int _loads;

    public RenderView(RenderWork work, Action<string> showFolder)
    {
        _work = work;
        Visible = false;
        FocusMode = FocusModeEnum.All;
        MouseFilter = MouseFilterEnum.Stop;
        AccessibilityName = "Rendered images";
        var close = UiButton.OfIcon("close", "Back to the scene (Esc)");
        close.Pressed += Close;
        var folder = new UiButton("Show in folder", "folder");
        folder.Pressed += () => showFolder(work.Pictures[_index].Path);
        _name.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        _strip.AddChild(_tiles);
        _strip.CustomMinimumSize = new Vector2(0, TileHeight + 12);
        var bar = new HBoxContainer().Gap(12).With(_name.Grow(), _doing, folder, close);
        AddChild(new ColorRect { Color = Palette.Wall, MouseFilter = MouseFilterEnum.Ignore }.Fill());
        AddChild(Layouts.Pad(new VBoxContainer().Gap(14).With(bar, _wipe.Grow(vertical: true), _strip), (int)Margin, 14, (int)Margin, 14).Fill());
        work.Changed += Refresh;
    }

    public bool IsOpen => Visible;

    /// <summary>Shows the newest image.</summary>
    public void Open()
    {
        if (_work.Pictures.Count == 0)
        {
            return;
        }

        Visible = true;
        GrabFocus(true);
        Show(_work.Pictures.Count - 1);
    }

    public void Close()
    {
        if (Visible)
        {
            Visible = false;
            _wipe.Show(null, null);
            _small.Clear();
            Closed?.Invoke();
        }
    }

    public event Action? Closed;

    public override void _UnhandledKeyInput(InputEvent @event)
    {
        if (!Visible || @event is not InputEventKey { Pressed: true, CtrlPressed: false, AltPressed: false } key)
        {
            return;
        }

        switch (key.Keycode)
        {
            case Key.Escape:
                Close();
                break;
            case Key.Left or Key.Up:
                Show(Math.Max(0, _index - 1));
                break;
            case Key.Right or Key.Down:
                Show(Math.Min(_work.Pictures.Count - 1, _index + 1));
                break;
            default:
                return;
        }

        GetViewport().SetInputAsHandled();
    }

    public override void _Process(double delta) => _wipe.ShowsBefore = Visible && Input.IsKeyPressed(Key.C);

    /// <summary>New images are shown as they come, unless the user went back to an earlier one.</summary>
    private void Refresh()
    {
        _doing.Text = _work.Doing ?? string.Empty;
        if (!Visible)
        {
            return;
        }

        if (_work.Pictures.Count == 0)
        {
            Close();
        }
        else if (_tiles.GetChildCount() != _work.Pictures.Count)
        {
            Show(_index >= _tiles.GetChildCount() - 1 ? _work.Pictures.Count - 1 : _index);
        }
    }

    private void Show(int index)
    {
        _index = index;
        var picture = _work.Pictures[index];
        _name.Text = picture.Render is null
            ? Path.GetFileNameWithoutExtension(picture.Path)
            : $"{Path.GetFileNameWithoutExtension(picture.Path)}. Drag across it or hold C to compare it with the render.";
        FillStrip();
        _ = LoadAsync(picture);
    }

    private void FillStrip()
    {
        foreach (var old in _tiles.GetChildren())
        {
            _tiles.RemoveChild(old);
            old.QueueFree();
        }

        _strip.Visible = _work.Pictures.Count > 1;
        for (var place = 0; place < _work.Pictures.Count; place++)
        {
            var index = place;
            var picture = _work.Pictures[place];
            var tile = new Tile(_small.GetValueOrDefault(picture.Path), index == _index, Path.GetFileNameWithoutExtension(picture.Path));
            tile.Pressed += () => Show(index);
            _tiles.AddChild(tile);
            if (!_small.ContainsKey(picture.Path))
            {
                _ = LoadSmallAsync(picture.Path, tile);
            }
        }
    }

    private async Task LoadSmallAsync(string path, Tile tile)
    {
        if (await ReadAsync(path, SmallEdge) is not { } image)
        {
            return;
        }

        using (image)
        {
            if (!Visible || !IsInstanceValid(this))
            {
                return;
            }

            var texture = ImageTexture.CreateFromImage(image);
            _small[path] = texture;
            if (IsInstanceValid(tile))
            {
                tile.Show(texture);
            }
        }
    }

    private async Task LoadAsync(RenderedPicture picture)
    {
        var load = ++_loads;
        var images = await Task.WhenAll(
            ReadAsync(picture.Path, LargestShown),
            picture.Render is { } render ? ReadAsync(render, LargestShown) : Task.FromResult<Image?>(null));
        if (IsInstanceValid(this) && Visible && load == _loads)
        {
            _wipe.Show(Textured(images[0]), Textured(images[1]));
        }

        foreach (var image in images)
        {
            image?.Dispose();
        }

        static ImageTexture? Textured(Image? image) => image is null ? null : ImageTexture.CreateFromImage(image);
    }

    private static Task<Image?> ReadAsync(string path, int edge) => Task.Run(() =>
    {
        var image = new Image();
        if (!File.Exists(path) || image.LoadPngFromBuffer(File.ReadAllBytes(path)) != Error.Ok)
        {
            image.Dispose();
            return null;
        }

        var scale = (float)edge / Math.Max(image.GetWidth(), image.GetHeight());
        if (scale < 1)
        {
            image.Resize(Math.Max(1, (int)(image.GetWidth() * scale)), Math.Max(1, (int)(image.GetHeight() * scale)), Image.Interpolation.Lanczos);
        }

        image.GenerateMipmaps();
        return image;
    });

    /// <summary>One image over another, with an edge between them that follows the pointer.</summary>
    private sealed partial class Wipe : Control
    {
        private Texture2D? _after;
        private Texture2D? _before;
        private float _edge;
        private bool _showsBefore;

        public Wipe()
        {
            TextureFilter = TextureFilterEnum.LinearWithMipmaps;
            MouseDefaultCursorShape = CursorShape.Hsplit;
            Resized += QueueRedraw;
        }

        public bool ShowsBefore
        {
            set
            {
                if (_showsBefore != value)
                {
                    _showsBefore = value;
                    QueueRedraw();
                }
            }
        }

        public void Show(Texture2D? after, Texture2D? before)
        {
            (_after, _before) = (after, before);
            MouseDefaultCursorShape = before is null ? CursorShape.Arrow : CursorShape.Hsplit;
            QueueRedraw();
        }

        public override void _GuiInput(InputEvent @event)
        {
            var x = @event switch
            {
                InputEventMouseButton { ButtonIndex: MouseButton.Left, Pressed: true } button => button.Position.X,
                InputEventMouseMotion motion when motion.ButtonMask.HasFlag(MouseButtonMask.Left) => motion.Position.X,
                _ => float.NaN,
            };
            if (!float.IsNaN(x) && _before is not null)
            {
                var place = Place();
                _edge = Math.Clamp((x - place.Position.X) / place.Size.X, 0, 1);
                AcceptEvent();
                QueueRedraw();
            }
        }

        public override void _Draw()
        {
            if (_after is null)
            {
                return;
            }

            var place = Place();
            DrawTextureRect(_after, place, tile: false);
            var edge = _before is null ? 0 : _showsBefore ? 1 : _edge;
            if (edge > 0)
            {
                // Both are stretched to the same place, since a model may round the size a little.
                var size = _before!.GetSize();
                DrawTextureRectRegion(_before, new Rect2(place.Position, place.Size.X * edge, place.Size.Y), new Rect2(0, 0, size.X * edge, size.Y));
            }

            if (_before is not null && edge < 1)
            {
                var x = place.Position.X + (place.Size.X * edge);
                DrawLine(new Vector2(x, place.Position.Y), new Vector2(x, place.End.Y), Palette.Text, 2);
                DrawCircle(new Vector2(x, place.GetCenter().Y), 7, Palette.Text, filled: true, antialiased: true);
            }
        }

        private Rect2 Place()
        {
            var size = _after!.GetSize();
            size *= Math.Min(Size.X / size.X, Size.Y / size.Y);
            return new Rect2((Size - size) / 2, size);
        }
    }

    private sealed partial class Tile : Button
    {
        private readonly bool _isShown;
        private Texture2D? _picture;

        public Tile(Texture2D? picture, bool isShown, string name)
        {
            (_picture, _isShown) = (picture, isShown);
            TooltipText = AccessibilityName = name;
            CustomMinimumSize = new Vector2(TileHeight * 1.4f, TileHeight);
            MouseDefaultCursorShape = CursorShape.PointingHand;
        }

        public void Show(Texture2D picture)
        {
            _picture = picture;
            QueueRedraw();
        }

        public override void _Draw()
        {
            var place = new Rect2(Vector2.Zero, Size);
            DrawRect(place, Palette.Raised);
            if (_picture is not null)
            {
                var size = _picture.GetSize();
                size *= Math.Min(Size.X / size.X, Size.Y / size.Y);
                DrawTextureRect(_picture, new Rect2((Size - size) / 2, size), tile: false);
            }

            if (_isShown || HasFocus())
            {
                DrawStyleBox(Boxes.Outline(_isShown ? Palette.Safelight : Palette.Text, 2, 2), place);
            }
        }
    }
}
