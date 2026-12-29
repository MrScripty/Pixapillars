using System.Text.Json.Serialization;
using Pixapillars.Scenes;

namespace Pixapillars.Tracking;

// These are comments in the form Fire Moss has them (web/src/lib/comments/thread.ts there), so that they can be shared later.
// Fire Moss passes over fields it doesn't know. Those are marked with "Ours" here, and must never be needed to make sense of a note.

/// <summary>A part of a picture, in fractions of its size. Without a size it is a point.</summary>
public sealed record NoteArea(double X, double Y, double W = 0, double H = 0)
{
    public static NoteArea Whole { get; } = new(0, 0, 1, 1);

    [JsonIgnore]
    public bool IsPoint => W == 0 && H == 0;

    [JsonIgnore]
    public bool IsValid => X is >= 0 and <= 1 && Y is >= 0 and <= 1 && W is >= 0 and <= 1 && H is >= 0 and <= 1;
}

/// <summary>From where a point on a 3D object was seen: around it, up from the horizon, and how far compared to where all of it fits.</summary>
public sealed record NoteView(double Yaw, double Pitch, double Distance)
{
    public const double Steepest = 1.55;
    public const double Nearest = 0.1;
    public const double Farthest = 20;

    [JsonIgnore]
    public bool IsValid => double.IsFinite(Yaw) && Pitch is >= -Steepest and <= Steepest && Distance is >= Nearest and <= Farthest;
}

/// <summary>Where something is, in any unit.</summary>
public sealed record NotePlace(double X, double Y)
{
    [JsonIgnore]
    public bool IsValid => double.IsFinite(X) && double.IsFinite(Y);
}

/// <summary>What a note is about.</summary>
public sealed record NoteAnchor
{
    /// <summary>A spot on a picture.</summary>
    public const string Point = "point";

    /// <summary>A shot at a moment, perhaps with a spot in its picture.</summary>
    public const string Time = "time";

    /// <summary>A point on a 3D object.</summary>
    public const string Spot = "spot";
    private const double Farthest = 1e6;

    public required string Kind { get; init; }

    /// <summary>The shot, or else the image, whose 3D model it may be about.</summary>
    public required string Item { get; init; }

    public NoteArea? Area { get; init; }

    /// <summary>Seconds from the start of the shot.</summary>
    [JsonPropertyName("time")]
    public double? Seconds { get; init; }

    /// <summary>For a spot: where it is on the model, as its file has it.</summary>
    public double? X { get; init; }

    public double? Y { get; init; }

    public double? Z { get; init; }

    public NoteView? View { get; init; }

    /// <summary>Ours: the scene of the shot or of the object.</summary>
    public string? Scene { get; init; }

    /// <summary>Ours: the shot that was open when an object was pointed at.</summary>
    public string? Shot { get; init; }

    /// <summary>Ours: the exact frame of the shot. None when it is about all of it.</summary>
    public int? Frame { get; init; }

    /// <summary>Ours: the object in the scene.</summary>
    public string? Piece { get; init; }

    /// <summary>Ours: the fingerprint of what it was about, to notice that this changed.</summary>
    public string? Print { get; init; }

    /// <summary>The shot it belongs to, or null.</summary>
    [JsonIgnore]
    public ShotName? OfShot => Scene is null ? null : Kind == Time ? new ShotName(Scene, Item) : Shot is null ? null : new ShotName(Scene, Shot);

    /// <summary>The image it is about, or null.</summary>
    [JsonIgnore]
    public string? OfImage => Kind == Time ? null : Item;

    [JsonIgnore]
    public bool IsValid => IsName(Item) && Area is null or { IsValid: true } && View is null or { IsValid: true }
        && (Scene is null || IsName(Scene)) && (Shot is null || IsName(Shot)) && (Piece is null || IsName(Piece)) && Frame is null or (>= 0 and < 1_000_000)
        && Print is null or { Length: > 0 and <= Track.LongestKey }
        && Kind switch
        {
            Point => Area is not null,
            Time => Seconds is >= 0 and <= 1e7 && Scene is not null,
            Spot => IsNear(X) && IsNear(Y) && IsNear(Z) && View is not null,
            _ => false,
        };

    private static bool IsName(string name) => name is { Length: > 0 and <= Author.LongestId };

    private static bool IsNear(double? value) => value is >= -Farthest and <= Farthest;
}

