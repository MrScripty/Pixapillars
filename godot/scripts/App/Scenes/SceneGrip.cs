using System.Globalization;
using Godot;
using Pixapillars.Scenes;

namespace Pixapillars.App;

/// <summary>
/// The selected objects while they are moved, turned or sized the way Blender
/// does it: the pointer steers, a key holds them to an axis, and a typed
/// number is exact. It ends with <see cref="Keep"/> or <see cref="Drop"/>,
/// and either way is at most one step to undo.
/// </summary>
public sealed class SceneGrip
{
    private const float Finer = 0.1f;
    private const float MoveStep = 0.25f;
    private const float TurnStep = 15;
    private const float SizeStep = 0.1f;
    private const float TrackballDegrees = 0.6f;
    private const float LeastReach = 8;
    private readonly SceneDesk _desk;
    private readonly SceneFinder _finder;
    private readonly bool _isCopy;
    private readonly Dictionary<string, Grabbed> _before;
    private readonly Vector3 _pivot;
    private readonly Vector3 _foot;
    private readonly Basis _own;
    private Vector2 _start;
    private Vector2 _at;
    private float _angle;
    private bool _trackball;
    private Hold _hold;
    private TypedNumber _typed;

    /// <param name="desk">Has the selected objects and takes the changes.</param>
    /// <param name="finder">Knows where things are on the canvas.</param>
    /// <param name="tool">What to do with them.</param>
    /// <param name="pointer">Where the pointer is on the canvas.</param>
    /// <param name="centerOf">The middle of an object, or null when it isn't shown.</param>
    /// <param name="isCopy">Whether they were just duplicated. The copies then stay when the move is dropped, as in Blender.</param>
    /// <param name="hold">The axis to begin with.</param>
    public SceneGrip(SceneDesk desk, SceneFinder finder, SceneTool tool, Vector2 pointer, Func<string, Vector3?> centerOf, bool isCopy = false, Hold hold = default)
    {
        (_desk, _finder, _isCopy, Tool, _hold) = (desk, finder, isCopy, tool, hold);
        (_start, _at) = (pointer, pointer);
        if (!isCopy)
        {
            desk.Begin();
        }

        _before = desk.Selected.ToDictionary(
            piece => piece.Id, piece => new Grabbed(piece.Placement, centerOf(piece.Id) ?? SceneFinder.From(piece.Placement.Position)));
        _pivot = Middle(_before.Values.Select(one => one.Center));
        _foot = Middle(_before.Values.Select(one => SceneFinder.From(one.Placement.Position)));
        _own = desk.Current is { } current ? TurnOf(current.Placement) : Basis.Identity;
        Report();
    }

    public SceneTool Tool { get; private set; }

    /// <summary>What is happening, in words.</summary>
    public string Status { get; private set; } = string.Empty;

    /// <summary>Where the pointer is, counting on beyond the edges of the canvas.</summary>
    public Vector2 Pointer => _at;

    /// <summary>What they are turned around, or null when the pointer's way to it means nothing.</summary>
    public Vector3? Pivot => Tool == SceneTool.Move || _trackball || !_typed.IsEmpty ? null : _pivot;

    /// <summary>The lines the objects are held to, through a point, each with its axis for the color.</summary>
    public (Vector3 Through, IReadOnlyList<(Axis Axis, Vector3 Direction)> Lines) Guides => (_pivot, _hold.Axis is null
        ? []
        : Enum.GetValues<Axis>().Where(_hold.Lets).Select(axis => (axis, Direction(axis))).ToArray());

    /// <summary>The axes of an object as it is turned.</summary>
    public static Basis TurnOf(Placement placement) => Basis.FromEuler(SceneFinder.From(placement.Turn) * (Mathf.Pi / 180));

    /// <summary>The middle of all given places.</summary>
    public static Vector3 Middle(IEnumerable<Vector3> places)
    {
        var all = places.ToArray();
        return all.Length == 0 ? Vector3.Zero : all.Aggregate(Vector3.Zero, (sum, place) => sum + place) / all.Length;
    }

