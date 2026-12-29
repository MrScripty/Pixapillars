using System.Text.Json;
using System.Text.Json.Serialization;
using Pixapillars.Scenes;

namespace Pixapillars.Shading;

/// <summary>What goes through a wire between two nodes.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<Wire>))]
public enum Wire
{
    Number,

    /// <summary>Two numbers, such as a place on an image.</summary>
    Place,

    /// <summary>Three numbers, such as a point or a direction.</summary>
    Vector,

    /// <summary>Red, green and blue as amounts of light, not as screens have them.</summary>
    Color,

    /// <summary>All that makes a surface look as it does.</summary>
    Surface,
}

/// <summary>What an input of a node has: numbers, an image, or what another node makes. One that isn't set has its usual value.</summary>
/// <param name="Name">The input.</param>
public sealed record NodeInput(string Name)
{
    /// <summary>One number counts for all where more are wanted.</summary>
    public IReadOnlyList<float>? Value { get; init; }

    /// <summary>The node that makes it.</summary>
    public string? From { get; init; }

    /// <summary>Which of the outputs of that node, or null for its first.</summary>
    public string? Output { get; init; }

    /// <summary>The name of an image file among the textures of the gallery.</summary>
    public string? Image { get; init; }

    [JsonIgnore]
    public bool IsValid => IsName(Name) && Value is null or { Count: > 0 and <= 4 } && (Value ?? []).All(number => float.IsFinite(number) && Math.Abs(number) <= 1e9f)
        && (From is null || IsName(From)) && (Output is null || IsName(Output)) && (Image is null || Sound.IsFileName(Image));

    public static bool IsName(string? name) => name is { Length: > 0 and <= 100 } && name.All(letter => char.IsAsciiLetterOrDigit(letter) || letter is '_' or ':' or '-');

    public bool Equals(NodeInput? other) => other is not null && (Name, From, Output, Image) == (other.Name, other.From, other.Output, other.Image)
        && (Value is null ? other.Value is null : other.Value is not null && Value.SequenceEqual(other.Value));

    public override int GetHashCode() => HashCode.Combine(Name, From, Output, Image, Hash.Of(Value));
}

/// <summary>One step of a network.</summary>
/// <param name="Id">Its identifier in the network.</param>
/// <param name="Kind">What it does, by its name in <see cref="NodeKinds"/>.</param>
/// <param name="X">Where it is drawn.</param>
/// <param name="Y">Where it is drawn, from the top.</param>
public sealed record ShaderNode(string Id, string Kind, float X = 0, float Y = 0)
{
    /// <summary>What it works with, for those that can work with several things.</summary>
    public Wire? Type { get; init; }

    /// <summary>What the user calls it.</summary>
    public string? Label { get; init; }

    public IReadOnlyList<NodeInput> Inputs { get; init; } = [];

    [JsonIgnore]
    public bool IsValid => NodeInput.IsName(Id) && NodeInput.IsName(Kind) && Sound.Within(X, -1e6f, 1e6f) && Sound.Within(Y, -1e6f, 1e6f) && Type is null or Wire.Number or Wire.Place or Wire.Vector or Wire.Color
        && Label is null or { Length: <= 100 } && Inputs is { Count: <= 64 } && Inputs.All(input => input is { IsValid: true }) && Inputs.DistinctBy(input => input.Name).Count() == Inputs.Count;

    public NodeInput? Find(string input) => Inputs.FirstOrDefault(entry => entry.Name == input);

    /// <summary>The node with one input otherwise. Null sets it back to its usual value.</summary>
    public ShaderNode With(string input, NodeInput? value) => this with
    {
        Inputs = value is null ? Inputs.Where(entry => entry.Name != input).ToArray()
            : Find(input) is null ? [.. Inputs, value]
            : Inputs.Select(entry => entry.Name == input ? value : entry).ToArray(),
    };

    public bool Equals(ShaderNode? other) => other is not null && (Id, Kind, X, Y, Type, Label) == (other.Id, other.Kind, other.X, other.Y, other.Type, other.Label) && Inputs.SequenceEqual(other.Inputs);

    public override int GetHashCode() => HashCode.Combine(Id, Kind, X, Y, Type, Label, Hash.Of(Inputs));
}

/// <summary>
/// A material made of nodes. One of them, of the kind <see cref="NodeKinds.Material"/>, is what comes out of it. It never changes; a change
/// makes a new one. Looks have it by value, so it goes wherever a look goes: into earlier versions, other shots and saved looks.
/// </summary>
/// <param name="Id">The same for all copies of one material, so that changing one changes the others of a scene.</param>
/// <param name="Name">What it is called.</param>
/// <param name="Nodes">Its nodes.</param>
public sealed record ShaderNetwork(string Id, string Name, IReadOnlyList<ShaderNode> Nodes)
{
    public const int MostNodes = 300;
    public const int LongestName = 100;
    public const int LongestFile = 4 << 20;

    public static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private int _hash;

    /// <summary>A copy is about to become something else, so it has to find out by itself what tells it from others.</summary>
    private ShaderNetwork(ShaderNetwork other) => (Id, Name, Nodes) = (other.Id, other.Name, other.Nodes);

    /// <summary>Whether it looks different where the object stands elsewhere or is seen from another side.</summary>
    [JsonIgnore]
    public bool DependsOnScene => Nodes.Any(node => node.Kind is "facingratio" || (node.Kind == NodeKinds.Surface && node.Find("sheen") is { } fuzz && (fuzz.From is not null || fuzz.Value is [not 0, ..])) || (node.Kind is "position" or "normal" && node.Find("space")?.Value is [>= 0.5f, ..]));

