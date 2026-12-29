using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Pixapillars.Scenes;

namespace Pixapillars.Agents;

/// <summary>Something an agent asked for that can't be done, with words that tell it what to do instead.</summary>
public sealed class AgentException(string message) : Exception(message);

/// <summary>
/// What an argument has to look like. Agents are told so in the terms of JSON
/// Schema, and what they send is checked against the same thing, so the two
/// can't differ.
/// </summary>
/// <param name="About">What it means, in words for the agent.</param>
public abstract record Form(string? About)
{
    public JsonObject ToJson()
    {
        var json = Describe();
        if (About is not null)
        {
            json["description"] = About;
        }

        return json;
    }

    /// <summary>Throws when a value isn't like this.</summary>
    /// <param name="value">What was sent.</param>
    /// <param name="at">Where it is, for the message.</param>
    public abstract void Check(JsonElement value, string at);

    protected abstract JsonObject Describe();

    protected static AgentException Wrong(string at, string should) => new($"{at} should be {should}.");
}

/// <summary>Text.</summary>
public sealed record Words(int Most, string? About = null) : Form(About)
{
    public override void Check(JsonElement value, string at)
    {
        if (value.ValueKind != JsonValueKind.String || value.GetString()!.Length > Most || string.IsNullOrWhiteSpace(value.GetString()))
        {
            throw Wrong(at, $"text of 1 to {Most} characters");
        }
    }

    protected override JsonObject Describe() => new() { ["type"] = "string", ["minLength"] = 1, ["maxLength"] = Most };
}

/// <summary>One of a few words.</summary>
public sealed record Choice(IReadOnlyList<string> Values, string? About = null) : Form(About)
{
    public override void Check(JsonElement value, string at)
    {
        if (value.ValueKind != JsonValueKind.String || !Values.Contains(value.GetString()))
        {
            throw Wrong(at, $"one of: {string.Join(", ", Values)}");
        }
    }

    protected override JsonObject Describe() => new() { ["type"] = "string", ["enum"] = new JsonArray(Values.Select(value => (JsonNode)value).ToArray()) };
}

/// <summary>A number in a range.</summary>
public sealed record Amount(double Low, double High, string? About = null, bool IsWhole = false) : Form(About)
{
    /// <summary>Limits often come from numbers with fewer digits, and would look odd with all of these.</summary>
    public double Low { get; } = Math.Round(Low, 4);

    public double High { get; } = Math.Round(High, 4);

    public override void Check(JsonElement value, string at)
    {
        if (value.ValueKind != JsonValueKind.Number || !value.TryGetDouble(out var number) || !(number >= Low && number <= High) || (IsWhole && number != Math.Floor(number)))
        {
            throw Wrong(at, string.Create(CultureInfo.InvariantCulture, $"a {(IsWhole ? "whole " : string.Empty)}number from {Low} to {High}"));
        }
    }

    protected override JsonObject Describe() => new() { ["type"] = IsWhole ? "integer" : "number", ["minimum"] = Low, ["maximum"] = High };
}

public sealed record Flag(string? About = null) : Form(About)
{
    public override void Check(JsonElement value, string at)
    {
        if (value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
        {
            throw Wrong(at, "true or false");
        }
    }

    protected override JsonObject Describe() => new() { ["type"] = "boolean" };
}

/// <summary>A color as six hexadecimal digits.</summary>
public sealed record Paint(string? About = null) : Form(About)
{
    public override void Check(JsonElement value, string at)
    {
        if (value.ValueKind != JsonValueKind.String || !Sound.IsColor(value.GetString()))
        {
            throw Wrong(at, "a color as six hexadecimal digits, such as c08040");
        }
    }

    protected override JsonObject Describe() => new() { ["type"] = "string", ["pattern"] = "^[0-9a-fA-F]{6}$" };
}

/// <summary>Three numbers, for X, Y and Z.</summary>
public sealed record Three(double Low, double High, string? About = null) : Form(About)
{
    public override void Check(JsonElement value, string at)
    {
        if (value.ValueKind != JsonValueKind.Array || value.GetArrayLength() != 3)
        {
            throw Wrong(at, "a list of three numbers, for X, Y and Z");
        }

        foreach (var number in value.EnumerateArray())
        {
            new Amount(Low, High).Check(number, $"Each number of {at}");
        }
    }

