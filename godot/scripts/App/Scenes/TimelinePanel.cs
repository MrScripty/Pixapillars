using Godot;
using Pixapillars.Scenes;
using Pixapillars.Ui;

namespace Pixapillars.App;

/// <summary>The timeline with the controls to play it, set keys and add sounds.</summary>
public sealed partial class TimelinePanel : PanelContainer
{
    private const float LeastHeight = 100;
    private const float MostHeight = 420;
    private static readonly string[] Paces = ["Smooth", "Even", "Hold"];
    private readonly Studio _studio;
    private readonly SceneDesk _desk;
    private readonly ScenePlayer _player;
    private readonly PopoverLayer _popovers;
    private readonly TimelineTracks _tracks;
    private readonly UiButton _play = UiButton.OfIcon("play", "Play (Space)", ButtonKind.Filled);
    private readonly Label _time = Layouts.Text(string.Empty, 14, Palette.Muted);
    private readonly Segmented _range = new("What plays", ("All", "Plays all shots"), ("Shot", "Plays only the open shot")) { Selected = 0 };
    private readonly UiButton _record = UiButton.OfIcon("record", "Record: what you place gets a key at this frame, so it moves");
    private readonly UiButton _key = new("Key", "key") { TooltipText = "Sets a key at this frame for the selected objects, or for the camera when none is selected (I)" };
    private readonly UiButton _split = UiButton.OfIcon("cut", "Split the shot here");
    private readonly HBoxContainer _picked = new HBoxContainer().Gap(6);
    private readonly Dropdown _pace;
    private readonly UiButton _through = new("Back to its camera", "camera") { TooltipText = "You look at the shot from elsewhere. This looks through its camera again." };
    private readonly UiButton _use = new("Use this view") { TooltipText = "Makes what you see now the view of the shot, or that of its camera at this frame" };
    private readonly UiButton _loud = new("Sound", "sound") { TooltipText = "How loud the picked sound is" };
    private readonly Dropdown _rate;

    public TimelinePanel(Studio studio, ScenePlayer player, ShotPictures pictures, PopoverLayer popovers)
    {
        (_studio, _desk, _player, _popovers) = (studio, studio.Desk, player, popovers);
        AddThemeStyleboxOverride("panel", Boxes.Round(Palette.Panel, 0));
        _tracks = new TimelineTracks(_desk, player, pictures, studio.ShotFiles).Grow(vertical: true);
        _pace = new Dropdown(popovers, "How it goes on from the key") { CustomMinimumSize = new Vector2(104, 36) };
        _rate = new Dropdown(popovers, "Frames per second") { CustomMinimumSize = new Vector2(94, 36) };
        var before = UiButton.OfIcon("key-before", "Key before (Up in the timeline)");
        var after = UiButton.OfIcon("key-after", "Next key (Down in the timeline)");
        var fit = UiButton.OfIcon("fit", "Show all of what plays");
        var delete = UiButton.OfIcon("trash", "Delete the picked keys");
        var files = new FilePicker("Choose sounds", ("Sounds", ShotFiles.SoundExtensions), several: true);
        var sound = new UiButton("Add sound", "sound") { TooltipText = "Puts a sound at the playhead. You can also drop files here." };
        _play.Pressed += player.Toggle;
        before.Pressed += () => _desk.SeekKey(forward: false);
        after.Pressed += () => _desk.SeekKey(forward: true);
        fit.Pressed += _tracks.Fit;
        delete.Pressed += _desk.DeleteKeys;
        _range.Chosen += index =>
        {
            player.PlayAll(index == 0);
            _tracks.Fit();
        };
        _record.Pressed += () => _desk.Record(!_desk.Records);
        _key.Pressed += Key;
        _split.Pressed += _desk.SplitShot;
        _pace.Chosen += value => _desk.PaceKeys(Enum.Parse<Pace>(value));
        _through.Pressed += _desk.LookThroughCamera;
        _use.Pressed += _desk.UseView;
        _loud.Pressed += OpenSound;
        _rate.Chosen += value => _desk.ChangeShots(scene => Cutting.AtRate(scene, int.Parse(value, System.Globalization.CultureInfo.InvariantCulture)));
        sound.Pressed += files.Ask;
        files.Chosen += paths => _ = AddSoundsAsync(paths);
        _time.CustomMinimumSize = new Vector2(142, 0);

        _picked.With(_pace, delete);
        var bar = new HBoxContainer().Gap(6).With(
            _play, _time, _range, before, _record, _key, after, _split, _picked, _use, _through, _loud, new Control().Grow(), sound, _rate, fit, files);
        var grip = new Grip();
        grip.Dragged += by => _tracks.CustomMinimumSize = new Vector2(0, Math.Clamp(_tracks.Size.Y - by, LeastHeight, MostHeight));
        _tracks.CustomMinimumSize = new Vector2(0, 118);
        AddChild(new VBoxContainer().Gap(0).With(grip, Layouts.Pad(bar, 14, 0, 14, 8), _tracks));

        _desk.Changed += Refresh;
        _desk.Moved += ShowTime;
        player.Changed += Refresh;
        _tracks.Picked += Refresh;
        VisibilityChanged += Refresh;
    }

