using Godot;
using Pixapillars.Library;
using Pixapillars.Scenes;
using Pixapillars.Ui;

namespace Pixapillars.App;

/// <summary>
/// The scene as the camera sees it, and the hands on it, which work as in
/// Blender. An object or one of its handles is dragged with the chosen tool,
/// a drag beside them selects, and the middle or right button moves the camera.
/// What a key begins, such as moving with G, is a <see cref="SceneGrip"/>.
/// </summary>
public sealed partial class SceneCanvas : Control
{
    private const float DragStart = 4;
    private const float CameraDegreesPerPixel = 0.35f;
    private const float DegreesPerPixel = 0.6f;
    private const float SnapDistance = 0.25f;
    private const float SnapDegrees = 15;
    private const float Margin = 20;
    private const float Breathing = 1.2f;
    private const float SteepestTilt = 89;
    private readonly Studio _studio;
    private readonly SceneDesk _desk;
    private readonly SceneStage _stage;
    private readonly ShaderMaterial _print = new() { Shader = GD.Load<Shader>("res://shaders/print.gdshader") };
    private readonly TextureRect _picture = new() { ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, MouseFilter = MouseFilterEnum.Ignore };
    private readonly SceneFinder _finder;
    private readonly SceneCompass _compass;
    private readonly Marks _marks;
    private SceneGrip? _grip;
    private bool _gripIsDrag;
    private bool _boxNext;
    private Vector2 _boxEnd;
    private Axis? _hovered;
    private Viewpoint? _viewBefore;
    private Viewpoint? _axisView;
    private Gesture _gesture;
    private Vector2 _pressedAt;
    private string? _pressedOn;
    private bool _selectOnRelease;
    private bool _dragging;
    private Vector3 _grabbed;
    private Vector2 _pulled;
    private Dictionary<string, Placement> _before = [];
    private bool _stood;

    public SceneCanvas(Studio studio, SceneStage stage)
    {
        (_studio, _desk, _stage) = (studio, studio.Desk, stage);
        FocusMode = FocusModeEnum.All;
        ClipContents = true;
        AccessibilityName = "Scene";
        AddChild(stage);
        _picture.Material = _print;
        _picture.Texture = stage.Picture;
        _finder = new SceneFinder(stage, () => Frame);
        _compass = new SceneCompass(_finder);
        _compass.Turned += Orbit;
        _compass.Chosen += LookFrom;
        _marks = new Marks(this);
        MouseExited += () =>
        {
            _hovered = null;
            _marks.QueueRedraw();
        };
        this.With(_picture, _marks.Fill(), _compass);
        _desk.Changed += Refresh;
        studio.Grader.Changed += ShowGrade;
        studio.WallChanged += () =>
        {
            if (IsVisibleInTree() && !IsRendering)
            {
                stage.Again();
            }
        };
        Resized += Fit;
        VisibilityChanged += Refresh;
    }

    /// <summary>What a drag that is under way does.</summary>
    private enum Gesture
    {
        None,
        Object,
        Handle,
        Box,
        Orbit,
        Pan,
        Zoom,
    }

    /// <summary>While a picture is rendered, the stage has another size and must be left alone.</summary>
    public bool IsRendering { get; set; }

    /// <summary>Whether a key began something that waits for the pointer.</summary>
    public bool IsGripping => _grip is not null;

    public bool AwaitsBox => _boxNext;

    private Rect2 Frame => new(_picture.Position, _picture.Size);

    /// <summary>Shows the scene again, for example after rendering.</summary>
    public void Refresh()
    {
        if (_desk.Scene is not { } scene || !IsVisibleInTree() || IsRendering)
        {
            return;
        }

        Fit();
        _stage.Show(scene, _desk, _desk.IsAlone ? _desk.Selected.Select(piece => piece.Id).ToArray() : null, _desk.IsPlain);
        ShowGrade();
        _marks.QueueRedraw();
    }

