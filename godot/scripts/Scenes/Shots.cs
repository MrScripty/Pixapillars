using System.Text.Json.Serialization;
using Pixapillars.Grading;

namespace Pixapillars.Scenes;

/// <summary>How a lamp is in one shot.</summary>
public sealed record LampState(Lamp Lamp, Placement Placement, bool Hidden);

/// <summary>The light one shot has for itself: that of the scene and the state of each lamp.</summary>
public sealed record ShotLight(Lighting Light, IReadOnlyDictionary<string, LampState> Lamps)
{
    [JsonIgnore]
    public bool IsValid => Light is { IsValid: true } && Lamps is not null
        && Lamps.Values.All(state => state is { Lamp.IsValid: true, Placement.IsValid: true });
}

/// <summary>The looks one shot has for itself, at every reach.</summary>
public sealed record ShotLooks(
    Look Look, IReadOnlyDictionary<string, Look> GroupLooks, IReadOnlyList<LookRule> Rules, IReadOnlyDictionary<string, Look> Own)
{
    [JsonIgnore]
    public bool IsValid => Look is { IsValid: true } && GroupLooks is not null && Rules is not null && Own is not null
        && GroupLooks.Values.Concat(Own.Values).All(look => look is { IsValid: true }) && Rules.All(rule => rule is { IsValid: true });
}

/// <summary>How the picture of a shot begins.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ShotStart>))]
public enum ShotStart
{
    Cut,

    /// <summary>The last picture of the shot before fades into it.</summary>
    Dissolve,

    /// <summary>It comes up from black.</summary>
    Black,
}

/// <summary>What is shown for a shot on the board and when it plays.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ShotContent>))]
public enum ShotContent
{
    /// <summary>The scene itself, with everything that moves in it.</summary>
    Scene,

    /// <summary>One still picture, such as a drawing or a finished render.</summary>
    Picture,

    /// <summary>A video made for it.</summary>
    Clip,

    /// <summary>White paper to draw on.</summary>
    Paper,
}

/// <summary>A video whose pictures lie as numbered files in a folder of their own.</summary>
public sealed record ShotClip(string Folder, int Count, float Rate)
{
    /// <summary>Whether it was made from what is drawn on the shot, which then isn't drawn over it again.</summary>
    public bool IsFromSketch { get; init; }

    [JsonIgnore]
    public bool IsValid => Sound.IsFileName(Folder) && Count is > 0 and <= Timeline.Longest && Sound.Within(Rate, 1, 240);

    /// <summary>Which of its pictures is due some seconds after its start. The last one stays.</summary>
    public int At(double seconds) => (int)Math.Clamp(Math.Floor((seconds * Rate) + 0.001), 0, Count - 1);
}

/// <summary>
/// A viewpoint kept under a name, and what happens there for how long. It can
/// have its own light, looks and color; what it doesn't have for itself is
/// that of the scene.
/// </summary>
public sealed record Shot(string Id, string Name, Viewpoint View)
{
    /// <summary>The longest a shot can be, in frames.</summary>
    public const int Longest = 100_000;
    public const int LongestText = 2000;
    public const int MostStrokes = 2000;

    /// <summary>Three seconds at the usual rate.</summary>
    public const int UsualLength = 72;
    private static readonly IReadOnlyDictionary<string, IReadOnlyList<PlaceKey>> Still = new Dictionary<string, IReadOnlyList<PlaceKey>>();
    private readonly IReadOnlyList<CameraKey> _camera = [];
    private readonly IReadOnlyList<SketchStroke> _sketch = [];
    private readonly IReadOnlyDictionary<string, IReadOnlyList<PlaceKey>> _moves = Still;

    /// <summary>In frames.</summary>
    public int Length { get; init; } = UsualLength;

    /// <summary>What happens in it.</summary>
    public string Action { get; init; } = string.Empty;

    /// <summary>What is said in it.</summary>
    public string Dialogue { get; init; } = string.Empty;

    /// <summary>How the camera moves. Without keys it stays at <see cref="View"/>.</summary>
    public IReadOnlyList<CameraKey> Camera
    {
        get => _camera;

        // No keys are always the same none, so that shots compare as equal.
        init => _camera = value is { Count: 0 } ? [] : value;
    }

    /// <summary>How objects move, by their identifier. The others stay where the scene has them.</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<PlaceKey>> Moves
    {
        get => _moves;
        init => _moves = value is { Count: 0 } ? Still : value;
    }

