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

    /// <summary>As many as Fire Moss reads.</summary>
    public const int MostNotes = 2000;
    private const int MostStatuses = 100_000;

    public static Track Empty { get; } = new();

    /// <summary>By <see cref="ShotName"/>. What isn't here is still to do.</summary>
    public IReadOnlyDictionary<string, StatusRecord> Shots { get; init; } = new Dictionary<string, StatusRecord>();

    /// <summary>By the key of the asset.</summary>
    public IReadOnlyDictionary<string, StatusRecord> Assets { get; init; } = new Dictionary<string, StatusRecord>();

    /// <summary>In the order they were kept.</summary>
    public IReadOnlyList<ShotVersion> Versions { get; init; } = [];

    /// <summary>By their identifiers. The name of this field and what is in it are those of Fire Moss.</summary>
    [JsonPropertyName("comments")]
    public IReadOnlyDictionary<string, Note> Notes { get; init; } = new Dictionary<string, Note>();

    [JsonIgnore]
    public bool IsValid => AreValid(Shots) && AreValid(Assets)
        && Notes is { Count: <= MostNotes } && Notes.All(pair => pair.Value is { IsValid: true } note && note.Id == pair.Key)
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

    /// <summary>Pins a new note.</summary>
    public Track AddNote(string id, NoteAnchor anchor, string about, string text, Author by, DateTimeOffset at)
    {
        if (Notes.Count >= MostNotes)
        {
            throw new TrackingException($"A project can have {MostNotes:N0} notes. Delete some that are resolved.");
        }

        about = about.ReplaceLineEndings(" ").Trim();
        var number = Notes.Values.Select(note => note.Number).Append(0).Max() + 1;
        return With(new Note(id, number, anchor, new NotePlace(0, 0), about[..Math.Min(about.Length, Note.LongestAbout)], [Message(id, text, by, at)]));
    }

    /// <summary>Adds an answer. When a person answers a note that was resolved, it is open again.</summary>
    public Track Reply(string note, string id, string text, Author by, DateTimeOffset at)
    {
        var found = Find(note);
        if (found.Messages.Count >= Note.MostMessages)
        {
            throw new TrackingException($"A note can have {Note.MostMessages} messages. Begin a new one.");
        }

        return With(found with { Messages = [.. found.Messages, Message(id, text, by, at)], Resolved = by.IsAgent ? found.Resolved : null });
    }

    /// <summary>Changes the words of a message. Only its author can.</summary>
    public Track Edit(string note, string message, string text, Author by)
    {
        var (found, old) = Find(note, message);
        if (old.By != by.Id)
        {
            throw new TrackingException("Only who wrote it can change it.");
        }

        return old.Text == Clean(text) ? this : With(found with { Messages = found.Messages.Select(other => other.Id == message ? other with { Text = Clean(text), Edited = true } : other).ToArray() });
    }

    /// <summary>Empties a message, or takes the note away with its last one. People can also delete what an agent wrote.</summary>
    public Track Delete(string note, string message, Author by)
    {
        var (found, old) = Find(note, message);
        if (old.By != by.Id && (by.IsAgent || !old.IsAgent))
        {
            throw new TrackingException("Only who wrote it can delete it.");
        }

        var next = found with { Messages = found.Messages.Select(other => other.Id == message ? other with { Text = string.Empty, Deleted = true, Edited = false } : other).ToArray() };
        return next.Messages.All(other => other.Deleted) ? this with { Notes = Notes.Where(pair => pair.Key != note).ToDictionary() } : With(next);
    }

    /// <summary>Says that a note is done, or open again. That is up to people, since they see whether it is what they meant.</summary>
    public Track Resolve(string note, bool isResolved, Author by, DateTimeOffset at)
    {
        if (by.IsAgent)
        {
            throw new TrackingException("Only a person can resolve a note. Reply to it instead.");
        }

        return With(Find(note) with { Resolved = isResolved ? new NoteResolved(by.Name, at.ToUnixTimeMilliseconds()) : null });
    }

    private static string Clean(string text)
    {
        text = text.ReplaceLineEndings("\n").Trim();
        return text.Length == 0 ? throw new TrackingException("A note needs some words.")
            : text.Length > NoteMessage.LongestText ? throw new TrackingException($"A message can have {NoteMessage.LongestText:N0} characters.")
            : text;
    }

    private static NoteMessage Message(string id, string text, Author by, DateTimeOffset at) =>
        new(id, by.Id, by.Name, $"#{by.Color}", Clean(text), at.ToUnixTimeMilliseconds()) { IsAgent = by.IsAgent };

    private Track With(Note note) => note.IsValid
        ? this with { Notes = new Dictionary<string, Note>(Notes) { [note.Id] = note } }
        : throw new TrackingException("This place can't have a note.");

    private Note Find(string note) => Notes.GetValueOrDefault(note) ?? throw new TrackingException("This note isn't there any more.");

    private (Note Note, NoteMessage Message) Find(string note, string message)
    {
        var found = Find(note);
        return (found, found.Messages.FirstOrDefault(other => other.Id == message && !other.Deleted) ?? throw new TrackingException("This message isn't there any more."));
    }

    private static (Progress, bool) Now(StatusRecord? status, string print) => status switch
    {
        null => (Progress.ToDo, false),
        { Standing: { } approval } when approval.Of == print => (Progress.Approved, false),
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

        var before = statuses.GetValueOrDefault(key);
        if (by.IsAgent && Now(before, print).Item1 == Progress.Approved)
        {
            throw new TrackingException("This is approved, and only a person can take that back.");
        }

        return new Dictionary<string, StatusRecord>(statuses)
        {
            [key] = new StatusRecord(progress, by, at, progress == Progress.Approved ? print : null)
            {
                Standing = !by.IsAgent ? null : before?.Progress == Progress.Approved ? before with { Standing = null } : before?.Standing,
            },
        };
    }

    private static bool AreValid(IReadOnlyDictionary<string, StatusRecord>? statuses) =>
        statuses is { Count: <= MostStatuses } && statuses.All(pair => pair.Key.Length is > 0 and <= LongestKey && pair.Value is { IsValid: true });
}
