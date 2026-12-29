using System.Globalization;
using Godot;

namespace Pixapillars.Ui;

/// <summary>
/// A number the user can type, or change by dragging sideways on it. Shift
/// makes a drag finer, Ctrl moves in steps, and Escape or the right button
/// takes it back. Invalid text returns to the last good value.
/// </summary>
public partial class NumberField : LineEdit
{
    private const float DragStart = 3;
    private const double Finer = 0.1;
    private const int PixelsPerStep = 10;
    private readonly int _decimals;
    private double _value;
    private bool _pressed;
    private bool _justFocused;
    private double _from;
    private double _pulled;
    private Vector2 _pressedAt;

    public NumberField(string meaning, int decimals = 0, float width = 72)
    {
        _decimals = decimals;
        CustomMinimumSize = new Vector2(width, 34);
        AccessibilityName = meaning;
        Alignment = HorizontalAlignment.Right;
        SelectAllOnFocus = true;
        ContextMenuEnabled = false;
        MouseDefaultCursorShape = CursorShape.Hsize;
        PerPixel = Math.Pow(10, -decimals);
        TooltipText = "Drag to change it, click to type";
        TextSubmitted += _ => ReleaseFocus();
        FocusExited += Commit;
        FocusEntered += () =>
        {
            _justFocused = true;
            Callable.From(() => _justFocused = false).CallDeferred();
        };

        // The press that gives the focus counts as handled by then, so only the signal still tells of it.
        GuiInput += Handle;
        EditingToggled += editing => MouseDefaultCursorShape = editing ? CursorShape.Ibeam : CursorShape.Hsize;
    }

    /// <summary>Raised with the typed or dragged number; the owner decides what it becomes and sets Value.</summary>
    public event Action<double>? Entered;

    /// <summary>A drag begins.</summary>
    public event Action? DragStarted;

    /// <summary>A drag has ended. When it was taken back, the number from before was entered again.</summary>
    public event Action<bool>? DragEnded;

    public bool IsDragging { get; private set; }

    /// <summary>How much a drag changes the number for each pixel.</summary>
    public double PerPixel { get; set; }

    /// <summary>What a drag stays within. Typing isn't held to it.</summary>
    public (double Low, double High) DragRange { get; set; } = (double.MinValue, double.MaxValue);

    public double Value
    {
        get => _value;
        set
        {
            _value = value;
            if (!IsEditing())
            {
                Text = Format(value);
            }
        }
    }

    public override void _Notification(int what)
    {
        // A hidden field gets no more events, and would keep the pointer.
        if ((what == NotificationVisibilityChanged || what == NotificationExitTree || what == NotificationApplicationFocusOut) && _pressed)
        {
            Drop(cancel: false);
        }
    }

    private void Handle(InputEvent @event)
    {
        switch (@event)
        {
            case not null when @event.IsActionPressed("ui_cancel"):
                if (_pressed)
                {
                    Drop(cancel: true);
                }

                Text = Format(_value);
                ReleaseFocus();
                break;
            case InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left } press when Editable && (_justFocused || !IsEditing()):
                // The press that gives the focus has already begun to edit. That waits until it turns out to be a click.
                Unedit();
                (_pressed, _from, _pulled, _pressedAt) = (true, _value, 0, press.Position);
                break;
            case InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Right } when _pressed:
                Drop(cancel: true);
                break;
            case InputEventMouseMotion motion when _pressed:
                Drag(motion);
                break;
            case InputEventMouseButton { Pressed: false, ButtonIndex: MouseButton.Left } when _pressed:
                var typed = !IsDragging;
                Drop(cancel: false);
                if (typed)
                {
                    Edit();
                    SelectAll();
                }

