using Godot;
using Pixapillars.Library;
using Pixapillars.Scenes;
using Pixapillars.Tracking;
using Pixapillars.Ui;

namespace Pixapillars.App;

/// <summary>All shots and assets of a project with how far they are, and which shot uses what.</summary>
public sealed partial class TrackView : Control
{
    private const int PageShots = 0;
    private const int PageNotes = 2;
    private const float NotesWidth = 760;
    private const string AnyStatus = "any";
    private readonly Studio _studio;
    private readonly Tracker _tracker;
    private readonly PopoverLayer _popovers;
    private readonly VersionPictures _pictures;
    private readonly Label _title = Layouts.Text(string.Empty, 18, font: Fonts.Strong);
    private readonly Label _summary = Layouts.Text(string.Empty, 13, Palette.Muted);
    private readonly Segmented _page = new("Show", ("Shots", null), ("Assets", null), ("Notes", null)) { Selected = 0 };
    private readonly Dropdown _status;
    private readonly VBoxContainer _rows = new VBoxContainer().Gap(6);
    private readonly Label _empty = Layouts.Paragraph(string.Empty, 15);
    private readonly NotesPanel _notes;
    private Project? _project;
    private string _filter = AnyStatus;
    private Control? _before;

    public TrackView(Studio studio, PopoverLayer popovers, VersionPictures pictures)
    {
        (_studio, _tracker, _popovers, _pictures) = (studio, studio.Tracker, popovers, pictures);
        Visible = false;
        MouseFilter = MouseFilterEnum.Stop;
        AccessibilityName = "Shots and assets of the project";
        _status = new Dropdown(popovers, "Status") { CustomMinimumSize = new Vector2(190, 36) };
        _status.Chosen += value =>
        {
            _filter = value;
            Refresh();
        };
        _page.Chosen += _ => Refresh();
        _notes = new NotesPanel(studio, popovers) { HasGoTo = true, CustomMinimumSize = new Vector2(NotesWidth, 0), SizeFlagsHorizontal = SizeFlags.ShrinkCenter };
        _notes.AddChild(_notes.Composer);
        _notes.NoteChosen += note =>
        {
            NoteAsked?.Invoke(_project!, note);
        };
        var close = UiButton.OfIcon("close", "Close (Esc)");
        close.Pressed += Close;
        var names = new VBoxContainer().Gap(2).With(_title, _summary).Grow();
        var scroll = new ScrollContainer { HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled, FollowFocus = true }.Grow(vertical: true);
        scroll.AddChild(Layouts.Pad(new VBoxContainer().With(_empty, _rows.Grow(), _notes).Grow(), 0, 0, 12, 24).Grow());
        AddChild(new ColorRect { Color = Palette.Wall, MouseFilter = MouseFilterEnum.Ignore }.Fill());
        AddChild(Layouts.Pad(new VBoxContainer().Gap(16).With(new HBoxContainer().Gap(12).With(names, _page, _status, close), scroll), 28, 18, 16, 0).Fill());
        _tracker.Changed += Refresh;
        pictures.Changed += Redraw;
        studio.Changed += Refresh;
        studio.WallChanged += Refresh;
    }

    /// <summary>The user wants to work on a shot.</summary>
    public event Action<Project, Scene, Shot>? ShotAsked;

    /// <summary>The user wants to see what a note is about.</summary>
    public event Action<Project, Note>? NoteAsked;

    /// <summary>The user wants to see an asset.</summary>
    public event Action<Project, GalleryImage>? AssetAsked;

    /// <summary>Finds a picture of a shot that has no kept version, or null.</summary>
    public Func<string, Texture2D?> Current { get; set; } = _ => null;

    public bool IsOpen => Visible;

    public void Open(Project project)
    {
        (_project, _filter) = (project, AnyStatus);
        _before = GetViewport().GuiGetFocusOwner();
        Visible = true;
        Refresh();
        (_rows.GetChildCount() > 0 ? _rows.GetChild<Control>(0) : _status).GrabFocus(true);
    }

    public void Close()
    {
        if (Visible)
        {
            Visible = false;
            if (IsInstanceValid(_before) && _before!.IsVisibleInTree())
            {
                _before.GrabFocus(true);
            }
        }
    }

    public override void _UnhandledKeyInput(InputEvent @event)
    {
        if (Visible && @event is InputEventKey { Pressed: true } key)
        {
            if (key.Keycode == Key.Escape)
            {
                Close();
            }

            GetViewport().SetInputAsHandled();
        }
    }

    private void Redraw()
    {
        foreach (var row in _rows.GetChildren().OfType<Row>())
        {
            row.QueueRedraw();
        }
    }

