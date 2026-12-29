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

    /// <summary>What sort of object or lamp it is.</summary>
    Kind,
}

/// <summary>What is written about an object, for rules to look in.</summary>
public sealed record PieceText(string Name, string? Group = null, string? Prompt = null, IReadOnlyList<string>? Labels = null)
{
    /// <summary>What sort of thing it is. It isn't part of what is written, so rules have to ask for it.</summary>
    public string Kind { get; init; } = string.Empty;

    public string In(RuleField field) => field switch
    {
        RuleField.Name => Name,
        RuleField.Group => Group ?? string.Empty,
        RuleField.Prompt => Prompt ?? string.Empty,
        RuleField.Labels => string.Join(' ', Labels ?? []),
        RuleField.Kind => Kind,
        _ => string.Join(' ', [Name, Group, Prompt, .. Labels ?? []]),
    };

    /// <summary>The words for what sort of object it is.</summary>
    public static string KindOf(Piece piece) => piece switch
    {
        { Lamp: { } lamp } => $"{lamp.Kind} lamp light",
        { Kind: PieceKind.Shape } => "3D model object",
        _ => "image object",
    };
}

/// <summary>
/// One thing to find out about an object. "blue teapot, kettle" means both of the first two words, or the last one.
/// </summary>
public sealed record RuleTest(string Words, RuleField Where = RuleField.Anything, bool IsNot = false)
{
    [JsonIgnore]
    public bool IsValid => Words is { Length: <= LookRule.LongestWords } && Enum.IsDefined(Where);

    /// <summary>Without words there is nothing to find out, and it is passed over.</summary>
    [JsonIgnore]
    public bool IsEmpty => Split(Words).Length == 0;

    /// <summary>A word counts when it starts a word of the text, so "teapot" also finds "teapots" but "pot" doesn't.</summary>
    public bool Passes(PieceText text)
    {
        var there = Split(text.In(Where));
        return IsNot != Words.Split(',', ';').Select(Split).Any(wanted =>
            wanted.Length > 0 && wanted.All(word => there.Any(other => other.StartsWith(word, StringComparison.CurrentCultureIgnoreCase))));
    }

    private static string[] Split(string text) =>
        string.Concat(text.Select(letter => char.IsLetterOrDigit(letter) ? letter : ' ')).Split(' ', StringSplitOptions.RemoveEmptyEntries);
}

/// <summary>What a rule does to lamps and the main light. What is null stays as it is.</summary>
public sealed record LightChange
{
    public const float Brightest = 4;

    public static LightChange None { get; } = new();

    /// <summary>How many times as bright.</summary>
    public float? Brightness { get; init; }

    /// <summary>A color that the light goes through.</summary>
    public string? Color { get; init; }

    // A lamp that has these set itself keeps its own.
    public float? Diffuse { get; init; }

    public float? Shine { get; init; }

    public float? Shadow { get; init; }

    public float? Falloff { get; init; }

    /// <summary>True to turn them off.</summary>
    public bool? TurnsOff { get; init; }

    [JsonIgnore]
    public bool IsValid => Sound.Within(Brightness ?? 1, 0, Brightest) && (Color is null || Sound.IsColor(Color)) && Lamp.AreShares(Diffuse, Shine, Shadow)
        && Sound.Within(Falloff ?? 1, 0, Lamp.MostFalloff);

    /// <summary>What applies when this is asked before another.</summary>
    public LightChange Over(LightChange wider) => new()
    {
        Brightness = Brightness ?? wider.Brightness,
        Color = Color ?? wider.Color,
        Diffuse = Diffuse ?? wider.Diffuse,
        Shine = Shine ?? wider.Shine,
        Shadow = Shadow ?? wider.Shadow,
        Falloff = Falloff ?? wider.Falloff,
        TurnsOff = TurnsOff ?? wider.TurnsOff,
    };

    /// <summary>The lamp as it shines then, which can be stronger than a lamp can be set.</summary>
    public Lamp Of(Lamp lamp)
    {
        var (strength, color) = LightGain.Through(lamp.Strength, lamp.Color, Gain);
        return lamp with
        {
            Strength = strength,
            Color = color,
            Diffuse = lamp.Diffuse ?? Usual(Diffuse, 1),
            Shine = lamp.Shine ?? Usual(Shine, 1),
            Shadow = lamp.Shadow ?? Usual(Shadow, 1),
            Falloff = lamp.Falloff ?? Usual(Falloff, Lamp.UsualFalloff),
        };
    }

