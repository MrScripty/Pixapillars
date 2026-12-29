using Godot;
using Pixapillars.Library;
using Pixapillars.Scenes;
using Pixapillars.Ui;

namespace Pixapillars.App;

/// <summary>What the open shot is: its name and length, what it shows, what happens in it, and how it begins and ends.</summary>
public sealed partial class ShotPanel : VBoxContainer
{
    private const float WordsHeight = 74;
    private static readonly ShotContent[] Contents = [ShotContent.Scene, ShotContent.Picture, ShotContent.Clip, ShotContent.Paper];
    private readonly Studio _studio;
    private readonly SceneDesk _desk;
    private readonly Label _hint = Layouts.Paragraph("Open a shot to describe it. A shot is a picture of the story: a view of the scene with its length, or an image, a video or a drawing.");
    private readonly UiButton _add = new("Make a shot of this view", "plus");
    private readonly VBoxContainer _controls = new VBoxContainer().Gap(20);
    private readonly LineEdit _name = new() { AccessibilityName = "Name of the shot", MaxLength = ProjectStore.LongestName, CustomMinimumSize = new Vector2(0, 36) };
    private readonly SliderSet<Shot> _set;
    private readonly Segmented _shows = new("What it shows", ("Scene", "The scene with everything that moves in it"), ("Image", "One still image"), ("Video", "A video made for it"), ("Paper", "White paper to draw on"));
    private readonly UiButton _file = new("Choose image");
    private readonly UiButton _draw = new("Draw on it", "pen") { TooltipText = "Draws over the picture, for arrows, notes and sketches (D)" };
    private readonly TextEdit _action = SetupPanel.PromptField("What happens", "She turns around and runs to the door", WordsHeight);
    private readonly TextEdit _dialogue = SetupPanel.PromptField("What is said", "Wait for me!", WordsHeight);
    private readonly Segmented _start = new("How it begins", ("Cut", null), ("Dissolve", "Fades over from the shot before"), ("From black", null));
    private readonly Control _startLength;
    private readonly UiButton _poster = new("Use this frame as its picture", "image") { TooltipText = "The board shows this frame, and single renders are made of it" };
    private readonly FilePicker _pictures = new("Choose an image", ("Images", ShotFiles.PictureExtensions));
    private readonly FilePicker _clips = new("Choose a video", ("Videos", ShotFiles.ClipExtensions));
    private string? _shown;

    public ShotPanel(Studio studio, ShotTrackFields track)
    {
        (_studio, _desk) = (studio, studio.Desk);
        _set = new SliderSet<Shot>((change, kind) => _desk.ChangeShot((shot, _) => change(shot), $"shot {kind}"), _desk.Settle);
        float Rate() => _desk.Timeline.Rate;
        int Frames(float seconds) => (int)MathF.Round(seconds * Rate());
        var copy = new UiButton("Duplicate");
        copy.Pressed += () => _desk.DuplicateShot(_desk.OpenShot!.Id);
        var delete = new UiButton("Delete", null, ButtonKind.Danger);
        delete.Pressed += () => _desk.ForgetShot(_desk.OpenShot!.Id);
        _startLength = _set.Add("How long it takes", "In seconds.", (0, 4), 0.05, 2, shot => shot.StartFrames / Rate(), (shot, value) => shot with { StartFrames = Math.Clamp(Frames(value), 0, Shot.Longest) });
        _controls.With(
            new VBoxContainer().Gap(10).With(
                _name,
                _set.Add("Length", "In seconds. You can also drag the end of the shot in the timeline.", (0.05, 20), 0.05, 2, shot => shot.Length / Rate(), (shot, value) => shot with { Length = Math.Clamp(Frames(value), 1, Shot.Longest) })),
            track,
            Sections.Section("What it shows", _shows, _file, _draw),
            Labelled("What happens", _action),
            Labelled("What is said", _dialogue),
            Sections.Section(
                "Begin and end",
                _start,
                _startLength,
                _set.Add("Fade to black", "How many seconds it goes dark at its end.", (0, 4), 0.05, 2, shot => shot.FadeOut / Rate(), (shot, value) => shot with { FadeOut = Math.Clamp(Frames(value), 0, Shot.Longest) }),
                _poster),
            Sections.Rows(2, copy, delete));
        this.Gap(12).With(_hint, _add, _controls, _pictures, _clips);

        _add.Pressed += () => _desk.KeepShot(_desk.NextName);
        _name.TextSubmitted += _ => _name.ReleaseFocus();
        _name.FocusExited += () =>
        {
            if (_name.Text.Trim() is { Length: > 0 } name && _shown is { } id)
            {
                _desk.ChangeShot(id, shot => shot with { Name = name });
            }
        };
        _shows.Chosen += index => Choose(Contents[index]);
        _file.Pressed += () => (_desk.OpenShot!.Shows == ShotContent.Clip ? _clips : _pictures).Ask();
        _pictures.Chosen += paths => _ = UsePictureAsync(paths[0]);
        _clips.Chosen += paths => _ = UseClipAsync(paths[0]);
        _draw.Pressed += () => _desk.Draw(!_desk.IsDrawing);
        _start.Chosen += index => _desk.ChangeShot((shot, _) => shot with { Start = (ShotStart)index, StartFrames = shot.StartFrames == 0 ? Frames(0.5f) : shot.StartFrames });
        _poster.Pressed += () => _desk.ChangeShot((shot, seen) => shot with { Poster = seen.Playhead });
        Connect(_action, shot => shot.Action, (shot, words) => shot with { Action = words }, "action");
        Connect(_dialogue, shot => shot.Dialogue, (shot, words) => shot with { Dialogue = words }, "dialogue");
        _desk.Changed += Refresh;
        VisibilityChanged += Refresh;
    }