    /// <summary>Sets a key for the selected objects, or else for the camera.</summary>
    public void Key()
    {
        if (_desk.OpenShot is null)
        {
            _studio.Say("Open a shot first. Keys belong to a shot.");
        }
        else if (_desk.Selected.Count > 0)
        {
            _desk.KeySelected();
        }
        else
        {
            _desk.KeyCamera();
        }
    }

    /// <summary>Puts sounds at the playhead, one after another.</summary>
    public async Task AddSoundsAsync(IReadOnlyList<string> paths)
    {
        if (_desk.Whole is not { Shots.Count: > 0, Id: var scene })
        {
            _studio.Say("Make a shot first. A sound starts in a shot.");
            return;
        }

        var at = _desk.Moment;
        try
        {
            foreach (var path in paths)
            {
                var file = await _studio.ShotFiles.AddSoundAsync(path, _studio.Closing);
                await AddSoundAsync(scene, Path.GetFileNameWithoutExtension(path), file, at);
            }
        }
        catch (Exception error) when (error is FfmpegException or IOException or UnauthorizedAccessException)
        {
            _studio.Say($"The sound couldn't be added. {error.Message.TrimEnd('.')}.");
        }
        catch (OperationCanceledException)
        {
            // The app is closing.
        }
    }

    private async Task AddSoundAsync(string scene, string name, string file, int at)
    {
        var seconds = await Task.Run(() => Loudness.Read(File.ReadAllBytes(_studio.ShotFiles.PathOf(new SoundClip(string.Empty, name, file, string.Empty, 0, 1)))).Seconds);
        if (_desk.Whole is not { } whole || whole.Id != scene || whole.Sounds.Count >= Timeline.MostSounds || seconds <= 0)
        {
            return;
        }

        var length = Math.Clamp((int)Math.Ceiling(seconds * whole.FrameRate), 1, Timeline.Longest);
        var clip = Cutting.Place(new SoundClip(Guid.NewGuid().ToString("N"), name, file, whole.Shots[0].Id, 0, length) { Seconds = seconds }, _desk.Timeline, at);
        _desk.ChangeShots(now => now with { Sounds = [.. now.Sounds, clip] });
    }