/// <summary>What someone wrote.</summary>
/// <param name="Id">Unique within the note.</param>
/// <param name="By">The author's <see cref="Author.Id"/>.</param>
/// <param name="Name">The author's name.</param>
/// <param name="Color">The author's color, with a number sign.</param>
/// <param name="Text">Empty when it was deleted.</param>
/// <param name="At">Milliseconds since 1970.</param>
public sealed record NoteMessage(string Id, string By, string Name, string Color, string Text, long At)
{
    public const int LongestText = 4000;

    /// <summary>The last time that both apps can have.</summary>
    public const long LatestTime = 100_000_000_000_000;

    public bool Edited { get; init; }

    /// <summary>The place of a deleted message stays, as in Fire Moss.</summary>
    public bool Deleted { get; init; }

    /// <summary>Ours: a program wrote it.</summary>
    public bool IsAgent { get; init; }

    [JsonIgnore]
    public DateTimeOffset When => DateTimeOffset.FromUnixTimeMilliseconds(At);

    [JsonIgnore]
    public bool IsValid => Id is { Length: > 0 and <= Author.LongestId } && By is { Length: > 0 and <= Author.LongestId } && Name is { Length: > 0 and <= Author.LongestName }
        && Color is ['#', .. var digits] && Sound.IsColor(digits) && At is >= 0 and <= LatestTime
        && Text is { Length: <= LongestText } && Deleted == string.IsNullOrWhiteSpace(Text);
}

/// <summary>Who said that a note is done, and when, in milliseconds since 1970.</summary>
public sealed record NoteResolved(string Name, long At)
{
    [JsonIgnore]
    public bool IsValid => Name is { Length: > 0 and <= Author.LongestName } && At is >= 0 and <= NoteMessage.LatestTime;
}

/// <summary>Something that was said about a spot, with the replies to it.</summary>
/// <param name="Id">Also its key in the track.</param>
/// <param name="Number">Ours: counted from 1 in the project, to talk about it.</param>
/// <param name="Anchor">What it is about.</param>
/// <param name="Place">Where Fire Moss shows it on a board when what it was about isn't there.</param>
/// <param name="About">What it is about, in words, for the same case.</param>
/// <param name="Messages">Never empty.</param>
public sealed record Note(string Id, int Number, NoteAnchor Anchor, NotePlace Place, string About, IReadOnlyList<NoteMessage> Messages)
{
    public const int LongestAbout = 120;
    public const int MostMessages = 200;

    /// <summary>Null while it is open.</summary>
    public NoteResolved? Resolved { get; init; }

    /// <summary>The first words that are still there.</summary>
    [JsonIgnore]
    public NoteMessage Opening => Messages.First(message => !message.Deleted);

    [JsonIgnore]
    public NoteMessage Latest => Messages.Last(message => !message.Deleted);

    [JsonIgnore]
    public bool IsValid => Id is { Length: > 0 and <= Author.LongestId } && Number > 0 && Anchor is { IsValid: true } && Place is { IsValid: true } && About is { Length: <= LongestAbout }
        && Resolved is null or { IsValid: true }
        && Messages is { Count: > 0 and <= MostMessages } && Messages.All(message => message is { IsValid: true }) && Messages.Any(message => !message.Deleted)
        && Messages.DistinctBy(message => message.Id).Count() == Messages.Count;
}

/// <summary>Which notes to show.</summary>
public sealed record NoteFilter
{
    /// <summary>Whether to show open ones, resolved ones, or both when null.</summary>
    public bool? Resolved { get; init; } = false;

    /// <summary>Only those where the last word is an agent's, or a person's, or both when null.</summary>
    public bool? LastByAgent { get; init; }

    /// <summary>Words that must all be in it.</summary>
    public string Text { get; init; } = string.Empty;

    public bool Has(Note note) => (Resolved is not { } resolved || resolved == note.Resolved is not null)
        && (LastByAgent is not { } agent || note.Latest.IsAgent == agent)
        && Text.Split(' ', StringSplitOptions.RemoveEmptyEntries).All(word =>
            note.About.Contains(word, StringComparison.CurrentCultureIgnoreCase) || $"#{note.Number}" == word
            || note.Messages.Any(message => message.Text.Contains(word, StringComparison.CurrentCultureIgnoreCase) || message.Name.Contains(word, StringComparison.CurrentCultureIgnoreCase)));
}
