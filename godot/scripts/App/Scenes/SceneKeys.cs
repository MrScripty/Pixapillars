using Godot;
using Pixapillars.Ui;

namespace Pixapillars.App;

/// <summary>What the keys and the mouse do in a scene. They are those of Blender wherever it has one for the same thing.</summary>
public static class SceneKeys
{
    public const float Width = 440;
    private const float MostHeight = 520;

    private static readonly (string Title, (string Keys, string Meaning)[] Rows)[] All =
    [
        ("Change what is selected",
        [
            ("G   R   S", "Move, turn, size"),
            ("then X, Y or Z", "Hold it to an axis, again for the object's own"),
            ("then Shift+X, Y or Z", "Hold it to the two other axes"),
            ("then a number", "Be exact, such as G X 2 Enter"),
            ("then Ctrl or Shift", "Move in steps, or finely"),
            ("Click or Enter", "Keep it"),
            ("Right-click or Esc", "Take it back"),
            ("R R", "Turn freely"),
            ("Shift+D", "Duplicate and move"),
            ("X or Delete", "Take out of the scene"),
            ("H   Shift+H   Alt+H", "Hide, hide the others, show all"),
            ("Alt+G   Alt+R   Alt+S", "Reset position, turn, stretch"),
        ]),
        ("Select",
        [
            ("Click, Shift+click", "Select, select more"),
            ("Drag beside objects, or B", "Select with a box"),
            ("A   Alt+A   Ctrl+I", "All, nothing, the others"),
        ]),
        ("Camera",
        [
            ("Middle or right drag", "Turn, with Shift move, with Ctrl zoom"),
            ("Alt+drag", "The same without a middle button"),
            ("Wheel, + or -", "Zoom"),
            ("1   3   7", "From the front, right, top; with Ctrl the other side"),
            ("9   0", "From the opposite side, back to before"),
            (". or F   Home", "Show what is selected, show all"),
            ("/", "Only what is selected"),
        ]),
        ("Brush, for an image shown alone with /",
        [
            ("Drag", "Cut away or bring back"),
            ("Ctrl+drag   X", "The opposite, switch"),
            ("[   ]", "Smaller, larger"),
            ("Wheel, middle drag", "Zoom to the pointer, move; with Shift turn"),
        ]),
        ("Guided generation",
        [
            ("Ctrl+G", "Guide or scene"),
            ("P   E   V", "Paint, erase, choose"),
            ("N", "Begin a new asset"),
            ("Ctrl+drag", "Erase while painting, and the opposite"),
            ("Shift+click", "Pick the painted asset under the pointer"),
            ("[   ]", "Smaller, larger brush"),
            ("Wheel over an asset", "Its versions, while choosing; with Ctrl zoom"),
            ("Left   Right", "Version before, next version"),
            ("Up   Down", "Asset before, next asset"),
        ]),
        ("Shots and time",
        [
            ("Space", "Play or stop"),
            ("Page Up   Page Down", "Shot before, shot after"),
            ("Ctrl+B", "Board or scene"),
            ("Ctrl+R", "Review or scene"),
            ("T", "Timeline or images"),
            ("I", "Set a key at this moment"),
            ("D", "Draw on the open shot"),
        ]),
        ("Nodes of a material, while the mouse is over them",
        [
            ("N", "Show the nodes, or what was there before"),
            ("Shift+A", "Add a node; so does letting go of a wire over nothing"),
            ("Drag a wire off a dot", "Take it off, or put it on another dot"),
            ("X or Delete", "Delete"),
            ("Ctrl+D   Ctrl+C   Ctrl+V", "Duplicate, copy, paste"),
            ("Ctrl+A   Esc", "Select all, nothing"),
            ("Home or F", "Show all"),
            ("Wheel, middle drag", "Zoom, move"),
        ]),
        ("Other",
        [
            ("C", "Hold to compare without looks"),
            ("Ctrl+Z   Ctrl+Shift+Z", "Undo, redo"),
        ]),
    ];

    public static Control List()
    {
        var list = new VBoxContainer().Gap(14);
        foreach (var (title, rows) in All)
        {
            var grid = new GridContainer { Columns = 2 };
            grid.AddThemeConstantOverride("h_separation", 14);
            grid.AddThemeConstantOverride("v_separation", 5);
            foreach (var (keys, meaning) in rows)
            {
                var name = Layouts.Text(keys, 13, Palette.Text, Fonts.Medium);
                name.CustomMinimumSize = new Vector2(166, 0);
                name.SizeFlagsVertical = Control.SizeFlags.ShrinkBegin;
                grid.With(name, Layouts.Paragraph(meaning, 13).Grow());
            }

            list.AddChild(Sections.Section(title, grid));
        }

        var scroll = new ScrollContainer { HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled, CustomMinimumSize = new Vector2(0, MostHeight) };
        scroll.AddChild(Layouts.Pad(list, 10, 8, 14, 8).Grow());
        return scroll;
    }
}
