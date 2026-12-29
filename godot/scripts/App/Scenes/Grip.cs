using Godot;
using Pixapillars.Ui;

namespace Pixapillars.App;

/// <summary>The upper edge, which can be dragged to give what is below it more room.</summary>
public sealed partial class Grip : Control
{
    private bool _held;

    public Grip()
    {
        CustomMinimumSize = new Vector2(0, 9);
        MouseDefaultCursorShape = CursorShape.Vsize;
    }

    public event Action<float>? Dragged;

    public override void _GuiInput(InputEvent @event)
    {
        switch (@event)
        {
            case InputEventMouseButton { ButtonIndex: MouseButton.Left } button:
                _held = button.Pressed;
                break;
            case InputEventMouseMotion motion when _held:
                Dragged?.Invoke(motion.Position.Y - (Size.Y / 2));
                break;
            default:
                return;
        }

        AcceptEvent();
    }

    public override void _Draw() => DrawStyleBox(Boxes.Round(Palette.Lifted, 1), new Rect2((Size.X / 2) - 18, 4, 36, 2));
}