    /// <summary>The place for making a video of the shot with a model.</summary>
    public Control Extra
    {
        set
        {
            _controls.AddChild(value);
            // Below what happens, which is what the model is told.
            _controls.MoveChild(value, 4);
        }
    }

    /// <summary>Has the open shot show an image from a file.</summary>
    public Task UsePictureAsync(string path) => UseAsync(async id =>
    {
        var file = await _studio.ShotFiles.AddPictureAsync(path);
        _desk.ChangeShot(id, shot => shot with { Picture = file, Shows = ShotContent.Picture });
    });

    /// <summary>Has the open shot play a video from a file.</summary>
    public Task UseClipAsync(string path) => UseAsync(async id =>
    {
        _studio.Say("Reading the video…");
        var added = await _studio.ShotFiles.AddClipAsync(path, _studio.Closing);
        ShowClip(_desk, id, added, Path.GetFileNameWithoutExtension(path));
    });

    /// <summary>Puts a video in a shot, which becomes as long as it is, and its sound on the timeline.</summary>
    internal static void ShowClip(SceneDesk desk, string id, (ShotClip Clip, SoundFile? Sound, string? SoundName) added, string name) => desk.ChangeShots(scene =>
    {
        if (scene.FindShot(id) is null)
        {
            return scene;
        }

        var length = Math.Clamp((int)Math.Round(added.Clip.Count / (double)added.Clip.Rate * scene.FrameRate), 1, Shot.Longest);
        var next = scene with
        {
            Shots = scene.Shots.Select(shot => shot.Id == id ? shot with { Clip = added.Clip, ClipSkip = 0, Shows = ShotContent.Clip, Length = length } : shot).ToArray(),
        };
        return added is { Sound: { Seconds: > 0 } sound, SoundName: { } file } && scene.Sounds.Count < Timeline.MostSounds
            ? next with { Sounds = [.. scene.Sounds, new SoundClip(Guid.NewGuid().ToString("N"), name, file, id, 0, Math.Max(1, Math.Min(length, (int)(sound.Seconds * scene.FrameRate)))) { Seconds = sound.Seconds }] }
            : next;
    });

    private static VBoxContainer Labelled(string label, Control field) => new VBoxContainer().Gap(6).With(Layouts.Text(label, 14, Palette.Muted), field);

    private void Choose(ShotContent content)
    {
        switch (content)
        {
            case ShotContent.Picture when _desk.OpenShot!.Picture is null:
                _pictures.Ask();
                break;
            case ShotContent.Clip when _desk.OpenShot!.Clip is null:
                _clips.Ask();
                break;
            default:
                _desk.ChangeShot((shot, _) => shot with { Shows = content });
                break;
        }

        // Without a file it still shows what it did.
        Refresh();
    }

    private async Task UseAsync(Func<string, Task> use)
    {
        if (_desk.OpenShot is not { Id: var id })
        {
            return;
        }

        try
        {
            await use(id);
        }
        catch (Exception error) when (error is FfmpegException or InvalidDataException or IOException or UnauthorizedAccessException)
        {
            _studio.Say($"The file couldn't be used. {error.Message.TrimEnd('.')}.");
        }
        catch (OperationCanceledException)
        {
            // The app is closing.
        }
    }

    private void Connect(TextEdit field, Func<Shot, string> get, Func<Shot, string, Shot> set, string kind)
    {
        field.TextChanged += () => _desk.ChangeShot((shot, _) => set(shot, field.Text[..Math.Min(field.Text.Length, Shot.LongestText)]), kind);
        field.FocusExited += _desk.Settle;
        field.GuiInput += @event => SetupPanel.SkipTabs(field, @event);
        _desk.Changed += () =>
        {
            if (IsVisibleInTree() && _desk.OpenShot is { } shot && field.Text != get(shot) && (!field.HasFocus() || shot.Id != _shown))
            {
                field.Text = get(shot);
            }
        };
        VisibilityChanged += () => field.Text = _desk.OpenShot is { } shot ? get(shot) : string.Empty;
    }

    private void Refresh()
    {
        if (!IsVisibleInTree() || _desk.Whole is not { } scene)
        {
            return;
        }

        var shot = _desk.OpenShot;
        _hint.Visible = _add.Visible = shot is null;
        _controls.Visible = shot is not null;
        if (shot is null)
        {
            _shown = null;
            return;
        }

        if (!_name.HasFocus() || _shown != shot.Id)
        {
            _name.Text = shot.Name;
        }

        _shown = shot.Id;
        _set.Show(shot, new Shot(shot.Id, shot.Name, shot.View) { Length = Shot.UsualLength * scene.FrameRate / 24 });
        _shows.Selected = Array.IndexOf(Contents, shot.Shows);
        _file.Visible = shot.Shows is ShotContent.Picture or ShotContent.Clip;
        _file.Show(shot.Shows == ShotContent.Clip ? "Choose another video" : "Choose another image", null, ButtonKind.Filled);
        _draw.Visible = !shot.HidesSketch;
        _draw.Show(_desk.IsDrawing ? "Stop drawing" : "Draw on it", "pen", ButtonKind.Filled);
        _start.Selected = (int)shot.Start;
        _startLength.Visible = shot.Start != ShotStart.Cut;
        _poster.Visible = shot.Shows is ShotContent.Scene or ShotContent.Clip;
        _poster.Disabled = shot.Poster == _desk.Playhead;
    }
}