    public void Steer(Vector2 relative, bool fine, bool steps)
    {
        var before = _at;
        _at += relative * (fine ? Finer : 1);
        if (_finder.OnCanvas(_pivot) is { } middle && before.DistanceTo(middle) > 1 && _at.DistanceTo(middle) > 1)
        {
            // Added up, so that it can go around more than once.
            _angle += (before - middle).AngleTo(_at - middle);
        }

        Apply(fine, steps);
    }

    /// <summary>Returns whether the key means something here.</summary>
    public bool Press(Key key, char character, bool shift)
    {
        switch (key)
        {
            case Key.X or Key.Y or Key.Z:
                _hold = _hold.Press(key switch { Key.X => Axis.X, Key.Y => Axis.Y, _ => Axis.Z }, shift && Tool != SceneTool.Turn);
                _trackball = false;
                break;
            case Key.G:
                Switch(SceneTool.Move);
                break;
            case Key.R:
                if (Tool == SceneTool.Turn)
                {
                    _trackball = !_trackball;
                    _hold = default;
                }

                Switch(SceneTool.Turn);
                break;
            case Key.S:
                Switch(SceneTool.Size);
                break;
            case Key.Backspace:
                _typed = _typed.Back();
                break;
            default:
                if (character is not ((>= '0' and <= '9') or '.' or ',' or '-'))
                {
                    return false;
                }

                _typed = _typed.Press(character);
                break;
        }

        Apply(fine: false, steps: false);
        return true;
    }

    public void Keep() => _desk.Settle();

    public void Drop()
    {
        if (_isCopy)
        {
            Place(one => one.Placement);
            _desk.Settle();
        }
        else
        {
            _desk.Cancel();
        }
    }

    private static float Step(float value, float step) => MathF.Round(value / step) * step;

    private void Switch(SceneTool tool)
    {
        if (tool != Tool)
        {
            (Tool, _start, _angle, _trackball, _typed) = (tool, _at, 0, false, default);
        }
    }

    private Vector3 Direction(Axis axis) => _hold.Own ? (_own * SceneFinder.Direction(axis)).Normalized() : SceneFinder.Direction(axis);

    private void Apply(bool fine, bool steps)
    {
        switch (Tool)
        {
            case SceneTool.Move:
                Move(steps ? MoveStep * (fine ? Finer : 1) : 0);
                break;
            case SceneTool.Turn:
                Turn(steps ? fine ? 1 : TurnStep : 0);
                break;
            default:
                Resize(steps ? SizeStep * (fine ? Finer : 1) : 0);
                break;
        }
    }

    private void Move(float step)
    {
        Vector3 by;
        if (_typed.Value is { } typed)
        {
            by = Direction(Enum.GetValues<Axis>().First(_hold.Lets)) * typed;
        }
        else if (_hold is { Axis: { } axis, Others: false })
        {
            var line = Direction(axis);
            var along = (_finder.AlongLine(_at, _pivot, line) ?? 0) - (_finder.AlongLine(_start, _pivot, line) ?? 0);
            by = line * (step > 0 ? Step(along, step) : along);
        }
        else
        {
            var normal = _hold.Axis is { } left ? Direction(left) : _finder.Facing;
            by = _finder.OnPlane(_at, normal, _pivot) is { } to && _finder.OnPlane(_start, normal, _pivot) is { } from ? to - from : Vector3.Zero;
            by = step > 0 ? new Vector3(Step(by.X, step), Step(by.Y, step), Step(by.Z, step)) : by;
        }

        Place(one => one.Placement with { Position = one.Placement.Position + SceneFinder.To(by) });
        Report(_hold is { Axis: not null, Others: false }
            ? $"{Number(by.Dot(Direction(_hold.Axis.Value)))}"
            : string.Join("  ", Enum.GetValues<Axis>().Where(_hold.Lets).Select(axis => $"{axis} {Number(by.Dot(Direction(axis)))}")));
    }

