using Godot;
using Pixapillars.Generation;
using Pixapillars.Library;
using Pixapillars.Pumas;
using Pixapillars.Scenes;
using Pixapillars.Ui;

namespace Pixapillars.App;

/// <summary>What models can do with the selected image: change it as words say, or make a 3D model of it in its place.</summary>
public sealed partial class ImageFields : VBoxContainer
{
    private const float WordsHeight = 74;
    private const float VersionEdge = 60;
    private readonly Studio _studio;
    private readonly SceneDesk _desk;
    private readonly SceneWork _work;
    private readonly UiButton _shape = new("Make 3D model", "cube") { TooltipText = "Puts a 3D model where the image stands. What you cut out decides what it is made of." };
    private readonly UiButton _open = new("Change with AI", "brush") { TooltipText = "Shows only this image, to change it with words (/)" };
    private readonly VBoxContainer _change;
    private readonly TextEdit _words = SetupPanel.PromptField("How to change it", "Make the pot blue and add a crack in the lid", WordsHeight);
    private readonly Segmented _where = new("Where", ("Whole image", null), ("Painted area", "Drag over the image to paint where it may change. Ctrl takes away."));
    private readonly UiButton _make = new("Change image", "brush", ButtonKind.Primary);
    private readonly VBoxContainer _versions = new VBoxContainer().Gap(8);
    private readonly HFlowContainer _tiles = new();
    private readonly UiButton _delete = new("Delete this version", null, ButtonKind.Danger) { TooltipText = "Moves it to the trash and shows the one it was made from" };
    private string _shown = string.Empty;

    public ImageFields(Studio studio, PopoverLayer popovers, SceneWork work)
    {
        (_studio, _desk, _work) = (studio, studio.Desk, work);
        _tiles.AddThemeConstantOverride("h_separation", 6);
        _tiles.AddThemeConstantOverride("v_separation", 6);
        _versions.With(Layouts.Text("Versions", 14, Palette.Muted), _tiles, _delete);
        _change = Sections.Section(
            "Change with AI",
            new ModelPicker(studio, popovers, ModelJob.Pictures, "Image model"),
            _words,
            _where,
            _make,
            new WorkStatus(studio, work, WorkKind.Change));
        this.Gap(12).With(_versions, _open, _change, new VBoxContainer().Gap(8).With(_shape, new WorkStatus(studio, work, WorkKind.Shape)));

        _shape.Pressed += () => _ = work.MakeShapeAsync(_desk.Current!);
        _open.Pressed += () =>
        {
            _desk.ShowAlone(true);
            _words.GrabFocus();
        };
        _where.Chosen += index => _desk.UseArea(index == 1);
        _make.Pressed += () => _ = work.ChangeAsync(_desk.Current!, _words.Text.Trim(), _desk.UsesArea ? _desk.Area : []);
        _words.TextChanged += Refresh;
        _words.GuiInput += @event => SetupPanel.SkipTabs(_words, @event);
        _delete.Pressed += () => _ = DeleteAsync();
        _desk.Changed += Refresh;
        work.Changed += Refresh;
        studio.Changed += Refresh;
        studio.WallChanged += Refresh;
        VisibilityChanged += Refresh;
    }

    private void Refresh()
    {
        if (!IsVisibleInTree() || _desk.Current is not { Picture: { } name } piece || _desk.Find(name) is not { } image)
        {
            return;
        }

        var cannot = _work.Doing is not null ? "Wait until the current work is done" : _studio.CannotWork;
        var noShape = cannot ?? _studio.CannotMakeShape;
        _shape.Disabled = noShape is not null;
        _shape.TooltipText = noShape ?? "Puts a 3D model where the image stands. What you cut out decides what it is made of.";
        _open.Visible = !_desk.CanBrush;
        _change.Visible = _desk.CanBrush;
        _where.Selected = _desk.UsesArea ? 1 : 0;
        var noChange = cannot ?? (_words.Text.Trim().Length == 0 ? "Describe the change first"
            : _desk.UsesArea && _desk.Area.Count == 0 ? "Paint where it may change first"
            : _studio.Models.Missing(ModelJob.Pictures));
        _make.Disabled = noChange is not null;
        _make.TooltipText = noChange ?? "Makes a changed version. This one stays.";

        var versions = Library.Versions.Of(image);
        _versions.Visible = versions.Count > 1;
        _delete.Visible = image.Change is not null && image.Shape is null;
        _delete.Disabled = cannot is not null;
        var key = string.Join(' ', versions.Select(version => version.Id).Append(image.Id));
        if (key == _shown)
        {
            return;
        }

        _shown = key;
        foreach (var old in _tiles.GetChildren())
        {
            _tiles.RemoveChild(old);
            old.QueueFree();
        }

        foreach (var version in versions)
        {
            var tile = new PictureTile(_studio, version, VersionEdge, asImage: true)
            {
                TooltipText = version.Change?.Prompt ?? "The image it began with",
                Modulate = new Color(1, 1, 1, version.Id == image.Id ? 1 : 0.55f),
            };
            tile.AccessibilityName = $"Version: {tile.TooltipText}{(version.Id == image.Id ? ", shown" : string.Empty)}";
            tile.Pressed += () => _desk.ShowVersion(_desk.Current!.Id, version);
            _tiles.AddChild(tile);
        }
    }

