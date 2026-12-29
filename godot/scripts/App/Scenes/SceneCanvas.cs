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
/// On a single image that is shown alone, a drag paints its mask.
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
    private const float FacedMargin = 1.06f;
    private const float SteepestTilt = 89;

    /// <summary>A stroke gets a new point after this part of its size, which can't be told from drawing each pixel.</summary>
    private const float StrokeStep = 0.1f;
    private const float LeastStrokeStep = 0.0004f;
    private readonly Studio _studio;
    private readonly SceneDesk _desk;
    private readonly SceneStage _stage;
    private readonly ShaderMaterial _print = new() { Shader = GD.Load<Shader>("res://shaders/print.gdshader") };
    private readonly TextureRect _picture = new() { ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, MouseFilter = MouseFilterEnum.Ignore };
    private readonly MomentLayer _moment;
    private readonly AreaLayer _area;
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
    private Vector2? _pointer;
    private string? _faced;
    private BrushStroke? _stroke;
    private bool _marksArea;
    private IReadOnlyList<BrushStroke> _strokesBefore = [];
    private SketchStroke? _line;
    private IReadOnlyList<SketchStroke> _sketchBefore = [];
    private PlacedShot? _played;
    private Texture2D? _lastOfBefore;

    /// <summary>The asset that is new from this view, and where it was put. While both stay, painting on can still move it along the view.</summary>
    private (string Id, Viewpoint View, Placement Placement)? _sheet;
    private string? _painted;
    private string? _over;

    /// <summary>The asset whose versions the wheel goes through. It stays the same while the pointer does, whatever shape the next version has.</summary>
    private (string Id, Vector2 At)? _wheeled;

    public SceneCanvas(Studio studio, SceneStage stage)
    {
        (_studio, _desk, _stage) = (studio, studio.Desk, stage);
        FocusMode = FocusModeEnum.All;
        ClipContents = true;
        AccessibilityName = "Scene";
        AddChild(stage);
        _picture.Material = _print;
        _picture.Texture = stage.Picture;
        _moment = new MomentLayer(studio.ShotFiles);
        _finder = new SceneFinder(stage, () => Frame);
        _compass = new SceneCompass(_finder);
        _compass.Turned += Orbit;
        _compass.Chosen += LookFrom;
        _marks = new Marks(this);
        MouseExited += () =>
        {
            (_hovered, _pointer, _over, _wheeled) = (null, null, null, null);
            _marks.QueueRedraw();
        };
        _area = new AreaLayer(this);
        this.With(_picture, _moment, _area.Fill(), new PaintLayer(this).Fill(), _marks.Fill(), _compass);
        _desk.Changed += Refresh;
        _desk.Moved += Follow;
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
        Brush,
        Sketch,
        Paint,
    }

    /// <summary>While a picture is rendered, the stage has another size and must be left alone.</summary>
    public bool IsRendering { get; set; }

    /// <summary>Goes on showing a picture while the stage shows other things for a render, until this is given null.</summary>
    public void Hold(Texture2D? still) => _picture.Texture = still ?? _stage.Picture;

    /// <summary>Whether a key began something that waits for the pointer.</summary>
    public bool IsGripping => _grip is not null;

    public bool AwaitsBox => _boxNext;

    /// <summary>Whether a drag or a key began something, which a render would interrupt.</summary>
    public bool IsBusy => _grip is not null || _gesture != Gesture.None;

    private Rect2 Frame => new(_picture.Position, _picture.Size);

    /// <summary>Lays something over the picture, below the compass.</summary>
    public void Cover(Control layer)
    {
        AddChild(layer.Fill());
        MoveChild(layer, _compass.GetIndex());
    }

    /// <summary>Where a place in fractions of the picture is on the canvas.</summary>
    public Vector2 FromFrame(Vector2 place) => Frame.Position + (place * Frame.Size);

    /// <summary>Shows the scene again, for example after rendering.</summary>
    public void Refresh()
    {
        if (_desk.Scene is not { } scene || !IsVisibleInTree() || IsRendering)
        {
            return;
        }

        if (_gesture == Gesture.Brush && !_desk.IsBrushing)
        {
            _gesture = Gesture.None;
            _desk.Settle();
            return;
        }

        Fit();
        if (Face())
        {
            // The desk changed by that, and this was called again.
            return;
        }

        _stage.Show(
            scene,
            _desk,
            _desk.IsAlone ? _desk.Selected.Select(piece => piece.Id).ToArray() : null,
            _desk.IsPlain,
            _desk.IsBrushing && !_desk.IsMarking ? _desk.Current!.Id : null,
            _desk.Brush.ShowsCut);
        ShowGrade();
        ShowMoment();
        _marks.QueueRedraw();
    }

    /// <summary>Shows the frame that is played. When a shot dissolves from the one before, its last picture is what was on screen just now.</summary>
    private void Follow()
    {
        var placed = _desk.OpenShot is { Id: var id } ? _desk.Timeline.Find(id) : null;
        if (placed?.Shot.Id != _played?.Shot.Id)
        {
            _lastOfBefore = placed is { Shot.Start: ShotStart.Dissolve } && _played?.Index == placed.Index - 1 && IsVisibleInTree() ? Seen() : null;
            _played = placed;
        }

        Refresh();
    }

    private ImageTexture Seen()
    {
        var scale = GetWindow().ContentScaleFactor;
        var frame = new Rect2I((Vector2I)((GlobalPosition + _picture.Position) * scale).Round(), (Vector2I)(_picture.Size * scale).Round());
        using var screen = GetViewport().GetTexture().GetImage();
        using var part = screen.GetRegion(frame.Intersection(new Rect2I(Vector2I.Zero, screen.GetSize())));
        return ImageTexture.CreateFromImage(part);
    }

    private void ShowMoment()
    {
        if (!_desk.IsPlaying)
        {
            (_played, _lastOfBefore) = (null, null);
        }

        var shot = _desk.IsAlone ? null : _desk.OpenShot;
        _moment.Show(shot, _desk.Playhead, _desk.Timeline.Rate, _desk.IsPlaying, _lastOfBefore);
        _compass.Visible = !_desk.IsPlaying && !_desk.IsDrawing && !MomentLayer.Covers(shot);
    }

    /// <summary>Whether the open shot shows something else than the scene, so that nothing in it can be worked on here.</summary>
    private bool IsCovered => !_desk.IsAlone && MomentLayer.Covers(_desk.OpenShot);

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
        var wasBusy = _boxNext || _gesture is Gesture.Object or Gesture.Box or Gesture.Brush or Gesture.Sketch or Gesture.Paint;
        _boxNext = false;
        var isUndone = _gesture is Gesture.Brush or Gesture.Sketch or Gesture.Paint || (_gesture == Gesture.Object && _dragging);
        if (wasBusy)
        {
            (_gesture, _dragging, _selectOnRelease) = (Gesture.None, false, false);
            _sheet = null;
            if (isUndone && _marksArea)
            {
                _desk.MarkArea(_strokesBefore);
            }
            else if (isUndone)
            {
                _desk.Cancel();
            }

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
            case InputEventMouseButton { Pressed: true, CtrlPressed: false, ButtonIndex: MouseButton.WheelUp or MouseButton.WheelDown } wheel when StepUnder(wheel):
                break;
            case InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.WheelUp } wheel:
                ZoomTo(MathF.Pow(1.12f, -Turns(wheel)), wheel.Position);
                break;
            case InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.WheelDown } wheel:
                ZoomTo(MathF.Pow(1.12f, Turns(wheel)), wheel.Position);
                break;
            case InputEventMouseButton { Pressed: true, DoubleClick: true, ButtonIndex: MouseButton.Left } when !_desk.IsBrushing && !_desk.IsPainting:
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
            // An image that is painted is flat, so moving over it is wanted more than turning.
            _gesture = press.CtrlPressed ? Gesture.Zoom : press.ShiftPressed != _desk.IsBrushing ? Gesture.Pan : Gesture.Orbit;
            return;
        }

        if (press.ButtonIndex != MouseButton.Left)
        {
            return;
        }

        if (_desk.IsDrawing)
        {
            _gesture = Gesture.Sketch;
            _sketchBefore = _desk.OpenShot!.Sketch;
            _line = null;
            _desk.Begin();
            Sketch(press.Position, press.CtrlPressed);
            return;
        }

        if (IsCovered)
        {
            return;
        }

        if (_desk.IsBrushing && !_boxNext)
        {
            BeginStroke(press.Position, press.CtrlPressed);
            return;
        }

        if (_desk.IsPainting && !_boxNext)
        {
            BeginPaint(press.Position, press.CtrlPressed, press.ShiftPressed);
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

        _pointer = motion.Position;
        if (_gesture == Gesture.Brush)
        {
            GoOn(motion.Position);
            return;
        }

        if (_gesture == Gesture.Paint)
        {
            PaintOn(motion.Position);
            return;
        }

        if (_gesture == Gesture.Sketch)
        {
            Sketch(motion.Position, motion.CtrlPressed);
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

        if (_gesture is Gesture.Brush or Gesture.Sketch or Gesture.Paint)
        {
            if (release.ButtonIndex == MouseButton.Left)
            {
                (_gesture, _stroke) = (Gesture.None, null);
                _desk.Settle();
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

    /// <summary>Draws on the shot up to a place, or takes away what is there.</summary>
    private void Sketch(Vector2 position, bool isOpposite)
    {
        var place = ToFrame(position);
        var pen = _desk.Pen;
        if (pen.Erases != isOpposite)
        {
            _line = null;
            _desk.ChangeShot((shot, _) => Sketching.Erase(shot.Sketch, place.X, place.Y, Math.Max(pen.Size / 2, 0.01f), Frame.Size.X / Frame.Size.Y) is var left && ReferenceEquals(left, shot.Sketch)
                ? shot
                : shot with { Sketch = left });
            _sketchBefore = _desk.OpenShot!.Sketch;
            return;
        }

        if (_sketchBefore.Count >= Shot.MostStrokes)
        {
            return;
        }

        _line = _line is null ? new SketchStroke(pen.Color, pen.Size, StrokePath.From(place.X, place.Y)) : _line with { Path = _line.Path.To(place.X, place.Y) };
        var line = _line;
        _desk.ChangeShot((shot, _) => shot with { Sketch = [.. _sketchBefore, line] });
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

    /// <summary>
    /// Looks straight at an image when its mask can be painted, and from where
    /// the scene is seen when that ends. Returns whether anything changed.
    /// </summary>
    private bool Face()
    {
        var id = _desk.CanBrush ? _desk.Current!.Id : null;
        if (id == _faced)
        {
            return false;
        }

        if (id is null)
        {
            _faced = null;
            _desk.LookFromNear(null);
            return true;
        }

        if (_stage.Board(id) is not { } board || _desk.Scene is not { } scene)
        {
            // Not loaded yet.
            return false;
        }

        _faced = id;
        var facing = board.Right.Cross(board.Up).Normalized();
        var tilt = Math.Clamp(Mathf.RadToDeg(MathF.Asin(Math.Clamp(facing.Y, -1, 1))), -SteepestTilt, SteepestTilt);
        var view = new Viewpoint(SceneFinder.To(board.Middle), Mathf.RadToDeg(MathF.Atan2(facing.X, facing.Z)), tilt, 1, scene.View.Lens);
        var camera = SceneStage.CameraPlace(view).Basis;
        var tall = MathF.Tan(Mathf.DegToRad(view.FieldOfView / 2));
        var distance = Math.Max(Half(camera.X) / (tall * scene.FrameShape.Aspect), Half(camera.Y) / tall) * FacedMargin;
        _desk.LookFromNear(view with { Distance = Math.Clamp(distance, 0.05f, 2000) });
        return true;

        float Half(Vector3 way) => Math.Abs(board.Right.Dot(way)) + Math.Abs(board.Up.Dot(way));
    }

    /// <summary>Zooms, while painting so that what is under the pointer stays there.</summary>
    private void ZoomTo(float factor, Vector2 position)
    {
        if (!_desk.IsBrushing || OnImage(position) is not { } at)
        {
            Zoom(factor);
            return;
        }

        _desk.Look(view => Math.Clamp(view.Distance * factor, 0.05f, 2000) is var distance
            ? view with { Distance = distance, Target = SceneFinder.To(at.Point + ((SceneFinder.From(view.Target) - at.Point) * (distance / view.Distance))) }
            : view);
        _marks.QueueRedraw();
    }

    /// <summary>The place under the pointer on the image that is painted, also beside it: in fractions of the image, and in the scene.</summary>
    private (Vector2 Place, Vector3 Point)? OnImage(Vector2 position)
    {
        if (_desk.Current is not { } piece || _stage.Board(piece.Id) is not { } board
            || _finder.OnPlane(position, board.Right.Cross(board.Up).Normalized(), board.Middle) is not { } point)
        {
            return null;
        }

        var away = point - board.Middle;
        return (new Vector2(0.5f + (away.Dot(board.Right) / board.Right.LengthSquared() / 2), 0.5f - (away.Dot(board.Up) / board.Up.LengthSquared() / 2)), point);
    }

    /// <summary>The radius of the brush at a point, as a part of the longer edge of the image, and how far that reaches to its right and up in the scene.</summary>
    private (float Size, Vector3 Right, Vector3 Up)? BrushAt(Vector3 point)
    {
        if (_desk.Current is not { Picture: { } name } piece || _desk.Find(name) is not { } image || _stage.Board(piece.Id) is not { } board)
        {
            return null;
        }

        // A stretched image also stretches the brush, since it paints on the image and not on the scene.
        float longer = Math.Max(image.Width, image.Height);
        var (right, up) = (board.Right * 2 * longer / image.Width, board.Up * 2 * longer / image.Height);
        var edge = MathF.Sqrt(right.Length() * up.Length());
        var size = Math.Clamp(_desk.Brush.Size * _finder.PerPixel(point, _desk.Scene!.View) / edge, BrushStroke.Thinnest, BrushStroke.Widest);
        return (size, right * size, up * size);
    }

    private void BeginStroke(Vector2 position, bool isOpposite)
    {
        if (OnImage(position) is not { } at || _desk.Current is not { } piece || BrushAt(at.Point) is not { } brush)
        {
            return;
        }

        var strokes = _desk.IsMarking ? _desk.Area : piece.Strokes;
        if (strokes.Count >= Piece.MostStrokes)
        {
            _studio.Say($"An image can have {Piece.MostStrokes} strokes.");
            return;
        }

        _gesture = Gesture.Brush;
        (_strokesBefore, _marksArea) = (strokes, _desk.IsMarking);
        _stroke = new BrushStroke(
            _marksArea ? !isOpposite : _desk.Brush.Keeps != isOpposite, brush.Size, !_marksArea && _desk.Brush.MatchesColor, StrokePath.From(at.Place.X, at.Place.Y));
        if (!_marksArea)
        {
            _desk.Begin();
        }

        PaintStroke(piece);
    }

    private void GoOn(Vector2 position)
    {
        _marks.QueueRedraw();
        if (_stroke is not { } stroke || OnImage(position) is not { } at || _desk.Current is not { } piece)
        {
            return;
        }

        var (x, y) = stroke.Path[stroke.Path.Count - 1];
        if (at.Place.DistanceTo(new Vector2(x, y)) >= Math.Max(LeastStrokeStep, stroke.Size * StrokeStep))
        {
            _stroke = stroke with { Path = stroke.Path.To(at.Place.X, at.Place.Y) };
            PaintStroke(piece);
        }
    }

    private void PaintStroke(Piece piece)
    {
        IReadOnlyList<BrushStroke> strokes = [.. _strokesBefore, _stroke!];
        if (_marksArea)
        {
            _desk.MarkArea(strokes);
        }
        else
        {
            _desk.Paint(piece.Id, strokes);
        }
    }

    /// <summary>
    /// Begins to paint the asset that is worked on, or a new one. A new one
    /// is painted on a sheet as large as the picture, so what is painted is
    /// where it is seen.
    /// </summary>
    private void BeginPaint(Vector2 position, bool isOpposite, bool picks)
    {
        var scene = _desk.Scene!;
        if (picks)
        {
            _desk.Select(AssetAt(position));
            return;
        }

        var erases = (_desk.GuideTool == GuideTool.Erase) != isOpposite;
        if (_desk.Asset is not { Block: { } block } asset)
        {
            if (erases)
            {
                _studio.Say("Pick the asset to erase from in the list, or with Shift and a click.");
                return;
            }

            var aspect = scene.FrameShape.Aspect;
            var place = ToFrame(position);
            _stroke = new BrushStroke(true, SizeOnSheet(1 / Math.Max(Frame.Size.X, Frame.Size.Y)), false, StrokePath.From(place.X, place.Y));
            if (Guiding.Fit([_stroke], aspect) is not { } shown)
            {
                return;
            }

            _desk.Begin();
            var placement = Stand(scene.View, aspect, [_stroke], shown, null);
            if (_desk.AddAsset(new Block(Guid.NewGuid().ToString("N"), Guiding.NextColor(scene), aspect, shown) { Strokes = [_stroke] }, placement) is not { } id)
            {
                _desk.Settle();
                return;
            }

            (_gesture, _painted, _strokesBefore, _marksArea) = (Gesture.Paint, id, [], false);
            _sheet = (id, scene.View, placement);
            return;
        }

        if (block.Strokes.Count >= Piece.MostStrokes)
        {
            _studio.Say($"An asset can have {Piece.MostStrokes} strokes.");
            return;
        }

        if (OnSheet(asset, position) is not { } at)
        {
            _studio.Say($"{asset.Name} is seen from the side here. Face the camera, below in the panel, turns it to you.");
            return;
        }

        var point = Guiding.PointAt(asset.Placement, block.ShownAspect, (at.X - block.Shown.Left) / block.Shown.Width, (at.Y - block.Shown.Top) / block.Shown.Height);
        var pixel = _finder.PerPixel(new Vector3(point.X, point.Y, point.Z), scene.View);
        _stroke = new BrushStroke(!erases, SizeOnSheet(pixel / Guiding.EdgeOf(asset.Placement, block)), false, StrokePath.From(at.X, at.Y));
        (_gesture, _painted, _strokesBefore, _marksArea) = (Gesture.Paint, asset.Id, block.Strokes, false);
        _desk.Begin();
        PaintAsset();
    }

    private float SizeOnSheet(float pixel) => Math.Clamp(_desk.PaintSize * pixel, BrushStroke.Thinnest, BrushStroke.Widest);

    private void PaintOn(Vector2 position)
    {
        _marks.QueueRedraw();
        if (_stroke is not { } stroke || _painted is not { } id || _desk.Scene?.Find(id) is not { } asset || OnSheet(asset, position) is not { } at)
        {
            return;
        }

        var (x, y) = stroke.Path[stroke.Path.Count - 1];
        if (new Vector2(at.X - x, at.Y - y).Length() >= Math.Max(LeastStrokeStep, stroke.Size * StrokeStep))
        {
            _stroke = stroke with { Path = stroke.Path.To(at.X, at.Y) };
            PaintAsset();
        }
    }

    private void PaintAsset()
    {
        var id = _painted!;
        var asset = _desk.Scene!.Find(id)!;
        IReadOnlyList<BrushStroke> strokes = [.. _strokesBefore, _stroke!];

        // Only what is still where this view put it goes along when its foot turns out to be lower.
        var view = _desk.Scene.View;
        var isNew = _sheet is { } sheet && sheet.Id == id && sheet.View == view && sheet.Placement == asset.Placement && asset.Picture is null;
        _desk.PaintAsset(id, strokes, isNew ? shown => Stand(view, asset.Block!.Aspect, strokes, shown, id) : null);
        _sheet = isNew ? (id, view, _desk.Scene.Find(id)!.Placement) : null;
    }

    /// <summary>The place on the sheet of an asset under the pointer.</summary>
    private (float X, float Y)? OnSheet(Piece asset, Vector2 position)
    {
        var (from, direction) = _stage.Ray(ToFrame(position));
        return Guiding.Meet(asset.Placement, asset.Block!, new(from.X, from.Y, from.Z), new(direction.X, direction.Y, direction.Z));
    }

    /// <summary>
    /// Puts what was painted as far away as what its lowest point is on: an
    /// object, or the floor. Above the horizon it goes behind the scene.
    /// </summary>
    private Placement Stand(Viewpoint view, float aspect, IReadOnlyList<BrushStroke> strokes, Bounds shown, string? self)
    {
        const float Farthest = 4;
        const float Before = 0.995f;
        var depth = view.Distance * Farthest;
        if (Guiding.Foot(strokes, aspect) is var (x, y))
        {
            var foot = new Vector2(x, y);
            var (from, direction) = _stage.Ray(foot);
            var ahead = -_stage.CameraBasis.Z.Normalized();
            if (_stage.Pick(foot, id => id != self && _desk.Scene!.Find(id)?.Kind != PieceKind.Lamp) is { } hit)
            {
                depth = Math.Min(depth, (hit.Point - from).Dot(ahead) * Before);
            }

            if (new Plane(Vector3.Up, 0).IntersectsRay(from, direction) is { } floor)
            {
                depth = Math.Min(depth, (floor - from).Dot(ahead));
            }
        }

        return Guiding.OnSheet(view, aspect, Math.Max(depth, view.Distance * 0.05f), shown);
    }

    /// <summary>The asset seen under the pointer, or null.</summary>
    private string? AssetAt(Vector2 position) =>
        !IsCovered && _stage.Pick(ToFrame(position)) is { } hit && _desk.Scene?.Find(hit.Id)?.Block is not null ? hit.Id : null;

    /// <summary>Shows the next version of the asset under the wheel. Returns whether there is one.</summary>
    private bool StepUnder(InputEventMouseButton wheel)
    {
        const float Same = 24;
        if (!_desk.IsGuiding || _desk.GuideTool != GuideTool.Choose || _desk.IsAlone || IsBusy)
        {
            return false;
        }

        var id = _wheeled is { } last && last.At.DistanceTo(wheel.Position) < Same && _desk.Scene?.Find(last.Id) is not null ? last.Id : AssetAt(wheel.Position);
        if (id is null || _desk.VersionsOf(_desk.Scene!.Find(id)!).Count == 0)
        {
            _wheeled = null;
            return false;
        }

        _wheeled = (id, _wheeled is { } before && before.Id == id ? before.At : wheel.Position);
        _over = id;
        _desk.StepVersion(id, wheel.ButtonIndex == MouseButton.WheelUp ? -1 : 1);
        return true;
    }

    /// <summary>Turns the selected objects so that their fronts face the camera. Their middles stay.</summary>
    public void FaceCamera()
    {
        if (_desk.Scene is { View: var view })
        {
            _desk.ChangeSelected(piece => piece with { Placement = piece.Placement with { Turn = Guiding.FacingOf(view) } });
        }
    }

    private void Hover(Vector2 position)
    {
        _pointer = position;
        var over = _desk.IsGuiding && _desk.GuideTool == GuideTool.Choose && !_desk.IsAlone ? AssetAt(position) : null;
        if (over != _over && !(_wheeled is { } wheeled && wheeled.Id == _over && wheeled.At.DistanceTo(position) < 24))
        {
            (_over, _wheeled) = (over, null);
            _marks.QueueRedraw();
        }

        if (IsCovered && !_desk.IsDrawing)
        {
            (_hovered, MouseDefaultCursorShape) = (null, CursorShape.Arrow);
            return;
        }

        if ((_desk.IsBrushing || _desk.IsDrawing || _desk.IsPainting) && !_boxNext)
        {
            _hovered = null;
            MouseDefaultCursorShape = CursorShape.Cross;
            _marks.QueueRedraw();
            return;
        }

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
        if (_grip is not null || _dragging || _desk.IsPlain || _desk.IsBrushing || _desk.IsPainting || IsRendering || _desk.Scene is not { } scene)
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

        if (_desk.IsGuiding && _desk.Assets is { Count: > 0 } assets)
        {
            var at = _desk.Asset is { } asset ? assets.TakeWhile(other => other.Id != asset.Id).Count() : -1;
            if (way.Y != 0 || at < 0)
            {
                _desk.Select(assets[Mathf.PosMod(at < 0 ? 0 : at + (int)way.Y, assets.Count)].Id);
            }
            else
            {
                _desk.StepVersion(assets[at].Id, (int)way.X);
            }

            return true;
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

    public Vector2 ToFrame(Vector2 position) => (position - _picture.Position) / _picture.Size;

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

        if (_desk.IsPlain || _desk.IsBrushing || scene.Grade.Colors.IsNeutral)
        {
            FrameComposer.Use(_print, null);
        }
        else if (_studio.Grader.Find(scene.Grade) is { } table)
        {
            FrameComposer.Use(_print, table);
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
        (_moment.Position, _moment.Size) = (_picture.Position, size);
        _compass.Position = _picture.Position + new Vector2(size.X - SceneCompass.Diameter - 8, 8);
        var pixels = (Vector2I)(size * GetWindow().ContentScaleFactor).Round();
        if (_stage.FrameSize != pixels)
        {
            _stage.FrameSize = pixels;
        }

        _marks.QueueRedraw();
    }

    /// <summary>Tints what was painted for assets that show a picture, while they are painted.</summary>
    private sealed partial class PaintLayer : Control
    {
        private static readonly Vector2[] Whole = [new(0, 0), new(1, 0), new(1, 1), new(0, 1)];
        private readonly SceneCanvas _canvas;
        private readonly Dictionary<string, (IReadOnlyList<BrushStroke> Strokes, Bounds Bounds, ImageTexture Texture)> _shapes = [];

        public PaintLayer(SceneCanvas canvas)
        {
            _canvas = canvas;
            MouseFilter = MouseFilterEnum.Ignore;
            canvas._desk.Changed += QueueRedraw;
            canvas._stage.Drawn += QueueRedraw;
        }

        public override void _Draw()
        {
            var desk = _canvas._desk;
            if (!desk.IsPainting || desk.Scene is not { } scene || _canvas.IsCovered)
            {
                _shapes.Clear();
                return;
            }

            var eye = Guiding.EyeOf(scene.View);
            foreach (var piece in desk.Assets.Where(piece => !piece.Hidden && piece.Picture is not null)
                .OrderByDescending(piece => (Guiding.PointAt(piece.Placement, piece.Block!.ShownAspect, 0.5f, 0.5f) - eye).Length()))
            {
                var block = piece.Block!;
                if (!_shapes.TryGetValue(piece.Id, out var shape) || !ReferenceEquals(shape.Strokes, block.Strokes))
                {
                    if (Guiding.Fit(block.Strokes, block.Aspect) is not { } bounds)
                    {
                        _shapes.Remove(piece.Id);
                        continue;
                    }

                    var mask = Guiding.Matte(block.Strokes, block.Aspect, bounds, Guiding.MatteEdge);
                    using var picture = Image.CreateFromData(mask.Width, mask.Height, false, Image.Format.La8, mask.Values.SelectMany(value => new[] { byte.MaxValue, value }).ToArray());
                    _shapes[piece.Id] = shape = (block.Strokes, bounds, ImageTexture.CreateFromImage(picture));
                }

                var corners = Whole.Select(corner => shape.Bounds.At(corner.X, corner.Y))
                    .Select(at => Guiding.PointAt(piece.Placement, block.ShownAspect, (at.X - block.Shown.Left) / block.Shown.Width, (at.Y - block.Shown.Top) / block.Shown.Height))
                    .Select(point => _canvas._finder.OnCanvas(new Vector3(point.X, point.Y, point.Z))).OfType<Vector2>().ToArray();
                if (corners.Length == 4)
                {
                    DrawColoredPolygon(corners, new Color(block.Color) with { A = desk.IsSelected(piece.Id) ? 0.7f : 0.45f }, Whole, shape.Texture);
                }
            }
        }
    }

    /// <summary>Tints the area of an image that is to be changed.</summary>
    private sealed partial class AreaLayer : Control
    {
        private static readonly Color Tint = new(1f, 0.69f, 0.13f, 0.5f);
        private static readonly Vector2[] Whole = [new(0, 0), new(1, 0), new(1, 1), new(0, 1)];
        private readonly SceneCanvas _canvas;
        private IReadOnlyList<BrushStroke> _shown = [];
        private ImageTexture? _texture;

        public AreaLayer(SceneCanvas canvas)
        {
            _canvas = canvas;
            MouseFilter = MouseFilterEnum.Ignore;
            canvas._desk.Changed += QueueRedraw;
            canvas._stage.Drawn += QueueRedraw;
        }

        public override void _Draw()
        {
            var desk = _canvas._desk;
            if (!desk.IsBrushing || !desk.ShowsArea || desk.Area.Count == 0 || desk.Current is not { Picture: { } name } piece || desk.Find(name) is not { } image
                || _canvas._stage.Board(piece.Id) is not { } board)
            {
                return;
            }

            if (!ReferenceEquals(_shown, desk.Area))
            {
                _shown = desk.Area;
                var mask = Retouch.AreaOf(_shown, image.Width, image.Height);
                using var picture = Image.CreateFromData(mask.Width, mask.Height, false, Image.Format.La8, mask.Values.SelectMany(value => new[] { byte.MaxValue, value }).ToArray());
                _texture = ImageTexture.CreateFromImage(picture);
            }

            var corners = new[] { new Vector2(-1, 1), new Vector2(1, 1), new Vector2(1, -1), new Vector2(-1, -1) }
                .Select(corner => _canvas._finder.OnCanvas(board.Middle + (board.Right * corner.X) + (board.Up * corner.Y))).OfType<Vector2>().ToArray();
            if (corners.Length == 4)
            {
                DrawColoredPolygon(corners, Tint, Whole, _texture);
            }
        }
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
            if (_canvas._desk.IsPlaying)
            {
                return;
            }

            if (_canvas._desk.IsDrawing || _canvas.IsCovered)
            {
                if (_canvas._desk.IsDrawing && _canvas._pointer is { } at)
                {
                    var pen = _canvas._desk.Pen;
                    var radius = Math.Max(1.5f, pen.Erases ? Math.Max(pen.Size / 2, 0.01f) * frame.Size.Y : pen.Size * frame.Size.Y / 2);
                    DrawArc(at, radius + 1, 0, Mathf.Tau, 40, new Color(0, 0, 0, 0.7f), 2.5f, antialiased: true);
                    DrawArc(at, radius, 0, Mathf.Tau, 40, Palette.Text, 1.2f, antialiased: true);
                }

                return;
            }

            if (scene.Pieces.Count == 0 && !_canvas._desk.IsGuiding && _canvas._studio.Walls.Any(wall => wall.Images.Count > 0))
            {
                var words = "Click an image below to put it in the scene, or drag it to its place.";
                var width = Fonts.Medium.GetStringSize(words, fontSize: 15).X;
                DrawStyleBox(Boxes.Round(new Color(0, 0, 0, 0.55f), 10), new Rect2(Size.X / 2 - (width / 2) - 18, frame.GetCenter().Y - 22, width + 36, 44));
                this.DrawText(words, (Size.X - width) / 2, width + 2, Fonts.Medium, 15, Palette.Text, frame.GetCenter().Y);
            }

            if (_canvas._desk.IsBrushing && _canvas._grip is null)
            {
                DrawBrush();
            }
            else if (_canvas._desk.IsPainting && _canvas._grip is null)
            {
                DrawPaintBrush(scene);
            }
            else
            {
                DrawBoxes(frame);
            }

            SceneHandles.Draw(this, _canvas._desk.Tool, _canvas.Handles(), _canvas._hovered);
            if (_canvas._grip is { } grip)
            {
                DrawGuides(grip);
                DrawPointer(grip);
                DrawStatus(grip.Status);
            }

            DrawVersion(scene);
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

        /// <summary>The outlines of what is selected.</summary>
        private void DrawBoxes(Rect2 frame)
        {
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
        }

        /// <summary>The brush for assets, in the color it paints.</summary>
        private void DrawPaintBrush(Scene scene)
        {
            var desk = _canvas._desk;
            if (_canvas._pointer is not { } pointer)
            {
                return;
            }

            var color = desk.GuideTool == GuideTool.Erase ? Palette.Text : new Color(desk.Asset?.Block?.Color ?? Guiding.NextColor(scene));
            DrawArc(pointer, desk.PaintSize, 0, Mathf.Tau, 64, new Color(0, 0, 0, 0.6f), 4.5f, antialiased: true);
            DrawArc(pointer, desk.PaintSize, 0, Mathf.Tau, 64, color, 2.2f, antialiased: true);
        }

        /// <summary>Names the asset under the pointer, or else the picked one, and says which of its versions it shows.</summary>
        private void DrawVersion(Scene scene)
        {
            if ((_canvas._over ?? _canvas._desk.Asset?.Id) is not { } id || _canvas.IsBusy || scene.Find(id) is not { Block: { } block } piece || !_canvas._desk.IsGuiding || _canvas._desk.IsPainting
                || _canvas.Outline(id) is not { } outline)
            {
                return;
            }

            var count = _canvas._desk.VersionsOf(piece).Count;
            var words = count == 0 ? $"{piece.Name}, no versions yet" : $"{piece.Name}   {_canvas._desk.VersionAt(piece) + 1} of {count}";
            var width = Fonts.Medium.GetStringSize(words, fontSize: 14).X;
            var frame = _canvas.Frame;
            var box = new Rect2(
                Math.Clamp(outline.GetCenter().X - (width / 2) - 24, frame.Position.X + 6, Math.Max(frame.Position.X + 6, frame.End.X - width - 54)),
                Math.Clamp(outline.Position.Y - 40, frame.Position.Y + 6, frame.End.Y - 38),
                width + 48,
                32);
            DrawStyleBox(Boxes.Round(new Color(0, 0, 0, 0.7f), 8), box);
            DrawCircle(new Vector2(box.Position.X + 17, box.GetCenter().Y), 5.5f, new Color(block.Color), antialiased: true);
            this.DrawText(words, box.Position.X + 32, width + 2, Fonts.Medium, 14, Palette.Text, box.GetCenter().Y);
        }

        /// <summary>What the brush would cover where the pointer is.</summary>
        private void DrawBrush()
        {
            const int Corners = 64;
            if (_canvas._pointer is not { } pointer || _canvas.OnImage(pointer) is not { } at || _canvas.BrushAt(at.Point) is not { } brush)
            {
                return;
            }

            var ring = Enumerable.Range(0, Corners + 1).Select(corner => corner * Mathf.Tau / Corners)
                .Select(angle => _canvas._finder.OnCanvas(at.Point + (brush.Right * MathF.Cos(angle)) + (brush.Up * MathF.Sin(angle)))).ToArray();
            if (ring.Any(point => point is null))
            {
                return;
            }

            var points = ring.Select(point => point!.Value).ToArray();
            DrawPolyline(points, new Color(0, 0, 0, 0.6f), 3.5f, antialiased: true);
            DrawPolyline(points, Palette.Text, 1.5f, antialiased: true);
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
