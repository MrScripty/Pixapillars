using Godot;
using Pixapillars.Ui;

namespace Pixapillars.App;

/// <summary>Something to compare.</summary>
/// <param name="Name">What it is called.</param>
/// <param name="Load">Reads or makes its picture.</param>
public sealed record Comparable(string Name, Func<Task<Image?>> Load);

/// <summary>
/// Shows two versions of the same thing over each other, with an edge between
/// them to drag. Either side can be chosen from all versions.
/// </summary>
public sealed partial class CompareView : Control
{
    private readonly PictureWipe _wipe = new();
    private readonly Label _title = Layouts.Text(string.Empty, 16, font: Fonts.Strong);
    private readonly Label _differences = Layouts.Paragraph(string.Empty, 14);
    private readonly Label _waiting = Layouts.Text("Drawing…", 13, Palette.Muted);
    private readonly Dropdown _left;
    private readonly Dropdown _right;
    private readonly UiButton _act = new(string.Empty);
    private readonly Dictionary<int, Texture2D> _pictures = [];
    private IReadOnlyList<Comparable> _items = [];
    private Func<int, int, Task<string>>? _describe;
    private Func<int, (string Label, Action Act)?>? _action;
    private Control? _before;
    private (int Left, int Right) _sides;
    private int _loads;

    public CompareView(PopoverLayer popovers)
    {
        Visible = false;
        FocusMode = FocusModeEnum.All;
        MouseFilter = MouseFilterEnum.Stop;
        AccessibilityName = "Compare versions";
        _left = new Dropdown(popovers, "Left side") { CustomMinimumSize = new Vector2(190, 36) };
        _right = new Dropdown(popovers, "Right side") { CustomMinimumSize = new Vector2(190, 36) };
        _left.Chosen += value => Choose(int.Parse(value, System.Globalization.CultureInfo.InvariantCulture), _sides.Right);
        _right.Chosen += value => Choose(_sides.Left, int.Parse(value, System.Globalization.CultureInfo.InvariantCulture));
        var swap = UiButton.OfIcon("swap", "Swap the sides");
        swap.Pressed += () => Choose(_sides.Right, _sides.Left);
        var close = UiButton.OfIcon("close", "Close (Esc)");
        close.Pressed += Close;
        _act.Pressed += () =>
        {
            var act = _action?.Invoke(_sides.Left);
            Close();
            act?.Act();
        };
        _title.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        var hint = Layouts.Text("Drag across it, or hold C to see the left one. Scroll to zoom.", 13, Palette.Muted);
        AddChild(new ColorRect { Color = Palette.Wall, MouseFilter = MouseFilterEnum.Ignore }.Fill());
        AddChild(Layouts.Pad(
            new VBoxContainer().Gap(14).With(
                new HBoxContainer().Gap(10).With(_title.Grow(), _waiting, _left, swap, _right, _act, close),
                _wipe.Grow(vertical: true),
                new HBoxContainer().Gap(24).With(_differences.Grow(), hint)),
            24, 14, 24, 14).Fill());
    }

    public bool IsOpen => Visible;

    /// <param name="title">What is compared.</param>
    /// <param name="items">All versions, from the oldest to the newest.</param>
    /// <param name="left">The one to show at the left.</param>
    /// <param name="right">The one at the right.</param>
    /// <param name="describe">Says in words how two of them differ, or null.</param>
    /// <param name="action">What can be done with the one at the left, or null.</param>
    public void Open(
        string title, IReadOnlyList<Comparable> items, int left, int right, Func<int, int, Task<string>>? describe = null, Func<int, (string Label, Action Act)?>? action = null)
    {
        (_title.Text, _items, _describe, _action) = (title, items, describe, action);
        _before = GetViewport().GuiGetFocusOwner();
        _pictures.Clear();
        Visible = true;
        GrabFocus(true);
        _wipe.Fit();
        _wipe.Divide(0.5f);
        Choose(left, right);
    }

    public void Close()
    {
        if (Visible)
        {
            Visible = false;
            _loads++;
            _wipe.Show(null, null);
            _pictures.Clear();
            if (IsInstanceValid(_before) && _before!.IsVisibleInTree())
            {
                _before.GrabFocus(true);
            }
        }
    }

    public override void _Process(double delta) => _wipe.ShowsBefore = Visible && Input.IsKeyPressed(Key.C);

    public override void _UnhandledKeyInput(InputEvent @event)
    {
        if (!Visible || @event is not InputEventKey { Pressed: true } key)
        {
            return;
        }

        switch (key.Keycode)
        {
            case Key.Escape:
                Close();
                break;
            case Key.Plus or Key.Equal or Key.KpAdd when !key.CtrlPressed:
                _wipe.Zoom(PictureWipe.ZoomStep);
                break;
            case Key.Minus or Key.KpSubtract when !key.CtrlPressed:
                _wipe.Zoom(1 / PictureWipe.ZoomStep);
                break;
            case Key.Key0 or Key.Kp0 when !key.CtrlPressed:
                _wipe.Fit();
                break;
        }

        // Nothing below may answer to a key meanwhile.
        GetViewport().SetInputAsHandled();
    }

    private async void Choose(int left, int right)
    {
        _sides = (left, right);
        var choices = _items.Select((item, index) => new Choice(index.ToString(System.Globalization.CultureInfo.InvariantCulture), item.Name)).ToArray();
        _left.Show(choices, choices[left].Value, string.Empty);
        _right.Show(choices, choices[right].Value, string.Empty);
        var act = _action?.Invoke(left);
        _act.Visible = act is not null;
        _act.Show(act?.Label ?? string.Empty, null, ButtonKind.Filled);
        _differences.Text = string.Empty;
        var load = ++_loads;
        _waiting.Visible = true;
        try
        {
            foreach (var side in new[] { left, right }.Where(side => !_pictures.ContainsKey(side)))
            {
                using var image = await _items[side].Load();
                if (load != _loads)
                {
                    return;
                }

                if (image is not null)
                {
                    image.GenerateMipmaps();
                    _pictures[side] = ImageTexture.CreateFromImage(image);
                }
            }

            _wipe.Show(_pictures.GetValueOrDefault(right), _pictures.GetValueOrDefault(left));
            var words = _describe is null ? string.Empty : await _describe(left, right);
            if (load == _loads)
            {
                _differences.Text = _pictures.ContainsKey(left) && _pictures.ContainsKey(right) ? words : "One of the pictures couldn't be read.";
                _waiting.Visible = false;
            }
        }
        catch (OperationCanceledException)
        {
            // The app is closing.
        }
    }
}
