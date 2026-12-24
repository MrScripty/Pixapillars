using System.Globalization;

namespace Pixapillars.Scenes;

/// <summary>The axes as the user sees them, which is how Blender has them: X to the right, Y away and Z up.</summary>
public enum Axis
{
    X,
    Y,
    Z,
}

/// <summary>
/// Between the axes the user sees and those scenes are stored and drawn in,
/// where Y is up and Z comes toward the viewer.
/// </summary>
public static class Axes
{
    /// <summary>A place, or angles about the three axes.</summary>
    public static Triple Shown(Triple stored) => new(stored.X, -stored.Z, stored.Y);

    public static Triple Stored(Triple shown) => new(shown.X, shown.Z, -shown.Y);

    /// <summary>Factors along the axes, which have no direction. It is its own way back.</summary>
    public static Triple Factors(Triple factors) => new(factors.X, factors.Z, factors.Y);

    /// <summary>The way an axis points, as stored.</summary>
    public static Triple Direction(Axis axis) => Stored(default(Triple).With(axis, 1));

    public static float Get(this Triple triple, Axis axis) => axis switch
    {
        Axis.X => triple.X,
        Axis.Y => triple.Y,
        _ => triple.Z,
    };

    public static Triple With(this Triple triple, Axis axis, float value) => axis switch
    {
        Axis.X => triple with { X = value },
        Axis.Y => triple with { Y = value },
        _ => triple with { Z = value },
    };
}

/// <summary>What something being moved, turned or sized is held to.</summary>
/// <param name="Axis">The axis, or null for none.</param>
/// <param name="Others">Whether it is held to the two other axes instead.</param>
/// <param name="Own">Whether the axes are those of the object rather than of the scene.</param>
public readonly record struct Hold(Axis? Axis, bool Others = false, bool Own = false)
{
    /// <summary>The same axis again means the object's own one, and a third time lets go.</summary>
    public Hold Press(Axis axis, bool others) => (Axis, Others) != (axis, others) ? new Hold(axis, others)
        : Own ? default
        : this with { Own = true };

    /// <summary>Whether something may change along an axis.</summary>
    public bool Lets(Axis axis) => Axis is null || (Axis == axis) != Others;

    public override string ToString() => Axis is null ? string.Empty
        : (Own ? "its own " : string.Empty) + (Others ? string.Join(" and ", Enum.GetValues<Axis>().Where(Lets)) : $"{Axis}");
}

/// <summary>A number typed key by key while something is being moved.</summary>
public readonly record struct TypedNumber(string? Text)
{
    private const int Longest = 10;

    public bool IsEmpty => string.IsNullOrEmpty(Text);

    /// <summary>What is typed so far, or null when that isn't a number yet.</summary>
    public float? Value => float.TryParse(Text, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value) ? value : null;

    /// <summary>A minus turns the sign around wherever it is typed. What can't follow is ignored.</summary>
    public TypedNumber Press(char key)
    {
        var text = Text ?? string.Empty;
        return key switch
        {
            '-' => new TypedNumber(text.StartsWith('-') ? text[1..] : $"-{text}"),
            '.' or ',' => text.Contains('.') ? this : new TypedNumber($"{text}."),
            >= '0' and <= '9' when text.Length < Longest => new TypedNumber(text + key),
            _ => this,
        };
    }

    public TypedNumber Back() => IsEmpty ? this : new TypedNumber(Text![..^1]);
}
