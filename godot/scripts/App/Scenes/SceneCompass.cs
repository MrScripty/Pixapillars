using Godot;
using Pixapillars.Scenes;
using Pixapillars.Ui;

namespace Pixapillars.App;

/// <summary>Shows which way the axes point. Dragging it turns the camera, and an end of an axis looks from there.</summary>
public sealed partial class SceneCompass : Control
{
    public const float Diameter = 84;
    private const float Arm = 29;
    private const float Ball = 9;
    private const float DragStart = 3;
    private readonly SceneFinder _finder;
    private (Axis, bool)? _hovered;
    private bool _pressed;
    private bool _dragging;
    private float _pulled;

    public SceneCompass(SceneFinder finder)
    {
        _finder = finder;
        Size = CustomMinimumSize = new Vector2(Diameter, Diameter);
        TooltipText = "Drag to turn the camera, click an axis to look from there";
        AccessibilityName = "Direction of the camera";
        MouseExited += () =>
        {
            _hovered = null;
            QueueRedraw();
        };
    }

    /// <summary>The camera is turned by a distance on the screen.</summary>
    public event Action<Vector2>? Turned;

    /// <summary>The user wants to look from one end of an axis, the far one when the second is true.</summary>
    public event Action<Axis, bool>? Chosen;

    public override void _GuiInput(InputEvent @event)
    {
        switch (@event)
        {
            case InputEventMouseButton { ButtonIndex: MouseButton.Left, Pressed: true }:
                (_pressed, _dragging, _pulled) = (true, false, 0);
                break;
            case InputEventMouseButton { ButtonIndex: MouseButton.Left } release when _pressed:
                _pressed = false;
                if (!_dragging && EndAt(release.Position) is { } end)
                {
                    Chosen?.Invoke(end.Axis, end.IsFar);
                }

                break;
            case InputEventMouseMotion motion when _pressed:
                _pulled += motion.Relative.Length();
                if (_dragging |= _pulled > DragStart)
                {
                    Turned?.Invoke(motion.Relative);
                }

                break;
            case InputEventMouseMotion motion:
                _hovered = EndAt(motion.Position);
                QueueRedraw();
                return;
            default:
                return;
        }

        QueueRedraw();
        AcceptEvent();
    }

    public override void _Draw()
    {
        var middle = Size / 2;
        if (_hovered is not null || _dragging)
        {
            DrawCircle(middle, Diameter / 2, new Color(0, 0, 0, 0.22f), antialiased: true);
        }

        foreach (var (axis, isFar, place, _) in Ends().OrderBy(end => end.Depth))
        {
            var color = SceneHandles.ColorOf(axis);
            var isHovered = _hovered == (axis, isFar);
            if (isFar)
            {
                DrawCircle(place, Ball - 2, color.Darkened(0.45f) with { A = 0.75f }, antialiased: true);
                DrawArc(place, Ball - 2, 0, MathF.Tau, 24, isHovered ? Colors.White : color, 1.5f, antialiased: true);
            }
            else
            {
                DrawLine(middle, place, new Color(0, 0, 0, 0.3f), 4, antialiased: true);
                DrawLine(middle, place, color, 2, antialiased: true);
                DrawCircle(place, Ball, isHovered ? color.Lightened(0.45f) : color, antialiased: true);
                var letter = axis.ToString();
                var width = Fonts.Strong.GetStringSize(letter, fontSize: 12).X;
                this.DrawText(letter, place.X - (width / 2), width + 2, Fonts.Strong, 12, new Color("151515"), place.Y);
            }
        }
    }

    private (Axis Axis, bool IsFar)? EndAt(Vector2 point) => Ends()
        .Where(end => end.Place.DistanceTo(point) <= Ball + 2)
        .OrderByDescending(end => end.Depth)
        .Select(end => ((Axis, bool)?)(end.Axis, end.IsFar))
        .FirstOrDefault();

    private IEnumerable<(Axis Axis, bool IsFar, Vector2 Place, float Depth)> Ends()
    {
        var camera = _finder.Camera;
        foreach (var axis in Enum.GetValues<Axis>())
        {
            foreach (var isFar in new[] { false, true })
            {
                var way = SceneFinder.Direction(axis) * (isFar ? -1 : 1);
                yield return (axis, isFar, (Size / 2) + (new Vector2(way.Dot(camera.X), -way.Dot(camera.Y)) * Arm), way.Dot(camera.Z));
            }
        }
    }
}
