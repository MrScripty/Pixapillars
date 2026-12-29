using Godot;
using Pixapillars.Library;
using Pixapillars.Passes;
using Pixapillars.Pumas;
using Pixapillars.Scenes;
using Pixapillars.Ui;

namespace Pixapillars.App;

/// <summary>How pictures of the scene are made: their size, which shots, and whether an image model finishes them.</summary>
public sealed partial class RenderPanel : VBoxContainer
{
    private const float WordsHeight = 92;
    private static readonly int[] LongEdges = [1920, 2560, 3840];
    private static readonly int[] Versions = [1, 2, 4, 8];
    private static readonly string[] Changes =
    [
        "Keeps every object, its color and the light as they are, and makes the surfaces real.",
        "Keeps the objects and where they stand, but may improve shapes, materials and light.",
        "Keeps the camera and the arrangement. What you write decides the rest.",
    ];

    private readonly Studio _studio;
    private readonly SceneDesk _desk;
    private readonly RenderWork _work;
    private readonly Segmented _size = new("Size", LongEdges.Select(edge => ($"{edge}", (string?)null)).ToArray());
    private readonly Label _pixels = Layouts.Paragraph(string.Empty, 13);
    private readonly SwitchRow _shots = new("All shots", "Renders every shot of the scene, one after another");
    private readonly SwitchRow _passes = new("Render passes", "Saves an EXR file beside each image, and beside each frame when a video is saved as images");
    private readonly VBoxContainer _passKinds = new VBoxContainer().Gap(2);
    private readonly SwitchRow _lights = new("A picture for each light", "Together they add up to the whole light of the scene");
    private readonly SwitchRow _depth = new("Depth", "How far away everything is, in meters");
    private readonly SwitchRow _normals = new("Normals", "Which way every surface faces");
    private readonly SwitchRow _masks = new("Object and group masks", "Cryptomatte: other programs can pick each object and group by its name");
    private readonly SwitchRow _baseColor = new("Base color", "The colors of surfaces without light");
    private readonly SwitchRow _finish = new("Finish with an image model", "An image model gets the rendered image and makes a finished one from it");
    private readonly VBoxContainer _finishing = new VBoxContainer().Gap(12);
    private readonly TextEdit _words = SetupPanel.PromptField("What it should look like", "Morning light in an old kitchen, glazed clay, shallow focus", WordsHeight);
    private readonly Segmented _closeness = new("How close it stays", ("Exact", null), ("Close", null), ("Free", null));
    private readonly Label _about = Layouts.Paragraph(string.Empty, 13);
    private readonly Segmented _versions = new("Versions of each", Versions.Select(count => ($"{count}", (string?)null)).ToArray());
    private readonly Label _doing = Layouts.Paragraph(string.Empty, 13, Palette.Text);
    private readonly Label _problem = Layouts.Paragraph(string.Empty, 13, Palette.Danger);
    private readonly UiButton _results = new("Show the last images", "image");
    private readonly VBoxContainer _video;
    private readonly Segmented _videoRange = new("What to make a video of", ("All shots", null), ("Open shot", null)) { Selected = 0 };
    private readonly Segmented _videoQuality = new("How carefully", ("Quick", "To see the timing"), ("Fine", "Smooth shadows and edges. Takes several times as long."), ("Images", "A folder with a PNG image of every frame, made as carefully")) { Selected = 0 };
    private readonly UiButton _makeVideo = new("Make video", "film");
    private readonly UiButton _playVideo = new("Play the last video", "play");
    private readonly UiButton _usd = new("Export scene as USD", "cube");
    private readonly UiButton _folder = new("Open renders folder", "folder");

