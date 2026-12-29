using Godot;
using Pixapillars.Library;
using Pixapillars.Scenes;
using Pixapillars.Tracking;
using Pixapillars.Ui;

namespace Pixapillars.App;

/// <summary>Small pictures of kept versions, read once.</summary>
public sealed class VersionPictures(Tracker tracker)
{
    private const int Edge = 320;
    private readonly Dictionary<string, Texture2D?> _pictures = new(StringComparer.Ordinal);

    /// <summary>One more arrived.</summary>
    public event Action? Changed;

    /// <summary>The picture, or null while it is read or drawn.</summary>
    public Texture2D? Find(Project project, ShotVersion version)
    {
        if (!_pictures.TryGetValue(version.Id, out var picture))
        {
            _pictures[version.Id] = null;
            _ = LoadAsync(project, version);
        }

        return picture;
    }

    private async Task LoadAsync(Project project, ShotVersion version)
    {
        try
        {
            if (await tracker.PictureOfAsync(project, version) is { } path && await RenderView.ReadAsync(path, Edge) is { } image)
            {
                using (image)
                {
                    _pictures[version.Id] = ImageTexture.CreateFromImage(image);
                }

                Changed?.Invoke();
                return;
            }
        }
        catch (OperationCanceledException)
        {
            // The app is closing.
        }

        // The next one who asks tries again.
        _pictures.Remove(version.Id);
    }
}

/// <summary>
/// The status of the open shot, its versions and what it uses. It stands in
/// the panel of the shot.
/// </summary>
public sealed partial class ShotTrackFields : VBoxContainer
{
    private const float UseEdge = 48;
    private readonly Studio _studio;
    private readonly SceneDesk _desk;
    private readonly Tracker _tracker;
    private readonly PopoverLayer _popovers;
    private readonly VersionPictures _pictures;
    private readonly ProgressButton _progress;
    private readonly UiButton _keep = new("Keep version", "history") { TooltipText = "Keeps the shot as it is now, to compare it or come back to it later" };
    private readonly LineEdit _words = new() { PlaceholderText = "What is new", AccessibilityName = "What is new in the version", MaxLength = ShotVersion.LongestWords, CustomMinimumSize = new Vector2(0, 36) };
    private readonly VBoxContainer _versions = new VBoxContainer().Gap(4);
    private readonly Label _none = Layouts.Paragraph("No version is kept yet. Approving the shot keeps one too.", 13);
    private readonly VBoxContainer _uses;
    private readonly HFlowContainer _used = new();
    private readonly Label _beside = Layouts.Paragraph(string.Empty, 13);
    private string _shown = string.Empty;
    private string _shownUses = string.Empty;

    public ShotTrackFields(Studio studio, PopoverLayer popovers, VersionPictures pictures)
    {
        (_studio, _desk, _tracker, _popovers, _pictures) = (studio, studio.Desk, studio.Tracker, popovers, pictures);
        _progress = new ProgressButton(popovers);
        _used.AddThemeConstantOverride("h_separation", 6);
        _used.AddThemeConstantOverride("v_separation", 6);
        _uses = Sections.Section("What it uses", _used, _beside);
        _progress.Chosen += progress => _tracker.Try(() => _tracker.SetAsync(_desk.Project!, _desk.Whole!.Id, _desk.OpenShot!.Id, progress, _tracker.Me));
        _keep.Pressed += Keep;
        _words.TextSubmitted += _ => Keep();
        this.Gap(20).With(
            _progress,
            Sections.Section("Versions", _none, _versions, new HBoxContainer().Gap(6).With(_words.Grow(), _keep)),
            _uses);
        _desk.Changed += Refresh;
        _tracker.Changed += Refresh;
        pictures.Changed += Redraw;
        studio.WallChanged += Refresh;
        VisibilityChanged += Refresh;
    }

    /// <summary>The user wants to compare a version with the shot as it is now.</summary>
    public event Action<ShotVersion>? CompareAsked;

    /// <summary>The user wants to see an asset that the shot uses.</summary>
    public event Action<GalleryImage>? AssetAsked;

    private void Keep() => _tracker.Try(async () =>
    {
        if (await _tracker.KeepAsync(_desk.Project!, _desk.Whole!.Id, _desk.OpenShot!.Id, _words.Text, _tracker.Me) is var (version, isNew))
        {
            if (isNew)
            {
                _words.Clear();
            }

            _studio.Say(isNew ? $"Version {version.Number} is kept." : $"The shot is still like version {version.Number}.");
        }
    });

    private void Redraw()
    {
        foreach (var row in _versions.GetChildren().OfType<Row>())
        {
            row.QueueRedraw();
        }
    }

