using System.Globalization;
using System.Text.Json.Serialization;

namespace Pixapillars.Scenes;

/// <summary>
/// A sound file that plays while the shots do. It belongs to the shot it
/// starts in and moves with it, but it can go on over the following ones.
/// </summary>
/// <param name="Id">Its identifier.</param>
/// <param name="Name">What the user sees.</param>
/// <param name="File">Its file in the folder of sounds.</param>
/// <param name="Shot">The shot it starts in.</param>
/// <param name="At">The frame of that shot it starts at.</param>
/// <param name="Length">How many frames of it play.</param>
public sealed record SoundClip(string Id, string Name, string File, string Shot, int At, int Length)
{
    public const float Loudest = 2;

    /// <summary>How many frames at its beginning are left out.</summary>
    public int Skip { get; init; }

    public float Volume { get; init; } = 1;

    public int FadeIn { get; init; }

    public int FadeOut { get; init; }

    /// <summary>How long the whole file is.</summary>
    public double Seconds { get; init; }

    [JsonIgnore]
    public bool IsValid => Id is { Length: > 0 } && Name is { Length: > 0 } && Sound.IsFileName(File) && Shot is { Length: > 0 }
        && At is >= 0 and < Scenes.Shot.Longest && Length is > 0 and <= Timeline.Longest && Skip is >= 0 and <= Timeline.Longest
        && FadeIn is >= 0 and <= Timeline.Longest && FadeOut is >= 0 and <= Timeline.Longest
        && Sound.Within(Volume, 0, Loudest) && Seconds is > 0 and < 100_000;

    /// <summary>How loud it is some frames after its start.</summary>
    public float VolumeAt(int frame) => frame < 0 || frame >= Length ? 0
        : Volume * Math.Min(FadeIn == 0 ? 1 : Math.Min(1, frame / (float)FadeIn), FadeOut == 0 ? 1 : Math.Min(1, (Length - frame) / (float)FadeOut));
}

/// <summary>A shot in its place among the others.</summary>
public sealed record PlacedShot(Shot Shot, int Index, int Start)
{
    public int End => Start + Shot.Length;
}

/// <summary>The shots of a scene one after another, which is what an animatic plays.</summary>
public sealed class Timeline
{
    /// <summary>The longest that anything on it can be, in frames.</summary>
    public const int Longest = 1_000_000;
    public const int MostSounds = 200;

    public Timeline(Scene scene)
    {
        Rate = scene.FrameRate;
        var start = 0;
        Shots = scene.Shots.Select((shot, index) =>
        {
            var placed = new PlacedShot(shot, index, start);
            start += shot.Length;
            return placed;
        }).ToArray();
        Length = start;
        Sounds = scene.Sounds.Select(sound => (sound, (Find(sound.Shot)?.Start ?? 0) + sound.At)).ToArray();
    }

    /// <summary>Frames per second.</summary>
    public int Rate { get; }

    public IReadOnlyList<PlacedShot> Shots { get; }

    /// <summary>Each sound with the frame of the whole it starts at.</summary>
    public IReadOnlyList<(SoundClip Clip, int Start)> Sounds { get; }

    public int Length { get; }

    public PlacedShot? Find(string id) => Shots.FirstOrDefault(placed => placed.Shot.Id == id);

    /// <summary>The shot at a frame of the whole. Before the first it is the first, after the last the last.</summary>
    public PlacedShot? At(int frame) => Shots.LastOrDefault(placed => placed.Start <= frame) ?? (Shots.Count > 0 ? Shots[0] : null);

    /// <summary>Hours, minutes, seconds and frames, as other programs for film write it.</summary>
    public static string Code(int frame, int rate, bool hours = false)
    {
        var (seconds, rest) = Math.DivRem(Math.Max(0, frame), rate);
        var text = string.Create(CultureInfo.InvariantCulture, $"{seconds / 60 % 60:00}:{seconds % 60:00}:{rest:00}");
        return hours || seconds >= 3600 ? string.Create(CultureInfo.InvariantCulture, $"{seconds / 3600:00}:{text}") : text;
    }
}