    private void Turn(float step)
    {
        Basis turn;
        string words;
        if (_trackball && _typed.IsEmpty)
        {
            var pulled = (_at - _start) * TrackballDegrees;
            pulled = step > 0 ? new Vector2(Step(pulled.X, step), Step(pulled.Y, step)) : pulled;
            turn = new Basis(_finder.Camera.X, Mathf.DegToRad(pulled.Y)) * new Basis(_finder.Camera.Y, Mathf.DegToRad(pulled.X));
            words = $"{Number(pulled.X, 0)}° and {Number(pulled.Y, 0)}°, freely";
        }
        else
        {
            // Around one axis there is no meaning to holding it to the two others, so the axis itself is taken.
            var around = _hold.Axis is { } axis ? Direction(axis) : _finder.Facing;

            // On the screen angles grow clockwise, in the scene the other way for an axis that points here.
            var degrees = _typed.Value ?? (Mathf.RadToDeg(_angle) * (around.Dot(_finder.Facing) >= 0 ? -1 : 1));
            degrees = step > 0 && _typed.IsEmpty ? Step(degrees, step) : degrees;
            turn = new Basis(around, Mathf.DegToRad(degrees));
            words = $"{Number(degrees, 1)}°";
        }

        Place(one =>
        {
            var angles = (turn * TurnOf(one.Placement)).Orthonormalized().GetEuler() * (180 / Mathf.Pi);
            var moved = _pivot + (turn * (one.Center - _pivot)) - one.Center;
            return one.Placement with { Turn = SceneFinder.To(angles), Position = one.Placement.Position + SceneFinder.To(moved) };
        });
        Report(words);
    }

    private void Resize(float step)
    {
        var factor = _typed.Value;
        if (factor is null)
        {
            var middle = _finder.OnCanvas(_pivot) ?? _start;
            factor = _at.DistanceTo(middle) / Math.Max(LeastReach, _start.DistanceTo(middle));
            factor = step > 0 ? Step(factor.Value, step) : factor;
        }

        var by = Math.Max(0.001f, factor.Value);
        Place(one =>
        {
            var now = one.Placement;
            if (_hold.Axis is null)
            {
                var size = Math.Clamp(now.Size * by, Placement.Smallest, Placement.Largest);
                var place = _foot + ((SceneFinder.From(now.Position) - _foot) * (size / now.Size));
                return now with { Size = size, Position = SceneFinder.To(place) };
            }

            // An object can only be stretched along its own axes; otherwise it would be skewed.
            var stretch = Axes.Factors(now.Stretch);
            foreach (var axis in Enum.GetValues<Axis>().Where(_hold.Lets))
            {
                stretch = stretch.With(axis, Math.Clamp(stretch.Get(axis) * by, Placement.LeastStretch, Placement.MostStretch));
            }

            return now with { Stretch = Axes.Factors(stretch) };
        });
        Report($"{Number(by)}×");
    }

    private void Place(Func<Grabbed, Placement> place) => _desk.ChangeSelected(
        piece => _before.TryGetValue(piece.Id, out var before) && place(before) is { IsValid: true } next ? piece with { Placement = next } : piece);

    private void Report(string? amount = null)
    {
        var verb = Tool switch { SceneTool.Move => "Move", SceneTool.Turn => "Turn", _ => "Size" };
        var hold = _hold.Axis is null ? string.Empty
            : Tool == SceneTool.Turn ? $" around {(_hold with { Others = false })}"
            : $" along {(Tool == SceneTool.Size ? _hold with { Own = true } : _hold)}";
        Status = $"{verb}{hold}: {(_typed.IsEmpty ? amount ?? "0" : $"{_typed.Text}|")}";
    }

    private static string Number(float value, int decimals = 2) => (MathF.Round(value, decimals) + 0f).ToString(CultureInfo.CurrentCulture);

    private sealed record Grabbed(Placement Placement, Vector3 Center);
}