                break;
            default:
                return;
        }

        AcceptEvent();
    }

    private void Drag(InputEventMouseMotion motion)
    {
        _pulled += motion.Relative.X * (IsDragging && motion.ShiftPressed ? Finer : 1);
        if (!IsDragging)
        {
            if (Math.Abs(_pulled) < DragStart)
            {
                return;
            }

            // Without a visible pointer there is no edge of the screen to stop at.
            (IsDragging, _pulled) = (true, 0);
            Input.MouseMode = Input.MouseModeEnum.Captured;
            DragStarted?.Invoke();
            return;
        }

        // A number typed beyond the range may stay there, but not go further.
        var next = _from + (_pulled * PerPixel);
        next = motion.CtrlPressed ? Math.Round(next / (PerPixel * PixelsPerStep)) * PerPixel * PixelsPerStep : next;
        Entered?.Invoke(Math.Clamp(next, Math.Min(DragRange.Low, _from), Math.Max(DragRange.High, _from)));
    }

    private void Drop(bool cancel)
    {
        _pressed = false;
        if (!IsDragging)
        {
            return;
        }

        Input.MouseMode = Input.MouseModeEnum.Visible;
        if (IsInsideTree())
        {
            WarpMouse(_pressedAt);
        }

        if (cancel)
        {
            Entered?.Invoke(_from);
        }

        IsDragging = false;
        Deselect();
        DragEnded?.Invoke(cancel);
        ReleaseFocus();
    }

    /// <summary>Adding zero turns a negative zero into an ordinary one.</summary>
    private string Format(double value) => (Math.Round(value, _decimals) + 0.0).ToString(CultureInfo.CurrentCulture);

    private void Commit()
    {
        if (double.TryParse(Text, NumberStyles.Float, CultureInfo.CurrentCulture, out var typed)
            && double.IsFinite(typed)
            && Text != Format(_value))
        {
            Entered?.Invoke(typed);
        }

        Text = Format(_value);
    }
}

/// <summary>A labelled slider with a number that can be typed beyond the slider's comfortable range.</summary>
public partial class ValueSlider : VBoxContainer
{
    private readonly Track _track;
    private readonly NumberField _field;
    private readonly UiButton _reset = UiButton.OfIcon("undo", "Reset");
    private bool _updating;

    public ValueSlider(string label, string help, double minimum, double maximum, double step, int decimals)
    {
        this.Gap(2);
        _field = new NumberField(label, decimals, 64);
        _track = new Track { MinValue = minimum, MaxValue = maximum, Step = step, AccessibilityName = label };
        var name = Layouts.Text(label, 14, Palette.Muted).Grow();
        name.TooltipText = help;
        name.MouseFilter = MouseFilterEnum.Stop;
        _reset.CustomMinimumSize = new Vector2(28, 28);
        _reset.SizeFlagsVertical = SizeFlags.ShrinkCenter;
        _reset.TooltipText = _reset.AccessibilityName = $"Reset {label.ToLowerInvariant()}";
        _reset.Visible = false;
        _reset.Pressed += () => Cleared?.Invoke();
        this.With(new HBoxContainer().With(name, _reset, _field), _track);
        _track.ValueChanged += value =>
        {
            if (!_updating)
            {
                Changed?.Invoke(value);
            }
        };
        _track.DragEnded += _ => Settled?.Invoke();
        _field.PerPixel = (maximum - minimum) / 300;
        _field.DragRange = (minimum, maximum);
        _field.Entered += value => Changed?.Invoke(value);
        _field.DragEnded += _ => Settled?.Invoke();
    }

    public event Action<double>? Changed;

    /// <summary>The user wants the value it has when nothing is set.</summary>
    public event Action? Cleared;

    /// <summary>The handle was let go.</summary>
    public event Action? Settled;

    /// <summary>Whether something is set here that can be reset.</summary>
    public bool CanReset
    {
        set => _reset.Visible = value;
    }

    public double Value
    {
        get => _field.Value;
        set
        {
            _updating = true;
            _track.Value = value;
            _updating = false;
            _field.Value = value;
        }
    }

    /// <summary>The slider itself, drawn by hand so the handle can respond to the pointer.</summary>
    public sealed partial class Track : HSlider
    {
        private const float Handle = 18;
        private readonly StyleBoxFlat _rail = Boxes.Round(Palette.Raised, 2);
        private readonly StyleBoxFlat _filled = Boxes.Round(Palette.Muted, 2);
        private float _active;
        private float _focus;
        private bool _held;

