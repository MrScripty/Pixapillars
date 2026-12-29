using Pixapillars.Scenes;

namespace Pixapillars.Usd;

/// <summary>One line of the hierarchy of a USD file: a prim, the object it is if it is one, and all objects in it.</summary>
public sealed record PrimLine(string Path, string Title, int Depth, Piece? Piece, IReadOnlyList<Piece> Pieces, bool HasInner, bool IsOpen);

/// <summary>Shows objects under what they are in, as their file has them.</summary>
public static class PrimTree
{
    /// <summary>The lines from top to bottom. What has only one thing in it shares a line with that.</summary>
    /// <param name="pieces">Objects with paths.</param>
    /// <param name="isOpen">Whether what is in a prim is shown, by its path and how deep it is.</param>
    public static IReadOnlyList<PrimLine> Lines(IEnumerable<Piece> pieces, Func<string, int, bool> isOpen)
    {
        var root = new Node(string.Empty, string.Empty);
        foreach (var piece in pieces.Where(piece => piece.Prim is not null))
        {
            var at = root;
            foreach (var name in piece.Prim!.Split('/', StringSplitOptions.RemoveEmptyEntries))
            {
                at = at.In(name);
            }

            at.Piece ??= piece;
        }

        var lines = new List<PrimLine>();
        foreach (var node in root.Inner)
        {
            Add(node, 0);
        }

        return lines;

        void Add(Node node, int depth)
        {
            var title = node.Name;
            while (node.Piece is null && node.Inner.Count == 1)
            {
                node = node.Inner[0];
                title = node.Piece is null ? $"{title} / {node.Name}" : node.Name;
            }

            var isShown = node.Inner.Count > 0 && isOpen(node.Path, depth);
            lines.Add(new PrimLine(node.Path, node.Piece?.Name ?? title, depth, node.Piece, node.All().ToArray(), node.Inner.Count > 0, isShown));
            if (isShown)
            {
                foreach (var inner in node.Inner)
                {
                    Add(inner, depth + 1);
                }
            }
        }
    }

    private sealed class Node(string path, string name)
    {
        private readonly Dictionary<string, Node> _byName = new(StringComparer.Ordinal);

        public string Path => path;

        public string Name => name;

        public Piece? Piece { get; set; }

        public List<Node> Inner { get; } = [];

        public Node In(string name)
        {
            if (!_byName.TryGetValue(name, out var node))
            {
                _byName[name] = node = new Node($"{path}/{name}", name);
                Inner.Add(node);
            }

            return node;
        }

        public IEnumerable<Piece> All() => (Piece is null ? [] : new[] { Piece }).Concat(Inner.SelectMany(node => node.All()));
    }
}
