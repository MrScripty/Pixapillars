using Godot;
using Pixapillars.Scenes;
using Pixapillars.Ui;

namespace Pixapillars.App;

/// <summary>What the picked rule does to lights.</summary>
public sealed partial class RuleLightFields : VBoxContainer
{
    /// <summary>What a light has when neither it nor a rule says otherwise.</summary>
    private static readonly LightChange Usual = new() { Brightness = 1, Diffuse = 1, Shine = 1, Shadow = 1, Falloff = Lamp.UsualFalloff };

    private readonly SceneDesk _desk;
    private readonly SliderSet<LightChange> _sliders;
    private readonly ColorField _color;
    private readonly SwitchRow _off = new("Turn off") { TooltipText = "The lights that the rule finds don't shine" };
    private readonly UiButton _clear = new("Clear all");

    public RuleLightFields(SceneDesk desk, PopoverLayer popovers)
    {
        _desk = desk;
        _sliders = new SliderSet<LightChange>(desk.ChangeRuleLight, desk.Settle);
        _color = new ColorField(popovers, "Color filter") { TooltipText = "A color that the light goes through" };
        _color.Changed += color => desk.ChangeRuleLight(light => light with { Color = color }, "color");
        _color.Cleared += () => desk.ChangeRuleLight(light => light with { Color = null });
        _off.Pressed += () => desk.ChangeRuleLight(light => light with { TurnsOff = _off.ButtonPressed ? true : null });
        _clear.Pressed += () => desk.ChangeRuleLight(_ => LightChange.None);
        this.Gap(12).With(
            _off,
            Slider("Brightness", "How many times as bright as they are set.", LightChange.Brightest, light => light.Brightness, (light, value) => light with { Brightness = value }),
            _color,
            Slider("Diffuse", "How much they brighten surfaces in their own colors.", Lamp.MostShare, light => light.Diffuse, (light, value) => light with { Diffuse = value }),
            Slider("Shine", "How bright their highlights are.", Lamp.MostShare, light => light.Shine, (light, value) => light with { Shine = value }),
            Slider("Shadow", "How dark their shadows are.", 1, light => light.Shadow, (light, value) => light with { Shadow = value }),
            Slider("Falloff", "How fast the light of lamps gets weaker with distance.", Lamp.MostFalloff, light => light.Falloff, (light, value) => light with { Falloff = value }),
            _clear);
    }

    public void Refresh()
    {
        if (_desk.Rule?.Light is not { } light)
        {
            return;
        }

        _sliders.Show(light, Usual);
        (_color.Value, _color.CanReset) = (light.Color ?? LightGain.White, light.Color is not null);
        _off.SetPressedNoSignal(light.TurnsOff == true);
        _clear.Disabled = light == LightChange.None;
    }

    private ValueSlider Slider(string label, string help, float most, Func<LightChange, float?> get, Func<LightChange, float?, LightChange> set) =>
        _sliders.AddInherited(label, help, (0, most), 0.01, 2, get, set);
}