        public Track()
        {
            CustomMinimumSize = new Vector2(80, 24);
            MouseDefaultCursorShape = CursorShape.PointingHand;
            DragStarted += () => _held = true;
            DragEnded += _ => _held = false;
            ValueChanged += _ => QueueRedraw();

            // The panel scrolls with the wheel; a slider under the pointer must not change by accident.
            Scrollable = false;
        }

        public override void _Process(double delta)
        {
            var before = (_active, _focus);
            var hovered = _held || GetViewport().GuiGetHoveredControl() == this;
            _active = Motion.Approach(_active, hovered ? 1 : 0, delta, Motion.Quick);
            _focus = Motion.Approach(_focus, HasFocus(true) ? 1 : 0, delta, Motion.Quick);
            if (before != (_active, _focus))
            {
                QueueRedraw();
            }
        }

        public override void _Draw()
        {
            var y = Size.Y / 2;
            var x = (float)(Ratio * (Size.X - Handle)) + (Handle / 2);
            DrawStyleBox(_rail, new Rect2(0, y - 2, Size.X, 4));
            DrawStyleBox(_filled, new Rect2(0, y - 2, x, 4));
            DrawCircle(new Vector2(x, y), 6.5f + (_active * 1.5f), Palette.Text, filled: true, antialiased: true);
            if (_focus > 0.01f)
            {
                DrawArc(new Vector2(x, y), 11, 0, Mathf.Tau, 40, Palette.Safelight with { A = _focus }, 2, antialiased: true);
            }
        }
    }
}

public sealed record Choice(string Value, string Label, string? Detail = null, bool Enabled = true, string? Section = null);

/// <summary>A field that opens a list of choices.</summary>
public partial class Dropdown : Button
{
    private const float WidestList = 360;
    private readonly StyleBoxFlat _box = Boxes.Round(Palette.Raised, 9);
    private readonly PopoverLayer _layer;
    private IReadOnlyList<Choice> _choices = [];
    private string? _value;
    private string _placeholder = string.Empty;
    private float _hover;
    private float _focus;
    private float _open;

    public Dropdown(PopoverLayer layer, string meaning)
    {
        _layer = layer;
        AccessibilityName = meaning;
        CustomMinimumSize = new Vector2(0, 38);
        MouseDefaultCursorShape = CursorShape.PointingHand;
        Pressed += Open;
    }

    public event Action<string>? Chosen;

    public void Show(IReadOnlyList<Choice> choices, string? value, string placeholder)
    {
        (_choices, _value, _placeholder) = (choices, value, placeholder);
        TooltipText = string.Empty;
        QueueRedraw();
    }

    public override void _Process(double delta)
    {
        var before = (_hover, _focus, _open);
        _hover = Motion.Approach(_hover, !Disabled && IsHovered() ? 1 : 0, delta, Motion.Quick);
        _focus = Motion.Approach(_focus, HasFocus(true) ? 1 : 0, delta, Motion.Quick);
        _open = Motion.Approach(_open, _layer.IsOpenFor(this) ? 1 : 0, delta, Motion.Smooth);
        if (before != (_hover, _focus, _open))
        {
            QueueRedraw();
        }
    }

    public override void _Draw()
    {
        _box.BgColor = Palette.Raised.Lerp(Palette.Lifted, _hover * 0.6f);
        DrawStyleBox(_box, new Rect2(Vector2.Zero, Size));
        var chosen = _choices.FirstOrDefault(choice => choice.Value == _value);
        this.DrawText(chosen?.Label ?? _placeholder, 12, Size.X - 44, Fonts.Regular, 14, chosen is null ? Palette.Muted : Palette.Text);

        var center = new Vector2(Size.X - 19, Size.Y / 2);
        DrawSetTransform(center, _open * Mathf.Pi);
        this.DrawIcon("chevron", Vector2.Zero, 18, Palette.Muted);
        DrawSetTransform(Vector2.Zero);
        this.DrawFocusRing(_focus, 9);
    }