    /// <summary>
    /// Whether its form is right. A kind of node that isn't known, a wire from nowhere or one that goes around in a circle don't make it
    /// invalid, for else a project from another version couldn't be opened. They are passed over.
    /// </summary>
    [JsonIgnore]
    public bool IsValid => Id is { Length: > 0 and <= 100 } && Name is { Length: > 0 and <= LongestName } && Nodes is { Count: > 0 and <= MostNodes }
        && Nodes.All(node => node is { IsValid: true }) && Nodes.DistinctBy(node => node.Id).Count() == Nodes.Count;

    /// <summary>The node that says what the material is, or null when it has none and shows the object as it is.</summary>
    [JsonIgnore]
    public ShaderNode? Result => Nodes.FirstOrDefault(node => node.Kind == NodeKinds.Material);

    /// <summary>The images it uses.</summary>
    [JsonIgnore]
    public IEnumerable<string> Images => Nodes.SelectMany(node => node.Inputs).Select(input => input.Image).OfType<string>().Distinct();

    public ShaderNode? Find(string id) => Nodes.FirstOrDefault(node => node.Id == id);

    public ShaderNetwork With(string id, Func<ShaderNode, ShaderNode> change) => this with { Nodes = Nodes.Select(node => node.Id == id ? change(node) : node).ToArray() };

    /// <summary>The network without some nodes, and without the wires that came from them.</summary>
    public ShaderNetwork Without(IReadOnlySet<string> ids) => this with
    {
        Nodes = Nodes.Where(node => !ids.Contains(node.Id)).Select(node => node.Inputs.Any(input => input.From is { } from && ids.Contains(from))
            ? node with { Inputs = node.Inputs.Select(input => input.From is { } from && ids.Contains(from) ? input with { From = null, Output = null } : input).Where(input => input is not { Value: null, Image: null }).ToArray() }
            : node).ToArray(),
    };

    /// <summary>The network with images that are called something else, or are gone when that is null.</summary>
    public ShaderNetwork WithImages(IReadOnlyDictionary<string, string?> names) => this with
    {
        Nodes = Nodes.Select(node => node.Inputs.All(input => input.Image is null)
            ? node
            : node with { Inputs = node.Inputs.Select(input => input.Image is { } image ? input with { Image = names[image] } : input).Where(input => input is not { Image: null, From: null, Value: null }).ToArray() }).ToArray(),
    };

    /// <summary>Whether what one node makes already depends on another, so that a wire back to it would go in a circle.</summary>
    public bool Needs(string node, string other)
    {
        var (waiting, seen) = (new Stack<string>([node]), new HashSet<string>(StringComparer.Ordinal));
        while (waiting.TryPop(out var id))
        {
            if (id == other)
            {
                return true;
            }

            if (seen.Add(id) && Find(id) is { } found)
            {
                foreach (var input in found.Inputs.Where(input => input.From is not null))
                {
                    waiting.Push(input.From!);
                }
            }
        }

        return false;
    }

    /// <summary>
    /// Only what counts for how it looks, with other names: the nodes that lead to the result, in the order they are met. Two networks that
    /// look the same because only names, places or loose nodes differ are the same here.
    /// </summary>
    public ShaderNetwork Essence()
    {
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        var nodes = new List<ShaderNode>();
        var byId = Nodes.ToDictionary(node => node.Id, StringComparer.Ordinal);
        if (Result is { } result)
        {
            Meet(result);
        }

        return new ShaderNetwork("-", "-", nodes.Count == 0 ? [new ShaderNode("-", "-")] : nodes);

        void Meet(ShaderNode node)
        {
            names[node.Id] = $"n{names.Count}";
            var at = nodes.Count;
            nodes.Add(node);
            foreach (var input in node.Inputs.Where(input => input.From is not null).OrderBy(input => input.Name, StringComparer.Ordinal))
            {
                if (!names.ContainsKey(input.From!) && byId.TryGetValue(input.From!, out var next))
                {
                    Meet(next);
                }
            }

            nodes[at] = new ShaderNode(names[node.Id], node.Kind)
            {
                Type = node.Type,
                Inputs = node.Inputs.OrderBy(input => input.Name, StringComparer.Ordinal).Select(input => input.From is { } from && names.TryGetValue(from, out var name)
                    ? new NodeInput(input.Name) { From = name, Output = input.Output }
                    : input with { From = null, Output = null }).ToArray(),
            };
        }
    }

    public string Write() => JsonSerializer.Serialize(this, Json);

    /// <summary>Null when it isn't one.</summary>
    public static ShaderNetwork? Read(string text)
    {
        try
        {
            return text.Length <= LongestFile && JsonSerializer.Deserialize<ShaderNetwork>(text, Json) is { IsValid: true } read ? read : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public bool Equals(ShaderNetwork? other) => ReferenceEquals(this, other)
        || (other is not null && (Id, Name) == (other.Id, other.Name) && GetHashCode() == other.GetHashCode() && Nodes.SequenceEqual(other.Nodes));

    public override int GetHashCode()
    {
        if (_hash == 0)
        {
            var hash = default(HashCode);
            hash.Add(Id);
            hash.Add(Name);
            foreach (var node in Nodes ?? [])
            {
                hash.Add(node);
            }

            _hash = hash.ToHashCode() is var made && made == 0 ? 1 : made;
        }

        return _hash;
    }
}

/// <summary>One number for all entries of a list, which lists don't have by themselves.</summary>
internal static class Hash
{
    public static int Of<T>(IReadOnlyList<T>? entries)
    {
        var hash = default(HashCode);
        foreach (var entry in entries ?? [])
        {
            hash.Add(entry);
        }

        return hash.ToHashCode();
    }
}