    /// <summary>The main light as it shines then.</summary>
    public Lighting Of(Lighting light)
    {
        var (strength, color) = LightGain.Through(light.Sun, light.SunColor ?? LightGain.White, Gain);
        return light with
        {
            Sun = strength,
            SunColor = LightGain.Unless(color),
            SunDiffuse = light.SunDiffuse ?? Usual(Diffuse, 1),
            SunShine = light.SunShine ?? Usual(Shine, 1),
            SunShadow = light.SunShadow ?? Usual(Shadow, 1),
        };
    }

    private LightGain Gain => new(Brightness ?? 1, Color ?? LightGain.White, TurnsOff == true);

    private static float? Usual(float? value, float usual) => value is { } set ? Lamp.Unless(set, usual) : null;
}

/// <summary>
/// Gives a look to every object that passes certain tests, also to those that join the scene later, or changes every light that does.
/// </summary>
/// <param name="Id">Its identifier.</param>
/// <param name="Words">The words of the first test.</param>
/// <param name="Look">The look, for a rule about surfaces.</param>
public sealed record LookRule(string Id, string Words, Look Look)
{
    public const int LongestWords = 200;

    /// <summary>How many tests a rule can have.</summary>
    public const int MostTests = 10;

    /// <summary>The main light has no object, so this stands for it.</summary>
    public static PieceText MainLight { get; } = new("Main light") { Kind = "main light sun" };

    public RuleField Where { get; init; }

    public bool IsOff { get; init; }

    // Rules from before these were there have none of them, and are still written the same.

    /// <summary>True when the first test must fail.</summary>
    public bool? IsNot { get; init; }

    /// <summary>The tests after the first, or null.</summary>
    public IReadOnlyList<RuleTest>? Also { get; init; }

    /// <summary>True when one of the tests is enough.</summary>
    public bool? TakesAny { get; init; }

    /// <summary>What it does to lights. Then it has nothing to do with surfaces.</summary>
    public LightChange? Light { get; init; }

    [JsonIgnore]
    public IReadOnlyList<RuleTest> Tests => [new RuleTest(Words, Where, IsNot == true), .. Also ?? []];

    [JsonIgnore]
    public bool IsValid => Id is { Length: > 0 } && Words is { Length: <= LongestWords } && Look is { IsValid: true } && Enum.IsDefined(Where)
        && Also is null or { Count: > 0 and < MostTests } && (Also ?? []).All(test => test is { IsValid: true }) && Light is null or { IsValid: true };

    /// <summary>What to call it.</summary>
    [JsonIgnore]
    public string Title => string.Join(TakesAny == true ? " or " : " and ", Tests.Where(test => !test.IsEmpty).Select(test => test.IsNot ? $"not {test.Words.Trim()}" : test.Words.Trim()));

    /// <summary>The same rule with other tests, of which there is at least one.</summary>
    public LookRule With(IReadOnlyList<RuleTest> tests) => this with
    {
        Words = tests[0].Words,
        Where = tests[0].Where,
        IsNot = tests[0].IsNot ? true : null,
        Also = tests.Count > 1 ? tests.Skip(1).ToArray() : null,
        TakesAny = tests.Count > 1 ? TakesAny : null,
    };

    /// <summary>Whether it is about something. Tests without words are passed over, and without any others it is about nothing.</summary>
    public bool Matches(PieceText text)
    {
        var tests = IsOff ? [] : Tests.Where(test => !test.IsEmpty).ToArray();
        return tests.Length > 0 && (TakesAny == true ? tests.Any(test => test.Passes(text)) : tests.All(test => test.Passes(text)));
    }

    public bool Equals(LookRule? other) => other is not null && (Id, Words, Look, Where, IsOff, IsNot, TakesAny, Light) == (other.Id, other.Words, other.Look, other.Where, other.IsOff, other.IsNot, other.TakesAny, other.Light)
        && (Also ?? []).SequenceEqual(other.Also ?? []);

    public override int GetHashCode() => HashCode.Combine(Id, Words, Look, Where, IsOff, Also?.Count, Light);
}
