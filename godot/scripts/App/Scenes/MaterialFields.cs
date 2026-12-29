using Godot;
using Pixapillars.Scenes;
using Pixapillars.Shading;
using Pixapillars.Ui;

namespace Pixapillars.App;

/// <summary>Chooses the material made of nodes that a look has.</summary>
public sealed partial class MaterialFields : VBoxContainer
{
    private const string None = "";
    private const string New = "/new";
    private readonly SceneDesk _desk;
    private readonly Func<Reach> _reach;
    private readonly Dropdown _choice;
    private readonly UiButton _nodes = new("Nodes") { TooltipText = "Shows the nodes that this material is made of, to change them (N)" };

    public MaterialFields(SceneDesk desk, PopoverLayer popovers, Func<Reach> reach)
    {
        (_desk, _reach) = (desk, reach);
        _choice = new Dropdown(popovers, "Material");
        _choice.Chosen += Use;
        this.Gap(4).With(Layouts.Text("Material", 14, Palette.Muted), new HBoxContainer().Gap(6).With(_choice.Grow(), _nodes));
        _nodes.Pressed += () => NodesAsked?.Invoke();
    }

    /// <summary>The user wants to see the nodes.</summary>
    public event Action? NodesAsked;

    public void Refresh(Look own, Look wider)
    {
        _nodes.Disabled = (own.Material ?? wider.Material) is not { } material || material.Id == ReadyMade.AsInFile.Id;
        var inScene = _desk.Whole!.Materials;
        var known = inScene.Select(material => material.Id).ToHashSet(StringComparer.Ordinal);
        var kept = _desk.KeptMaterials.Where(material => known.Add(material.Id)).ToArray();
        var choices = new List<Choice>
        {
            new(None, wider.Material is { } inherited ? $"{inherited.Name}, as set more widely" : "As in its file"),
            new(New, "New material", "Starts with the object as it is"),
        };
        if (wider.Material is not null)
        {
            choices.Insert(1, new Choice(ReadyMade.AsInFile.Id, ReadyMade.AsInFile.Name));
        }

        choices.AddRange(inScene.Where(material => material.Id != ReadyMade.AsInFile.Id).Select(material => new Choice(material.Id, material.Name, Section: "In this scene")));
        choices.AddRange(kept.Select(material => new Choice(material.Id, material.Name, Section: "Saved")));
        choices.AddRange(ReadyMade.All.Where(material => known.Add(material.Id)).Select(material => new Choice(material.Id, material.Name, Section: "Ready-made")));
        _choice.Show(choices, own.Material?.Id ?? None, own.Material?.Name ?? string.Empty);
    }

    private void Use(string id)
    {
        var network = id switch
        {
            None => null,
            New => ReadyMade.Start(Guid.NewGuid().ToString("N"), _desk.FreeMaterialName("Material")),
            _ when id == ReadyMade.AsInFile.Id => ReadyMade.AsInFile,
            _ => _desk.Whole!.Materials.Concat(_desk.KeptMaterials).Concat(ReadyMade.All).FirstOrDefault(material => material.Id == id),
        };
        _desk.ChangeLook(_reach(), look => look with { Material = network });
        if (id == New)
        {
            NodesAsked?.Invoke();
        }
    }
}