    /// <summary>The frame that stands for it on the board and in renders of single pictures.</summary>
    public int Poster { get; init; }

    public ShotStart Start { get; init; }

    /// <summary>How many frames the beginning takes, unless it is a cut.</summary>
    public int StartFrames { get; init; }

    /// <summary>For how many frames it goes to black at its end.</summary>
    public int FadeOut { get; init; }

    public ShotContent Shows { get; init; }

    /// <summary>The still picture, a file in the folder of boards.</summary>
    public string? Picture { get; init; }

    public ShotClip? Clip { get; init; }

    /// <summary>How many frames at the beginning of the video are left out.</summary>
    public int ClipSkip { get; init; }

    /// <summary>Whether what is drawn is left out, because the video it shows was made from it.</summary>
    [JsonIgnore]
    public bool HidesSketch => Shows == ShotContent.Clip && Clip?.IsFromSketch == true;

    /// <summary>What is drawn over its picture.</summary>
    public IReadOnlyList<SketchStroke> Sketch
    {
        get => _sketch;
        init => _sketch = value is { Count: 0 } ? [] : value;
    }

    /// <summary>Whether anything moves in it.</summary>
    [JsonIgnore]
    public bool IsMoving => Camera.Count > 1 || Moves.Values.Any(keys => keys.Count > 1);

    public ShotLight? Light { get; init; }

    public ShotLooks? Looks { get; init; }

    public Grade? Grade { get; init; }

    [JsonIgnore]
    public bool IsValid => Id is { Length: > 0 } && Name is { Length: > 0 } && View is { IsValid: true }
        && Light is null or { IsValid: true } && Looks is null or { IsValid: true } && Grade is null or { IsValid: true }
        && Length is > 0 and <= Longest && Poster is >= 0 and < Longest && StartFrames is >= 0 and <= Longest && FadeOut is >= 0 and <= Longest
        && Action is { Length: <= LongestText } && Dialogue is { Length: <= LongestText } && Enum.IsDefined(Start) && Enum.IsDefined(Shows)
        && Keys.AreValid(Camera, key => key.View is { IsValid: true })
        && Moves is not null && Moves.Values.All(keys => Keys.AreValid(keys, key => key.Placement is { IsValid: true }))
        && (Picture is null || Sound.IsFileName(Picture)) && Clip is null or { IsValid: true } && ClipSkip is >= 0 and <= Longest
        && Sketch is { Count: <= MostStrokes } && Sketch.All(stroke => stroke is { IsValid: true })
        && (Shows != ShotContent.Picture || Picture is not null) && (Shows != ShotContent.Clip || Clip is not null);

    /// <summary>Where the camera of this shot is at one of its frames.</summary>
    public Viewpoint ViewAt(int frame) => Camera.Count == 0 ? View : Keys.At(Camera, frame);

    /// <summary>How much of its picture is there at a frame, between black at 0 and all of it at 1.</summary>
    public float BrightnessAt(int frame) => Math.Clamp(
        Math.Min(
            Start == ShotStart.Black && StartFrames > 0 ? frame / (float)StartFrames : 1,
            FadeOut > 0 ? (Length - 1 - frame) / (float)FadeOut : 1),
        0,
        1);

    /// <summary>How much of the shot before can still be seen at a frame.</summary>
    public float RemainderAt(int frame) => Start == ShotStart.Dissolve && frame < StartFrames ? 1 - ((frame + 1) / (float)(StartFrames + 1)) : 0;

    /// <summary>The scene as this shot has it at the frame where the scene is.</summary>
    public Scene Of(Scene scene)
    {
        scene = Unmoved(scene);
        return Moves.Count == 0 ? scene : scene.With(piece => Moves.ContainsKey(piece.Id) && Moves[piece.Id].Count > 0, piece =>
        {
            var (placement, hidden) = Keys.At(Moves[piece.Id], scene.Playhead);
            return piece with { Placement = placement, Hidden = hidden };
        });
    }

    /// <summary>The scene as this shot has it, with every object where it stands when nothing moves it.</summary>
    private Scene Unmoved(Scene scene)
    {
        if (Light is { } light)
        {
            scene = scene with { Light = light.Light };
            scene = scene.With(piece => light.Lamps.ContainsKey(piece.Id) && piece.Lamp is not null, piece =>
                light.Lamps[piece.Id] is var state ? piece with { Lamp = state.Lamp, Placement = state.Placement, Hidden = state.Hidden } : piece);
        }

        if (Looks is { } looks)
        {
            scene = scene with { Look = looks.Look, GroupLooks = looks.GroupLooks, Rules = looks.Rules };
            scene = scene.With(piece => looks.Own.ContainsKey(piece.Id), piece => piece with { Look = looks.Own[piece.Id] });
        }

        return Grade is { } grade ? scene with { Grade = grade } : scene;
    }

