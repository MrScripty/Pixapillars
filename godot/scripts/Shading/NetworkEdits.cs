namespace Pixapillars.Shading;

/// <summary>What can be done to a network by hand. Each returns the network as it is then.</summary>
public static class NetworkEdits
{
    /// <summary>Whether something of one type can be used where another is asked for. Only a surface stands for nothing else.</summary>
    public static bool Fits(Wire from, Wire to) => from != Wire.Surface || to == Wire.Surface;

    /// <summary>What an input asks for in a node.</summary>
    public static Wire TypeOf(ShaderNode node, NodeSlot slot) => slot.Type ?? NodeKinds.Find(node.Kind)?.TypeOf(node) ?? Wire.Color;

    /// <summary>What an output gives, or null when there is none of this name.</summary>
    public static Wire? TypeOf(ShaderNode node, string? output) => NodeKinds.Find(node.Kind) is { } kind && kind.Output(output) is { } made ? made.Type ?? kind.TypeOf(node) : null;

    /// <summary>Wires an output to an input, in place of what was there. Null when it doesn't fit or would go in a circle.</summary>
    public static ShaderNetwork? Connect(ShaderNetwork network, string from, string? output, string to, string input)
    {
        if (network.Find(from) is not { } source || network.Find(to) is not { } target || NodeKinds.Find(target.Kind)?.Find(input) is not { IsFixed: false, IsImage: false } slot
            || TypeOf(source, output) is not { } type || !Fits(type, TypeOf(target, slot)) || network.Needs(from, to))
        {
            return null;
        }

        // The first output is the usual one and isn't named, as in MaterialX.
        var name = NodeKinds.Find(source.Kind)!.Outputs[0].Name == output ? null : output;
        return network.With(to, node => node.With(input, new NodeInput(input) { From = from, Output = name, Value = node.Find(input)?.Value }));
    }

    /// <summary>Takes the wire of an input away. The value it had before comes back.</summary>
    public static ShaderNetwork Disconnect(ShaderNetwork network, string to, string input) =>
        network.With(to, node => node.With(input, node.Find(input) is { Value: not null } had ? had with { From = null, Output = null } : null));

    /// <summary>Sets the value of an input. Its usual value isn't written.</summary>
    public static ShaderNode Set(ShaderNode node, NodeSlot slot, IReadOnlyList<float> value) =>
        node.With(slot.Name, slot.Given == Given.Nothing && IsUsual(slot, value) ? null : new NodeInput(slot.Name) { Value = value });

    /// <summary>What an input has when nothing is wired to it, in as many numbers as its type has.</summary>
    public static float[] ValueOf(ShaderNode node, NodeSlot slot)
    {
        var set = node.Find(slot.Name)?.Value ?? slot.Usual;
        var count = TypeOf(node, slot) switch { Wire.Number => 1, Wire.Place => 2, _ => 3 };
        return Enumerable.Range(0, count).Select(place => set.Count switch { 0 => 0, 1 => set[0], _ => place < set.Count ? set[place] : 0 }).ToArray();
    }

    /// <summary>Adds a node. Null when there are too many.</summary>
    public static (ShaderNetwork Network, string Id)? Add(ShaderNetwork network, NodeKind kind, float x, float y, Wire? type = null)
    {
        if (network.Nodes.Count >= ShaderNetwork.MostNodes)
        {
            return null;
        }

        var id = FreeId(network, kind.Name);
        var node = new ShaderNode(id, kind.Name, x, y) { Type = type is { } wanted && kind.Types.Count > 1 && kind.Types.Contains(wanted) ? wanted : null };
        return (network with { Nodes = [.. network.Nodes, node] }, id);
    }

    /// <summary>Adds a node for each of some images, one below the other.</summary>
    public static (ShaderNetwork Network, IReadOnlyList<string> Ids)? AddImages(ShaderNetwork network, IReadOnlyList<string> files, float x, float y)
    {
        const float Step = 230;
        return Paste(network, [.. files.Select((file, index) => new ShaderNode($"image_{index + 1}", "image", x, y + (index * Step)) { Type = Wire.Color, Inputs = [new NodeInput("file") { Image = file }] })], 0, 0);
    }

    /// <summary>Copies nodes beside themselves, with the wires between them and those that come from others.</summary>
    public static (ShaderNetwork Network, IReadOnlyList<string> Ids)? Duplicate(ShaderNetwork network, IReadOnlySet<string> ids, float by) =>
        Paste(network, network.Nodes.Where(node => ids.Contains(node.Id)).ToArray(), by, by);

    /// <summary>Adds copies of nodes, perhaps from another network. The one that is the result can only be there once.</summary>
    public static (ShaderNetwork Network, IReadOnlyList<string> Ids)? Paste(ShaderNetwork network, IReadOnlyList<ShaderNode> nodes, float x, float y)
    {
        nodes = nodes.Where(node => node.Kind != NodeKinds.Material).ToArray();
        if (nodes.Count == 0 || network.Nodes.Count + nodes.Count > ShaderNetwork.MostNodes)
        {
            return null;
        }

        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        var grown = network;
        foreach (var node in nodes)
        {
            names[node.Id] = FreeId(grown, node.Kind);
            grown = grown with { Nodes = [.. grown.Nodes, node with { Id = names[node.Id], X = node.X + x, Y = node.Y + y }] };
        }

        foreach (var id in names.Values)
        {
            grown = grown.With(id, node => node with
            {
                Inputs = node.Inputs.Select(input => input.From is not { } from ? input
                    : names.TryGetValue(from, out var copy) ? input with { From = copy }
                    : network.Find(from) is not null ? input
                    : input with { From = null, Output = null }).Where(input => input is not { From: null, Value: null, Image: null }).ToArray(),
            });
        }

        return (grown, names.Values.ToArray());
    }

    /// <summary>The first input of a kind that takes a type, for a wire that was let go beside all nodes. One of the same type goes first.</summary>
    public static NodeSlot? InputFor(NodeKind kind, Wire type)
    {
        var free = kind.Inputs.Where(slot => !slot.IsFixed && !slot.IsImage).ToArray();
        return free.FirstOrDefault(slot => (slot.Type ?? (kind.Types.Contains(type) ? type : null)) == type)
            ?? (type == Wire.Surface ? null : free.FirstOrDefault(slot => slot.Type != Wire.Surface));
    }

    /// <summary>The first output of a kind that can go where a type is asked for.</summary>
    public static NodeOutput? OutputFor(NodeKind kind, Wire type) => kind.Outputs.FirstOrDefault(output => (output.Type ?? (kind.Types.Contains(type) ? type : null)) == type)
        ?? kind.Outputs.FirstOrDefault(output => Fits(output.Type ?? kind.Types[0], type));

    private static bool IsUsual(NodeSlot slot, IReadOnlyList<float> value) =>
        value.Select((number, place) => number == slot.Usual.Length switch { 0 => 0, 1 => slot.Usual[0], _ => place < slot.Usual.Length ? slot.Usual[place] : 0 }).All(same => same);

    private static string FreeId(ShaderNetwork network, string kind)
    {
        var known = network.Nodes.Select(node => node.Id).ToHashSet(StringComparer.Ordinal);
        var name = kind.Length > 60 ? kind[..60] : kind;
        return Enumerable.Range(1, int.MaxValue).Select(number => $"{name}{number}").First(id => !known.Contains(id));
    }
}
