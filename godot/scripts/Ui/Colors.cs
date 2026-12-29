using Godot;
using Pixapillars.Grading;

namespace Pixapillars.Ui;

/// <summary>A named color that opens a picker.</summary>
public partial class ColorField : HBoxContainer
{
    private const float SwatchWidth = 64;
    private readonly Swatch _swatch;
    private readonly UiButton _reset;

    public ColorField(PopoverLayer layer, string label)
    {
        _swatch = new Swatch(layer, label) { CustomMinimumSize = new Vector2(SwatchWidth, 30) };
        _reset = UiButton.OfIcon("undo", $"Reset {label.ToLowerInvariant()}");
        _reset.CustomMinimumSize = new Vector2(28, 28);
        _reset.SizeFlagsVertical = SizeFlags.ShrinkCenter;
        _reset.Visible = false;
        _reset.Pressed += () => Cleared?.Invoke();
        _swatch.Changed += color => Changed?.Invoke(color);
        this.With(Layouts.Text(label, 14, Palette.Muted).Grow(), _reset, _swatch);
    }

    /// <summary>Six hexadecimal digits.</summary>
    public event Action<string>? Changed;

    public event Action? Cleared;

    public bool CanReset
    {
        set => _reset.Visible = value;
    }

    public string Value
    {
        set => _swatch.Show(new Color(value));
    }
}

/// <summary>A color that opens a picker.</summary>
public partial class Swatch : Button
{
    private readonly StyleBoxFlat _box = Boxes.Round(Colors.White, 8);
    private readonly PopoverLayer _layer;

    public Swatch(PopoverLayer layer, string meaning)
    {
        _layer = layer;
        AccessibilityName = meaning;
        MouseDefaultCursorShape = CursorShape.PointingHand;
        FocusEntered += QueueRedraw;
        FocusExited += QueueRedraw;
        Pressed += Open;
    }

    /// <summary>Six hexadecimal digits.</summary>
    public event Action<string>? Changed;

    public Color Color { get; private set; } = Colors.White;

    public void Show(Color color)
    {
        Color = color;
        QueueRedraw();
    }

    public override void _Draw()
    {
        _box.BgColor = Color;
        _box.BorderColor = Palette.Lifted;
        _box.SetBorderWidthAll(1);
        DrawStyleBox(_box, new Rect2(Vector2.Zero, Size));
        this.DrawFocusRing(HasFocus(true) ? 1 : 0, 8);
    }

    private void Open()
    {
        var picker = new ColorPad(Color);
        picker.Changed += color =>
        {
            Show(new Color(color));
            Changed?.Invoke(color);
        };
        _layer.Open(this, Layouts.Pad(picker, 8, 8, 8, 8), picker.First, 252);
    }
}

/// <summary>Picks a color: a field of shades, a strip of hues and the code to type.</summary>
public partial class ColorPad : VBoxContainer
{
    private const float FieldHeight = 150;
    private readonly Shades _shades = new();
    private readonly Hues _hues = new();
    private readonly LineEdit _code = new() { AccessibilityName = "Color code", MaxLength = 7, CustomMinimumSize = new Vector2(0, 34), SelectAllOnFocus = true };
    private float _hue;
    private float _saturation;
    private float _brightness;

    public ColorPad(Color color)
    {
        color.ToHsv(out _hue, out _saturation, out _brightness);
        _code.AddThemeStyleboxOverride("normal", Boxes.Round(Palette.Panel, 9, 12, 7));
        this.Gap(10).With(_shades, _hues, _code);
        _shades.Picked += (saturation, brightness) =>
        {
            (_saturation, _brightness) = (saturation, brightness);
            Tell();
        };
        _hues.Picked += hue =>
        {
            _hue = hue;
            Tell();
        };
        _code.TextSubmitted += _ => TakeCode();
        _code.FocusExited += TakeCode;
        Refresh();
    }

    public event Action<string>? Changed;

    public Control First => _shades;

    private string Code => Color.FromHsv(_hue, _saturation, _brightness).ToHtml(false);

    private void TakeCode()
    {
        var typed = _code.Text.Trim().TrimStart('#');
        if (Pixapillars.Scenes.Sound.IsColor(typed) && typed != Code)
        {
            new Color(typed).ToHsv(out _hue, out _saturation, out _brightness);
            Changed?.Invoke(typed.ToLowerInvariant());
        }

        Refresh();
    }

    private void Tell()
    {
        Refresh();
        Changed?.Invoke(Code);
    }

    private void Refresh()
    {
        _shades.Show(_hue, _saturation, _brightness);
        _hues.Show(_hue);
        _code.Text = $"#{Code}";
    }

    private sealed partial class Shades : Control
    {
        private const float KeyStep = 0.04f;
        private float _hue;
        private Vector2 _at;