    private void Refresh()
    {
        if (!Visible || _project is not { } project)
        {
            return;
        }

        if (!_studio.Book.Projects.Contains(project))
        {
            Close();
            return;
        }

        _title.Text = project.Name;
        var isNotes = _page.Selected == PageNotes;
        (_notes.Visible, _rows.Visible, _status.Visible) = (isNotes, !isNotes, !isNotes);
        if (isNotes)
        {
            _empty.Visible = false;
            var all = _tracker.Of(project).Notes.Values.ToArray();
            _summary.Text = all.Length == 0 ? string.Empty : $"{all.Count(note => note.Resolved is null):N0} open, {all.Count(note => note.Resolved is not null):N0} resolved";
            _notes.Show(project, _ => true, "There are no notes yet. Pin them to shots and objects under Review in a scene, or to an image in the viewer.");
            return;
        }

        var isShots = _page.Selected == PageShots;
        var lines = isShots
            ? project.Scenes.SelectMany(scene => scene.Shots.Select(shot => ShotLine(project, scene, shot))).ToArray()
            : _tracker.AssetsOf(project).Select(asset => AssetLine(project, asset)).ToArray();
        var counts = ProgressLook.All.Select(progress => (progress, Count: lines.Count(line => line.Progress == progress))).ToArray();
        _summary.Text = lines.Length == 0 ? string.Empty : string.Join(", ", counts.Where(pair => pair.Count > 0).Select(pair => $"{pair.Count:N0} {pair.progress.Name().ToLowerInvariant()}"));
        _status.Show(
            [new Choice(AnyStatus, "Every status"), .. counts.Select(pair => new Choice($"{pair.progress}", $"{pair.progress.Name()} ({pair.Count:N0})"))], _filter, string.Empty);
        var shown = lines.Where(line => _filter == AnyStatus || $"{line.Progress}" == _filter).ToArray();
        _empty.Visible = shown.Length == 0;
        _empty.Text = lines.Length > 0 ? "None has this status."
            : isShots ? "There are no shots yet. Open a scene of this project and make some on its board."
            : "There are no assets yet. Put images in a group of this project, or in one of its scenes.";

        // Rows are kept, so that the focus and the scrolling stay where they are.
        while (_rows.GetChildCount() > shown.Length)
        {
            var last = _rows.GetChild(_rows.GetChildCount() - 1);
            _rows.RemoveChild(last);
            last.QueueFree();
        }

        while (_rows.GetChildCount() < shown.Length)
        {
            _rows.AddChild(new Row(this));
        }

        for (var index = 0; index < shown.Length; index++)
        {
            _rows.GetChild<Row>(index).Show(shown[index]);
        }
    }

    private Line ShotLine(Project project, Scene scene, Shot shot)
    {
        var (progress, hasChanged) = _tracker.Of(project, scene, shot);
        var versions = _tracker.Of(project).VersionsOf(new ShotName(scene.Id, shot.Id));
        var print = _tracker.PrintOf(scene, shot);
        var uses = _tracker.UsesOf(scene, shot).Where(use => use.IsSeen).Select(use => _studio.Desk.Find(use.Picture)).OfType<GalleryImage>().ToArray();
        return new Line(
            $"{scene.Id}/{shot.Id}",
            shot.Name,
            string.Join(", ", new[] { scene.Name, $"{shot.Length / (double)scene.FrameRate:0.0} s", versions.Count == 0 ? "no version kept" : Words.Count(versions.Count, "version", "versions") }.Concat(Notes(_tracker.OpenNotes(project, new ShotName(scene.Id, shot.Id))))),
            shot.Action,
            progress,
            hasChanged,
            versions.LastOrDefault(),
            versions.Count == 0 ? shot.Id : null,
            null,
            uses,
            [],
            next => _tracker.Try(() => _tracker.SetAsync(project, scene.Id, shot.Id, next, _tracker.Me, print)),
            () => ShotAsked?.Invoke(project, scene, shot));
    }

    private static IEnumerable<string> Notes(int open) => open == 0 ? [] : [Words.Count(open, "open note", "open notes")];

    private Line AssetLine(Project project, TrackedAsset asset)
    {
        var (progress, hasChanged) = _tracker.Of(project, asset);
        var uses = _tracker.UsesOf(project, asset.Key);
        var image = asset.Shown;
        return new Line(
            asset.Key,
            _tracker.NameOf(project, asset),
            $"{Words.Count(asset.Versions.Count, "version", "versions")}{(image.Shape is null ? string.Empty : ", in 3D")}{string.Concat(Notes(_tracker.OpenNotes(project, asset)).Select(words => $", {words}"))}",
            uses.Count == 0 ? "Not used in a shot" : $"Used in {string.Join(", ", uses.Take(6).Select(use => use.Shot.Name))}{(uses.Count > 6 ? $" and {uses.Count - 6} more" : string.Empty)}",
            progress,
            hasChanged,
            null,
            null,
            image,
            [],
            uses,
            next => _tracker.Try(() => _tracker.SetAsset(project, asset.Key, next, _tracker.Me)),
            () => AssetAsked?.Invoke(project, image));
    }

    private sealed record Line(
        string Key, string Name, string Facts, string Words, Progress Progress, bool HasChanged, ShotVersion? Version, string? Unkept, GalleryImage? Image,
        IReadOnlyList<GalleryImage> Uses, IReadOnlyList<AssetUse> UsedIn, Action<Progress> SetProgress, Action Open);

