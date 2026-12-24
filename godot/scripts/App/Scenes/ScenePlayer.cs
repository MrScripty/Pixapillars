using Godot;
using Pixapillars.Scenes;

namespace Pixapillars.App;

/// <summary>Plays the open shot or all of them with their sounds, over and over until it is stopped.</summary>
public sealed partial class ScenePlayer(SceneDesk desk, ShotFiles files) : Node
{
    private readonly Dictionary<string, AudioStreamPlayer> _voices = new(StringComparer.Ordinal);
    private ulong _startedAt;
    private int _from;

    public event Action? Changed;

    public bool IsPlaying { get; private set; }

    /// <summary>Whether all shots play, and not only the open one.</summary>
    public bool PlaysAll { get; private set; } = true;

    /// <summary>The frames of the whole that play.</summary>
    public (int Start, int End) Range => !PlaysAll && desk.OpenShot is { Id: var id } && desk.Timeline.Find(id) is { } placed
        ? (placed.Start, placed.End)
        : (0, desk.Timeline.Length);

    public void PlayAll(bool all)
    {
        PlaysAll = all;
        Changed?.Invoke();
    }

    public void Toggle()
    {
        if (IsPlaying)
        {
            Stop();
        }
        else
        {
            Start();
        }
    }

    public void Start()
    {
        if (desk.Whole is not { Shots.Count: > 0 })
        {
            return;
        }

        IsPlaying = true;
        var (start, end) = Range;
        Jump(desk.Moment is var now && now >= start && now < end - 1 ? now : start);
        Changed?.Invoke();
    }

    public void Stop()
    {
        if (IsPlaying)
        {
            IsPlaying = false;
            Silence();
            desk.Rest();
            Changed?.Invoke();
        }
    }

    /// <summary>Goes to a frame of the whole, and goes on playing from there if it does.</summary>
    public void Jump(int frame)
    {
        if (!IsPlaying)
        {
            desk.SeekAll(frame);
            return;
        }

        Silence();
        (_from, _startedAt) = (frame, Time.GetTicksUsec());
        desk.Play(frame);
    }

    public override void _Process(double delta)
    {
        if (!IsPlaying)
        {
            return;
        }

        if (desk.Whole is not { Shots.Count: > 0 } scene)
        {
            Stop();
            return;
        }

        var (start, end) = Range;
        var frame = _from + (int)((Time.GetTicksUsec() - _startedAt) / 1e6 * scene.FrameRate);
        if (frame >= end || frame < start)
        {
            Jump(start);
            frame = start;
        }

        desk.Play(frame);
        Speak(frame, scene.FrameRate);
    }

    private void Speak(int frame, int rate)
    {
        foreach (var (clip, start) in desk.Timeline.Sounds)
        {
            var at = frame - start;
            var isHeard = at >= 0 && at < clip.Length;
            if (isHeard && !_voices.ContainsKey(clip.Id) && files.Sound(clip.File) is { } sound)
            {
                var voice = new AudioStreamPlayer { Stream = sound.Stream };
                AddChild(voice);
                _voices[clip.Id] = voice;
                voice.VolumeDb = Mathf.LinearToDb(clip.VolumeAt(at));
                voice.Play((at + clip.Skip) / (float)rate);
            }
            else if (_voices.TryGetValue(clip.Id, out var voice))
            {
                if (isHeard)
                {
                    voice.VolumeDb = Mathf.LinearToDb(clip.VolumeAt(at));
                }
                else
                {
                    voice.QueueFree();
                    _voices.Remove(clip.Id);
                }
            }
        }
    }

    private void Silence()
    {
        foreach (var voice in _voices.Values)
        {
            voice.QueueFree();
        }

        _voices.Clear();
    }
}
