using Godot;
using Pixapillars.Scenes;
using Pixapillars.Ui;

namespace Pixapillars.App;

/// <summary>Says which objects a light falls on, and opens a list to choose them from.</summary>
public sealed partial class LinkField : UiButton
{
    private static readonly string[] About =
    [
        "Its light falls on everything.",
        "Its light falls only on what is switched on here.",
        "Its light falls on everything but what is switched on here.",
    ];

    private readonly SceneDesk _desk;
    private readonly PopoverLayer _popovers;
    private readonly bool _isMain;
    private LightLink _link = LightLink.Everything;

    /// <param name="desk">The scene.</param>
    /// <param name="popovers">Where the list opens.</param>
    /// <param name="isMain">Whether it is for the main light rather than the selected lamp.</param>
    public LinkField(SceneDesk desk, PopoverLayer popovers, bool isMain)
        : base("Lights everything", "target")
    {
        (_desk, _popovers, _isMain) = (desk, popovers, isMain);
        TooltipText = "Choose which objects this light falls on";
        Pressed += OpenList;
    }

    public void Show(LightLink link)
    {
        _link = link;
        var count = link.Names.Count(Exists);
        Show(link.Mode switch
        {
            LinkMode.Only => $"Lights only {count}",
            LinkMode.Except => $"Leaves out {count}",
            _ => "Lights everything",
        }, "target", ButtonKind.Filled);
    }

    private bool Exists(string name) => name == LightLink.Floor || _desk.Scene!.Find(name) is not null || _desk.GroupName(name) is not null;

    /// <summary>What a list starts with: the selected objects, or else everything, so that the light doesn't just go out.</summary>
    private string[] First(LinkMode mode)
    {
        var scene = _desk.Scene!;
        var selected = _desk.Selected.Where(piece => piece.Kind != PieceKind.Lamp).Select(piece => piece.Id).ToArray();
        return selected.Length > 0 ? selected
            : mode == LinkMode.Only ? scene.Pieces.Where(piece => piece.Kind != PieceKind.Lamp).Select(piece => piece.Id).Prepend(LightLink.Floor).ToArray()
            : [];
    }

    private void OpenList()
    {
        var modes = new Segmented("Which objects", ("Everything", null), ("Only", null), ("All but", null)) { Selected = (int)_link.Mode };
        var about = Layouts.Paragraph(string.Empty, 13);
        var shadows = new SwitchRow("Others still cast shadows", "Objects it doesn't light block it all the same.") { IsFloating = true };
        shadows.SetPressedNoSignal(_link.ShadowsOfAll);
        shadows.Pressed += () => _desk.ChangeLink(_isMain, link => link with { ShadowsOfAll = shadows.ButtonPressed });

        var rows = new VBoxContainer().Gap(0);
        var named = new List<(SwitchRow Row, string Name)>();
        var scene = _desk.Scene!;
        Row("Floor", LightLink.Floor);
        foreach (var group in _desk.Project!.Groups.Where(group => scene.Pieces.Any(piece => piece.Group == group.Id)))
        {
            Row($"All of {group.Name}", group.Id);
        }

        foreach (var piece in scene.Pieces.Where(piece => piece.Kind != PieceKind.Lamp))
        {
            Row(piece.Name, piece.Id);
        }

        var list = new VBoxContainer().Gap(10).With(modes, about, rows, shadows);
        modes.Chosen += index =>
        {
            _desk.ChangeLink(_isMain, link => link with { Mode = (LinkMode)index, Names = link.Names.Any(Exists) ? link.Names : First((LinkMode)index) });
            Refresh();
            foreach (var (row, name) in named)
            {
                row.SetPressedNoSignal(_link.Names.Contains(name));
            }
        };
        Refresh();
        _popovers.Open(this, Layouts.Pad(list, 10, 10, 10, 10), null, 300);

        void Refresh()
        {
            modes.Selected = (int)_link.Mode;
            about.Text = About[(int)_link.Mode];
            rows.Visible = shadows.Visible = _link.Mode != LinkMode.Everything;
        }

        void Row(string label, string name)
        {
            var row = new SwitchRow(label) { IsFloating = true };
            row.SetPressedNoSignal(_link.Names.Contains(name));
            row.Pressed += () => _desk.ChangeLink(_isMain, link => link.With(name, row.ButtonPressed));
            rows.AddChild(row);
            named.Add((row, name));
        }
    }
}
