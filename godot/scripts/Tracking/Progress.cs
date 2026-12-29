using System.Text.Json.Serialization;
using Pixapillars.Scenes;

namespace Pixapillars.Tracking;

/// <summary>How far the work on a shot or an asset is.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<Progress>))]
public enum Progress
{
    ToDo,
    InProgress,

    /// <summary>Someone should look at it.</summary>
    Review,
    Approved,
}

/// <summary>Who did something. The name is only what was typed, and proves nothing.</summary>
/// <param name="Id">The same for everything from one place.</param>
/// <param name="Name">What others see.</param>
/// <param name="Color">Six hexadecimal digits.</param>
/// <param name="IsAgent">Whether it is a program and not a person.</param>
public sealed record Author(string Id, string Name, string Color, bool IsAgent = false)
{
    public const int LongestId = 64;
    public const int LongestName = 40;

    [JsonIgnore]
    public bool IsValid => Id is { Length: > 0 and <= LongestId } && Name is { Length: > 0 and <= LongestName } && Sound.IsColor(Color);
}

/// <summary>A status, and who gave it when.</summary>
/// <param name="Progress">The status.</param>
/// <param name="By">Who gave it.</param>
/// <param name="At">When.</param>
/// <param name="Of">For an approval: what exactly was approved. Anything else isn't.</param>
public sealed record StatusRecord(Progress Progress, Author By, DateTimeOffset At, string? Of = null)
{
    /// <summary>
    /// The approval there was before an agent said something else about a later state. It holds again
    /// when that state is back, for what a person approved isn't an agent's to take away.
    /// </summary>
    public StatusRecord? Standing { get; init; }

    [JsonIgnore]
    public bool IsValid => Enum.IsDefined(Progress) && By is { IsValid: true } && (Progress == Progress.Approved) == Of is { Length: > 0 and <= Track.LongestKey }
        && !(Progress == Progress.Approved && By.IsAgent) && Standing is null or { Progress: Progress.Approved, Standing: null, IsValid: true };
}

/// <summary>A shot in a project. Copies of scenes have shots with the same identifiers, so the scene belongs to its name.</summary>
public readonly record struct ShotName(string Scene, string Shot)
{
    public override string ToString() => $"{Scene}/{Shot}";
}

/// <summary>A state of a shot that was kept. What it showed is in a file of its own.</summary>
/// <param name="Id">The name of that file.</param>
/// <param name="Scene">The scene it belongs to.</param>
/// <param name="Shot">The shot.</param>
/// <param name="Number">Counted from 1 for each shot.</param>
/// <param name="Print">The fingerprint of what it shows.</param>
/// <param name="By">Who kept it.</param>
/// <param name="At">When.</param>
public sealed record ShotVersion(string Id, string Scene, string Shot, int Number, string Print, Author By, DateTimeOffset At)
{
    public const int LongestWords = 500;

    /// <summary>What is new in it.</summary>
    public string Words { get; init; } = string.Empty;

    [JsonIgnore]
    public ShotName Of => new(Scene, Shot);

    [JsonIgnore]
    public bool IsValid => Sound.IsFileName(Id) && Id.Length <= Author.LongestId && Scene is { Length: > 0 and <= Track.LongestKey } && Shot is { Length: > 0 and <= Track.LongestKey }
        && Number > 0 && Print is { Length: > 0 and <= Track.LongestKey } && By is { IsValid: true } && Words is { Length: <= LongestWords };
}

/// <summary>Something that isn't allowed, or can't be done, with the reason in words for whoever asked.</summary>
public sealed class TrackingException(string message) : Exception(message);
