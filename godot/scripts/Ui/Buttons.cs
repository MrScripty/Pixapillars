using Godot;

namespace Pixapillars.Ui;

public enum ButtonKind
{
    /// <summary>The one main action.</summary>
    Primary,
    Filled,
    Quiet,
    Danger,
}

/// <summary>A button whose colours ease between states instead of switching.</summary>
public partial class UiButton : Button
{
    private readonly StyleBoxFlat _box = Boxes.Round(Colors.Transparent, 9);
    private readonly float _height;
    private string _label;
    private string? _icon;
    private float _hover;
    private float _press;
    private float _focus;
    private float _enabled = 1;

    public UiButton(string label, string? icon = null, ButtonKind kind = ButtonKind.Filled, int height = 36)
    {
        _label = label;
        _icon = icon;
        Kind = kind;
        _height = height;
        MouseDefaultCursorShape = CursorShape.PointingHand;
        AccessibilityName = label;
        Reserve();
    }

    /// <summary>An icon alone; its meaning is in the tooltip and accessible name.</summary>
    public static UiButton OfIcon(string icon, string meaning, ButtonKind kind = ButtonKind.Quiet) =>
        new(string.Empty, icon, kind) { TooltipText = meaning, AccessibilityName = meaning };

    public ButtonKind Kind { get; private set; }

    public Color? IconColor { get; set; }

    public void Show(string label, string? icon, ButtonKind kind)
    {
        if ((_label, _icon, Kind) == (label, icon, kind))
        {
            return;
        }

        (_label, _icon, Kind) = (label, icon, kind);
        if (label.Length > 0)
        {
            AccessibilityName = label;
        }

        Reserve();
        QueueRedraw();
    }

    public override void _Process(double delta)
    {
        var before = (_hover, _press, _focus, _enabled);
        _hover = Motion.Approach(_hover, !Disabled && IsHovered() ? 1 : 0, delta, Motion.Quick);
        _press = Motion.Approach(_press, !Disabled && ButtonPressed && !ToggleMode ? 1 : 0, delta, Motion.Quick * 1.5f);
        _focus = Motion.Approach(_focus, HasFocus(true) ? 1 : 0, delta, Motion.Quick);
        _enabled = Motion.Approach(_enabled, Disabled ? 0 : 1, delta, Motion.Quick);
        if (before != (_hover, _press, _focus, _enabled))
        {
            QueueRedraw();
        }
    }

    public override void _Draw()
    {
        var (background, text) = Kind switch
        {
            ButtonKind.Primary => (Palette.Safelight.Lerp(Colors.White, _hover * 0.22f), Palette.OnSafelight),
            ButtonKind.Filled => (Palette.Raised.Lerp(Palette.Lifted, _hover), Palette.Text),
            ButtonKind.Danger => (Palette.Raised.Lerp(Palette.Danger, _hover * 0.25f), Palette.Danger),
            _ => (Palette.Lifted with { A = _hover * 0.8f }, Palette.Muted.Lerp(Palette.Text, _hover)),
        };
        if (Kind == ButtonKind.Primary)
        {
            background = Palette.Raised.Lerp(background, _enabled);
            text = Palette.Faint.Lerp(text, _enabled);
        }
        else
        {
            text.A *= Mathf.Lerp(0.45f, 1, _enabled);
        }

        _box.BgColor = background.Darkened(_press * 0.12f);
        var inset = _press;
        DrawStyleBox(_box, new Rect2(inset, inset, Size.X - (2 * inset), Size.Y - (2 * inset)));

        var iconColor = IconColor ?? text;
        if (_label.Length == 0)
        {
            this.DrawIcon(_icon!, Size / 2, 20, iconColor);
        }
        else
        {
            var width = Fonts.Medium.GetStringSize(_label, fontSize: FontSize).X;
            var start = (Size.X - width - (_icon is null ? 0 : 24)) / 2;
            if (_icon is not null)
            {
                this.DrawIcon(_icon, new Vector2(start + 8, Size.Y / 2), 18, iconColor);
                start += 24;
            }

            this.DrawText(_label, start, width + 2, Fonts.Medium, FontSize, text);
        }

        this.DrawFocusRing(_focus, 9);
    }

    private int FontSize => _height >= 44 ? 16 : 14;

    /// <summary>Godot's Button sizes itself from its own text, which stays empty here.</summary>
    private void Reserve() => CustomMinimumSize = _label.Length == 0
        ? new Vector2(_height, _height)
        : new Vector2(
            MathF.Ceiling(Fonts.Medium.GetStringSize(_label, fontSize: FontSize).X) + 28 + (_icon is null ? 0 : 24),
            _height);
}

public static class TextDrawing
{
    /// <summary>Draws one vertically centred line, shortened with an ellipsis when it doesn't fit.</summary>
    public static void DrawText(this Control control, string text, float x, float width, Font font, int size, Color color, float? centerY = null)
    {
        if (width <= 0 || text.Length == 0)
        {
            return;
        }

        using var line = new TextLine { Width = width, TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis };
        line.AddString(text, font, size);
        var y = (centerY ?? (control.Size.Y / 2)) - (line.GetSize().Y / 2);
        line.Draw(control.GetCanvasItem(), new Vector2(x, MathF.Round(y)), color);
    }
}