    /// <summary>Moves the camera so that the selected objects, or all of them, fill the frame.</summary>
    public void FrameSelection(bool all = false)
    {
        if (_desk.Scene is not { } scene)
        {
            return;
        }

        var corners = (!all && _desk.Selected is { Count: > 0 } selected ? selected : scene.Pieces.Where(piece => piece.Kind != PieceKind.Lamp))
            .SelectMany(piece => _stage.Corners(piece.Id) ?? []).ToArray();
        if (corners.Length == 0)
        {
            return;
        }

        var box = corners.Aggregate(new Aabb(corners[0], Vector3.Zero), (all, corner) => all.Expand(corner));
        var center = box.GetCenter();
        var tall = MathF.Tan(Mathf.DegToRad(scene.View.FieldOfView / 2));
        var wide = tall * scene.FrameShape.Aspect;
        var camera = _stage.CameraBasis;
        var distance = corners.Max(corner => (corner - center) is var way
            ? way.Dot(camera.Z) + (Math.Max(Math.Abs(way.Dot(camera.X)) / wide, Math.Abs(way.Dot(camera.Y)) / tall) * Breathing)
            : 0);
        _desk.Look(view => view with { Target = new Triple(center.X, center.Y, center.Z), Distance = Math.Clamp(distance, 0.05f, 2000) });
    }

    /// <summary>
    /// Begins to move, turn or size what is selected with the pointer, without
    /// a button held. A click or Enter keeps it, the right button or Escape doesn't.
    /// </summary>
    public void Grab(SceneTool tool)
    {
        if (_gesture == Gesture.None && _desk.Selected.Count > 0 && !IsRendering)
        {
            Grip(tool, isCopy: false, default, isDrag: false);
        }
    }

    public void DuplicateAndGrab()
    {
        if (_gesture != Gesture.None || _desk.Selected.Count == 0 || IsRendering)
        {
            return;
        }

        _desk.Begin();
        if (_desk.Duplicate(inPlace: true))
        {
            Grip(SceneTool.Move, isCopy: true, default, isDrag: false);
        }
        else
        {
            _desk.Settle();
        }
    }

    /// <summary>The next drag draws a box to select with, also when it begins on an object.</summary>
    public void SelectWithBox()
    {
        _boxNext = true;
        MouseDefaultCursorShape = CursorShape.Cross;
    }

    /// <summary>Returns whether there was something to stop.</summary>
    public bool Stop()
    {
        var wasBusy = _boxNext || _gesture is Gesture.Object or Gesture.Box;
        _boxNext = false;
        if (_gesture == Gesture.Object && _dragging)
        {
            _desk.Cancel();
        }

        if (wasBusy)
        {
            (_gesture, _dragging, _selectOnRelease) = (Gesture.None, false, false);
            _marks.QueueRedraw();
        }

        return wasBusy;
    }

    /// <summary>Turns the camera by a distance on the screen.</summary>
    public void Orbit(Vector2 by) => _desk.Look(view => view with
    {
        Turn = Mathf.Wrap(view.Turn - (by.X * CameraDegreesPerPixel), -180, 180),
        Tilt = Math.Clamp(view.Tilt + (by.Y * CameraDegreesPerPixel), -SteepestTilt, SteepestTilt),
    });

    /// <summary>Looks from the positive end of an axis, or the negative one. <see cref="LookBack"/> returns.</summary>
    public void LookFrom(Axis axis, bool isFar)
    {
        if (_desk.Scene is not { View: var now })
        {
            return;
        }

        if (now != _axisView)
        {
            _viewBefore = now;
        }

        var (turn, tilt) = axis switch
        {
            Axis.X => (90f, 0f),
            Axis.Y => (180f, 0f),
            _ => (0f, SteepestTilt),
        };
        (turn, tilt) = isFar ? axis == Axis.Z ? (turn, -tilt) : (turn - 180, tilt) : (turn, tilt);
        _axisView = now with { Turn = turn, Tilt = tilt };
        _desk.Look(_ => _axisView);
    }

