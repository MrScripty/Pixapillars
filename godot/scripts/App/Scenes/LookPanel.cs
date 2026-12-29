using Godot;
using Pixapillars.Library;
using Pixapillars.Scenes;
using Pixapillars.Ui;

namespace Pixapillars.App;

/// <summary>Look development: what surfaces are like, for everything, a whole group or one object. The closest setting wins.</summary>
public sealed partial class LookPanel : VBoxContainer
{
    private static readonly string[] Explanations =
    [
        "For everything in the scene, unless a group or an object has its own setting.",
        "For all objects of this group, unless one has its own setting.",
        "For the selected objects only.",
        "For every object that meets the conditions, also those you add later. An object's own look wins over it, and it wins over those of groups.",
    ];

    private const string LightRule =
        "For every light that meets the conditions. Brightness and color come on top of the lamp's own. In all else, what is set on the lamp wins.";

    private readonly SceneDesk _desk;
    private readonly PopoverLayer _popovers;
    private readonly Segmented _reach = new("Change the look of", ("Everything", null), ("Group", null), ("Object", null), ("Rule", "Everything that meets conditions")) { Selected = 0 };
    private readonly Label _about = Layouts.Paragraph(string.Empty, 13);
    private readonly RuleFields _rule;
    private readonly RuleLightFields _light;
    private readonly VBoxContainer _controls = new VBoxContainer().Gap(12);
    private readonly SliderSet<Look> _sliders;
    private readonly MaterialFields _material;
    private readonly ColorField _paint;
    private readonly ValueSlider _cover;
    private readonly UiButton _paste = new("Paste");
    private readonly UiButton _clear = new("Clear all");
    private Look? _copied;
    private int _objects;

    public LookPanel(SceneDesk desk, PopoverLayer popovers)
    {
        (_desk, _popovers) = (desk, popovers);
        _sliders = new SliderSet<Look>((change, kind) => desk.ChangeLook(Reach, change, kind), desk.Settle);
        _paint = new ColorField(popovers, "Paint");
        _paint.Changed += color => desk.ChangeLook(Reach, look => look with { Paint = color }, "paint");
        _paint.Cleared += () => desk.ChangeLook(Reach, look => look with { Paint = null, Cover = null });
        _cover = Slider("Paint cover", "How much of the paint covers its own colors.", (0, 1), look => look.Cover, (look, value) => look with { Cover = value });

        _material = new MaterialFields(desk, popovers, () => Reach);
        _material.NodesAsked += () => NodesAsked?.Invoke();
        var start = new UiButton("Ready-made looks", "chevron") { TooltipText = "Start from a ready-made look, which lies over the material" };
        start.Pressed += () => OpenPresets(start);
        var copy = new UiButton("Copy");
        copy.TooltipText = "Copy this look to use it on something else";
        copy.Pressed += () =>
        {
            _copied = desk.OwnLook(Reach).Over(desk.WiderLook(Reach));
            Refresh();
        };
        _paste.Pressed += () => desk.ChangeLook(Reach, _ => _copied!);
        var save = new UiButton("Save") { TooltipText = "Keep this look in the project under a name" };
        save.Pressed += () => AskForName(save);
        _clear.Pressed += () => desk.ChangeLook(Reach, _ => Look.Unset);

        _rule = new RuleFields(desk, popovers);
        _light = new RuleLightFields(desk, popovers);
        _controls.With(
            _material,
            start,
            _paint,
            _cover,
            Slider("Gloss", "Smoother or rougher than it was generated.", (-1, 1), look => look.Gloss, (look, value) => look with { Gloss = value }),
            Slider("Metal", "More or less metallic than it was generated.", (-1, 1), look => look.Metal, (look, value) => look with { Metal = value }),
            Slider("Varnish", "A layer of clear varnish over everything.", (0, 1), look => look.Varnish, (look, value) => look with { Varnish = value }),
            Slider("Glow", "Light of its own, in its own colors.", (0, 8), look => look.Glow, (look, value) => look with { Glow = value }),
            Sections.Rows(4, copy, _paste, save, _clear));
        this.Gap(12).With(_reach, _about, _rule, _light, _controls);
        _reach.Chosen += _ => Refresh();
        desk.Changed += Refresh;
        VisibilityChanged += Refresh;
    }

