using System.Text.Json.Serialization;

namespace Pixapillars.Passes;

/// <summary>What is saved beside a finished picture, for work in other programs.</summary>
public sealed record PassChoice
{
    public bool IsOn { get; init; }

    public bool Depth { get; init; } = true;

    public bool Normals { get; init; } = true;

    public bool Masks { get; init; } = true;

    public bool BaseColor { get; init; } = true;

    /// <summary>Whether anything but the picture itself has to be drawn.</summary>
    [JsonIgnore]
    public bool HasData => Depth || Normals || Masks || BaseColor;
}