    private void Open()
    {
        var list = new VBoxContainer().Gap(1);
        string? section = null;
        MenuRow? current = null;
        foreach (var choice in _choices)
        {
            if (choice.Section is not null && choice.Section != section)
            {
                section = choice.Section;
                list.AddChild(Layouts.Pad(Layouts.Text(section, 12, Palette.Muted), 10, 8, 10, 4));
            }

            var row = new MenuRow(choice, choice.Value == _value);
            row.Pressed += () =>
            {
                _layer.Close();
                Chosen?.Invoke(choice.Value);
            };
            list.AddChild(row);
            if (choice.Value == _value)
            {
                current = row;
            }
        }

        // The rows need room beside their text for the check mark and the edges of the list.
        var widest = _choices.Max(choice => Math.Max(
            Fonts.Medium.GetStringSize(choice.Label, fontSize: 14).X,
            choice.Detail is null ? 0 : Fonts.Regular.GetStringSize(choice.Detail, fontSize: 12).X));
        _layer.Open(this, list, current, Math.Clamp(MathF.Ceiling(widest) + 58, Size.X, Math.Max(Size.X, WidestList)));
    }
}

/// <summary>Shows one floating list at a time above everything else.</summary>
public partial class PopoverLayer : Control
{
    private const float MaxListHeight = 340;
    private readonly PanelContainer _panel = new();
    private readonly ScrollContainer _scroll = new() { HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
    private Control? _anchor;
    private Control? _content;
    private float _width;
    private float _wanted;
    private float _most;
    private float _shown;
    private bool _above;

    public PopoverLayer()
    {
        Visible = false;
        var box = Boxes.Round(Palette.Raised, 11, 6, 6);
        box.ShadowColor = new Color(0, 0, 0, 0.45f);
        box.ShadowSize = 18;
        box.ShadowOffset = new Vector2(0, 6);
        _panel.AddThemeStyleboxOverride("panel", box);
        _panel.AddChild(_scroll);
        AddChild(_panel);
    }

    public bool IsOpen => _anchor is not null;

    public bool IsOpenFor(Control anchor) => _anchor == anchor;

    /// <summary>Shows content next to its anchor, as wide as that unless a width is given.</summary>
    /// <param name="most">How high it can be before it scrolls.</param>
    public void Open(Control anchor, Control content, Control? focus, float? width = null, float most = MaxListHeight)
    {
        _most = most;
        foreach (var old in _scroll.GetChildren())
        {
            _scroll.RemoveChild(old);
            old.QueueFree();
        }

        _anchor = anchor;
        _scroll.AddChild(content.Grow());
        Visible = true;
        MouseFilter = MouseFilterEnum.Stop;
        MouseBehaviorRecursive = MouseBehaviorRecursiveEnum.Inherited;
        _content = content;
        _width = width ?? anchor.Size.X;
        _wanted = -1;
        Fit();
        _shown = Motion.Reduced ? 1 : 0;
        Apply();
        _scroll.ScrollVertical = 0;
        (focus ?? content.GetChildren().OfType<Button>().FirstOrDefault(button => !button.Disabled))?.GrabFocus(true);
        if (focus is not null)
        {
            // Once its rows have their places.
            Callable.From(() =>
            {
                if (IsInstanceValid(focus) && _scroll.IsAncestorOf(focus))
                {
                    _scroll.EnsureControlVisible(focus);
                }
            }).CallDeferred();
        }
    }

    /// <summary>
    /// Sizes and places the panel for its content, which can grow while it is
    /// open and only knows the height of its text once it has a width.
    /// </summary>
    private void Fit()
    {
        var wanted = Math.Min(_most, _content!.GetCombinedMinimumSize().Y);
        if (wanted == _wanted || !IsInstanceValid(_anchor))
        {
            return;
        }

        _wanted = wanted;
        var place = _anchor!.GetGlobalRect();
        var below = Size.Y - place.End.Y - 20;
        _above = below < wanted + 12 && place.Position.Y > below;
        var height = Math.Min(wanted, (_above ? place.Position.Y - 20 : below) - 12);
        _scroll.CustomMinimumSize = new Vector2(_width - 12, height);
        _panel.ResetSize();
        _panel.Position = new Vector2(
            Math.Clamp(place.Position.X, 8, Math.Max(8, Size.X - _width - 8)),
            _above ? place.Position.Y - height - 18 : place.End.Y + 6);
        _panel.PivotOffset = new Vector2(_width / 2, _above ? height + 12 : 0);
    }

    public void Close()
    {
        if (_anchor is null)
        {
            return;
        }

        // While it fades, clicks belong to what is below.
        MouseFilter = MouseFilterEnum.Ignore;
        MouseBehaviorRecursive = MouseBehaviorRecursiveEnum.Disabled;
        var anchor = _anchor;
        _anchor = null;

        // What it was opened from can be gone by now.
        if (IsInstanceValid(anchor) && anchor.IsInsideTree())
        {
            anchor.GrabFocus(true);
        }
    }

    public override void _GuiInput(InputEvent @event)
    {
        if (@event is InputEventMouseButton { Pressed: true } button)
        {
            // Turning the wheel at the end of the list goes on to here.
            var isWheel = button.ButtonIndex is MouseButton.WheelUp or MouseButton.WheelDown or MouseButton.WheelLeft or MouseButton.WheelRight;
            if (!isWheel || !_panel.GetRect().HasPoint(button.Position))
            {
                Close();
            }

            AcceptEvent();
        }
    }

    public override void _Input(InputEvent @event)
    {
        if (_anchor is not null && @event.IsActionPressed("ui_cancel"))
        {
            Close();
            GetViewport().SetInputAsHandled();
        }
    }

    public override void _Process(double delta)
    {
        if (_anchor is not null)
        {
            Fit();
        }

        var target = _anchor is null ? 0 : 1;
        if (_shown == target)
        {
            if (target == 0)
            {
                Visible = false;
            }

            return;
        }

        _shown = Motion.Approach(_shown, target, delta, Motion.Quick);
        Apply();
    }

    private void Apply()
    {
        _panel.Modulate = new Color(1, 1, 1, _shown);
        var scale = Mathf.Lerp(0.97f, 1, _shown);
        _panel.Scale = new Vector2(scale, scale);
    }
}

/// <summary>A setting that is on or off: its name, what it does, and a switch that slides.</summary>
public partial class SwitchRow : Button
{
    private const float SwitchWidth = 38;
    private readonly StyleBoxFlat _track = Boxes.Round(Palette.Raised, 11);
    private readonly string _label;
    private float _on;
    private float _hover;
    private float _focus;

