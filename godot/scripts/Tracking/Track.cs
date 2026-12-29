using System.Text.Json.Serialization;

namespace Pixapillars.Tracking;

/// <summary>
/// What is known about the work on a project: the status of its shots and
/// assets, and the versions of shots that were kept. It never changes; a
/// change makes a new one. The rules about who may do what are here, so that
/// no way in can go around them.
/// </summary>
public sealed record Track
{
    public const int LongestKey = 200;
    public const int MostVersions = 20_000;
    private const int MostStatuses = 100_000;

    public static Track Empty { get; } = new();

    /// <summary>By <see cref="ShotName"/>. What isn't here is still to do.</summary>
    public IReadOnlyDictionary<string, StatusRecord> Shots { get; init; } = new Dictionary<string, StatusRecord>();

    /// <summary>By the key of the asset.</summary>
    public IReadOnlyDictionary<string, StatusRecord> Assets { get; init; } = new Dictionary<string, StatusRecord>();

    /// <summary>In the order they were kept.</summary>
    public IReadOnlyList<ShotVersion> Versions { get; init; } = [];

    [JsonIgnore]
    public bool IsValid => AreValid(Shots) && AreValid(Assets)
        && Versions is { Count: <= MostVersions } && Versions.All(version => version is { IsValid: true }) && Versions.DistinctBy(version => version.Id).Count() == Versions.Count;

    public IReadOnlyList<ShotVersion> VersionsOf(ShotName shot) => Versions.Where(version => version.Of == shot).ToArray();

    public ShotVersion? FindVersion(string id) => Versions.FirstOrDefault(version => version.Id == id);

    /// <summary>The status of a shot that shows something with this fingerprint. An approval is only for what was approved.</summary>
    public (Progress Progress, bool HasChanged) Of(ShotName shot, string print) => Now(Shots.GetValueOrDefault(shot.ToString()), print);

    /// <summary>The status of an asset whose newest version this is.</summary>
    public (Progress Progress, bool HasChanged) OfAsset(string asset, string print) => Now(Assets.GetValueOrDefault(asset), print);

    public Track With(ShotName shot, Progress progress, Author by, DateTimeOffset at, string print) =>
        this with { Shots = Changed(Shots, shot.ToString(), progress, by, at, print) };

    public Track WithAsset(string asset, Progress progress, Author by, DateTimeOffset at, string print) =>
        this with { Assets = Changed(Assets, asset, progress, by, at, print) };

    /// <summary>Adds a version of a shot with the next free number.</summary>
    public Track Keep(ShotName shot, string id, string print, string words, Author by, DateTimeOffset at)
    {
        if (Versions.Count >= MostVersions)
        {
            throw new TrackingException($"A project can keep {MostVersions:N0} versions.");
        }

        words = words.Trim();
        var number = VersionsOf(shot).Select(version => version.Number).Append(0).Max() + 1;
        var version = new ShotVersion(id, shot.Scene, shot.Shot, number, print, by, at) { Words = words[..Math.Min(words.Length, ShotVersion.LongestWords)] };
        return this with { Versions = [.. Versions, version] };
    }

    private static (Progress, bool) Now(StatusRecord? status, string print) => status switch
    {
        null => (Progress.ToDo, false),
        { Progress: Progress.Approved } when status.Of != print => (Progress.InProgress, true),
        _ => (status.Progress, false),
    };

    private static Dictionary<string, StatusRecord> Changed(
        IReadOnlyDictionary<string, StatusRecord> statuses, string key, Progress progress, Author by, DateTimeOffset at, string print)
    {
        if (by.IsAgent && progress == Progress.Approved)
        {
            throw new TrackingException("Only a person can approve. Mark it ready for review instead.");
        }

        if (by.IsAgent && Now(statuses.GetValueOrDefault(key), print).Item1 == Progress.Approved)
        {
            throw new TrackingException("This is approved, and only a person can take that back.");
        }

        return new Dictionary<string, StatusRecord>(statuses) { [key] = new StatusRecord(progress, by, at, progress == Progress.Approved ? print : null) };
    }

    private static bool AreValid(IReadOnlyDictionary<string, StatusRecord>? statuses) =>
        statuses is { Count: <= MostStatuses } && statuses.All(pair => pair.Key.Length is > 0 and <= LongestKey && pair.Value is { IsValid: true });
}