    /// <summary>Returns to where the camera was before it looked along an axis.</summary>
    public void LookBack()
    {
        if (_viewBefore is { } before && _desk.Scene?.View == _axisView)
        {
            _desk.Look(_ => before);
        }
    }

    public void LookFromOpposite() => _desk.Look(view => view with { Turn = Mathf.Wrap(view.Turn + 180, -180, 180), Tilt = -view.Tilt });

    public void Zoom(float factor) => _desk.Look(view => view with { Distance = Math.Clamp(view.Distance * factor, 0.05f, 2000) });

    /// <summary>Lets the selected objects stand on the floor with their lowest point.</summary>
    public void StandOnFloor()
    {
        var heights = _desk.Selected.ToDictionary(piece => piece.Id, piece => _stage.HeightOf(piece.Id));
        _desk.ChangeSelected(piece => heights.GetValueOrDefault(piece.Id) is { } height
            ? piece with { Placement = piece.Placement with { Position = piece.Placement.Position + new Triple(0, -height, 0) } }
            : piece);
    }

    /// <summary>What a key began takes the pointer and the keys wherever they are, until it ends.</summary>
    public override void _Input(InputEvent @event)
    {
        if (_grip is null)
        {
            return;
        }

        switch (@event)
        {
            case InputEventMouseMotion motion when !_gripIsDrag:
                Steer(motion);
                break;
            case InputEventMouseButton { Pressed: true } press when !_gripIsDrag:
                if (press.ButtonIndex is MouseButton.Left or MouseButton.Right)
                {
                    EndGrip(keep: press.ButtonIndex == MouseButton.Left);
                }

                break;
            case InputEventKey { Pressed: true, Keycode: Godot.Key.Enter or Godot.Key.KpEnter or Godot.Key.Space }:
                EndGrip(keep: true);
                break;
            case InputEventKey { Pressed: true, Keycode: Godot.Key.Escape }:
                EndGrip(keep: false);
                break;
            case InputEventKey { Pressed: true, CtrlPressed: false } key when !key.Echo || key.Keycode == Godot.Key.Backspace:
                _grip.Press(key.Keycode, (char)key.Unicode, key.ShiftPressed);
                _marks.QueueRedraw();
                break;
            case InputEventKey or InputEventMouse when !_gripIsDrag:
                break;
            default:
                return;
        }

        GetViewport().SetInputAsHandled();
    }

    public override void _Notification(int what)
    {
        if (what == NotificationApplicationFocusOut && _grip is not null)
        {
            // The pointer belongs to another program now.
            EndGrip(keep: false);
        }
    }