    protected override JsonObject Describe() =>
        new() { ["type"] = "array", ["items"] = new Amount(Low, High).ToJson(), ["minItems"] = 3, ["maxItems"] = 3 };
}

public sealed record ListOf(Form Item, int Most, string? About = null) : Form(About)
{
    public override void Check(JsonElement value, string at)
    {
        if (value.ValueKind != JsonValueKind.Array || value.GetArrayLength() is var count && (count < 1 || count > Most))
        {
            throw Wrong(at, $"a list with 1 to {Most} entries");
        }

        var index = 0;
        foreach (var item in value.EnumerateArray())
        {
            Item.Check(item, $"{at}[{index++}]");
        }
    }

    protected override JsonObject Describe() => new() { ["type"] = "array", ["items"] = Item.ToJson(), ["minItems"] = 1, ["maxItems"] = Most };
}

public sealed record Field(string Name, Form Form, bool IsNeeded = false);

/// <summary>Named values. Names that aren't known are refused, so that nothing an agent asks for is passed over in silence.</summary>
/// <param name="All">Every name there is.</param>
/// <param name="About">What it is for.</param>
/// <param name="TakesOne">Whether exactly one of them has to be there.</param>
public sealed record Fields(IReadOnlyList<Field> All, string? About = null, bool TakesOne = false) : Form(About)
{
    public override void Check(JsonElement value, string at)
    {
        if (value.ValueKind != JsonValueKind.Object)
        {
            throw Wrong(at, "an object");
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in value.EnumerateObject())
        {
            var field = All.FirstOrDefault(field => field.Name == property.Name)
                ?? throw new AgentException($"{at} has no \"{(property.Name.Length > 40 ? property.Name[..40] : property.Name)}\". It can have: {string.Join(", ", All.Select(field => field.Name))}.");
            if (!seen.Add(property.Name))
            {
                throw new AgentException($"{at} has \"{property.Name}\" twice.");
            }

            field.Form.Check(property.Value, $"{at}.{property.Name}");
        }

        if (All.FirstOrDefault(field => field.IsNeeded && !seen.Contains(field.Name)) is { } missing)
        {
            throw new AgentException($"{at} needs \"{missing.Name}\".");
        }

        if (TakesOne && seen.Count != 1)
        {
            throw new AgentException($"{at} needs exactly one of: {string.Join(", ", All.Select(field => field.Name))}.");
        }
    }

    protected override JsonObject Describe()
    {
        var json = new JsonObject
        {
            ["type"] = "object",
            ["properties"] = new JsonObject(All.Select(field => KeyValuePair.Create(field.Name, (JsonNode?)field.Form.ToJson()))),
            ["additionalProperties"] = false,
        };
        if (All.Any(field => field.IsNeeded))
        {
            json["required"] = new JsonArray(All.Where(field => field.IsNeeded).Select(field => (JsonNode)field.Name).ToArray());
        }

        if (TakesOne)
        {
            (json["minProperties"], json["maxProperties"]) = (1, 1);
        }

        return json;
    }
}

/// <summary>Reads values that were checked before.</summary>
public static class Values
{
    public static bool Has(this JsonElement value, string name) => value.TryGetProperty(name, out _);

    public static string? Text(this JsonElement value, string name) => value.TryGetProperty(name, out var found) ? found.GetString() : null;

    public static float? Number(this JsonElement value, string name) => value.TryGetProperty(name, out var found) ? found.GetSingle() : null;

    public static int? Whole(this JsonElement value, string name) => value.TryGetProperty(name, out var found) ? (int)found.GetDouble() : null;

    public static bool? Truth(this JsonElement value, string name) => value.TryGetProperty(name, out var found) ? found.GetBoolean() : null;

    public static Triple? Triple(this JsonElement value, string name) =>
        value.TryGetProperty(name, out var found) ? new Triple(found[0].GetSingle(), found[1].GetSingle(), found[2].GetSingle()) : null;
}