/// <summary>A row of choices with one highlight that slides to the chosen one.</summary>
public partial class Segmented : Control
{
    private const float Height = 34;
    private readonly StyleBoxFlat _track = Boxes.Round(Palette.Raised, 9);
    private readonly StyleBoxFlat _thumb = Boxes.Round(Palette.Lifted.Lightened(0.12f), 7);
    private readonly Segment[] _segments;
    private Rect2 _thumbRect;
    private int _selected = -1;

    public Segmented(string meaning, params (string Label, string? Tooltip)[] choices)
        : this(meaning, choices, null)
    {
    }

    public Segmented(string meaning, (string Label, string? Tooltip)[] choices, Action<Control, int, Color>? glyph)
    {
        CustomMinimumSize = new Vector2(0, glyph is null ? Height : 50);
        AccessibilityName = meaning;
        _segments = choices.Select((choice, index) => new Segment(choice.Label, glyph is null ? null : (control, color) => glyph(control, index, color))
        {
            TooltipText = choice.Tooltip ?? string.Empty,
            AccessibilityName = $"{meaning}: {choice.Tooltip ?? choice.Label}",
        }).ToArray();
        for (var index = 0; index < _segments.Length; index++)
        {
            var chosen = index;
            _segments[index].Pressed += () =>
            {
                Selected = chosen;
                Chosen?.Invoke(chosen);
            };
            AddChild(_segments[index]);
        }

        Resized += Arrange;
    }

    /// <summary>Raised when the user picks a choice, not when the code sets one.</summary>
    public event Action<int>? Chosen;

    /// <summary>The highlighted choice, or -1 when none matches.</summary>
    public int Selected
    {
        get => _selected;
        set
        {
            if (_selected == value)
            {
                return;
            }

            var appearing = _selected < 0;
            _selected = value;
            for (var index = 0; index < _segments.Length; index++)
            {
                _segments[index].Active = index == value;
            }

            if (appearing)
            {
                _thumbRect = Target;
            }

            QueueRedraw();
        }
    }

    private Rect2 Target => _selected < 0 ? default : new Rect2(_segments[_selected].Position, _segments[_selected].Size).Grow(-3);

    public override Vector2 _GetMinimumSize() => new(_segments.Sum(segment => segment.NaturalWidth), CustomMinimumSize.Y);

    public override void _Process(double delta)
    {
        if (_selected >= 0 && _thumbRect != Target)
        {
            _thumbRect = Motion.Approach(_thumbRect, Target, delta, Motion.Smooth * 1.4f);
            QueueRedraw();
        }
    }

    public override void _Draw()
    {
        DrawStyleBox(_track, new Rect2(Vector2.Zero, Size));
        if (_selected >= 0)
        {
            DrawStyleBox(_thumb, _thumbRect);
        }
    }

    private void Arrange()
    {
        // Spare width is shared evenly, so longer labels keep their room.
        var spare = Math.Max(0, Size.X - _segments.Sum(segment => segment.NaturalWidth)) / _segments.Length;
        var x = 0f;
        foreach (var segment in _segments)
        {
            segment.Position = new Vector2(x, 0);
            segment.Size = new Vector2(segment.NaturalWidth + spare, Size.Y);
            x += segment.Size.X;
        }

        _thumbRect = Target;
        QueueRedraw();
    }

    private sealed partial class Segment(string label, Action<Control, Color>? glyph) : Button
    {
        private float _hover;
        private float _active;
        private float _focus;

        public bool Active { get; set; }

        public float NaturalWidth => glyph is not null
            ? 38
            : MathF.Ceiling(Fonts.Medium.GetStringSize(label, fontSize: 13).X) + 18;

        public override void _Ready() => MouseDefaultCursorShape = CursorShape.PointingHand;

        public override void _Process(double delta)
        {
            var before = (_hover, _active, _focus);
            _hover = Motion.Approach(_hover, IsHovered() ? 1 : 0, delta, Motion.Quick);
            _active = Motion.Approach(_active, Active ? 1 : 0, delta, Motion.Quick);
            _focus = Motion.Approach(_focus, HasFocus(true) ? 1 : 0, delta, Motion.Quick);
            if (before != (_hover, _active, _focus))
            {
                QueueRedraw();
            }
        }

        public override void _Draw()
        {
            var color = Palette.Muted.Lerp(Palette.Text, Math.Max(_hover, _active));
            var width = Fonts.Medium.GetStringSize(label, fontSize: 13).X;
            if (glyph is null)
            {
                this.DrawText(label, (Size.X - width) / 2, width + 2, Fonts.Medium, 13, color);
            }
            else
            {
                glyph(this, color);
                width = Fonts.Medium.GetStringSize(label, fontSize: 11).X;
                this.DrawText(label, (Size.X - width) / 2, width + 2, Fonts.Medium, 11, color, Size.Y - 12);
            }

            this.DrawFocusRing(_focus, 9);
        }
    }
}
