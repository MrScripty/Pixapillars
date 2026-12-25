using System.Text.Json.Serialization;

namespace Pixapillars.Scenes;

[JsonConverter(typeof(JsonStringEnumConverter<RuleField>))]
public enum RuleField
{
    Anything,
    Name,
    Group,
    Prompt,
    Labels,
}

/// <summary>What is written about an object, for rules to look in.</summary>
public sealed record PieceText(string Name, string? Group = null, string? Prompt = null, IReadOnlyList<string>? Labels = null)
{
    public string In(RuleField field) => field switch
    {
        RuleField.Name => Name,
        RuleField.Group => Group ?? string.Empty,
        RuleField.Prompt => Prompt ?? string.Empty,
        RuleField.Labels => string.Join(' ', Labels ?? []),
        _ => string.Join(' ', [Name, Group, Prompt, .. Labels ?? []]),
    };
}

/// <summary>
/// Gives a look to every object that is about certain words, also to those
/// that join the scene later. "blue teapot, kettle" means both of the first
/// two words, or the last one.
/// </summary>
public sealed record LookRule(string Id, string Words, Look Look)
{
    public const int LongestWords = 200;

    public RuleField Where { get; init; }

    public bool IsOff { get; init; }

    [JsonIgnore]
    public bool IsValid => Id is { Length: > 0 } && Words is { Length: <= LongestWords } && Look is { IsValid: true } && Enum.IsDefined(Where);

    /// <summary>A word counts when it starts a word of the text, so "teapot" also finds "teapots" but "pot" doesn't.</summary>
    public bool Matches(PieceText text)
    {
        if (IsOff)
        {
            return false;
        }

        var there = Split(text.In(Where));
        return Words.Split(',', ';').Select(Split).Any(wanted =>
            wanted.Length > 0 && wanted.All(word => there.Any(other => other.StartsWith(word, StringComparison.CurrentCultureIgnoreCase))));
    }

    private static string[] Split(string text) =>
        string.Concat(text.Select(letter => char.IsLetterOrDigit(letter) ? letter : ' ')).Split(' ', StringSplitOptions.RemoveEmptyEntries);
}