/// <summary>Changes the order and length of shots. What belongs to a shot goes with it.</summary>
public static class Cutting
{
    /// <summary>Puts a shot before the one that is at a place now, or at the end.</summary>
    public static Scene Move(Scene scene, string id, int before)
    {
        var from = IndexOf(scene, id);
        if (from < 0 || before == from || before == from + 1)
        {
            return scene;
        }

        var shots = scene.Shots.ToList();
        var shot = shots[from];
        shots.Insert(Math.Clamp(before, 0, shots.Count), shot);
        shots.RemoveAt(before <= from ? from + 1 : from);
        return scene with { Shots = shots.ToArray() };
    }

    /// <summary>Adds a shot after another one, or at the end.</summary>
    public static Scene Insert(Scene scene, Shot shot, string? after)
    {
        var index = after is null ? -1 : IndexOf(scene, after);
        return scene with { Shots = index < 0 ? [.. scene.Shots, shot] : [.. scene.Shots.Take(index + 1), shot, .. scene.Shots.Skip(index + 1)] };
    }

    /// <summary>Takes a shot out. Sounds that start in it and go on after it stay for the rest of their length; the others leave with it.</summary>
    public static Scene Remove(Scene scene, string id)
    {
        var timeline = new Timeline(scene);
        if (timeline.Find(id) is not { } gone)
        {
            return scene;
        }

        var next = gone.Index + 1 < scene.Shots.Count ? scene.Shots[gone.Index + 1] : null;
        var sounds = new List<SoundClip>();
        foreach (var sound in scene.Sounds)
        {
            if (sound.Shot != id)
            {
                sounds.Add(sound);
                continue;
            }

            var cut = gone.Shot.Length - sound.At;
            if (next is not null && sound.Length > cut)
            {
                sounds.Add(cut >= 0
                    ? sound with { Shot = next.Id, At = 0, Skip = sound.Skip + cut, Length = sound.Length - cut, FadeIn = 0, FadeOut = Math.Min(sound.FadeOut, sound.Length - cut) }
                    : sound with { Shot = next.Id, At = Math.Min(-cut, Shot.Longest - 1) });
            }
        }

        return scene with
        {
            Shots = scene.Shots.Where(shot => shot.Id != id).ToArray(),
            OpenShot = scene.OpenShot == id ? null : scene.OpenShot,
            Playhead = scene.OpenShot == id ? 0 : scene.Playhead,
            Sounds = sounds.ToArray(),
        };
    }

    /// <summary>
    /// Divides a shot into two at one of its frames. Together they look as it
    /// did before. The second gets the given identifier and the words stay with the first.
    /// </summary>
    public static Scene Split(Scene scene, string id, int frame, string newId, string newName)
    {
        if (scene.FindShot(id) is not { } shot || frame <= 0 || frame >= shot.Length)
        {
            return scene;
        }

        var first = shot with { Length = frame, FadeOut = 0, Poster = Math.Min(shot.Poster, frame - 1), StartFrames = Math.Min(shot.StartFrames, frame) };
        var second = shot with
        {
            Id = newId,
            Name = newName,
            Length = shot.Length - frame,
            View = shot.ViewAt(frame),
            Camera = After(shot.Camera, frame, () => new CameraKey(0, shot.ViewAt(frame))),
            Moves = shot.Moves.ToDictionary(move => move.Key, move => After(move.Value, frame, () =>
            {
                var (placement, hidden) = Keys.At(move.Value, frame);
                return new PlaceKey(0, placement, hidden);
            })),
            Poster = Math.Max(0, shot.Poster - frame),
            Start = ShotStart.Cut,
            StartFrames = 0,
            FadeOut = Math.Min(shot.FadeOut, shot.Length - frame),
            Action = string.Empty,
            Dialogue = string.Empty,
            ClipSkip = shot.ClipSkip + frame,
        };
        var split = Insert(scene with { Shots = scene.Shots.Select(other => other.Id == id ? first : other).ToArray() }, second, id);
        return split with { Sounds = split.Sounds.Select(sound => sound.Shot == id && sound.At >= frame ? sound with { Shot = newId, At = sound.At - frame } : sound).ToArray() };
    }

