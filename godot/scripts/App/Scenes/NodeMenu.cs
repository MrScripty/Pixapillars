using Godot;
using Pixapillars.Shading;
using Pixapillars.Ui;

namespace Pixapillars.App;

/// <summary>All kinds of nodes to add one. Typing narrows them down, and Enter takes the first.</summary>
public static class NodeMenu
{
    private const float Width = 268;
    private const float Height = 420;

    public static void Open(PopoverLayer popovers, Control anchor, Func<NodeKind, bool> fits, Action<NodeKind> chosen)
    {
        var search = new LineEdit { PlaceholderText = "Search nodes", AccessibilityName = "Search nodes", CustomMinimumSize = new Vector2(0, 36) };
        search.AddThemeStyleboxOverride("normal", Boxes.Round(Palette.Panel, 9, 12, 7));
        var rows = new List<(NodeKind Kind, MenuRow Row)>();
        var groups = new List<(string Name, Control Heading)>();
        var list = new VBoxContainer().Gap(1).With(Layouts.Pad(search, 0, 0, 0, 4));
        var none = Layouts.Pad(Layouts.Paragraph("No node is called that.", 13), 10, 6, 10, 8);
        none.Visible = false;
        foreach (var group in NodeKinds.All.Where(kind => kind.Name != NodeKinds.Material && fits(kind)).GroupBy(kind => kind.Group))
        {
            var heading = Layouts.Pad(Layouts.Text(group.Key, 12, Palette.Muted), 10, 8, 10, 4);
            groups.Add((group.Key, heading));
            list.AddChild(heading);
            foreach (var kind in group)
            {
                var row = new MenuRow(new Choice(kind.Name, kind.Approximation is null ? kind.Label : $"{kind.Label}  ≈")) { TooltipText = kind.Approximation ?? string.Empty };
                row.Pressed += () => Choose(kind);
                rows.Add((kind, row));
                list.AddChild(row);
            }
        }

        list.AddChild(none);
        search.TextChanged += _ => Filter();
        search.TextSubmitted += _ =>
        {
            if (rows.FirstOrDefault(entry => entry.Row.Visible) is { Kind: { } first })
            {
                Choose(first);
            }
        };
        popovers.Open(anchor, list, search, Width, Height);

        void Filter()
        {
            var words = search.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            foreach (var (kind, row) in rows)
            {
                row.Visible = words.All(word => $"{kind.Label} {kind.Name} {kind.Group}".Contains(word, StringComparison.OrdinalIgnoreCase));
            }

            foreach (var (name, heading) in groups)
            {
                heading.Visible = rows.Any(entry => entry.Kind.Group == name && entry.Row.Visible);
            }

            none.Visible = !rows.Any(entry => entry.Row.Visible);
        }

        void Choose(NodeKind kind)
        {
            popovers.Close();
            chosen(kind);
        }
    }
}