    public SwitchRow(string label, string? help = null)
    {
        _label = label;
        ToggleMode = true;
        AccessibilityName = label;
        MouseDefaultCursorShape = CursorShape.PointingHand;
        TooltipText = help ?? string.Empty;
        CustomMinimumSize = new Vector2(0, 34);
    }

    /// <summary>Whether it lies on a floating list, whose color its track would vanish in.</summary>
    public bool IsFloating { get; init; }

    public override void _Process(double delta)
    {
        var before = (_on, _hover, _focus);
        _on = Motion.Approach(_on, ButtonPressed ? 1 : 0, delta, Motion.Smooth * 1.4f);
        _hover = Motion.Approach(_hover, IsHovered() ? 1 : 0, delta, Motion.Quick);
        _focus = Motion.Approach(_focus, HasFocus(true) ? 1 : 0, delta, Motion.Quick);
        if (before != (_on, _hover, _focus))
        {
            QueueRedraw();
        }
    }

    public override void _Draw()
    {
        this.DrawText(_label, 0, Size.X - SwitchWidth - 12, Fonts.Regular, 14, Palette.Muted.Lerp(Palette.Text, Math.Max(_hover, _on)));
        var place = new Rect2(Size.X - SwitchWidth, (Size.Y - 22) / 2, SwitchWidth, 22);
        _track.BgColor = (IsFloating ? Palette.Lifted : Palette.Raised).Lerp(Palette.Lifted, _hover).Lerp(Palette.Text, _on);
        DrawStyleBox(_track, place);
        var knob = new Vector2(place.Position.X + 11 + (_on * (SwitchWidth - 22)), place.GetCenter().Y);
        DrawCircle(knob, 7.5f, Palette.Muted.Lerp(Palette.Panel, _on), filled: true, antialiased: true);
        if (_focus > 0.01f)
        {
            DrawStyleBox(Boxes.Outline(Palette.Safelight with { A = _focus }, 13, 2), place.Grow(3));
        }
    }
}