    /// <summary>The user wants to see the nodes of the material.</summary>
    public event Action? NodesAsked;

    private Reach Reach => (Reach)_reach.Selected;

    /// <summary>Follows the selection: a picked object is most likely what the user wants to change.</summary>
    public static int Follow(int reach, int objectsBefore, int objects) =>
        reach == (int)App.Reach.Rule ? reach : objectsBefore == 0 && objects > 0 ? (int)App.Reach.Object : objects == 0 ? (int)App.Reach.Everything : reach;

    private ValueSlider Slider(string label, string help, (double, double) range, Func<Look, float?> get, Func<Look, float?, Look> set) =>
        _sliders.AddInherited(label, help, range, 0.01, 2, get, set);

    private void Refresh()
    {
        if (!IsVisibleInTree() || _desk.Scene is null)
        {
            return;
        }

        var objects = _desk.Selected.Count(piece => piece.Kind != PieceKind.Lamp);
        _reach.Selected = Follow(_reach.Selected, _objects, objects);
        _objects = objects;
        var group = _desk.GroupName(_desk.Current?.Group);
        _rule.Visible = Reach == Reach.Rule;
        if (_rule.Visible)
        {
            _rule.Show();
        }

        _light.Visible = Reach == Reach.Rule && _desk.Rule?.Light is not null;
        _light.Refresh();
        _controls.Visible = Reach switch { Reach.Group => group is not null, Reach.Rule => _desk.Rule is { Light: null }, _ => true };
        _about.Text = Reach == Reach.Group
            ? group is null ? "This object isn't from a group of the project." : $"{group}: {char.ToLowerInvariant(Explanations[1][0])}{Explanations[1][1..]}"
            : _light.Visible ? LightRule : Explanations[_reach.Selected];
        var (own, wider) = (_desk.OwnLook(Reach), _desk.WiderLook(Reach));
        _sliders.Show(own, wider);
        _material.Refresh(own, wider);
        var applies = own.Over(wider);
        _paint.Value = applies.Paint ?? "ffffff";
        _paint.CanReset = own.Paint is not null;

        // Paint covers fully until said otherwise.
        _cover.Visible = applies.Paint is not null;
        if (applies.Cover is null)
        {
            _cover.Value = 1;
        }

        _paste.Disabled = _copied is null;
        _clear.Disabled = own == Look.Unset;
    }

    private void OpenPresets(Control anchor)
    {
        var saved = _desk.Project!.Looks;
        var list = new VBoxContainer().Gap(1);
        if (saved.Count > 0)
        {
            Title("Saved in this project");
        }

        foreach (var look in saved)
        {
            var row = Row(look.Name, look.Look);
            var forget = UiButton.OfIcon("trash", $"Delete {look.Name}");
            forget.CustomMinimumSize = new Vector2(30, 30);
            forget.Pressed += () =>
            {
                _popovers.Close();
                _desk.ForgetLook(look);
            };
            list.AddChild(new HBoxContainer().Gap(2).With(row.Grow(), forget));
        }

        if (saved.Count > 0)
        {
            Title("Ready-made");
        }

        foreach (var (name, look) in Presets.Looks)
        {
            list.AddChild(Row(name, look));
        }

        _popovers.Open(anchor, list, null, GroupMenu.Width);

        void Title(string text) => list.AddChild(Layouts.Pad(Layouts.Text(text, 12, Palette.Muted), 10, 8, 10, 4));

        MenuRow Row(string name, Look look)
        {
            var row = new MenuRow(new Choice(name, name));
            row.Pressed += () =>
            {
                _popovers.Close();
                _desk.ChangeLook(Reach, before => look with { Grade = look.Grade ?? before.Grade, Material = look.Material ?? before.Material });
            };
            return row;
        }
    }

    private void AskForName(Control anchor)
    {
        var form = new NameForm(
            "Save look",
            ProjectStore.LongestName,
            names =>
            {
                _popovers.Close();
                _desk.KeepLook(names[0], _desk.OwnLook(Reach).Over(_desk.WiderLook(Reach)));
                return Task.FromResult<string?>(null);
            },
            ("Name", string.Empty, "Old brass"));
        _popovers.Open(anchor, Layouts.Pad(form, 8, 8, 8, 8), form.First, GroupMenu.Width);
    }
}
