using Godot;
using Pixapillars.Scenes;
using Pixapillars.Tracking;
using Pixapillars.Ui;

namespace Pixapillars.App;

/// <summary>
/// Looking at shots to say what should change: the status of the open shot, its
/// notes, and pins on the picture and on the objects in it.
/// </summary>
public sealed partial class ReviewPage : VBoxContainer
{
    private const int OnFrame = 0;
    private readonly Studio _studio;
    private readonly SceneDesk _desk;
    private readonly Tracker _tracker;
    private readonly SceneCanvas _canvas;
    private readonly SceneStage _stage;
    private readonly Label _title = Layouts.Text(string.Empty, 16, font: Fonts.Strong);
    private readonly ProgressButton _progress;
    private readonly UiButton _compare = new("Compare", "compare") { TooltipText = "Compare the shot as it is now with the last version that was different" };
    private readonly Segmented _target = new("Pin notes to", ("Frame", "A click pins a note to this frame of the shot"), ("Object", "A click pins a note to the object under it, which it then follows")) { Selected = OnFrame };
    private readonly UiButton _whole = new("Whole shot", "note") { TooltipText = "Write a note about the shot as a whole" };
    private readonly Segmented _reach = new("Notes of", ("This shot", null), ("Whole scene", null)) { Selected = 0 };
    private readonly VBoxContainer _shotFields;
    private readonly NotesPanel _notes;

    public ReviewPage(Studio studio, PopoverLayer popovers, SceneCanvas canvas, SceneStage stage)
    {
        (_studio, _desk, _tracker, _canvas, _stage) = (studio, studio.Desk, studio.Tracker, canvas, stage);
        _progress = new ProgressButton(popovers);
        _progress.Chosen += progress => _tracker.Try(() => _tracker.SetAsync(_desk.Project!, _desk.Whole!.Id, _desk.OpenShot!.Id, progress, _tracker.Me));
        _title.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        _compare.Pressed += () => CompareAsked?.Invoke(LastOther());
        _notes = new NotesPanel(studio, popovers);
        _notes.NoteChosen += Visit;
        _whole.Pressed += () => _notes.Compose(new NoteDraft(OnShot(null, null), _desk.OpenShot!.Name));
        _reach.Chosen += _ => Refresh();
        _target.Chosen += _ => Refresh();
        _shotFields = new VBoxContainer().Gap(12).With(_title, new HBoxContainer().Gap(6).With(_progress.Grow(), _compare));
        this.Gap(16).With(
            _shotFields,
            Sections.Section("New note", Layouts.Paragraph("Click in the picture to pin a note there.", 13), new HBoxContainer().Gap(6).With(_target.Grow(), _whole), _notes.Composer),
            Sections.Section("Notes", _reach, _notes));
        Pins = new NotePins
        {
            Notes = () => _notes.Notes,
            Locate = Locate,
            Selected = () => _notes.Selected,
            Draft = () => _notes.Draft?.Anchor,
            TakesClicks = true,
            Visible = false,
        };
        Pins.Placed += Place;
        Pins.Chosen += note =>
        {
            _notes.Choose(note.Id);
            Visit(note);
        };
        _desk.Changed += Refresh;
        _desk.Moved += Refresh;
        _tracker.Changed += Refresh;
        VisibilityChanged += Refresh;
    }

    /// <summary>The user wants to compare a version with the shot as it is now.</summary>
    public event Action<ShotVersion>? CompareAsked;

    /// <summary>Lies over the picture.</summary>
    public NotePins Pins { get; }

    /// <summary>Begins to look at the open shot, or at the first.</summary>
    public void Begin()
    {
        Pins.Visible = true;
        _desk.Select(null);
        _desk.Record(false);
        if (_desk.OpenShot is null && _desk.Whole is { Shots: [var first, ..] })
        {
            _desk.Enter(first.Id);
        }
        else
        {
            _desk.LookThroughCamera();
        }
    }

    public void End()
    {
        Pins.Visible = false;
        _notes.Compose(null);
    }

    /// <summary>Opens a note and goes to what it is about.</summary>
    public void Choose(Note note)
    {
        if (note.Anchor.OfShot is { } shot && _desk.OpenShot?.Id != shot.Shot)
        {
            _desk.Enter(shot.Shot);
        }

        Refresh();
        _notes.Choose(note.Id);
        Visit(note);
    }

    private void Refresh()
    {
        if (!IsVisibleInTree() || _desk is not { Project: { } project, Whole: { } scene })
        {
            return;
        }

        var shot = _desk.OpenShot;
        _shotFields.Visible = _target.Visible = _whole.Visible = _reach.Visible = shot is not null;
        if (shot is not null)
        {
            _title.Text = shot.Name;
            var (progress, hasChanged) = _tracker.Of(project, scene, shot);
            _progress.Show(progress, hasChanged, !_tracker.IsLocked(project));
            _compare.Disabled = Versions().Count == 0;
        }

        var ofAll = shot is null || _reach.Selected == 1;
        _notes.Show(
            project,
            note => note.Anchor.Scene == scene.Id && (ofAll || note.Anchor.OfShot is null || note.Anchor.OfShot == new ShotName(scene.Id, shot!.Id)),
            ofAll ? "No one has pinned a note in this scene yet." : "No one has pinned a note to this shot yet.");
    }

    private ShotVersion LastOther()
    {
        var now = _tracker.PrintOf(_desk.Whole!, _desk.OpenShot!);
        return Versions() is var versions && versions.LastOrDefault(version => version.Print != now) is { } other ? other : versions[^1];
    }