    /// <summary>Copies a shot and puts the copy after it.</summary>
    public static Scene Duplicate(Scene scene, string id, string newId, string newName) =>
        scene.FindShot(id) is { } shot ? Insert(scene, shot with { Id = newId, Name = newName }, id) : scene;

    /// <summary>Plays at another number of frames per second. Everything keeps its time in seconds, as exactly as the frames allow.</summary>
    public static Scene AtRate(Scene scene, int rate)
    {
        if (rate == scene.FrameRate)
        {
            return scene;
        }

        var factor = rate / (double)scene.FrameRate;
        int Frame(int frame) => (int)Math.Round(frame * factor);
        return scene with
        {
            FrameRate = rate,
            Playhead = Frame(scene.Playhead),
            Shots = scene.Shots.Select(shot => shot with
            {
                Length = Math.Clamp(Frame(shot.Length), 1, Shot.Longest),
                Poster = Math.Clamp(Frame(shot.Poster), 0, Shot.Longest - 1),
                StartFrames = Math.Min(Frame(shot.StartFrames), Shot.Longest),
                FadeOut = Math.Min(Frame(shot.FadeOut), Shot.Longest),
                ClipSkip = Math.Min(Frame(shot.ClipSkip), Shot.Longest),
                Camera = Keys.Retime(shot.Camera, Frame),
                Moves = shot.Moves.ToDictionary(move => move.Key, move => Keys.Retime(move.Value, Frame)),
            }).ToArray(),
            Sounds = scene.Sounds.Select(sound => sound with
            {
                At = Math.Min(Frame(sound.At), Shot.Longest - 1),
                Length = Math.Clamp(Frame(sound.Length), 1, Timeline.Longest),
                Skip = Math.Min(Frame(sound.Skip), Timeline.Longest),
                FadeIn = Math.Min(Frame(sound.FadeIn), Timeline.Longest),
                FadeOut = Math.Min(Frame(sound.FadeOut), Timeline.Longest),
            }).ToArray(),
        };
    }

    /// <summary>Puts a sound at a frame of the whole, and so into the shot that is there.</summary>
    public static SoundClip Place(SoundClip sound, Timeline timeline, int frame)
    {
        frame = Math.Max(0, frame);
        return timeline.At(frame) is { } placed
            ? sound with { Shot = placed.Shot.Id, At = Math.Min(frame - placed.Start, Shot.Longest - 1) }
            : sound;
    }

    private static int IndexOf(Scene scene, string id) => scene.Shots.Select((shot, index) => (shot, index)).FirstOrDefault(found => found.shot.Id == id, (null!, -1)).index;

    /// <summary>The keys from a frame on, with one there that holds what was worked out for it.</summary>
    private static IReadOnlyList<T> After<T>(IReadOnlyList<T> keys, int frame, Func<T> there)
        where T : class, IKey
    {
        if (keys.Count == 0)
        {
            return keys;
        }

        var last = keys.LastOrDefault(key => key.Frame <= frame) ?? keys[0];
        var rest = Keys.Retime(keys.Where(key => key.Frame > frame).ToArray(), at => at - frame);
        return keys.Any(key => key.Frame == frame)
            ? Keys.Retime(keys.Where(key => key.Frame >= frame).ToArray(), at => at - frame)
            : [there() switch { CameraKey camera => (T)(object)(camera with { Pace = last.Pace }), PlaceKey place => (T)(object)(place with { Pace = last.Pace }), var other => other }, .. rest];
    }
}
