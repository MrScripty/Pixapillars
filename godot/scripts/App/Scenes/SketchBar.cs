using Godot;
using Pixapillars.Ui;

namespace Pixapillars.App;

/// <summary>The pen's colors and sizes, floating over the picture while the user draws on a shot.</summary>
public sealed partial class SketchBar : PanelContainer
{
    private static readonly (string Color, string Name)[] Inks =
        [("e8402a", "Red"), ("2f7de0", "Blue"), ("ffc83d", "Yellow"), ("161616", "Black"), ("ffffff", "White")];

    private static readonly float[] Sizes = [0.004f, 0.008f, 0.02f, 0.05f];
    private readonly SceneDesk _desk;
    private readonly Ink[] _inks;
    private readonly Segmented _size = new("Size of the pen", ("Fine", null), ("Medium", null), ("Thick", null), ("Marker", null));
    private readonly UiButton _erase = new("Eraser") { TooltipText = "Takes whole strokes away. Ctrl does the same meanwhile." };
    private readonly UiButton _clear = new("Clear") { TooltipText = "Takes away everything drawn on this shot" };

    public SketchBar(SceneDesk desk)
    {
        _desk = desk;
        AddThemeStyleboxOverride("panel", Boxes.Round(Palette.Panel with { A = 0.94f }, 11, 8, 6));
        _inks = Inks.Select(ink => new Ink(ink.Color, ink.Name)).ToArray();
        foreach (var ink in _inks)
        {
            ink.Pressed += () => desk.UsePen(pen => pen with { Color = ink.Color, Erases = false });
        }

        _size.Chosen += index => desk.UsePen(pen => pen with { Size = Sizes[index] });
        _erase.Pressed += () => desk.UsePen(pen => pen with { Erases = !pen.Erases });
        _clear.Pressed += () => desk.ChangeShot((shot, _) => shot with { Sketch = [] });
        var done = new UiButton("Done") { TooltipText = "Puts the pen away (Esc)" };
        done.Pressed += () => desk.Draw(false);
        AddChild(new HBoxContainer().Gap(6).With(_inks).With(_size, _erase, _clear, done));
        desk.Changed += Refresh;
        Refresh();
    }

    private void Refresh()
    {
        Visible = _desk.IsDrawing;
        if (!Visible)
        {
            return;
        }

        foreach (var ink in _inks)
        {
            ink.IsChosen = !_desk.Pen.Erases && ink.Color == _desk.Pen.Color;
        }

        _size.Selected = Array.IndexOf(Sizes, _desk.Pen.Size);
        _erase.Show("Eraser", null, _desk.Pen.Erases ? ButtonKind.Primary : ButtonKind.Filled);
        _clear.Disabled = _desk.OpenShot!.Sketch.Count == 0;
    }

    private sealed partial class Ink : Button
    {
        private bool _isChosen;

        public Ink(string color, string name)
        {
            Color = color;
            CustomMinimumSize = new Vector2(28, 36);
            TooltipText = AccessibilityName = name;
            MouseDefaultCursorShape = CursorShape.PointingHand;
        }

        public string Color { get; }

        public bool IsChosen
        {
            set
            {
                _isChosen = value;
                QueueRedraw();
            }
        }

        public override void _Draw()
        {
            DrawCircle(Size / 2, 9, new Color(Color), filled: true, antialiased: true);
            DrawArc(Size / 2, 9, 0, Mathf.Tau, 32, Palette.Faint, 1, antialiased: true);
            if (_isChosen || HasFocus(true))
            {
                DrawArc(Size / 2, 12.5f, 0, Mathf.Tau, 32, HasFocus(true) ? Palette.Safelight : Palette.Text, 2, antialiased: true);
            }
        }

        public override void _Notification(int what)
        {
            if (what == NotificationFocusEnter || what == NotificationFocusExit)
            {
                QueueRedraw();
            }
        }
    }
}