    private IReadOnlyList<ShotVersion> Versions() => _desk is { Project: { } project, Whole: { } scene, OpenShot: { } shot } ? _tracker.Of(project).VersionsOf(new ShotName(scene.Id, shot.Id)) : [];

    /// <summary>Goes to the shot and the frame of a note.</summary>
    private void Visit(Note note)
    {
        if (note.Anchor.OfShot is not { } shot || shot.Scene != _desk.Whole?.Id || _desk.Whole.FindShot(shot.Shot) is not { } found)
        {
            return;
        }

        if (_desk.OpenShot?.Id != found.Id)
        {
            _desk.Enter(found.Id);
        }

        if (note.Anchor.Frame is { } frame)
        {
            _desk.Seek(Math.Min(frame, found.Length - 1));
        }

        if (note.Anchor.Kind == NoteAnchor.Time)
        {
            _desk.LookThroughCamera();
        }
    }

    private void Place(Vector2 at)
    {
        if (_desk is not { Project: { } project, Whole: { } scene } || _tracker.IsLocked(project) || _desk.IsPlaying)
        {
            return;
        }

        var place = _canvas.ToFrame(at);
        if (_desk.OpenShot is { } shot && _target.Selected == OnFrame)
        {
            if (!_desk.IsThroughCamera)
            {
                _desk.LookThroughCamera();
                _studio.Say("Now you look through the camera of the shot again. Click where the note belongs.");
            }
            else if (new Rect2(0, 0, 1, 1).HasPoint(place))
            {
                var area = new NoteArea(place.X, place.Y);
                _notes.Compose(new NoteDraft(OnShot(_desk.Playhead, area), shot.IsMoving || shot.Shows == ShotContent.Clip ? $"{shot.Name}, frame {_desk.Playhead}" : shot.Name));
            }
        }
        else if (!MomentLayer.Covers(_desk.OpenShot) && _stage.Pick(place, id => scene.Find(id) is { Kind: not PieceKind.Lamp, Picture: not null }) is var (id, point) && OnObject(scene, id, point) is { } anchor)
        {
            _notes.Compose(new NoteDraft(anchor, scene.Find(id)!.Name + (_desk.OpenShot is { } seen ? $" in {seen.Name}" : string.Empty)));
        }
        else
        {
            _studio.Say(_desk.OpenShot is null ? "Click an object to pin a note to it. To pin notes to frames, open a shot." : "There is no object there. Choose Frame to pin the note to the picture.");
        }
    }

    private NoteAnchor OnShot(int? frame, NoteArea? area)
    {
        var (scene, shot) = (_desk.Whole!, _desk.OpenShot!);
        return new NoteAnchor
        {
            Kind = NoteAnchor.Time,
            Item = shot.Id,
            Scene = scene.Id,
            Seconds = Math.Round((frame ?? 0) / (double)scene.FrameRate, 4),
            Frame = frame,
            Area = area,
            Print = _tracker.PrintOf(scene, shot),
        };
    }

    private NoteAnchor? OnObject(Scene scene, string id, Vector3 point)
    {
        if (scene.Find(id) is not { Picture: { } name } || _desk.Find(name) is not { } image || _stage.OnBody(id, point) is not { } place)
        {
            return null;
        }

        var on = new NoteAnchor
        {
            Kind = NoteAnchor.Spot,
            Item = image.Id,
            Scene = scene.Id,
            Shot = _desk.OpenShot?.Id,
            Frame = _desk.OpenShot is null ? null : _desk.Playhead,
            Piece = id,
            Print = ShotUses.PrintOf(image),
        };
        return _stage.ShowsPicture(id)
            ? on with { Kind = NoteAnchor.Point, Area = new NoteArea(Math.Clamp(place.X, 0, 1), Math.Clamp(place.Y, 0, 1)) }
            : on with { X = place.X, Y = place.Y, Z = place.Z, View = _stage.ViewOf(id) };
    }

    private (Vector2, bool)? Locate(NoteAnchor anchor)
    {
        if (_desk.Whole is not { } scene || anchor.Scene != scene.Id)
        {
            return null;
        }

        if (anchor.Kind == NoteAnchor.Time)
        {
            var shot = _desk.OpenShot;
            var isNow = shot is not null && (shot.IsMoving || shot.Shows == ShotContent.Clip ? anchor.Frame == _desk.Playhead : !_desk.IsPlaying);
            return shot?.Id == anchor.Item && isNow && anchor.Area is { } area && _desk.IsThroughCamera ? (_canvas.FromFrame(new Vector2((float)area.X, (float)area.Y)), false) : null;
        }

        if (anchor.Piece is not { } id || MomentLayer.Covers(_desk.OpenShot) || scene.Find(id)?.Picture?.Image != anchor.Item)
        {
            return null;
        }

        var place = anchor.Area is { } spot ? new Vector3((float)spot.X, (float)spot.Y, 0) : new Vector3((float)anchor.X!, (float)anchor.Y!, (float)anchor.Z!);
        if (_stage.InWorld(id, place) is not { } point || _stage.Place(point) is not { } at || !new Rect2(0, 0, 1, 1).HasPoint(at))
        {
            return null;
        }

        var (from, _) = _stage.Ray(at);
        var isHidden = _stage.Pick(at) is { } front && front.Point.DistanceTo(from) < point.DistanceTo(from) * 0.985f;
        return (_canvas.FromFrame(at), isHidden);
    }
}