    private void Refresh()
    {
        if (!IsVisibleInTree() || _desk.Whole is not { } scene)
        {
            return;
        }

        var shot = _desk.OpenShot;
        var hasShots = scene.Shots.Count > 0;
        _play.Show(string.Empty, _player.IsPlaying ? "pause" : "play", ButtonKind.Filled);
        _play.TooltipText = _play.AccessibilityName = _player.IsPlaying ? "Pause (Space)" : "Play (Space)";
        _play.Disabled = !hasShots;
        _range.Selected = _player.PlaysAll ? 0 : 1;
        _record.Disabled = _key.Disabled = shot is null;
        _record.IconColor = _desk.Records ? new Color("ff5a48") : null;
        _record.AccessibilityName = _desk.Records ? "Stop recording" : "Record";
        _record.QueueRedraw();
        _split.Disabled = shot is null || _desk.Playhead == 0;
        var picked = shot is null ? [] : _desk.PickedKeys.Select(shot.Find).OfType<IKey>().ToArray();
        _picked.Visible = picked.Length > 0;
        if (picked.Length > 0)
        {
            var paces = picked.Select(key => key.Pace).Distinct().ToArray();
            _pace.Show(Enum.GetValues<Pace>().Select(pace => new Choice(pace.ToString(), Paces[(int)pace])).ToArray(), paces.Length == 1 ? paces[0].ToString() : null, "Mixed");
        }

        _use.Visible = _through.Visible = shot is not null && !_desk.IsThroughCamera && !_player.IsPlaying;
        _loud.Visible = _tracks.PickedSound is not null;
        _rate.Show(Scene.Rates.Select(rate => new Choice($"{rate}", $"{rate} fps")).ToArray(), $"{scene.FrameRate}", string.Empty);
        ShowTime();
    }

    private void ShowTime()
    {
        if (_desk.Whole is { } scene)
        {
            var (start, end) = _player.Range;
            _time.Text = $"{Timeline.Code(_desk.OpenShot is null ? 0 : _desk.Moment - start, scene.FrameRate)} / {Timeline.Code(end - start, scene.FrameRate)}";
        }
    }

    private void OpenSound()
    {
        var id = _tracks.PickedSound;
        SoundClip? Current() => _desk.Whole?.Sounds.FirstOrDefault(sound => sound.Id == id);
        if (Current() is not { } sound)
        {
            return;
        }

        var rate = _desk.Timeline.Rate;
        var set = new SliderSet<SoundClip>(
            (change, kind) => _desk.ChangeShots(scene => scene with { Sounds = scene.Sounds.Select(other => other.Id == id ? change(other) : other).ToArray() }, $"{id} {kind}"), _desk.Settle);
        var most = Math.Max(1, sound.Length / (double)rate);
        var list = new VBoxContainer().Gap(10).With(
            Layouts.Text(sound.Name, 14, font: Fonts.Strong),
            set.Add("Volume", "1 is as loud as the file.", (0, SoundClip.Loudest), 0.01, 2, clip => clip.Volume, (clip, value) => clip with { Volume = value }),
            set.Add("Fade in", "In seconds.", (0, most), 0.05, 2, clip => clip.FadeIn / (float)rate, (clip, value) => clip with { FadeIn = (int)MathF.Round(value * rate) }),
            set.Add("Fade out", "In seconds.", (0, most), 0.05, 2, clip => clip.FadeOut / (float)rate, (clip, value) => clip with { FadeOut = (int)MathF.Round(value * rate) }));
        var neutral = sound with { Volume = 1, FadeIn = 0, FadeOut = 0 };
        void Follow()
        {
            if (Current() is { } now)
            {
                set.Show(now, neutral);
            }
        }

        Follow();
        _desk.Changed += Follow;
        list.TreeExited += () => _desk.Changed -= Follow;
        _popovers.Open(_loud, Layouts.Pad(list, 10, 8, 10, 8), null, GroupMenu.Width);
    }

    /// <summary>The upper edge, which can be dragged to give the timeline more room.</summary>
    private sealed partial class Grip : Control
    {
        private bool _held;

        public Grip()
        {
            CustomMinimumSize = new Vector2(0, 9);
            MouseDefaultCursorShape = CursorShape.Vsize;
        }

        public event Action<float>? Dragged;

        public override void _GuiInput(InputEvent @event)
        {
            switch (@event)
            {
                case InputEventMouseButton { ButtonIndex: MouseButton.Left } button:
                    _held = button.Pressed;
                    break;
                case InputEventMouseMotion motion when _held:
                    Dragged?.Invoke(motion.Position.Y - (Size.Y / 2));
                    break;
                default:
                    return;
            }

            AcceptEvent();
        }

        public override void _Draw() => DrawStyleBox(Boxes.Round(Palette.Lifted, 1), new Rect2((Size.X / 2) - 18, 4, 36, 2));
    }
}
