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
    private const string ReadingLights = "Reading the lights…";
    private readonly RenderWork _work;
    private readonly PictureWipe _wipe = new();
    private readonly HBoxContainer _tiles = new HBoxContainer().Gap(8);
    private readonly ScrollContainer _strip = new() { VerticalScrollMode = ScrollContainer.ScrollMode.Disabled, FollowFocus = true };
    private readonly Label _name = Layouts.Text(string.Empty, 14);
    private readonly Label _doing = Layouts.Text(string.Empty, 13, Palette.Muted);
    private readonly Dropdown _pass;
    private readonly UiButton _fit = new("100 %") { TooltipText = "Fit the window (0)", Visible = false };
    private readonly Dictionary<string, Texture2D> _small = [];
    private readonly Studio _studio;
    private readonly MixStage _stage;
    private readonly MixPanel _mixer;
    private readonly MarginContainer _mixerSide = new() { Visible = false };
    private readonly UiButton _mix = new("Mix lights", "lamp") { ToggleMode = true, Visible = false, TooltipText = "Change the brightness and color of each light, without rendering again" };

    /// <summary>For each file with the pictures of lights, how they are mixed, and the mix that the scene was given.</summary>
    private readonly Dictionary<string, LightMix> _mixes = [];
    private readonly Dictionary<string, LightMix> _applied = [];
    private CancellationTokenSource _mixing = new();
    private ImageTexture? _before;

    /// <summary>The file whose lights are mixed now.</summary>
    private string? _mixed;

    /// <summary>When to draw the mix with all pixels.</summary>
    private ulong? _finishAt;
    private int _index;
    private int _loads;
    private string _shownPass = WholePicture;
    private IReadOnlyList<string> _passes = [];

    public RenderView(Studio studio, RenderWork work, PopoverLayer popovers, Action<string> showFolder)
    {
        (_studio, _work) = (studio, work);
        _stage = new MixStage(studio.Grader);
        _mixer = new MixPanel(popovers);
        AddChild(_stage);
        _mix.Pressed += () => Mix(_mix.ButtonPressed);
        _mixer.Changed += Change;
        _mixer.SaveAsked += () => _ = SaveMixAsync();
        _mixer.ApplyAsked += Apply;
        studio.Grader.Changed += DrawMix;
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
        var bar = new HBoxContainer().Gap(12).With(_name.Grow(), _doing, _fit, _pass, _mix, folder, close);
        _mixerSide.AddChild(_mixer.Grow(vertical: true));
        AddChild(new ColorRect { Color = Palette.Wall, MouseFilter = MouseFilterEnum.Ignore }.Fill());
        AddChild(Layouts.Pad(new VBoxContainer().Gap(14).With(bar, new HBoxContainer().Gap(20).With(_wipe.Grow().Grow(vertical: true), _mixerSide).Grow(vertical: true), _strip), (int)Margin, 14, (int)Margin, 14).Fill());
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
            EndMix();
            _before?.Dispose();
            _before = null;
            _mix.SetPressedNoSignal(false);
            _mixerSide.Visible = false;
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

    public override void _Process(double delta)
    {
        _wipe.ShowsBefore = Visible && Input.IsKeyPressed(Key.C) && GetViewport().GuiGetFocusOwner() is not LineEdit;
        if (_finishAt is { } moment && Time.GetTicksMsec() >= moment)
        {
            _finishAt = null;
            _ = FinishMixAsync();
        }
    }

    public override void _ExitTree()
    {
        _studio.Grader.Changed -= DrawMix;
        EndMix();
    }

    /// <summary>New images are shown as they come, unless the user went back to an earlier one.</summary>
    private void Refresh()
    {
        _doing.Text = _work.Doing ?? string.Empty;
        _mixer.CanSave = _work.Doing is null;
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
        _mix.Show(_mix.ButtonPressed ? "Stop mixing" : "Mix lights", "lamp", ButtonKind.Filled);
        _name.Text = Path.GetFileNameWithoutExtension(picture.Path) + (_mix.ButtonPressed ? ". Drag across it or hold C to compare the mix with the render. Scroll to zoom." : _shownPass != WholePicture ? ". Drag across it or hold C to compare it with the image. Scroll to zoom."
            : picture.Render is null ? ". Scroll to zoom."
            : ". Drag across it or hold C to compare it with the render. Scroll to zoom.");
        if (_mixed is not null && _mixed != picture.Passes)
        {
            // What is mixed belongs to the image before, so nothing can be done with it until the lights of this one are there.
            _mixed = null;
            _mixer.Say(ReadingLights);
        }

        FillStrip();
        _ = LoadAsync(picture);
    }

    private void ShowPasses()
    {
        _pass.Visible = _passes.Count > 0 && !_mix.ButtonPressed;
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
        var (passes, pass, isMixable) = await ReadPassAsync(picture.Passes, wanted);
        var images = await Task.WhenAll(
            pass is not null ? Task.FromResult<Image?>(pass) : ReadAsync(picture.Path, LargestShown),
            pass is not null ? ReadAsync(picture.Before, LargestShown) : picture.Render is { } render ? ReadAsync(render, LargestShown) : Task.FromResult<Image?>(null));
        if (IsInstanceValid(this) && Visible && load == _loads)
        {
            _mix.Visible = isMixable;
            _passes = passes;
            _shownPass = pass is null ? WholePicture : wanted;
            _mix.SetPressedNoSignal(_mix.ButtonPressed && isMixable);
            _mixerSide.Visible = _mix.ButtonPressed;
            ShowPasses();
            if (!_mix.ButtonPressed)
            {
                EndMix();
                _wipe.Show(Textured(images[0]), Textured(images[1]));
            }
            else
            {
                // The mix is compared with the render, also while a finished version of it is chosen.
                _before = Textured(images[1] ?? images[0]);
                _ = OpenMixAsync(picture.Passes);
            }
        }

        foreach (var image in images)
        {
            image?.Dispose();
        }

        static ImageTexture? Textured(Image? image) => image is null ? null : ImageTexture.CreateFromImage(image);
    }

    private void Mix(bool mixes)
    {
        _shownPass = WholePicture;
        if (!mixes)
        {
            EndMix();
        }

        Show(_index);
    }

    private async Task OpenMixAsync(string path)
    {
        if (_mixed != path)
        {
            EndMix();
            _wipe.Show(_before, null);
            _mixer.Say(ReadingLights);
            var cancel = _mixing.Token;
            if (!await _stage.OpenAsync(path, cancel))
            {
                if (!cancel.IsCancellationRequested && IsInstanceValid(this))
                {
                    _mixer.Say("The lights of this image can't be read.");
                }

                return;
            }

            _mixed = path;
        }

        _mixer.Show(_stage.Notes!.Lights, _mixes.GetValueOrDefault(path, LightMix.Usual));
        _mixer.WasApplied = _applied.ContainsKey(path);
        DrawMix();
    }

    private void EndMix()
    {
        _mixing.Cancel();
        _mixing = new CancellationTokenSource();
        (_mixed, _finishAt) = (null, null);
        _stage.Close();
    }

    private void Change(LightMix mix)
    {
        if (_mixed is not null)
        {
            _mixes[_mixed] = mix;
            DrawMix();
        }
    }

    /// <summary>Draws the small picture at once and the whole one after a while without changes.</summary>
    private void DrawMix()
    {
        if (_mixed is null)
        {
            return;
        }

        const ulong Rest = 400;
        _mixing.Cancel();
        _mixing = new CancellationTokenSource();
        _stage.Draw(_mixes.GetValueOrDefault(_mixed, LightMix.Usual));
        _wipe.Show(_stage.Picture, _before, _stage.WholeSize);
        _finishAt = Time.GetTicksMsec() + Rest;
    }

    private async Task FinishMixAsync()
    {
        if (_mixed is { } path && await _stage.FinishAsync(_mixes.GetValueOrDefault(path, LightMix.Usual), this, _mixing.Token) is var (light, shown))
        {
            light.Dispose();
            if (_mixed == path && _finishAt is null)
            {
                shown.GenerateMipmaps();
                _wipe.Show(ImageTexture.CreateFromImage(shown), _before);
            }

            shown.Dispose();
        }
    }

    private async Task SaveMixAsync()
    {
        if (_mixed is not { } path || _stage.Notes is not { } notes || _work.Doing is not null)
        {
            return;
        }

        var from = _work.Pictures[_index];
        _mixer.CanSave = false;
        var made = await _stage.FinishAsync(_mixes.GetValueOrDefault(path, LightMix.Usual), this, CancellationToken.None);
        _mixer.CanSave = true;
        if (made is var (light, shown))
        {
            shown.Dispose();
            using (light)
            {
                if (await _work.KeepMixAsync(from, light, notes.Grade))
                {
                    _studio.Say($"The image was saved as {Path.GetFileName(_work.Pictures[^1].Path)}.");
                }
            }
        }
        else
        {
            _studio.Say("The image couldn't be saved. Try again.");
        }
    }

    private void Apply()
    {
        if (_mixed is not { } path || _stage.Notes is not { } notes)
        {
            return;
        }

        var mix = _mixes.GetValueOrDefault(path, LightMix.Usual);
        var before = _applied.GetValueOrDefault(path);
        var (count, left) = (0, (IReadOnlyList<string>)[]);
        _studio.Desk.ChangeShots(scene =>
        {
            (scene, count, left) = notes.Apply(scene, mix, before);
            return scene;
        });
        if (count > 0)
        {
            _applied[path] = mix;
            _mixer.WasApplied = true;
        }

        var done = count == 0 ? "No light of the scene was changed." : $"{Words.Count(count, "light", "lights")} of the scene {(count == 1 ? "was" : "were")} set.";
        _studio.Say(string.Join(' ', left.Prepend(done).Take(4)));
    }

    /// <summary>The names of the passes beside a picture, one of them to look at, and whether its lights can be mixed.</summary>
    private static Task<(IReadOnlyList<string> Passes, Image? Shown, bool IsMixable)> ReadPassAsync(string path, string pass) => Task.Run<(IReadOnlyList<string>, Image?, bool)>(() =>
    {
        try
        {
            using var file = File.OpenRead(path);
            var picture = ExrFile.Read(file);
            if (PassPictures.Draw(file, picture, pass) is not { } pixels)
            {
                return (PassPictures.Of(picture), null, MixStage.Find(picture) is not null);
            }

            var image = Image.CreateFromData(picture.Width, picture.Height, false, Image.Format.Rgb8, pixels);
            image.GenerateMipmaps();
            return (PassPictures.Of(picture), image, MixStage.Find(picture) is not null);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ExrException)
        {
            // Most images have none.
            return ([], null, false);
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