    /// <summary>The shot with its own light, which starts as it is now, or without.</summary>
    public Shot WithOwnLight(Scene seen, bool own) => this with { Light = own ? LightOf(seen) : null };

    public Shot WithOwnLooks(Scene seen, bool own) => this with { Looks = own ? LooksOf(seen) : null };

    public Shot WithOwnGrade(Scene seen, bool own) => this with { Grade = own ? seen.Grade : null };

    /// <summary>
    /// Divides a change that was made in this shot: what the shot has for
    /// itself is kept in it, and the rest goes to the scene and so to all shots.
    /// An object that moves in this shot gets a key where the scene is.
    /// </summary>
    /// <param name="before">The scene with all its shots.</param>
    /// <param name="changed">The scene as this shot had it, changed.</param>
    /// <param name="records">Whether objects that don't move yet start to when they are placed elsewhere.</param>
    public Scene Divide(Scene before, Scene changed, bool records = false)
    {
        var moves = Recorded(Of(before), changed, records);
        var unmoved = Unmoved(before);
        changed = changed.With(piece => moves.ContainsKey(piece.Id), piece => unmoved.Find(piece.Id) is { } old
            ? piece with { Placement = old.Placement, Hidden = old.Hidden }
            : piece);
        var shot = this with
        {
            Moves = moves,
            Light = Light is null ? null : LightOf(changed),
            Looks = Looks is null ? null : LooksOf(changed),
            Grade = Grade is null ? null : changed.Grade,
        };
        var scene = changed with { Shots = before.Shots.Select(other => other.Id == Id ? shot : other).ToArray() };
        if (Light is not null)
        {
            // A lamp added here is there for the other shots too, but switched off.
            scene = scene with { Light = before.Light };
            scene = scene.With(piece => piece.Lamp is not null, piece => before.Find(piece.Id) is { } old
                ? piece with { Lamp = old.Lamp, Placement = old.Placement, Hidden = old.Hidden }
                : piece with { Hidden = true });
        }

        if (Looks is not null)
        {
            scene = scene with { Look = before.Look, GroupLooks = before.GroupLooks, Rules = before.Rules };
            scene = scene.With(_ => true, piece => before.Find(piece.Id) is { } old ? piece with { Look = old.Look } : piece);
        }

        return Grade is null ? scene : scene with { Grade = before.Grade };
    }

    private IReadOnlyDictionary<string, IReadOnlyList<PlaceKey>> Recorded(Scene seen, Scene changed, bool records)
    {
        Dictionary<string, IReadOnlyList<PlaceKey>>? moves = null;
        foreach (var piece in changed.Pieces)
        {
            if (seen.Find(piece.Id) is not { } old || (piece.Placement == old.Placement && piece.Hidden == old.Hidden))
            {
                continue;
            }

            var keys = Moves.GetValueOrDefault(piece.Id) ?? [];
            if (keys.Count == 0)
            {
                if (!records)
                {
                    continue;
                }

                // It has to come from somewhere: until now it stood where it was.
                keys = changed.Playhead > 0 ? [new PlaceKey(0, old.Placement, old.Hidden)] : keys;
            }

            var pace = keys.LastOrDefault(key => key.Frame <= changed.Playhead)?.Pace ?? Pace.Smooth;
            moves ??= new Dictionary<string, IReadOnlyList<PlaceKey>>(Moves);
            moves[piece.Id] = Keys.Set(keys, new PlaceKey(changed.Playhead, piece.Placement, piece.Hidden) { Pace = pace });
        }

        return moves ?? Moves;
    }

    private static ShotLight LightOf(Scene scene) => new(
        scene.Light,
        scene.Pieces.Where(piece => piece.Lamp is not null).ToDictionary(piece => piece.Id, piece => new LampState(piece.Lamp!, piece.Placement, piece.Hidden)));

    private static ShotLooks LooksOf(Scene scene) =>
        new(scene.Look, scene.GroupLooks, scene.Rules, scene.Pieces.ToDictionary(piece => piece.Id, piece => piece.Look));
}