    public RenderPanel(Studio studio, PopoverLayer popovers, RenderWork work)
    {
        (_studio, _desk, _work) = (studio, studio.Desk, work);
        _finishing.With(
            new ModelPicker(studio, popovers, ModelJob.Pictures, "Image model"),
            Labelled("What it should look like", _words),
            Labelled("How close it stays", new VBoxContainer().Gap(6).With(_closeness, _about)),
            Labelled("Versions of each", _versions));
        _video = Sections.Section(
            "Video of the shots",
            Layouts.Paragraph("Plays the shots with everything that moves, their fades and their sounds, in the size above. Mist, grain and sharpness are only in single images.", 13),
            _videoRange,
            _videoQuality,
            Sections.Rows(2, _makeVideo, _playVideo));
        _makeVideo.Pressed += () => _ = work.FilmAsync(_videoRange.Selected == 1, _videoQuality.Selected == 0 ? FilmQuality.Quick : FilmQuality.Fine, _videoQuality.Selected == 2);
        _playVideo.Pressed += () => OS.ShellOpen(work.Film!);
        this.Gap(22).With(
            Sections.Section("Size", _size, _pixels, _shots),
            Sections.Section(null, _passes, _passKinds),
            Sections.Section(null, _finish, _finishing),
            Sections.Section(null, _doing, _problem, _results, _folder),
            _video,
            Sections.Section("For other programs", Layouts.Paragraph("Writes objects, looks, lights and all cameras as USD, for Blender, Houdini or Katana. Blender 5.0 shows the main light four times too strong; divide its strength by 4 there.", 13), _usd));
        _usd.Pressed += () => UsdAsked?.Invoke();

        _size.Chosen += index => studio.ChangePreferences(preferences => preferences with { RenderEdge = LongEdges[index] });
        _shots.Pressed += () => studio.ChangePreferences(preferences => preferences with { RendersAllShots = _shots.ButtonPressed });
        _passKinds.With(Layouts.Paragraph("An EXR file beside each image, with its light uncorrected and what is chosen here. Blender, Nuke and others open it.", 13), _lights, _depth, _normals, _masks, _baseColor);
        Chooses(_passes, (passes, isOn) => passes with { IsOn = isOn });
        Chooses(_lights, (passes, isOn) => passes with { Lights = isOn });
        Chooses(_depth, (passes, isOn) => passes with { Depth = isOn });
        Chooses(_normals, (passes, isOn) => passes with { Normals = isOn });
        Chooses(_masks, (passes, isOn) => passes with { Masks = isOn });
        Chooses(_baseColor, (passes, isOn) => passes with { BaseColor = isOn });
        _finish.Pressed += () => studio.ChangePreferences(preferences => preferences with { FinishesRenders = _finish.ButtonPressed });
        _versions.Chosen += index => studio.ChangePreferences(preferences => preferences with { FinishVersions = Versions[index] });
        _closeness.Chosen += index => ChangeFinish(finish => finish with { Closeness = (Closeness)index }, null);
        _words.TextChanged += () => ChangeFinish(finish => finish with { Words = _words.Text[..Math.Min(_words.Text.Length, Finish.LongestWords)] }, "finish words");
        _words.FocusExited += _desk.Settle;
        _words.GuiInput += @event => SetupPanel.SkipTabs(_words, @event);
        _results.Pressed += () => ResultsAsked?.Invoke();
        _folder.Pressed += () => OS.ShellOpen(work.Folder(_desk.Project!));
        _desk.Changed += Refresh;
        studio.Changed += Refresh;
        work.Changed += Refresh;
        VisibilityChanged += Refresh;
    }

    /// <summary>The user wants to see the images made last.</summary>
    public event Action? ResultsAsked;

    /// <summary>The user wants the scene for another program.</summary>
    public event Action? UsdAsked;

    private void Chooses(SwitchRow row, Func<PassChoice, bool, PassChoice> change) =>
        row.Pressed += () => _studio.ChangePreferences(preferences => preferences with { Passes = change(preferences.Passes, row.ButtonPressed) });

    private void ChangeFinish(Func<Finish, Finish> change, string? kind) =>
        _desk.Change(scene => scene with { Finish = change(scene.Finish) }, kind);

    private static VBoxContainer Labelled(string label, Control field) => new VBoxContainer().Gap(6).With(Layouts.Text(label, 14, Palette.Muted), field);

    private void Refresh()
    {
        if (!IsVisibleInTree() || _desk.Scene is not { } scene)
        {
            return;
        }

        var preferences = _studio.Preferences;
        var (width, height) = scene.FrameShape.Pixels(preferences.RenderEdge);
        _size.Selected = Array.IndexOf(LongEdges, preferences.RenderEdge);
        _pixels.Text = $"{width} × {height} pixels";
        _shots.Visible = scene.Shots.Count > 0;
        _video.Visible = scene.Shots.Count > 0;
        _videoRange.Visible = _desk.OpenShot is not null;
        _makeVideo.Disabled = _work.Doing is not null;
        _playVideo.Visible = _work.Film is not null;
        _shots.SetPressedNoSignal(preferences.RendersAllShots);
        var passes = preferences.Passes;
        _passes.SetPressedNoSignal(passes.IsOn);
        _passKinds.Visible = passes.IsOn;
        foreach (var (row, isOn) in new[] { (_lights, passes.Lights), (_depth, passes.Depth), (_normals, passes.Normals), (_masks, passes.Masks), (_baseColor, passes.BaseColor) })
        {
            row.SetPressedNoSignal(isOn);
        }

        _finish.SetPressedNoSignal(preferences.FinishesRenders);
        _finishing.Visible = preferences.FinishesRenders;
        _closeness.Selected = (int)scene.Finish.Closeness;
        _about.Text = Changes[(int)scene.Finish.Closeness];
        _versions.Selected = Array.IndexOf(Versions, preferences.FinishVersions);
        if (_words.Text != scene.Finish.Words && !_words.HasFocus())
        {
            _words.Text = scene.Finish.Words;
        }

        _doing.Visible = _work.Doing is not null;
        _doing.Text = _work.Doing ?? string.Empty;
        _problem.Text = _work.Problem is { } problem ? $"{problem}." : string.Empty;
        _problem.Visible = _problem.Text.Length > 0;
        _results.Visible = _work.Pictures.Count > 0;
        _usd.Disabled = _work.Doing is not null || scene.Pieces.Count == 0;
        _folder.Visible = Directory.Exists(_work.Folder(_desk.Project!));
    }
}
