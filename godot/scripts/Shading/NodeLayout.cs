namespace Pixapillars.Shading;

/// <summary>Finds places for nodes, so that wires go from left to right.</summary>
public static class NodeLayout
{
    private const float Column = 280;
    private const float Gap = 36;

    /// <summary>About how high a node is drawn.</summary>
    public static float HeightOf(ShaderNode node) => 64 + ((NodeKinds.Find(node.Kind) is { } kind ? kind.Inputs.Count + kind.Outputs.Count : node.Inputs.Count + 1) * 31);

    public static ShaderNetwork Arrange(ShaderNetwork network)
    {
        var nodes = network.Nodes.ToDictionary(node => node.Id, StringComparer.Ordinal);
        var depths = new Dictionary<string, int>(StringComparer.Ordinal);
        var order = new List<string>();
        foreach (var root in network.Nodes.Where(node => node.Kind == NodeKinds.Material).Concat(network.Nodes))
        {
            if (!depths.ContainsKey(root.Id))
            {
                Go(root, 0);
            }
        }

        var places = new Dictionary<string, (float X, float Y)>(StringComparer.Ordinal);
        foreach (var column in order.GroupBy(id => depths[id]))
        {
            var height = column.Sum(id => HeightOf(nodes[id]) + Gap) - Gap;
            var y = -height / 2;
            foreach (var id in column)
            {
                places[id] = (-column.Key * Column, y);
                y += HeightOf(nodes[id]) + Gap;
            }
        }

        return network with { Nodes = network.Nodes.Select(node => node with { X = places[node.Id].X, Y = places[node.Id].Y }).ToArray() };

        // A node stands left of all that need it. What goes in a circle is stopped by the number of nodes.
        void Go(ShaderNode node, int depth)
        {
            if (depth >= nodes.Count || (depths.TryGetValue(node.Id, out var known) && known >= depth))
            {
                return;
            }

            if (depths.TryAdd(node.Id, depth))
            {
                order.Add(node.Id);
            }

            depths[node.Id] = depth;
            foreach (var input in node.Inputs)
            {
                if (input.From is { } from && nodes.TryGetValue(from, out var next))
                {
                    Go(next, depth + 1);
                }
            }
        }
    }
}
