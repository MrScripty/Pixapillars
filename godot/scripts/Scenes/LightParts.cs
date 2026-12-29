namespace Pixapillars.Scenes;

/// <summary>Where light can come from.</summary>
public enum LightKind
{
    Sun,
    Lamp,

    /// <summary>What is around the scene, as far as it lights it.</summary>
    Surroundings,

    /// <summary>What shines by itself, and what is seen behind the scene.</summary>
    Itself,
}

/// <summary>One of the parts whose light adds up to that of the scene.</summary>
/// <param name="Kind">Where it comes from.</param>
/// <param name="Name">What it is called. No other part of the scene has the same name.</param>
/// <param name="Lamp">The object, if it is a lamp.</param>
public sealed record LightPart(LightKind Kind, string Name, string? Lamp = null)
{
    /// <summary>All the parts of the light in a scene. What is dark is left out.</summary>
    /// <param name="scene">The scene as it is seen.</param>
    /// <param name="plain">Makes a name fit for where it is used.</param>
    public static IReadOnlyList<LightPart> Of(Scene scene, Func<string, string>? plain = null)
    {
        var parts = new List<LightPart>();
        if (scene.Light.Sun > 0)
        {
            Add(LightKind.Sun, "Main light");
        }

        foreach (var piece in scene.Pieces.Where(piece => piece is { Hidden: false, Lamp.Strength: > 0 }))
        {
            Add(LightKind.Lamp, piece.Name, piece.Id);
        }

        if (scene.Light.Surroundings > 0)
        {
            Add(LightKind.Surroundings, "Surroundings");
        }

        Add(LightKind.Itself, "Background and glow");
        return parts;

        void Add(LightKind kind, string name, string? lamp = null)
        {
            name = plain?.Invoke(name) ?? name;
            var next = name;
            for (var number = 2; parts.Any(part => part.Name == next); number++)
            {
                next = $"{name} {number}";
            }

            parts.Add(new LightPart(kind, next, lamp));
        }
    }
}
