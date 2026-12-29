using Godot;
using Pixapillars.Passes;
using Pixapillars.Scenes;
using Pixapillars.Ui;

namespace Pixapillars.App;

/// <summary>
/// Shows the images that were just made. A finished one can be compared with
/// the render it was made from by dragging across it. The mouse wheel zooms.
/// </summary>
public sealed partial class RenderView : Control
{
    /// <summary>The longest side a render or a finished image can have, so that zooming in shows every pixel.</summary>
    private const int LargestShown = 4096;
    private const int SmallEdge = 220;
    private const float TileHeight = 64;
    private const float Margin = 24;

    /// <summary>What is chosen when no pass is.</summary>
    private const string WholePicture = "";
    private readonly RenderWork _work;
    private readonly PictureWipe _wipe = new();
    private readonly HBoxContainer _tiles = new HBoxContainer().Gap(8);
    private readonly ScrollContainer _strip = new() { VerticalScrollMode = ScrollContainer.ScrollMode.Disabled, FollowFocus = true };
    private readonly Label _name = Layouts.Text(string.Empty, 14);
    private readonly Label _doing = Layouts.Text(string.Empty, 13, Palette.Muted);
    private readonly Dropdown _pass;
    private readonly UiButton _fit = new("100 %") { TooltipText = "Fit the window (0)", Visible = false };
    private readonly Dictionary<string, Texture2D> _small = [];
    private int _index;
    private int _loads;
    private string _shownPass = WholePicture;
    private IReadOnlyList<string> _passes = [];

    public RenderView(RenderWork work, PopoverLayer popovers, Action<string> showFolder)
    {
        _work = work;
        _pass = new Dropdown(popovers, "Render pass") { CustomMinimumSize = new Vector2(170, 36), Visible = false };
        _pass.Chosen += pass =>
        {
            _shownPass = pass;
            ShowPasses();
            Show(_index);
        };
        Visible = false;
        FocusMode = FocusModeEnum.All;
        MouseFilter = MouseFilterEnum.Stop;
        AccessibilityName = "Rendered images";
        var close = UiButton.OfIcon("close", "Back to the scene (Esc)");
        close.Pressed += Close;
        var folder = new UiButton("Show in folder", "folder");
        folder.Pressed += () => showFolder(work.Pictures[_index].Path);
        _fit.Pressed += _wipe.Fit;
        _wipe.Zoomed += () =>
        {
            _fit.Visible = !_wipe.IsFitting;
            _fit.Show($"{_wipe.PixelSize * 100:0} %", null, ButtonKind.Filled);
        };
        _name.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        _strip.AddChild(_tiles);
        _strip.CustomMinimumSize = new Vector2(0, TileHeight + 12);
        var bar = new HBoxContainer().Gap(12).With(_name.Grow(), _doing, _fit, _pass, folder, close);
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
            _wipe.Fit();
            _small.Clear();
            _shownPass = WholePicture;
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
            case Key.Plus or Key.Equal or Key.KpAdd:
                _wipe.Zoom(PictureWipe.ZoomStep);
                break;
            case Key.Minus or Key.KpSubtract:
                _wipe.Zoom(1 / PictureWipe.ZoomStep);
                break;
            case Key.Key0 or Key.Kp0:
                _wipe.Fit();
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
        _name.Text = Path.GetFileNameWithoutExtension(picture.Path) + (_shownPass != WholePicture ? ". Drag across it or hold C to compare it with the image. Scroll to zoom."
            : picture.Render is null ? ". Scroll to zoom."
            : ". Drag across it or hold C to compare it with the render. Scroll to zoom.");
        FillStrip();
        _ = LoadAsync(picture);
    }

    private void ShowPasses()
    {
        _pass.Visible = _passes.Count > 0;
        _pass.Show([new Choice(WholePicture, "Image"), .. _passes.Select(name => new Choice(name, name))], _shownPass, string.Empty);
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
        var wanted = _shownPass;
        var (passes, pass) = await ReadPassAsync(picture.Passes, wanted);
        var images = await Task.WhenAll(
            pass is not null ? Task.FromResult<Image?>(pass) : ReadAsync(picture.Path, LargestShown),
            pass is not null ? ReadAsync(picture.Before, LargestShown) : picture.Render is { } render ? ReadAsync(render, LargestShown) : Task.FromResult<Image?>(null));
        if (IsInstanceValid(this) && Visible && load == _loads)
        {
            _passes = passes;
            _shownPass = pass is null ? WholePicture : wanted;
            ShowPasses();
            _wipe.Show(Textured(images[0]), Textured(images[1]));
        }

        foreach (var image in images)
        {
            image?.Dispose();
        }

        static ImageTexture? Textured(Image? image) => image is null ? null : ImageTexture.CreateFromImage(image);
    }

    /// <summary>The names of the passes beside a picture, and one of them to look at.</summary>
    private static Task<(IReadOnlyList<string> Passes, Image? Shown)> ReadPassAsync(string path, string pass) => Task.Run<(IReadOnlyList<string>, Image?)>(() =>
    {
        try
        {
            using var file = File.OpenRead(path);
            var picture = ExrFile.Read(file);
            if (PassPictures.Draw(file, picture, pass) is not { } pixels)
            {
                return (PassPictures.Of(picture), null);
            }

            var image = Image.CreateFromData(picture.Width, picture.Height, false, Image.Format.Rgb8, pixels);
            image.GenerateMipmaps();
            return (PassPictures.Of(picture), image);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ExrException)
        {
            // Most images have none.
            return ([], null);
        }
    });

    internal static Task<Image?> ReadAsync(string path, int edge) => Task.Run(() =>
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