    private async Task DeleteAsync()
    {
        if (_desk.Current is { Picture: { } name } piece && _desk.Find(name) is { Change: { } change } image)
        {
            var before = image.Wall.Find(change.Of) ?? Library.Versions.Of(image).FirstOrDefault(version => version.Id != image.Id);
            if (before is not null)
            {
                _desk.ShowVersion(piece.Id, before);
                await _studio.TrashAsync([image]);
            }
        }
    }
}

/// <summary>Has an object drawn again as it is seen from the camera, with the right perspective.</summary>
public sealed partial class RedrawField : VBoxContainer
{
    private const string Meaning = "Makes a picture of it as it is seen from here and puts that in its place. A model can then make versions of it that have this perspective.";
    private readonly Studio _studio;
    private readonly SceneWork _work;
    private readonly UiButton _redraw = new("Redraw as seen from here", "camera") { TooltipText = Meaning };

    public RedrawField(Studio studio, GuideWork guide, SceneWork work)
    {
        (_studio, _work) = (studio, work);
        this.Gap(8).With(_redraw, new WorkStatus(studio, work, WorkKind.Versions));
        _redraw.Pressed += () => _ = guide.RedrawAsync(studio.Desk.Current!);
        studio.Desk.Changed += Refresh;
        work.Changed += Refresh;
        studio.Changed += Refresh;
        Refresh();
    }

    private void Refresh()
    {
        var desk = _studio.Desk;
        Visible = desk.Selected is [{ Picture: not null, Hidden: false }] && !desk.IsAlone;
        var cannot = _work.Doing is not null ? "Wait until the current work is done" : _studio.CannotWork;
        _redraw.Disabled = cannot is not null;
        _redraw.TooltipText = cannot ?? Meaning;
    }
}

/// <summary>Has a model make a video of the open shot.</summary>
public sealed partial class VideoFields : VBoxContainer
{
    private readonly Studio _studio;
    private readonly SceneDesk _desk;
    private readonly SceneWork _work;
    private readonly Label _about = Layouts.Paragraph(string.Empty, 13);
    private readonly UiButton _make = new("Make AI video", "film");

    public VideoFields(Studio studio, PopoverLayer popovers, SceneWork work)
    {
        (_studio, _desk, _work) = (studio, studio.Desk, work);
        this.Gap(10).With(
            Layouts.Text("Bring it to life", 15, font: Fonts.Strong),
            new ModelPicker(studio, popovers, ModelJob.Videos, "Video model"),
            _about,
            _make,
            new WorkStatus(studio, work, WorkKind.Video));
        _make.Pressed += () => _ = work.MakeVideoAsync(_desk.OpenShot!);
        _desk.Changed += Refresh;
        work.Changed += Refresh;
        studio.Changed += Refresh;
        VisibilityChanged += Refresh;
    }

    private void Refresh()
    {
        if (!IsVisibleInTree() || _desk.OpenShot is not { } shot || _desk.Whole is not { } scene)
        {
            return;
        }

        var model = _studio.Models.Current(ModelJob.Videos) as VideoModel;
        _about.Text = model is null
            ? "A video model in Pumas, such as LTX or Wan, makes a video of what happens in the shot, from its first picture."
            : VideoPlan.For(model, scene.FrameShape.Aspect, shot.Length / (double)scene.FrameRate) is var plan
                ? $"Makes {plan.Seconds:0.0} seconds of what happens, {plan.Width} × {plan.Height}, {(model.Start is null ? "from the words alone" : "from the first picture of the shot")}."
                : string.Empty;
        var cannot = _work.Doing is not null ? "Wait until the current work is done"
            : _studio.CannotWork ?? _studio.Models.Missing(ModelJob.Videos)
            ?? (shot.Action.Trim().Length == 0 ? "Write what happens in the shot first" : null);
        _make.Disabled = cannot is not null;
        _make.TooltipText = cannot ?? "The shot then shows the video. What it shows now stays and can be chosen again.";
    }
}