    private void Refresh()
    {
        if (!IsVisibleInTree() || _desk is not { Project: { } project, Whole: { } scene, OpenShot: { } shot })
        {
            return;
        }

        var (progress, hasChanged) = _tracker.Of(project, scene, shot);
        var isLocked = _tracker.IsLocked(project);
        _progress.Show(progress, hasChanged, !isLocked);
        _keep.Disabled = isLocked;
        _words.Editable = !isLocked;
        var versions = _tracker.Of(project).VersionsOf(new ShotName(scene.Id, shot.Id));
        _none.Visible = versions.Count == 0;
        _none.Text = isLocked ? "The statuses and versions of this project can't be read, so nothing is changed in them." : "No version is kept yet. Approving the shot keeps one too.";
        var print = versions.Count == 0 ? string.Empty : _tracker.PrintOf(scene, shot);
        var key = string.Join(' ', versions.Select(version => version.Id + (version.Print == print ? "*" : string.Empty)).Append(shot.Id));
        if (key != _shown)
        {
            _shown = key;
            Fill(_versions, versions.Reverse().Select(version => new Row(this, project, version, version.Print == print)));
        }

        ShowUses(scene, shot);
    }

    private void ShowUses(Scene scene, Shot shot)
    {
        var uses = _tracker.UsesOf(scene, shot);
        var images = uses.Where(use => use.IsSeen).Select(use => (use.Name, Image: _desk.Find(use.Picture))).Where(use => use.Image is not null).ToArray();
        _uses.Visible = uses.Count > 0;
        var beside = uses.Count(use => !use.IsSeen);
        _beside.Visible = beside > 0;
        _beside.Text = images.Length == 0 ? $"Nothing is in its picture. {Words.Count(beside, "asset stands", "assets stand")} beside it." : $"{Words.Count(beside, "more stands", "more stand")} beside its picture.";
        var key = string.Join(' ', images.Select(use => use.Image!.Id + use.Image.Shape?.File));
        if (key != _shownUses)
        {
            _shownUses = key;
            Fill(_used, images.Select(use =>
            {
                var tile = new PictureTile(_studio, use.Image!, UseEdge) { TooltipText = use.Name, AccessibilityName = $"Asset {use.Name}" };
                tile.Pressed += () => AssetAsked?.Invoke(use.Image!);
                return tile;
            }));
        }
    }

    private static void Fill(Container box, IEnumerable<Control> controls)
    {
        foreach (var old in box.GetChildren())
        {
            box.RemoveChild(old);
            old.QueueFree();
        }

        foreach (var control in controls)
        {
            box.AddChild(control);
        }
    }

    private void OpenMenu(Control anchor, Project project, ShotVersion version, bool isNow)
    {
        var list = new VBoxContainer().Gap(1);
        var compare = new MenuRow(new Choice("compare", "Compare with now"), icon: "compare");
        compare.Pressed += () =>
        {
            _popovers.Close();
            CompareAsked?.Invoke(version);
        };
        var back = new MenuRow(new Choice("back", "Bring back", isNow ? "The shot is like this now" : "Only this shot changes", Enabled: !isNow), icon: "undo");
        back.Pressed += () =>
        {
            _popovers.Close();
            _tracker.Try(async () =>
            {
                await _tracker.BringBackAsync(project, version);
                _studio.Say($"The shot is like version {version.Number} again.");
            });
        };
        _popovers.Open(anchor, list.With(compare, back), compare, GroupMenu.Width);
    }

    /// <summary>One version: its picture, number, and what is new in it.</summary>
    private sealed partial class Row : Button
    {
        private const float PictureWidth = 92;
        private readonly ShotTrackFields _fields;
        private readonly Project _project;
        private readonly ShotVersion _version;
        private readonly bool _isNow;
        private float _hover;

        public Row(ShotTrackFields fields, Project project, ShotVersion version, bool isNow)
        {
            (_fields, _project, _version, _isNow) = (fields, project, version, isNow);
            CustomMinimumSize = new Vector2(0, 62);
            MouseDefaultCursorShape = CursorShape.PointingHand;
            TooltipText = version.Words.Length > 30 ? version.Words : string.Empty;
            AccessibilityName = $"Version {version.Number}, {version.Words}, by {version.By.Name}{(isNow ? ", as it is now" : string.Empty)}";
            Pressed += () => fields.OpenMenu(this, project, version, isNow);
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
            DrawStyleBox(Boxes.Round(Palette.Raised with { A = _isNow ? 1 : _hover * 0.8f }, 8), new Rect2(Vector2.Zero, Size));
            var place = new Rect2(6, 5, PictureWidth, 52);
            DrawRect(place, Palette.Wall);
            if (_fields._pictures.Find(_project, _version) is { } picture)
            {
                var size = picture.GetSize();
                size *= Math.Min(place.Size.X / size.X, place.Size.Y / size.Y);
                DrawTextureRect(picture, new Rect2(place.GetCenter() - (size / 2), size), tile: false);
            }

            var left = place.End.X + 10;
            var width = Size.X - left - 8;
            this.DrawText($"Version {_version.Number}{(_isNow ? ", as it is now" : string.Empty)}", left, width, Fonts.Medium, 14, Palette.Text, 16);
            this.DrawText(_version.Words, left, width, Fonts.Regular, 13, Palette.Text with { A = 0.85f }, 33);
            this.DrawText($"{_version.By.Name}, {Words.When(_version.At)}", left, width, Fonts.Regular, 12, Palette.Muted, 49);
            this.DrawFocusRing(HasFocus(true) ? 1 : 0, 8);
        }
    }
}
