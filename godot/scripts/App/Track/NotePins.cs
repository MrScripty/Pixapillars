using Godot;
using Pixapillars.Tracking;
using Pixapillars.Ui;

namespace Pixapillars.App;

/// <summary>
/// Shows notes as pins on what lies below, and takes clicks to pin new ones.
/// Everything else the mouse does goes on to what is below.
/// </summary>
public sealed partial class NotePins : Control
{
    private const float Reach = 13;
    private (string Id, Vector2 At, bool IsHidden)[] _places = [];
    private Vector2? _draft;
    private string? _hovered;
    private (IReadOnlyList<Note> Notes, string? Selected, string? Hovered) _drawn = ([], null, null);

    public NotePins() => MouseFilter = MouseFilterEnum.Pass;

    /// <summary>The user wants a note at this place.</summary>
    public event Action<Vector2>? Placed;

    /// <summary>The user clicked a pin.</summary>
    public event Action<Note>? Chosen;

    /// <summary>The notes that may have pins here.</summary>
    public Func<IReadOnlyList<Note>> Notes { get; init; } = () => [];

    /// <summary>Where something is here, or null when it isn't. It is hidden when an object is in front of it.</summary>
    public Func<NoteAnchor, (Vector2 At, bool IsHidden)?> Locate { get; init; } = _ => null;

    public Func<string?> Selected { get; init; } = () => null;

    public Func<NoteAnchor?> Draft { get; init; } = () => null;

    /// <summary>Whether a click beside the pins makes a new one.</summary>
    public bool TakesClicks { get; set; }

    /// <summary>A rounded field in the author's color with the number of the note, or only an outline when it is resolved.</summary>
    public static void DrawBadge(CanvasItem on, Rect2 place, Note note)
    {
        var color = new Color(note.Opening.Color);
        var box = Boxes.Round(note.Resolved is null ? color : Palette.Wall, (int)(place.Size.Y / 2));
        box.BorderColor = color;
        box.SetBorderWidthAll(note.Resolved is null ? 0 : 2);
        on.DrawStyleBox(box, place);
        var text = $"{note.Number}";
        var size = Fonts.Strong.GetStringSize(text, fontSize: 13);
        on.DrawString(Fonts.Strong, new Vector2(place.GetCenter().X - (size.X / 2), place.GetCenter().Y + 4.5f), text, fontSize: 13, modulate: note.Resolved is not null ? color : color.Luminance > 0.45f ? new Color("1c1c1c") : Colors.White);
    }

    public override bool _HasPoint(Vector2 point) => new Rect2(Vector2.Zero, Size).HasPoint(point) && (TakesClicks || At(point) is not null);

    public override void _Process(double delta)
    {
        if (!IsVisibleInTree())
        {
            return;
        }

        var places = Notes().Select(note => (note.Id, Place: Locate(note.Anchor))).Where(pin => pin.Place is not null).Select(pin => (pin.Id, pin.Place!.Value.At.Round(), pin.Place.Value.IsHidden)).ToArray();
        var draft = Draft() is { } anchor ? Locate(anchor)?.At : null;
        var now = (Notes(), Selected(), _hovered);
        if (!places.SequenceEqual(_places) || draft != _draft || now != _drawn)
        {
            (_places, _draft, _drawn) = (places, draft, now);
            QueueRedraw();
        }
    }

    public override void _GuiInput(InputEvent @event)
    {
        switch (@event)
        {
            case InputEventMouseMotion motion when motion.ButtonMask == 0:
                _hovered = At(motion.Position);
                MouseDefaultCursorShape = _hovered is null ? CursorShape.Cross : CursorShape.PointingHand;
                TooltipText = _hovered is null ? string.Empty : Notes().FirstOrDefault(note => note.Id == _hovered) is { } note ? $"{note.Opening.Name}: {note.Opening.Text}" : string.Empty;
                break;
            case InputEventMouseButton { ButtonIndex: MouseButton.Left } press when press.Pressed:
                if (At(press.Position) is { } id && Notes().FirstOrDefault(other => other.Id == id) is { } chosen)
                {
                    Chosen?.Invoke(chosen);
                }
                else
                {
                    Placed?.Invoke(press.Position);
                }

                break;
            case InputEventMouseButton { ButtonIndex: MouseButton.Left }:
                break;
            default:
                return;
        }

        AcceptEvent();
    }

    public override void _Draw()
    {
        var notes = Notes().ToDictionary(note => note.Id);
        var selected = Selected();
        foreach (var (id, at, isHidden) in _places.OrderBy(place => place.Id == selected))
        {
            if (!notes.TryGetValue(id, out var note))
            {
                continue;
            }

            var width = Math.Max(24, 14 + (8 * $"{note.Number}".Length));
            var place = new Rect2(at.X - (width / 2f), at.Y - 12, width, 24);
            DrawStyleBox(Boxes.Round(id == selected ? Palette.Safelight : new Color(0, 0, 0, isHidden ? 0.25f : 0.6f), 15), place.Grow(id == selected ? 3 : 1.5f));
            if (!isHidden || id == selected || id == _hovered)
            {
                DrawBadge(this, place, note);
            }
        }

        if (_draft is { } point)
        {
            DrawCircle(point, 12, Palette.Safelight, filled: false, width: 3, antialiased: true);
            DrawCircle(point, 2.5f, Palette.Safelight, antialiased: true);
        }
    }

    private string? At(Vector2 point) => _places.Where(place => place.At.DistanceTo(point) < Reach).OrderBy(place => place.At.DistanceTo(point)).Select(place => place.Id).FirstOrDefault();
}