    /// <summary>One shot or asset.</summary>
    private sealed partial class Row : Button
    {
        private const float Height = 84;
        private const float PictureWidth = 124;
        private const float StatusWidth = 210;
        private const float UseEdge = 44;
        private const int MostUses = 6;
        private readonly TrackView _view;
        private readonly ProgressButton _progress;
        private readonly HBoxContainer _uses = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore }.Gap(6);
        private PictureTile? _cover;
        private Line _line = null!;
        private Line _asked = null!;
        private string _shown = string.Empty;
        private float _hover;

        public Row(TrackView view)
        {
            _view = view;
            _progress = new ProgressButton(view._popovers);
            CustomMinimumSize = new Vector2(0, Height);
            MouseDefaultCursorShape = CursorShape.PointingHand;
            _progress.Opening += () => _asked = _line;
            _progress.Chosen += progress => _asked.SetProgress(progress);
            Pressed += () => _line.Open();
            this.With(_progress, _uses);
            Resized += Arrange;
        }

        private float UsesWidth => _line.Uses.Count == 0 ? 0 : (Math.Min(_line.Uses.Count, MostUses + 1) * (UseEdge + 6)) + 10;

        public void Show(Line line)
        {
            _line = line;
            _progress.Show(line.Progress, line.HasChanged, !_view._tracker.IsLocked(_view._project!));
            AccessibilityName = $"{line.Name}, {line.Facts}, {line.Words}, {line.Progress.Name()}";
            var key = string.Join(' ', line.Uses.Select(image => image.Id).Append(line.Image?.Id + line.Image?.Shape?.File));
            if (key != _shown)
            {
                _shown = key;
                foreach (var old in _uses.GetChildren())
                {
                    _uses.RemoveChild(old);
                    old.QueueFree();
                }

                foreach (var image in line.Uses.Take(MostUses))
                {
                    var tile = new PictureTile(_view._studio, image, UseEdge) { TooltipText = image.Name ?? image.Prompt, AccessibilityName = "Asset in it" };
                    tile.Pressed += () => _view.AssetAsked?.Invoke(_view._project!, image);
                    _uses.AddChild(tile);
                }

                if (line.Uses.Count > MostUses)
                {
                    _uses.AddChild(Layouts.Text($"+{line.Uses.Count - MostUses}", 14, Palette.Muted));
                }

                _cover?.QueueFree();
                _cover = line.Image is null ? null : new PictureTile(_view._studio, line.Image, Height - 16) { MouseFilter = MouseFilterEnum.Ignore, FocusMode = FocusModeEnum.None };
                if (_cover is not null)
                {
                    AddChild(_cover);
                }
            }

            Arrange();
            QueueRedraw();
        }

        public override void _Process(double delta)
        {
            var next = Motion.Approach(_hover, IsHovered() ? 1 : 0, delta, Motion.Quick);
            if (next != _hover)
            {
                _hover = next;
                QueueRedraw();
            }
        }

        public override void _Draw()
        {
            DrawStyleBox(Boxes.Round(Palette.Panel.Lerp(Palette.Raised, _hover * 0.7f), 10), new Rect2(Vector2.Zero, Size));
            var place = new Rect2(8, 8, PictureWidth, Height - 16);
            if (_line.Image is null)
            {
                DrawStyleBox(Boxes.Round(Palette.Wall, 5), place);
                var picture = _line.Version is { } version ? _view._pictures.Find(_view._project!, version) : _line.Unkept is { } shot ? _view.Current(shot) : null;
                if (picture is not null)
                {
                    var size = picture.GetSize();
                    size *= Math.Min(place.Size.X / size.X, place.Size.Y / size.Y);
                    DrawTextureRect(picture, new Rect2(place.GetCenter() - (size / 2), size), tile: false);
                }
                else
                {
                    this.DrawIcon("film", place.GetCenter(), 26, Palette.Faint);
                }
            }

            var left = place.End.X + 16;
            var width = Size.X - left - StatusWidth - UsesWidth - 20;
            this.DrawText(_line.Name, left, width, Fonts.Medium, 15, Palette.Text, 22);
            this.DrawText(_line.Facts, left, width, Fonts.Regular, 13, Palette.Muted, 43);
            this.DrawText(_line.Words, left, width, Fonts.Regular, 13, Palette.Text with { A = 0.85f }, 63);
            this.DrawFocusRing(HasFocus(true) ? 1 : 0, 10);
        }

        private void Arrange()
        {
            if (_line is null)
            {
                return;
            }

            _progress.Position = new Vector2(Size.X - StatusWidth, (Height - 36) / 2);
            _progress.Size = new Vector2(StatusWidth - 16, 36);
            _uses.Position = new Vector2(Size.X - StatusWidth - UsesWidth, (Height - UseEdge) / 2);
            _uses.Size = new Vector2(UsesWidth, UseEdge);
            if (_cover is not null)
            {
                _cover.Position = new Vector2(8 + ((PictureWidth - Height + 16) / 2), 8);
                _cover.Size = Vector2.One * (Height - 16);
            }
        }
    }
}
