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

/// <summary>
/// A viewpoint kept under a name. It can have its own light, looks and color;
/// what it doesn't have for itself is that of the scene.
/// </summary>
public sealed record Shot(string Id, string Name, Viewpoint View)
{
    public ShotLight? Light { get; init; }

    public ShotLooks? Looks { get; init; }

    public Grade? Grade { get; init; }

    [JsonIgnore]
    public bool IsValid => Id is { Length: > 0 } && Name is { Length: > 0 } && View is { IsValid: true }
        && Light is null or { IsValid: true } && Looks is null or { IsValid: true } && Grade is null or { IsValid: true };

    /// <summary>The scene as this shot has it.</summary>
    public Scene Of(Scene scene)
    {
        if (Light is { } light)
        {
            scene = scene.With(piece => light.Lamps.ContainsKey(piece.Id) && piece.Lamp is not null, piece =>
                light.Lamps[piece.Id] is var state ? piece with { Lamp = state.Lamp, Placement = state.Placement, Hidden = state.Hidden } : piece)
                with { Light = light.Light };
        }

        if (Looks is { } looks)
        {
            scene = scene.With(piece => looks.Own.ContainsKey(piece.Id), piece => piece with { Look = looks.Own[piece.Id] })
                with { Look = looks.Look, GroupLooks = looks.GroupLooks, Rules = looks.Rules };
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
    /// </summary>
    public Scene Divide(Scene before, Scene changed)
    {
        var shot = this with
        {
            Light = Light is null ? null : LightOf(changed),
            Looks = Looks is null ? null : LooksOf(changed),
            Grade = Grade is null ? null : changed.Grade,
        };
        var scene = changed with { Shots = before.Shots.Select(other => other.Id == Id ? shot : other).ToArray() };
        if (Light is not null)
        {
            // A lamp added here is there for the other shots too, but switched off.
            scene = scene.With(piece => piece.Lamp is not null, piece => before.Find(piece.Id) is { } old
                ? piece with { Lamp = old.Lamp, Placement = old.Placement, Hidden = old.Hidden }
                : piece with { Hidden = true }) with { Light = before.Light };
        }

        if (Looks is not null)
        {
            scene = scene.With(_ => true, piece => before.Find(piece.Id) is { } old ? piece with { Look = old.Look } : piece)
                with { Look = before.Look, GroupLooks = before.GroupLooks, Rules = before.Rules };
        }

        return Grade is null ? scene : scene with { Grade = before.Grade };
    }

    private static ShotLight LightOf(Scene scene) => new(
        scene.Light,
        scene.Pieces.Where(piece => piece.Lamp is not null).ToDictionary(piece => piece.Id, piece => new LampState(piece.Lamp!, piece.Placement, piece.Hidden)));

    private static ShotLooks LooksOf(Scene scene) =>
        new(scene.Look, scene.GroupLooks, scene.Rules, scene.Pieces.ToDictionary(piece => piece.Id, piece => piece.Look));
}