        public Shades()
        {
            CustomMinimumSize = new Vector2(0, FieldHeight);
            FocusMode = FocusModeEnum.All;
            AccessibilityName = "Shade. Arrow keys change it.";
            MouseDefaultCursorShape = CursorShape.Cross;
        }

        public event Action<float, float>? Picked;

        public void Show(float hue, float saturation, float brightness)
        {
            (_hue, _at) = (hue, new Vector2(saturation, 1 - brightness));
            QueueRedraw();
        }

        public override void _GuiInput(InputEvent @event)
        {
            var step = @event is InputEventKey { Pressed: true } key
                ? key.Keycode switch
                {
                    Key.Left => new Vector2(-KeyStep, 0),
                    Key.Right => new Vector2(KeyStep, 0),
                    Key.Up => new Vector2(0, -KeyStep),
                    Key.Down => new Vector2(0, KeyStep),
                    _ => Vector2.Zero,
                }
                : Vector2.Zero;
            var place = @event switch
            {
                InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left } press => press.Position / Size,
                InputEventMouseMotion { ButtonMask: MouseButtonMask.Left } drag => drag.Position / Size,
                _ => _at + step,
            };
            if (place != _at)
            {
                place = place.Clamp(Vector2.Zero, Vector2.One);
                Picked?.Invoke(place.X, 1 - place.Y);
                AcceptEvent();
            }
        }

        public override void _Draw()
        {
            Vector2[] corners = [Vector2.Zero, new(Size.X, 0), Size, new(0, Size.Y)];
            var full = Color.FromHsv(_hue, 1, 1);
            var clear = new Color(0, 0, 0, 0);
            DrawPolygon(corners, [Colors.White, full, full, Colors.White]);
            DrawPolygon(corners, [clear, clear, Colors.Black, Colors.Black]);
            var at = _at * Size;
            DrawArc(at, 7, 0, Mathf.Tau, 32, Colors.Black with { A = 0.5f }, 4, antialiased: true);
            DrawArc(at, 7, 0, Mathf.Tau, 32, Colors.White, 2, antialiased: true);
            this.DrawFocusRing(HasFocus(true) ? 1 : 0, 3);
        }
    }

    private sealed partial class Hues : Control
    {
        private const float KeyStep = 1 / 72f;
        private float _hue;

        public Hues()
        {
            CustomMinimumSize = new Vector2(0, 18);
            FocusMode = FocusModeEnum.All;
            AccessibilityName = "Hue. Arrow keys change it.";
            MouseDefaultCursorShape = CursorShape.PointingHand;
        }

        public event Action<float>? Picked;

        public void Show(float hue)
        {
            _hue = hue;
            QueueRedraw();
        }

        public override void _GuiInput(InputEvent @event)
        {
            float? next = @event switch
            {
                InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left } press => press.Position.X / Size.X,
                InputEventMouseMotion { ButtonMask: MouseButtonMask.Left } drag => drag.Position.X / Size.X,
                InputEventKey { Pressed: true, Keycode: Key.Left } => _hue - KeyStep,
                InputEventKey { Pressed: true, Keycode: Key.Right } => _hue + KeyStep,
                _ => null,
            };
            if (next is { } hue)
            {
                Picked?.Invoke(Math.Clamp(hue, 0, 0.9999f));
                AcceptEvent();
            }
        }

        public override void _Draw()
        {
            const int Parts = 6;
            for (var part = 0; part < Parts; part++)
            {
                float left = Size.X * part / Parts, right = Size.X * (part + 1) / Parts;
                Color from = Color.FromHsv(part / (float)Parts, 1, 1), to = Color.FromHsv((part + 1) % Parts / (float)Parts, 1, 1);
                DrawPolygon([new(left, 0), new(right, 0), new(right, Size.Y), new(left, Size.Y)], [from, to, to, from]);
            }

            var x = _hue * Size.X;
            DrawRect(new Rect2(x - 3, -2, 6, Size.Y + 4), Colors.White);
            DrawRect(new Rect2(x - 1, 0, 2, Size.Y), Color.FromHsv(_hue, 1, 1));
            this.DrawFocusRing(HasFocus(true) ? 1 : 0, 3);
        }
    }
}

/// <summary>A color wheel of a grade: drag anywhere on it to push toward a color, and the slider below for its level.</summary>
public partial class GradeWheel : VBoxContainer
{
    private readonly Disc _disc;
    private readonly ValueSlider.Track _level;
    private readonly UiButton _reset;
    private Wheel _value;
    private bool _updating;

