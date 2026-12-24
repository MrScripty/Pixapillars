using Godot;
using Pixapillars.Scenes;
using Pixapillars.Ui;

namespace Pixapillars.App;

/// <summary>
/// The shots of a scene over time: a ruler, the shots themselves, their
/// sounds, and for the open one the keys of its camera and of everything
/// that moves in it. All of it can be dragged.
/// </summary>
public sealed partial class TimelineTracks : Control
{
    private const float Head = 132;
    private const float RulerHeight = 22;
    private const float ShotHeight = 46;
    private const float LaneHeight = 22;
    private const float Edge = 6;
    private const float DragStart = 4;
    private const float KeySize = 5.5f;
    private const float MostScale = 40;
    private readonly SceneDesk _desk;
    private readonly ScenePlayer _player;
    private readonly ShotPictures _pictures;
    private readonly ShotFiles _files;
    private float _scale = 2;
    private float _from;
    private float _down;
    private bool _fits = true;
    private Hit? _pressed;
    private Vector2 _pressedAt;
    private Vector2 _pointer;
    private bool _dragging;
    private bool _pans;
    private Shot? _shotBefore;
    private SoundClip? _soundBefore;
    private IReadOnlySet<KeyName> _keysBefore = new HashSet<KeyName>();
    private int? _insertBefore;

    public TimelineTracks(SceneDesk desk, ScenePlayer player, ShotPictures pictures, ShotFiles files)
    {
        (_desk, _player, _pictures, _files) = (desk, player, pictures, files);
        FocusMode = FocusModeEnum.All;
        ClipContents = true;
        AccessibilityName = "Timeline";
        CustomMinimumSize = new Vector2(0, RulerHeight + ShotHeight + LaneHeight);
        desk.Changed += Refresh;
        desk.Moved += QueueRedraw;
        player.Changed += Refresh;
        pictures.Changed += QueueRedraw;
        files.Arrived += QueueRedraw;
        Resized += Refresh;
        VisibilityChanged += Refresh;
    }

    /// <summary>What can be under the pointer.</summary>
    private enum Part
    {
        Ruler,
        Shot,
        ShotEnd,
        Key,
        Lane,
        Sound,
        SoundStart,
        SoundEnd,
        Head,
    }

    /// <summary>The sound that is picked, or null.</summary>
    public string? PickedSound { get; private set; }

    /// <summary>The user picked another sound.</summary>
    public event Action? Picked;

    /// <summary>Shows all of what plays at once.</summary>
    public void Fit()
    {
        _fits = true;
        Refresh();
    }

    public override void _Notification(int what)
    {
        if (what == NotificationFocusEnter || what == NotificationFocusExit)
        {
            QueueRedraw();
        }
    }