    public override void _GuiInput(InputEvent @event)
    {
        if (IsRendering)
        {
            return;
        }

        switch (@event)
        {
            case InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Right } when _gesture == Gesture.Handle:
                EndGrip(keep: false);
                break;
            case InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Right } when Stop():
                break;
            case InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.WheelUp } wheel:
                Zoom(MathF.Pow(1.12f, -Turns(wheel)));
                break;
            case InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.WheelDown } wheel:
                Zoom(MathF.Pow(1.12f, Turns(wheel)));
                break;
            case InputEventMouseButton { Pressed: true, DoubleClick: true, ButtonIndex: MouseButton.Left }:
                FrameSelection();
                break;
            case InputEventMouseButton { Pressed: true } press when _gesture == Gesture.None:
                Press(press);
                break;
            case InputEventMouseButton { Pressed: false } release when _gesture != Gesture.None:
                Release(release);
                break;
            case InputEventMouseMotion motion when _gesture != Gesture.None:
                Drag(motion);
                break;
            case InputEventMouseMotion motion:
                Hover(motion.Position);
                break;
            case InputEventMagnifyGesture pinch:
                Zoom(1 / pinch.Factor);
                break;
            case InputEventKey { Pressed: true } key when Key(key):
                break;
            default:
                return;
        }

        AcceptEvent();
    }

    public override bool _CanDropData(Vector2 atPosition, Variant data) => SceneTray.Dragged(_studio, data) is not null;

    public override void _DropData(Vector2 atPosition, Variant data)
    {
        if (SceneTray.Dragged(_studio, data) is { } dragged)
        {
            _desk.Add([dragged], OnFloor(ToFrame(atPosition), 0));
            GrabFocus(true);
        }
    }

    private void Press(InputEventMouseButton press)
    {
        GrabFocus(true);
        (_pressedAt, _boxEnd, _dragging, _pressedOn, _selectOnRelease) = (press.Position, press.Position, false, null, false);

        // Alt makes a drag of the left button one of the middle button, for those who have none.
        if (press.ButtonIndex is MouseButton.Middle or MouseButton.Right || (press.ButtonIndex == MouseButton.Left && press.AltPressed))
        {
            _gesture = press.ShiftPressed ? Gesture.Pan : press.CtrlPressed ? Gesture.Zoom : Gesture.Orbit;
            return;
        }

        if (press.ButtonIndex != MouseButton.Left)
        {
            return;
        }

        if (!_boxNext && SceneHandles.At(Handles(), press.Position) is { } axis)
        {
            _gesture = Gesture.Handle;
            Grip(_desk.Tool, isCopy: false, new Hold(axis), isDrag: true);
            return;
        }

        if (_boxNext || _stage.Pick(ToFrame(press.Position)) is not { } hit)
        {
            (_gesture, _selectOnRelease) = (Gesture.Box, !_boxNext);
            _boxNext = false;
            return;
        }

        (_pressedOn, _grabbed, _pulled) = (hit.Id, hit.Point, Vector2.Zero);
        if (press.ShiftPressed || press.CtrlPressed)
        {
            // Whether this picks one more or is a drag with a key held shows when it moves.
            _selectOnRelease = true;
            if (_desk.Selected.Count == 0)
            {
                _desk.Select(hit.Id);
                _selectOnRelease = false;
            }
        }
        else if (!_desk.IsSelected(hit.Id))
        {
            _desk.Select(hit.Id);
        }

        _gesture = Gesture.Object;
        _before = _desk.Selected.ToDictionary(piece => piece.Id, piece => piece.Placement);
        _stood = _stage.HeightOf(hit.Id) is { } height && MathF.Abs(height) < 0.02f * _desk.Scene!.Find(hit.Id)!.Placement.Size;
    }

    private void Drag(InputEventMouseMotion motion)
    {
        if (_gesture == Gesture.Handle)
        {
            Steer(motion);
            return;
        }

        if (!_dragging)
        {
            if (motion.Position.DistanceTo(_pressedAt) < DragStart)
            {
                return;
            }

            _dragging = true;
            _selectOnRelease = false;
            if (_gesture == Gesture.Object)
            {
                _desk.Begin();
            }
        }

        switch (_gesture)
        {
            case Gesture.Orbit:
                Orbit(motion.Relative);
                break;
            case Gesture.Zoom:
                Zoom(MathF.Exp(motion.Relative.Y * 0.006f));
                break;
            case Gesture.Box:
                _boxEnd = motion.Position;
                _marks.QueueRedraw();
                break;
            case Gesture.Pan:
                var perPixel = 2 * _desk.Scene!.View.Distance * MathF.Tan(Mathf.DegToRad(_desk.Scene.View.FieldOfView / 2)) / _picture.Size.Y;
                var by = ((-_stage.CameraBasis.X * motion.Relative.X) + (_stage.CameraBasis.Y * motion.Relative.Y)) * perPixel;
                _desk.Look(view => view with { Target = view.Target + new Triple(by.X, by.Y, by.Z) });
                break;
            case Gesture.Object:
                _pulled += motion.Relative;
                switch (_desk.Tool)
                {
                    case SceneTool.Move:
                        MoveTo(motion);
                        break;
                    case SceneTool.Turn:
                        TurnBy(_pulled * DegreesPerPixel, motion.CtrlPressed);
                        break;
                    case SceneTool.Size:
                        SizeBy(MathF.Exp((_pulled.X - _pulled.Y) * 0.006f));
                        break;
                }

                break;
        }
    }

    private void Release(InputEventMouseButton release)
    {
        if (_gesture == Gesture.Handle)
        {
            if (release.ButtonIndex == MouseButton.Left)
            {
                EndGrip(keep: true);
            }

            return;
        }

        if (_gesture == Gesture.Box && _dragging)
        {
            var box = new Rect2(_pressedAt, _boxEnd - _pressedAt).Abs();
            var ids = _desk.Scene!.Pieces.Where(piece => Outline(piece.Id) is { } outline && outline.Intersects(box)).Select(piece => piece.Id).ToArray();
            _desk.Select(ids, add: release.ShiftPressed, remove: release.CtrlPressed);
        }
        else if (_selectOnRelease)
        {
            _desk.Select(_pressedOn, more: _pressedOn is not null);
        }
        else if (_dragging && _gesture == Gesture.Object)
        {
            // What stood on the floor before it was tilted should stand on it again.
            if (_desk.Tool == SceneTool.Turn && _stood)
            {
                StandAgain();
            }

            _desk.Settle();
        }

        _gesture = Gesture.None;
        _dragging = false;
        _marks.QueueRedraw();
        Hover(release.Position);
    }

    /// <summary>What an object covers of the canvas, or null when it can't be seen.</summary>
    private Rect2? Outline(string id)
    {
        var points = (_stage.Corners(id) ?? []).Select(_finder.OnCanvas).ToArray();
        return points.Length == 0 || points.Any(point => point is null)
            ? null
            : points.Aggregate(new Rect2(points[0]!.Value, Vector2.Zero), (all, point) => all.Expand(point!.Value));
    }

    /// <summary>A pointer that leaves the canvas at one side comes back at the other.</summary>
    private Vector2 OnCanvas(Vector2 pointer) => new(Mathf.PosMod(pointer.X, Size.X), Mathf.PosMod(pointer.Y, Size.Y));

    private static float Turns(InputEventMouseButton wheel) => wheel.Factor > 0 ? wheel.Factor : 1;

    private void Grip(SceneTool tool, bool isCopy, Hold hold, bool isDrag)
    {
        _grip = new SceneGrip(_desk, _finder, tool, GetLocalMousePosition(), _stage.CenterOf, isCopy, hold);
        _gripIsDrag = isDrag;
        if (!isDrag)
        {
            // Without a visible pointer there is no edge of the screen to stop at. The canvas draws one.
            Input.MouseMode = Input.MouseModeEnum.Captured;
        }

        _marks.QueueRedraw();
    }

    private void Steer(InputEventMouseMotion motion)
    {
        _grip!.Steer(motion.Relative, motion.ShiftPressed, motion.CtrlPressed);
        _marks.QueueRedraw();
    }

    private void EndGrip(bool keep)
    {
        var grip = _grip!;
        (_grip, _gesture) = (null, Gesture.None);
        if (!_gripIsDrag)
        {
            Input.MouseMode = Input.MouseModeEnum.Visible;
            WarpMouse(OnCanvas(grip.Pointer));
        }

        if (keep)
        {
            grip.Keep();
        }
        else
        {
            grip.Drop();
        }

        _marks.QueueRedraw();
    }

    private void Hover(Vector2 position)
    {
        var hovered = _boxNext ? null : SceneHandles.At(Handles(), position);
        if (hovered != _hovered)
        {
            _hovered = hovered;
            _marks.QueueRedraw();
        }

        MouseDefaultCursorShape = _boxNext ? CursorShape.Cross
            : hovered is not null || _stage.Pick(ToFrame(position)) is not null ? CursorShape.PointingHand
            : CursorShape.Arrow;
    }

    /// <summary>The handles of the chosen tool. There are none while something is under way.</summary>
    private IReadOnlyList<SceneHandles.Handle> Handles()
    {
        if (_grip is not null || _dragging || _desk.IsPlain || IsRendering || _desk.Scene is not { } scene)
        {
            return [];
        }

        var centers = _desk.Selected.Select(piece => _stage.CenterOf(piece.Id)).OfType<Vector3>().ToArray();
        return centers.Length == 0 ? []
            : SceneHandles.Around(_finder, scene.View, _desk.Tool, SceneGrip.Middle(centers), SceneGrip.TurnOf(_desk.Current!.Placement));
    }

    private void StandAgain()
    {
        var heights = _desk.Selected.ToDictionary(piece => piece.Id, piece => _stage.HeightOf(piece.Id) ?? 0);
        Place((id, _) => _desk.Scene!.Find(id)!.Placement is var now ? now with { Position = now.Position + new Triple(0, -heights[id], 0) } : null!);
    }

    /// <summary>Moves on the floor under the pointer, or up and down with Shift.</summary>
    private void MoveTo(InputEventMouseMotion motion)
    {
        Vector3 by;
        if (motion.ShiftPressed)
        {
            var (from, direction) = _stage.Ray(ToFrame(motion.Position));
            var facing = _stage.CameraBasis.Z with { Y = 0 };
            by = facing.LengthSquared() > 0.001f && new Plane(facing.Normalized(), _grabbed).IntersectsRay(from, direction) is { } wall
                ? new Vector3(0, wall.Y - _grabbed.Y, 0)
                : Vector3.Zero;
        }
        else if (OnFloor(ToFrame(motion.Position), _grabbed.Y) is { } floor)
        {
            by = floor - _grabbed;
        }
        else
        {
            return;
        }

        Place((_, before) => before with
        {
            Position = new Triple(
                Snap(before.Position.X + by.X, by.X != 0),
                Snap(before.Position.Y + by.Y, by.Y != 0),
                Snap(before.Position.Z + by.Z, by.Z != 0)),
        });

        float Snap(float value, bool moved) => motion.CtrlPressed && moved ? MathF.Round(value / SnapDistance) * SnapDistance : value;
    }

    /// <summary>Spins around the upright axis and tilts toward or away from the camera.</summary>
    private void TurnBy(Vector2 degrees, bool snap)
    {
        if (snap)
        {
            degrees = (degrees / SnapDegrees).Round() * SnapDegrees;
        }

        var turn = new Basis(_stage.CameraBasis.X.Normalized(), Mathf.DegToRad(degrees.Y)) * new Basis(Vector3.Up, Mathf.DegToRad(degrees.X));
        Place((_, before) =>
        {
            var own = Basis.FromEuler(new Vector3(before.Turn.X, before.Turn.Y, before.Turn.Z) * (Mathf.Pi / 180));
            var angles = (turn * own).Orthonormalized().GetEuler() * (180 / Mathf.Pi);
            return before with { Turn = new Triple(angles.X, angles.Y, angles.Z) };
        });
    }

    private void SizeBy(float factor) =>
        Place((_, before) => before with { Size = Math.Clamp(before.Size * factor, Placement.Smallest, Placement.Largest) });

    /// <summary>Puts the dragged objects somewhere, worked out from where they were when the drag began.</summary>
    private void Place(Func<string, Placement, Placement> place) => _desk.ChangeSelected(
        piece => _before.TryGetValue(piece.Id, out var before) && place(piece.Id, before) is { IsValid: true } next ? piece with { Placement = next } : piece,
        "nudge");

    private bool Key(InputEventKey key)
    {
        var step = key.ShiftPressed ? 0.25f : 0.05f;
        var way = key.Keycode switch
        {
            Godot.Key.Left => Vector2.Left,
            Godot.Key.Right => Vector2.Right,
            Godot.Key.Up => Vector2.Up,
            Godot.Key.Down => Vector2.Down,
            _ => Vector2.Zero,
        };
        if (way == Vector2.Zero || key.CtrlPressed)
        {
            return false;
        }

        if (_desk.Selected.Count == 0)
        {
            _desk.Look(view => view with { Turn = Mathf.Wrap(view.Turn - (way.X * 5), -180, 180), Tilt = Math.Clamp(view.Tilt - (way.Y * 5), -SteepestTilt, SteepestTilt) });
            return true;
        }

        _before = _desk.Selected.ToDictionary(piece => piece.Id, piece => piece.Placement);
        switch (_desk.Tool)
        {
            case SceneTool.Turn:
                TurnBy(way * (key.ShiftPressed ? 45 : 5), snap: false);
                break;
            case SceneTool.Size:
                SizeBy(1 + ((way.X - way.Y) * step));
                break;
            default:
                // Right is right as the camera sees it.
                var right = (_stage.CameraBasis.X with { Y = 0 }).Normalized();
                var by = ((right * way.X) + (Vector3.Up.Cross(right) * way.Y)) * step;
                Place((_, before) => before with { Position = before.Position + new Triple(by.X, by.Y, by.Z) });
                break;
        }

        return true;
    }

    private Vector2 ToFrame(Vector2 position) => (position - _picture.Position) / _picture.Size;

    /// <summary>The point under the pointer at a height, or null above the horizon.</summary>
    private Vector3? OnFloor(Vector2 place, float height)
    {
        var (from, direction) = _stage.Ray(place);
        return new Plane(Vector3.Up, height).IntersectsRay(from, direction) is { } point && point.DistanceTo(from) < 400 ? point : null;
    }

    private void ShowGrade()
    {
        if (_desk.Scene is not { } scene)
        {
            return;
        }

        if (_desk.IsPlain || scene.Grade.Colors.IsNeutral)
        {
            _print.SetShaderParameter("table_size", 0f);
        }
        else if (_studio.Grader.Find(scene.Grade) is { } table)
        {
            _print.SetShaderParameter("table", table);
            _print.SetShaderParameter("table_size", (float)table.GetWidth());
        }
    }

    /// <summary>Makes the picture as large as fits, in the proportions of the scene's frame.</summary>
    private void Fit()
    {
        if (_desk.Scene is not { } scene || Size.X <= 2 * Margin || Size.Y <= 2 * Margin || IsRendering)
        {
            return;
        }

        var room = Size - (Vector2.One * 2 * Margin);
        var aspect = scene.FrameShape.Aspect;
        var size = (room.X / room.Y > aspect ? new Vector2(room.Y * aspect, room.Y) : new Vector2(room.X, room.X / aspect)).Floor();
        _picture.Position = ((Size - size) / 2).Floor();
        _picture.Size = size;
        _compass.Position = _picture.Position + new Vector2(size.X - SceneCompass.Diameter - 8, 8);
        var pixels = (Vector2I)(size * GetWindow().ContentScaleFactor).Round();
        if (_stage.FrameSize != pixels)
        {
            _stage.FrameSize = pixels;
        }

        _marks.QueueRedraw();
    }

    /// <summary>The outlines of selected objects, and words for an empty scene.</summary>
    private sealed partial class Marks : Control
    {
        private static readonly (int From, int To)[] Edges =
            [(0, 1), (2, 3), (4, 5), (6, 7), (0, 2), (1, 3), (4, 6), (5, 7), (0, 4), (1, 5), (2, 6), (3, 7)];

        private readonly SceneCanvas _canvas;
        private int _arrived;

        public Marks(SceneCanvas canvas)
        {
            _canvas = canvas;
            MouseFilter = MouseFilterEnum.Ignore;
            canvas._stage.Drawn += () => _arrived++;
        }

        public override void _Process(double delta)
        {
            // An outline can only be drawn once its object is loaded.
            if (_arrived > 0)
            {
                _arrived = 0;
                QueueRedraw();
                _canvas._compass.QueueRedraw();
            }
        }

        public override void _Draw()
        {
            if (_canvas._desk.Scene is not { } scene)
            {
                return;
            }

            var frame = _canvas.Frame;
            if (scene.Pieces.Count == 0 && _canvas._studio.Walls.Any(wall => wall.Images.Count > 0))
            {
                var words = "Click an image below to put it in the scene, or drag it to its place.";
                var width = Fonts.Medium.GetStringSize(words, fontSize: 15).X;
                DrawStyleBox(Boxes.Round(new Color(0, 0, 0, 0.55f), 10), new Rect2(Size.X / 2 - (width / 2) - 18, frame.GetCenter().Y - 22, width + 36, 44));
                this.DrawText(words, (Size.X - width) / 2, width + 2, Fonts.Medium, 15, Palette.Text, frame.GetCenter().Y);
            }

            foreach (var piece in _canvas._desk.Selected)
            {
                if (_canvas._stage.Corners(piece.Id) is not { } corners)
                {
                    continue;
                }

                var places = corners.Select(corner => _canvas._stage.Place(corner) * frame.Size + frame.Position).ToArray();
                if (places.Any(place => place is null))
                {
                    continue;
                }

                foreach (var (from, to) in Edges)
                {
                    DrawLine(places[from]!.Value, places[to]!.Value, new Color(0, 0, 0, 0.35f), 3, antialiased: true);
                    DrawLine(places[from]!.Value, places[to]!.Value, Palette.Text with { A = 0.85f }, 1.2f, antialiased: true);
                }
            }

            SceneHandles.Draw(this, _canvas._desk.Tool, _canvas.Handles(), _canvas._hovered);
            if (_canvas._grip is { } grip)
            {
                DrawGuides(grip);
                DrawPointer(grip);
                DrawStatus(grip.Status);
            }

            if (_canvas._gesture == Gesture.Box && _canvas._dragging)
            {
                var box = new Rect2(_canvas._pressedAt, _canvas._boxEnd - _canvas._pressedAt).Abs();
                DrawRect(box, Palette.Text with { A = 0.08f });
                DrawRect(box, Palette.Text with { A = 0.8f }, filled: false, width: 1);
            }

            if (_canvas.HasFocus(true))
            {
                DrawStyleBox(Boxes.Outline(Palette.Safelight, 3, 2), frame.Grow(3));
            }
        }

        private void DrawPointer(SceneGrip grip)
        {
            if (_canvas._gripIsDrag)
            {
                return;
            }

            var pointer = _canvas.OnCanvas(grip.Pointer);
            if (grip.Pivot is { } pivot && _canvas._finder.OnCanvas(pivot) is { } middle)
            {
                DrawDashedLine(middle, pointer, new Color(0, 0, 0, 0.5f), 3, 6, antialiased: true);
                DrawDashedLine(middle, pointer, Palette.Text, 1.5f, 6, antialiased: true);
            }

            foreach (var way in new[] { Vector2.Up, Vector2.Down, Vector2.Left, Vector2.Right })
            {
                DrawLine(pointer + (way * 4), pointer + (way * 12), new Color(0, 0, 0, 0.6f), 4);
                DrawLine(pointer + (way * 5), pointer + (way * 11), Colors.White, 2);
            }
        }

        private void DrawStatus(string words)
        {
            var width = Fonts.Medium.GetStringSize(words, fontSize: 14).X;
            var box = new Rect2(_canvas.Frame.Position + new Vector2(10, 10), new Vector2(width + 24, 32));
            DrawStyleBox(Boxes.Round(new Color(0, 0, 0, 0.62f), 8), box);
            this.DrawText(words, box.Position.X + 12, width + 2, Fonts.Medium, 14, Palette.Text, box.GetCenter().Y);
        }

        /// <summary>A line right across the picture for each axis the objects are held to.</summary>
        private void DrawGuides(SceneGrip grip)
        {
            const float Across = 4000;
            var (through, lines) = grip.Guides;
            var near = _canvas._finder.PerPixel(through, _canvas._desk.Scene!.View) * 40;
            foreach (var (axis, direction) in lines)
            {
                if (_canvas._finder.OnCanvas(through) is { } middle && _canvas._finder.OnCanvas(through + (direction * near)) is { } next && next.DistanceTo(middle) > 0.5f)
                {
                    var way = (next - middle).Normalized() * Across;
                    DrawLine(middle - way, middle + way, SceneHandles.ColorOf(axis) with { A = 0.8f }, 1.5f, antialiased: true);
                }
            }
        }
    }
}