    public GradeWheel(string label, string help)
    {
        _disc = new Disc { AccessibilityName = $"{label}: color. Arrow keys push it, Delete resets.", TooltipText = help };
        _level = new ValueSlider.Track { MinValue = -1, MaxValue = 1, Step = 0.005, AccessibilityName = $"{label}: level" };
        _reset = UiButton.OfIcon("undo", $"Reset {label.ToLowerInvariant()}");
        _reset.CustomMinimumSize = new Vector2(26, 26);
        _reset.Modulate = Colors.Transparent;
        _reset.Pressed += () => Changed?.Invoke(default);
        _disc.Moved += at => Changed?.Invoke(_value with { X = at.X, Y = at.Y });
        _disc.Settled += () => Settled?.Invoke();
        _level.DragEnded += _ => Settled?.Invoke();
        _level.ValueChanged += level =>
        {
            if (!_updating)
            {
                Changed?.Invoke(_value with { Level = (float)level });
            }
        };
        this.Gap(2).With(new HBoxContainer().With(Layouts.Text(label, 14, Palette.Muted).Grow(), _reset), _disc, _level);
    }

    public event Action<Wheel>? Changed;

    public event Action? Settled;

    public Wheel Value
    {
        set
        {
            _value = value;
            _disc.Show(new Vector2(value.X, value.Y));
            _updating = true;
            _level.Value = value.Level;
            _updating = false;

            // It keeps its room, so the wheel doesn't jump.
            _reset.Modulate = value == default ? Colors.Transparent : Colors.White;
            _reset.Disabled = value == default;
        }
    }

    private sealed partial class Disc : Control
    {
        /// <summary>Slower than the pointer, since small pushes matter.</summary>
        private const float Pull = 0.45f;
        private const float KeyStep = 0.03f;
        private readonly ColorRect _face = new() { MouseFilter = MouseFilterEnum.Ignore };
        private readonly Handle _handle = new();
        private Vector2 _at;

        public Disc()
        {
            CustomMinimumSize = new Vector2(120, 120);
            FocusMode = FocusModeEnum.All;
            MouseDefaultCursorShape = CursorShape.Cross;
            _face.Material = new ShaderMaterial { Shader = GD.Load<Shader>("res://shaders/wheel.gdshader") };
            AddChild(_face);
            AddChild(_handle.Fill());
            Resized += Arrange;
            FocusEntered += Arrange;
            FocusExited += Arrange;
        }

        public event Action<Vector2>? Moved;

        public event Action? Settled;

        private float Radius => Math.Min(Size.X, Size.Y) / 2;

        public void Show(Vector2 at)
        {
            _at = at;
            Arrange();
        }

        public override void _GuiInput(InputEvent @event)
        {
            switch (@event)
            {
                case InputEventMouseButton { DoubleClick: true, ButtonIndex: MouseButton.Left }:
                case InputEventKey { Pressed: true, Keycode: Key.Delete }:
                    Moved?.Invoke(Vector2.Zero);
                    break;
                case InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left }:
                    GrabFocus(true);
                    break;
                case InputEventMouseButton { Pressed: false, ButtonIndex: MouseButton.Left }:
                    Settled?.Invoke();
                    break;
                case InputEventMouseMotion { ButtonMask: MouseButtonMask.Left } drag:
                    Push(new Vector2(drag.Relative.X, -drag.Relative.Y) * Pull / Radius);
                    break;
                case InputEventKey { Pressed: true, Keycode: Key.Left }:
                    Push(new Vector2(-KeyStep, 0));
                    break;
                case InputEventKey { Pressed: true, Keycode: Key.Right }:
                    Push(new Vector2(KeyStep, 0));
                    break;
                case InputEventKey { Pressed: true, Keycode: Key.Up }:
                    Push(new Vector2(0, KeyStep));
                    break;
                case InputEventKey { Pressed: true, Keycode: Key.Down }:
                    Push(new Vector2(0, -KeyStep));
                    break;
                default:
                    return;
            }

            AcceptEvent();
        }

        private void Push(Vector2 by) => Moved?.Invoke((_at + by).LimitLength());

        private void Arrange()
        {
            _face.Size = Vector2.One * Radius * 2;
            _face.Position = (Size / 2) - (Vector2.One * Radius);
            _handle.At = (Size / 2) + (new Vector2(_at.X, -_at.Y) * Radius * 0.9f);
            _handle.Center = Size / 2;
            _handle.Radius = Radius;
            _handle.Focused = HasFocus(true);
            _handle.QueueRedraw();
        }
    }

    private sealed partial class Handle : Control
    {
        public Handle() => MouseFilter = MouseFilterEnum.Ignore;

        public Vector2 At { get; set; }

        public Vector2 Center { get; set; }

        public float Radius { get; set; }

        public bool Focused { get; set; }

        public override void _Draw()
        {
            DrawLine(Center, At, Palette.Text with { A = 0.35f }, 1.5f, antialiased: true);
            DrawCircle(At, 7, Palette.Wall, filled: true, antialiased: true);
            DrawArc(At, 6, 0, Mathf.Tau, 32, Palette.Text, 2, antialiased: true);
            if (Focused)
            {
                DrawArc(Center, Radius + 2, 0, Mathf.Tau, 64, Palette.Safelight, 2, antialiased: true);
            }
        }
    }
}