    public override void _GuiInput(InputEvent @event)
    {
        if (_desk.Whole is not { Shots.Count: > 0 })
        {
            return;
        }

        switch (@event)
        {
            case InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.WheelUp or MouseButton.WheelDown } wheel:
                Wheel(wheel, wheel.ButtonIndex == MouseButton.WheelUp ? 1 : -1);
                break;
            case InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.WheelLeft or MouseButton.WheelRight } wheel:
                Scroll(wheel.ButtonIndex == MouseButton.WheelLeft ? -60 : 60);
                break;
            case InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Right } when _pressed is not null:
                Cancel();
                break;
            case InputEventMouseButton { ButtonIndex: MouseButton.Middle } middle:
                _pans = middle.Pressed;
                break;
            case InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left } press:
                Press(press);
                break;
            case InputEventMouseButton { Pressed: false, ButtonIndex: MouseButton.Left } when _pressed is not null:
                Release();
                break;
            case InputEventMouseMotion motion:
                Move(motion);
                break;
            case InputEventKey { Pressed: true } key when Key(key):
                break;
            default:
                return;
        }

        AcceptEvent();
    }

    public override void _Draw()
    {
        DrawRect(new Rect2(Vector2.Zero, Size), Palette.Wall);
        if (_desk.Whole is not { Shots.Count: > 0 } scene)
        {
            this.DrawText("Make a shot of the view with +, and it appears here with its length.", 20, Size.X - 40, Fonts.Regular, 14, Palette.Muted);
            return;
        }

        var timeline = _desk.Timeline;
        var open = _desk.OpenShot is { Id: var id } ? timeline.Find(id) : null;
        DrawLanes(scene, timeline, open);
        DrawShots(timeline, open);
        DrawRuler(timeline);
        if (_dragging && _pressed?.Part == Part.Lane)
        {
            var box = new Rect2(_pressedAt, _pointer - _pressedAt).Abs();
            DrawRect(box, Palette.Text with { A = 0.08f });
            DrawRect(box, Palette.Text with { A = 0.7f }, filled: false, width: 1);
        }

        DrawPlayhead();
        if (HasFocus(true))
        {
            DrawStyleBox(Boxes.Outline(Palette.Safelight, 3, 2), new Rect2(Vector2.Zero, Size));
        }
    }

    private float X(float frame) => Head + (frame * _scale) - _from;

    private int FrameAt(float x) => (int)MathF.Floor((x - Head + _from) / _scale);

    private float LanesTop => RulerHeight + ShotHeight + 4;

    private void Refresh()
    {
        if (!IsVisibleInTree() || _desk.Whole is not { Shots.Count: > 0 })
        {
            QueueRedraw();
            return;
        }

        if (PickedSound is { } sound && _desk.Whole.Sounds.All(clip => clip.Id != sound))
        {
            PickedSound = null;
        }

        // While something is dragged the scale stays, for else it would run away from the pointer.
        if (_fits && _pressed is null && Size.X > Head + 40)
        {
            var (start, end) = _player.Range;
            _scale = Math.Clamp((Size.X - Head - 24) / Math.Max(1, end - start), 0.02f, MostScale);
            _from = (start * _scale) - 8;
        }

        _down = Math.Clamp(_down, 0, Math.Max(0, (LaneCount() * LaneHeight) - (Size.Y - LanesTop)));
        AccessibilityDescription = $"{Timeline.Code(_desk.Moment, _desk.Timeline.Rate)} in {_desk.OpenShot?.Name ?? "no shot"}, {Words.Count(_desk.PickedKeys.Count, "key", "keys")} picked";
        QueueRedraw();
    }

    /// <summary>The rows below the shots: first the sounds, packed so that none overlap, then the camera and what moves.</summary>
    private (IReadOnlyList<(SoundClip Clip, int Start, int Row)> Sounds, int SoundRows, IReadOnlyList<(string? Track, string Name)> Tracks) Lanes()
    {
        var ends = new List<int>();
        var sounds = new List<(SoundClip, int, int)>();
        foreach (var (clip, start) in _desk.Timeline.Sounds.OrderBy(sound => sound.Start))
        {
            var row = ends.FindIndex(end => end <= start);
            if (row < 0)
            {
                row = ends.Count;
                ends.Add(0);
            }

            ends[row] = start + clip.Length;
            sounds.Add((clip, start, row));
        }

        var tracks = new List<(string?, string)>();
        if (_desk.OpenShot is { } shot)
        {
            tracks.Add((null, "Camera"));
            tracks.AddRange(shot.Moves.Keys.Select(id => (Id: id, Piece: _desk.Whole!.Find(id))).Where(track => track.Piece is not null).Select(track => ((string?)track.Id, track.Piece!.Name)));
        }

        return (sounds, ends.Count, tracks);
    }

    private int LaneCount()
    {
        var (_, rows, tracks) = Lanes();
        return rows + tracks.Count;
    }

    private float LaneY(int lane) => LanesTop + (lane * LaneHeight) - _down;

    private void DrawLanes(Scene scene, Timeline timeline, PlacedShot? open)
    {
        var (sounds, soundRows, tracks) = Lanes();
        foreach (var (clip, start, row) in sounds)
        {
            DrawSound(clip, new Rect2(X(start), LaneY(row) + 1, clip.Length * _scale, LaneHeight - 2), timeline.Rate);
        }

        if (open is not null)
        {
            for (var index = 0; index < tracks.Count; index++)
            {
                DrawTrack(open, tracks[index].Track, LaneY(soundRows + index));
            }
        }

        // The names lie over what scrolls below them.
        DrawRect(new Rect2(0, LanesTop, Head, Size.Y - LanesTop), Palette.Wall);
        for (var row = 0; row < soundRows; row++)
        {
            DrawName(row == 0 ? "Sound" : string.Empty, "sound", LaneY(row), isPicked: false);
        }

        for (var index = 0; index < tracks.Count; index++)
        {
            var (track, name) = tracks[index];
            var icon = track is null ? "camera" : scene.Find(track)!.Kind switch { PieceKind.Lamp => "lamp", PieceKind.Shape => "cube", _ => "image" };
            DrawName(name, icon, LaneY(soundRows + index), track is not null && _desk.IsSelected(track));
        }

        DrawRect(new Rect2(0, 0, Size.X, LanesTop), Palette.Wall);
    }

    private void DrawName(string name, string icon, float y, bool isPicked)
    {
        if (name.Length > 0)
        {
            this.DrawIcon(icon, new Vector2(22, y + (LaneHeight / 2)), 15, Palette.Muted);
            this.DrawText(name, 36, Head - 44, Fonts.Regular, 13, isPicked ? Palette.Safelight : Palette.Muted, y + (LaneHeight / 2));
        }
    }

    private void DrawTrack(PlacedShot open, string? track, float y)
    {
        var middle = y + (LaneHeight / 2);
        DrawRect(new Rect2(X(open.Start), y + 2, open.Shot.Length * _scale, LaneHeight - 4), Palette.Panel);
        IReadOnlyList<IKey> keys = track is null ? open.Shot.Camera : open.Shot.Moves[track];
        for (var index = 0; index < keys.Count; index++)
        {
            var x = X(open.Start + keys[index].Frame + 0.5f);
            if (index + 1 < keys.Count && !IsAlike(keys[index], keys[index + 1]))
            {
                var next = X(open.Start + keys[index + 1].Frame + 0.5f);
                if (keys[index].Pace == Pace.Hold)
                {
                    DrawDashedLine(new Vector2(x, middle), new Vector2(next, middle), Palette.Faint, 1.5f, 3);
                }
                else
                {
                    DrawLine(new Vector2(x, middle), new Vector2(next, middle), Palette.Faint, keys[index].Pace == Pace.Smooth ? 3 : 1.5f);
                }
            }
        }

        foreach (var key in keys)
        {
            var at = new Vector2(X(open.Start + key.Frame + 0.5f), middle);
            var isPicked = _desk.PickedKeys.Contains(new KeyName(track, key.Frame));
            var isLate = key.Frame >= open.Shot.Length;
            Vector2[] shape = key.Pace == Pace.Hold
                ? [at + new Vector2(-KeySize, -KeySize), at + new Vector2(KeySize, -KeySize), at + new Vector2(KeySize, KeySize), at + new Vector2(-KeySize, KeySize)]
                : [at + new Vector2(0, -KeySize - 1), at + new Vector2(KeySize + 1, 0), at + new Vector2(0, KeySize + 1), at + new Vector2(-KeySize - 1, 0)];
            DrawColoredPolygon(shape, isPicked ? Palette.Safelight : isLate ? Palette.Lifted : Palette.Text);
            DrawPolyline([.. shape, shape[0]], Palette.Wall, 1, antialiased: true);
        }
    }

    /// <summary>Whether nothing moves between two keys.</summary>
    private static bool IsAlike(IKey left, IKey right) => (left, right) switch
    {
        (CameraKey one, CameraKey two) => one.View == two.View,
        (PlaceKey one, PlaceKey two) => one.Placement == two.Placement,
        _ => false,
    };

    private void DrawSound(SoundClip clip, Rect2 box, int rate)
    {
        var isPicked = clip.Id == PickedSound;
        DrawStyleBox(Boxes.Round(Palette.Raised, 4), box);
        var color = isPicked ? Palette.Safelight : Palette.Leaf;
        if (_files.Sound(clip.File) is { } sound)
        {
            var first = Math.Max(box.Position.X, Head);
            var last = Math.Min(box.End.X, Size.X);
            for (var x = MathF.Floor(first); x < last; x++)
            {
                // A pixel can stand for much of the sound; its loudest part is what is seen.
                var frame = (x - box.Position.X) / _scale;
                var at = (int)((frame + clip.Skip) / rate * Loudness.PerSecond);
                var until = Math.Max(at + 1, (int)((frame + (1 / _scale) + clip.Skip) / rate * Loudness.PerSecond));
                var loud = 0f;
                for (var part = Math.Max(0, at); part < Math.Min(until, sound.Peaks.Length); part++)
                {
                    loud = Math.Max(loud, sound.Peaks[part]);
                }

                var height = Math.Clamp(MathF.Sqrt(loud * clip.VolumeAt((int)frame)), 0.04f, 1) * (box.Size.Y - 4);
                DrawRect(new Rect2(x, box.GetCenter().Y - (height / 2), 1, height), color with { A = 0.75f });
            }
        }

        var from = Math.Max(box.Position.X, Head) + 6;
        this.DrawText(clip.Name, from, box.End.X - from - 6, Fonts.Medium, 12, Palette.Text, box.GetCenter().Y);
        if (isPicked)
        {
            DrawStyleBox(Boxes.Outline(Palette.Safelight, 4, 1), box);
        }
    }

    private void DrawShots(Timeline timeline, PlacedShot? open)
    {
        foreach (var placed in timeline.Shots)
        {
            var box = new Rect2(X(placed.Start) + 1, RulerHeight, (placed.Shot.Length * _scale) - 2, ShotHeight);
            if (box.End.X < Head || box.Position.X > Size.X || box.Size.X < 0.5f)
            {
                continue;
            }

            var isOpen = placed == open;
            DrawStyleBox(Boxes.Round(isOpen ? Palette.Lifted : Palette.Raised, 5), box);
            var isDragged = _dragging && _pressed is { Part: Part.Shot } hit && hit.Id == placed.Shot.Id;
            if (_pictures.Find(placed.Shot.Id) is { } picture)
            {
                var room = box.Grow(-3);
                var wide = Math.Min(room.Size.X, room.Size.Y * picture.GetWidth() / picture.GetHeight());
                if (wide > 2)
                {
                    var share = wide / (room.Size.Y * picture.GetWidth() / picture.GetHeight());
                    DrawTextureRectRegion(picture, new Rect2(room.Position, new Vector2(wide, room.Size.Y)), new Rect2(0, 0, picture.GetWidth() * share, picture.GetHeight()), new Color(1, 1, 1, isDragged ? 0.5f : 1));
                }

                var left = Math.Max(room.Position.X + wide + 8, Head + 6);
                this.DrawText(placed.Shot.Name, left, box.End.X - left - 6, Fonts.Medium, 13, isOpen ? Palette.Text : Palette.Muted, box.Position.Y + 15);
                this.DrawText(Timeline.Code(placed.Shot.Length, timeline.Rate), left, box.End.X - left - 6, Fonts.Regular, 12, Palette.Muted, box.Position.Y + 32);
            }
            else
            {
                this.DrawText(placed.Shot.Name, box.Position.X + 8, box.Size.X - 14, Fonts.Medium, 13, isOpen ? Palette.Text : Palette.Muted, box.GetCenter().Y);
            }

            DrawFades(placed.Shot, box);
            if (isOpen)
            {
                DrawStyleBox(Boxes.Outline(Palette.Text with { A = 0.85f }, 5, 1), box);
            }
        }

        if (_insertBefore is { } index)
        {
            var x = X(index < timeline.Shots.Count ? timeline.Shots[index].Start : timeline.Length);
            DrawRect(new Rect2(x - 1.5f, RulerHeight - 3, 3, ShotHeight + 6), Palette.Safelight);
        }

        DrawRect(new Rect2(0, 0, Head, LanesTop - 2), Palette.Wall);
        this.DrawIcon("film", new Vector2(22, RulerHeight + (ShotHeight / 2)), 16, Palette.Muted);
        this.DrawText("Shots", 36, Head - 44, Fonts.Regular, 13, Palette.Muted, RulerHeight + (ShotHeight / 2));
    }

    /// <summary>Triangles where a shot comes up from black or the one before, and where it ends in black.</summary>
    private void DrawFades(Shot shot, Rect2 box)
    {
        if (shot.Start != ShotStart.Cut && shot.StartFrames * _scale is > 2 and var begins)
        {
            var width = Math.Min(begins, box.Size.X);
            var color = shot.Start == ShotStart.Black ? new Color(0, 0, 0, 0.7f) : Palette.Safelight with { A = 0.45f };
            DrawColoredPolygon([box.Position, box.Position + new Vector2(width, 0), box.Position + new Vector2(0, box.Size.Y)], color);
        }

        if (shot.FadeOut * _scale is > 2 and var ends)
        {
            var width = Math.Min(ends, box.Size.X);
            DrawColoredPolygon([box.End, box.End - new Vector2(width, 0), box.End - new Vector2(0, box.Size.Y)], new Color(0, 0, 0, 0.7f));
        }
    }

    private void DrawRuler(Timeline timeline)
    {
        DrawRect(new Rect2(Head, 0, Size.X - Head, RulerHeight), Palette.Wall);
        var (start, end) = _player.Range;
        DrawRect(new Rect2(Math.Max(Head, X(start)), RulerHeight - 3, Math.Min(Size.X, X(end)) - Math.Max(Head, X(start)), 2), Palette.Lifted);

        // Whole seconds where there is room, else more of them.
        int[] steps = [1, 2, timeline.Rate / 2, timeline.Rate, timeline.Rate * 2, timeline.Rate * 5, timeline.Rate * 10, timeline.Rate * 30, timeline.Rate * 60, timeline.Rate * 300, timeline.Rate * 1800];
        var step = steps.Where(frames => frames > 0).FirstOrDefault(frames => frames * _scale >= 68, steps[^1]);
        for (var frame = Math.Max(0, FrameAt(Head) / step * step); X(frame) < Size.X; frame += step)
        {
            if (X(frame) >= Head)
            {
                DrawRect(new Rect2(X(frame), RulerHeight - 9, 1, 6), Palette.Faint);
                this.DrawText(Timeline.Code(frame, timeline.Rate), X(frame) + 4, 70, Fonts.Regular, 11, Palette.Muted, 9);
            }
        }
    }

    private void DrawPlayhead()
    {
        if (_desk.OpenShot is null)
        {
            return;
        }

        var x = X(_desk.Moment + 0.5f);
        if (x >= Head && x <= Size.X)
        {
            DrawRect(new Rect2(x - 0.75f, RulerHeight - 6, 1.5f, Size.Y), Palette.Safelight);
            DrawColoredPolygon([new Vector2(x - 6, RulerHeight - 14), new Vector2(x + 6, RulerHeight - 14), new Vector2(x + 6, RulerHeight - 8), new Vector2(x, RulerHeight - 2), new Vector2(x - 6, RulerHeight - 8)], Palette.Safelight);
        }
    }

    private Hit HitAt(Vector2 at)
    {
        var timeline = _desk.Timeline;
        var frame = FrameAt(at.X);
        if (at.X < Head)
        {
            var (_, rows, named) = Lanes();
            var lane = (int)MathF.Floor((at.Y - LanesTop + _down) / LaneHeight) - rows;
            return new Hit(Part.Head, at.Y >= LanesTop && lane >= 0 && lane < named.Count ? named[lane].Track : null, frame);
        }

        if (at.Y < RulerHeight)
        {
            return new Hit(Part.Ruler, null, frame);
        }

        if (at.Y < LanesTop)
        {
            // The end of a shot is where the next begins, and what is dragged there is the end.
            foreach (var placed in timeline.Shots)
            {
                if (Math.Abs(at.X - X(placed.End)) <= Math.Min(Edge, Math.Max(2, placed.Shot.Length * _scale / 3)))
                {
                    return new Hit(Part.ShotEnd, placed.Shot.Id, frame);
                }
            }

            return timeline.Shots.FirstOrDefault(placed => frame >= placed.Start && frame < placed.End) is { } under
                ? new Hit(Part.Shot, under.Shot.Id, frame)
                : new Hit(Part.Ruler, null, frame);
        }

        var (sounds, soundRows, tracks) = Lanes();
        var row = (int)MathF.Floor((at.Y - LanesTop + _down) / LaneHeight);
        foreach (var (clip, start, _) in sounds.Where(sound => sound.Row == row))
        {
            var (from, to) = (X(start), X(start + clip.Length));
            if (at.X >= from - 3 && at.X <= to + 3)
            {
                var edge = Math.Min(Edge, (to - from) / 4);
                return new Hit(at.X <= from + edge ? Part.SoundStart : at.X >= to - edge ? Part.SoundEnd : Part.Sound, clip.Id, frame);
            }
        }

        if (row >= soundRows && row - soundRows < tracks.Count && _desk.OpenShot is { } shot)
        {
            var track = tracks[row - soundRows].Track;
            var start = timeline.Find(shot.Id)!.Start;
            var near = shot.All().Where(key => key.Track == track)
                .Select(key => (Key: key, Away: Math.Abs(X(start + key.Frame + 0.5f) - at.X)))
                .Where(key => key.Away <= KeySize + 3).OrderBy(key => key.Away).ToArray();
            if (near.Length > 0)
            {
                return new Hit(Part.Key, track, near[0].Key.Frame);
            }
        }

        return new Hit(Part.Lane, null, frame);
    }

    private void Press(InputEventMouseButton press)
    {
        GrabFocus(true);
        var hit = HitAt(press.Position);
        (_pressed, _pressedAt, _pointer, _dragging) = (hit, press.Position, press.Position, false);
        switch (hit.Part)
        {
            case Part.Ruler when press.DoubleClick:
                _pressed = null;
                Fit();
                break;
            case Part.Ruler:
                Scrub(press.Position);
                break;
            case Part.Head:
                if (hit.Id is { } id)
                {
                    _desk.Select(id, more: press.ShiftPressed);
                }

                _pressed = null;
                break;
            case Part.Key:
                PickSound(null);
                var key = new KeyName(hit.Id, hit.Frame);
                if (press.ShiftPressed)
                {
                    _desk.PickKeys(_desk.PickedKeys.Contains(key) ? _desk.PickedKeys.Where(other => other != key) : _desk.PickedKeys.Append(key));
                }
                else if (!_desk.PickedKeys.Contains(key))
                {
                    _desk.PickKeys([key]);
                }

                break;
            case Part.Sound or Part.SoundStart or Part.SoundEnd:
                PickSound(hit.Id);
                break;
        }
    }

    private void Move(InputEventMouseMotion motion)
    {
        _pointer = motion.Position;
        if (_pans)
        {
            Scroll(-motion.Relative.X);
            _down -= motion.Relative.Y;
            Refresh();
            return;
        }

        if (_pressed is not { } hit)
        {
            MouseDefaultCursorShape = HitAt(motion.Position).Part switch
            {
                Part.ShotEnd or Part.SoundStart or Part.SoundEnd => CursorShape.Hsize,
                Part.Shot or Part.Key or Part.Sound => CursorShape.PointingHand,
                _ => CursorShape.Arrow,
            };
            return;
        }

        if (!_dragging && hit.Part != Part.Ruler)
        {
            if (Math.Abs(motion.Position.X - _pressedAt.X) < DragStart && (hit.Part != Part.Lane || motion.Position.DistanceTo(_pressedAt) < DragStart))
            {
                return;
            }

            _dragging = true;
            if (hit.Part is not (Part.Lane or Part.Shot))
            {
                _desk.Begin();
                _shotBefore = hit.Part == Part.Key ? _desk.OpenShot : hit.Id is { } id ? _desk.Whole!.FindShot(id) : null;
                _soundBefore = _desk.Whole!.Sounds.FirstOrDefault(sound => sound.Id == hit.Id);
                _keysBefore = _desk.PickedKeys;
            }
        }

        Drag(hit, (int)MathF.Round((motion.Position.X - _pressedAt.X) / _scale));
    }

    private void Drag(Hit hit, int by)
    {
        switch (hit.Part)
        {
            case Part.Ruler:
                Scrub(_pointer);
                break;
            case Part.ShotEnd when _shotBefore is { } shot:
                _desk.ChangeShot(shot.Id, now => now with { Length = Math.Clamp(shot.Length + by, 1, Shot.Longest) });
                break;
            case Part.Shot:
                var shots = _desk.Timeline.Shots;
                _insertBefore = shots.TakeWhile(placed => X(placed.Start + (placed.Shot.Length / 2f)) < _pointer.X).Count();
                QueueRedraw();
                break;
            case Part.Key when _shotBefore is { } shot && _keysBefore.Count > 0:
                _desk.MoveKeys(shot, _keysBefore, by);
                break;
            case Part.Lane:
                PickWithin(new Rect2(_pressedAt, _pointer - _pressedAt).Abs());
                break;
            case Part.Sound or Part.SoundStart or Part.SoundEnd when _soundBefore is { } sound:
                ChangeSound(sound.Id, _ => Changed(hit.Part, sound, by));
                break;
        }
    }

    private SoundClip Changed(Part part, SoundClip before, int by)
    {
        var start = (_desk.Timeline.Find(before.Shot)?.Start ?? 0) + before.At;
        var most = (int)Math.Ceiling(before.Seconds * _desk.Timeline.Rate);
        switch (part)
        {
            case Part.SoundStart:
                // The rest stays where it is, only more or less of the beginning is heard.
                by = Math.Clamp(by, -Math.Min(before.Skip, start), before.Length - 1);
                return Cutting.Place(before, _desk.Timeline, start + by) with { Skip = before.Skip + by, Length = before.Length - by };
            case Part.SoundEnd:
                return before with { Length = Math.Clamp(before.Length + by, 1, Math.Max(1, most - before.Skip)) };
            default:
                return Cutting.Place(before, _desk.Timeline, Math.Clamp(start + by, 0, Math.Max(0, _desk.Timeline.Length - 1)));
        }
    }

    private void Release()
    {
        var (hit, wasDragged) = (_pressed!, _dragging);
        var before = _insertBefore;
        (_pressed, _dragging, _insertBefore) = (null, false, null);
        switch (hit.Part)
        {
            case Part.Shot when wasDragged && before is { } index:
                _desk.ChangeShots(scene => Cutting.Move(scene, hit.Id!, index));
                break;
            case Part.Shot:
                _player.Jump(hit.Frame);
                break;
            case Part.ShotEnd when !wasDragged:
                break;
            case Part.Key when !wasDragged:
                if (_desk.PickedKeys.Count == 1)
                {
                    _desk.Seek(hit.Frame);
                }

                break;
            case Part.Lane when !wasDragged:
                PickSound(null);
                _desk.PickKeys([]);
                break;
            case Part.ShotEnd or Part.Key or Part.Sound or Part.SoundStart or Part.SoundEnd when wasDragged:
                _desk.Settle();
                break;
        }

        Refresh();
    }

    private void Cancel()
    {
        var wasChanging = _dragging && _pressed?.Part is not (Part.Lane or Part.Shot or Part.Ruler);
        (_pressed, _dragging, _insertBefore) = (null, false, null);
        if (wasChanging)
        {
            _desk.Cancel();
            _desk.PickKeys(_keysBefore);
        }

        Refresh();
    }

    private void Scrub(Vector2 at) => _player.Jump(Math.Clamp(FrameAt(at.X), 0, Math.Max(0, _desk.Timeline.Length - 1)));

    private void PickWithin(Rect2 box)
    {
        var (_, soundRows, tracks) = Lanes();
        if (_desk.OpenShot is not { } shot)
        {
            return;
        }

        var start = _desk.Timeline.Find(shot.Id)!.Start;
        _desk.PickKeys(shot.All().Where(key =>
        {
            var row = tracks.Select((track, index) => (track, index)).FirstOrDefault(track => track.track.Track == key.Track, (default, -1)).index;
            return row >= 0 && box.Grow(2).HasPoint(new Vector2(X(start + key.Frame + 0.5f), LaneY(soundRows + row) + (LaneHeight / 2)));
        }).ToArray());
    }

    private void PickSound(string? id)
    {
        if (PickedSound != id)
        {
            PickedSound = id;
            Picked?.Invoke();
            QueueRedraw();
        }
    }

    private void ChangeSound(string id, Func<SoundClip, SoundClip> change) =>
        _desk.ChangeShots(scene => scene with { Sounds = scene.Sounds.Select(sound => sound.Id == id ? change(sound) : sound).ToArray() });

    private void Wheel(InputEventMouseButton wheel, int way)
    {
        var turns = way * (wheel.Factor > 0 ? wheel.Factor : 1);
        if (wheel.CtrlPressed)
        {
            // What is under the pointer stays there.
            var under = (wheel.Position.X - Head + _from) / _scale;
            _scale = Math.Clamp(_scale * MathF.Pow(1.2f, turns), 0.02f, MostScale);
            _from = (under * _scale) - (wheel.Position.X - Head);
            _fits = false;
            Scroll(0);
        }
        else if (wheel.Position.X < Head || wheel.ShiftPressed)
        {
            _down -= turns * LaneHeight;
            Refresh();
        }
        else
        {
            Scroll(-turns * 60);
        }
    }

    private void Scroll(float by)
    {
        var next = Math.Clamp(_from + by, -40, Math.Max(-40, (_desk.Timeline.Length * _scale) - ((Size.X - Head) / 2)));
        _fits &= by == 0 || next == _from;
        _from = next;
        QueueRedraw();
    }

    private bool Key(InputEventKey key)
    {
        if (key.CtrlPressed || key.AltPressed)
        {
            return false;
        }

        var step = key.ShiftPressed ? 10 : 1;
        switch (key.Keycode)
        {
            case Godot.Key.Left:
                _player.Jump(Math.Max(0, _desk.Moment - step));
                break;
            case Godot.Key.Right:
                _player.Jump(Math.Min(_desk.Timeline.Length - 1, _desk.Moment + step));
                break;
            case Godot.Key.Up:
                _desk.SeekKey(forward: false);
                break;
            case Godot.Key.Down:
                _desk.SeekKey(forward: true);
                break;
            case Godot.Key.Home:
                _player.Jump(_player.Range.Start);
                break;
            case Godot.Key.End:
                _player.Jump(_player.Range.End - 1);
                break;
            case Godot.Key.Escape when _pressed is not null:
                Cancel();
                break;
            case Godot.Key.Delete or Godot.Key.X or Godot.Key.Backspace when PickedSound is { } sound:
                _desk.ChangeShots(scene => scene with { Sounds = scene.Sounds.Where(clip => clip.Id != sound).ToArray() });
                break;
            case Godot.Key.Delete or Godot.Key.X or Godot.Key.Backspace when _desk.PickedKeys.Count > 0:
                _desk.DeleteKeys();
                break;
            case Godot.Key.Delete or Godot.Key.X or Godot.Key.Backspace:
                // Nothing is picked here, and the objects in the scene aren't meant.
                break;
            default:
                return false;
        }

        return true;
    }

    private sealed record Hit(Part Part, string? Id, int Frame);
}
