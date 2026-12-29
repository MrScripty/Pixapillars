using Godot;
using Pixapillars.Scenes;
using Pixapillars.Ui;

namespace Pixapillars.App;

/// <summary>One image over another, with an edge between them that follows the pointer. Both are zoomed as one.</summary>
public sealed partial class PictureWipe : Control
{
    public const float ZoomStep = 1.2f;
    private readonly PictureZoom _zoom = new();
    private Texture2D? _after;
    private Texture2D? _before;
    private Vector2? _counted;
    private float _edge;
    private bool _showsBefore;

    public PictureWipe()
    {
        TextureFilter = TextureFilterEnum.LinearWithMipmaps;
        ClipContents = true;
        Resized += Place;
    }

    /// <summary>The size of the image on the screen changed.</summary>
    public event Action? Zoomed;

    public bool IsFitting => _zoom.IsFitting;

    /// <summary>How large a pixel of the image is on the screen.</summary>
    public float PixelSize => _zoom.PixelSize;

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

    /// <summary>Puts the edge somewhere, as a part of the width.</summary>
    public void Divide(float edge)
    {
        _edge = edge;
        QueueRedraw();
    }

    /// <param name="after">The image.</param>
    /// <param name="before">What to compare it with, if there is something.</param>
    /// <param name="size">How large the image counts, when it is shown with fewer pixels for now.</param>
    public void Show(Texture2D? after, Texture2D? before, Vector2? size = null)
    {
        (_after, _before, _counted) = (after, before, size);
        Place();
    }

    public void Zoom(float factor) => Zoom(factor, Size / 2);

    public void Fit()
    {
        _zoom.Fit();
        Place();
    }

    public override void _GuiInput(InputEvent @event)
    {
        if (_after is null)
        {
            return;
        }

        const MouseButtonMask Moving = MouseButtonMask.Middle | MouseButtonMask.Right;
        switch (@event)
        {
            case InputEventMouseButton { ButtonIndex: MouseButton.WheelUp or MouseButton.WheelDown, Pressed: true } wheel:
                // Fine wheels and touchpads send parts of a step.
                var steps = wheel.Factor > 0 ? wheel.Factor : 1;
                Zoom(MathF.Pow(ZoomStep, wheel.ButtonIndex == MouseButton.WheelUp ? steps : -steps), wheel.Position);
                break;
            case InputEventMouseMotion motion when (motion.ButtonMask & (_before is null ? Moving | MouseButtonMask.Left : Moving)) != 0:
                _zoom.Move(new(motion.Relative.X, motion.Relative.Y));
                QueueRedraw();
                break;
            case InputEventMouseButton { ButtonIndex: MouseButton.Left, Pressed: true } button when _before is not null:
                Compare(button.Position.X);
                break;
            case InputEventMouseMotion motion when _before is not null && motion.ButtonMask.HasFlag(MouseButtonMask.Left):
                Compare(motion.Position.X);
                break;
            default:
                return;
        }

        AcceptEvent();
    }

    public override void _Draw()
    {
        if (_after is null)
        {
            return;
        }

        var place = new Rect2(_zoom.Position.X, _zoom.Position.Y, _zoom.Size.X, _zoom.Size.Y);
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

            // At the side of the image, the handle would be cut in half.
            const float Radius = 7;
            var handle = x >= 0 && x <= Size.X ? Math.Clamp(x, Radius, Size.X - Radius) : x;
            DrawCircle(new Vector2(handle, Size.Y / 2), Radius, Palette.Text, filled: true, antialiased: true);
        }
    }

    private void Compare(float x)
    {
        _edge = Math.Clamp((x - _zoom.Position.X) / _zoom.Size.X, 0, 1);
        QueueRedraw();
    }

    private void Zoom(float factor, Vector2 point)
    {
        _zoom.By(factor, new(point.X, point.Y));
        Place();
    }

    /// <summary>The zoom stays when another image is shown, so that the same part of both can be compared.</summary>
    private void Place()
    {
        if (_after is not null)
        {
            var picture = _counted ?? _after.GetSize();
            _zoom.Set(new(picture.X, picture.Y), new(Size.X, Size.Y));
        }

        MouseDefaultCursorShape = _before is not null ? CursorShape.Hsplit : _zoom.IsEnlarged ? CursorShape.Drag : CursorShape.Arrow;
        QueueRedraw();
        Zoomed?.Invoke();
    }
}
