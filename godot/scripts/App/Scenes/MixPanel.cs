using Godot;
using Pixapillars.Scenes;
using Pixapillars.Ui;

namespace Pixapillars.App;

/// <summary>A mixing desk for the lights of a rendered picture: how bright each is and in which color, without rendering again.</summary>
public sealed partial class MixPanel : VBoxContainer
{
    public const float Width = 300;
    private readonly PopoverLayer _popovers;
    private readonly VBoxContainer _rows = new VBoxContainer().Gap(18).Grow();
    private readonly Label _about = Layouts.Paragraph(string.Empty, 13);
    private readonly UiButton _save = new("Save image", "image", ButtonKind.Primary);
    private readonly UiButton _apply = new("Apply to scene", "scene") { TooltipText = "Gives the lights of the scene this brightness and color. It can be undone there." };
    private readonly UiButton _reset = new("Reset all", "undo", ButtonKind.Quiet);
    private readonly List<Row> _lights = [];
    private LightMix _mix = LightMix.Usual;
    private bool _wasApplied;

    public MixPanel(PopoverLayer popovers)
    {
        _popovers = popovers;
        CustomMinimumSize = new Vector2(Width, 0);
        var scroll = new ScrollContainer
        {
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
            VerticalScrollMode = ScrollContainer.ScrollMode.Reserve,
            FollowFocus = true,
        }.Grow(vertical: true);
        scroll.AddChild(Layouts.Pad(_rows, 0, 0, 10, 8).Grow());
        _save.Pressed += () => SaveAsked?.Invoke();
        _apply.Pressed += () => ApplyAsked?.Invoke();
        _reset.Pressed += () => Change(LightMix.Usual);
        this.Gap(12).With(new HBoxContainer().With(Layouts.Text("Lights", 15, font: Fonts.Strong).Grow(), _reset), scroll, _about, _save, _apply);
    }

    /// <summary>The user changed something.</summary>
    public event Action<LightMix>? Changed;

    public event Action? SaveAsked;

    public event Action? ApplyAsked;

    /// <summary>Whether an image can be saved now.</summary>
    public bool CanSave
    {
        set => _save.Disabled = !value;
    }

    /// <summary>Whether a mix was given to the scene, so that it can also be taken back.</summary>
    public bool WasApplied
    {
        set
        {
            _wasApplied = value;
            _apply.Disabled = _mix.IsUsual && !value;
        }
    }

    /// <summary>Shows lights to mix.</summary>
    public void Show(IReadOnlyList<MixedLight> lights, LightMix mix)
    {
        foreach (var old in _rows.GetChildren())
        {
            _rows.RemoveChild(old);
            old.QueueFree();
        }

        _lights.Clear();
        _about.Text = "Drag a slider to change a light. Afterwards the image gets sharp again.";
        foreach (var light in lights)
        {
            var row = new Row(light, _popovers, change => Change(_mix.With(light.Name, change)), () => Change(_mix with { Alone = _mix.Alone == light.Name ? null : light.Name }));
            _lights.Add(row);
            _rows.AddChild(row);
        }

        (_save.Visible, _apply.Visible, _about.Visible) = (true, true, true);
        Take(mix);
    }

    /// <summary>Says something instead of showing lights.</summary>
    public void Say(string words)
    {
        Show([], LightMix.Usual);
        (_save.Visible, _apply.Visible) = (false, false);
        _about.Text = words;
    }

    private void Change(LightMix mix)
    {
        Take(mix);
        Changed?.Invoke(mix);
    }

    private void Take(LightMix mix)
    {
        _mix = mix;
        _reset.Disabled = mix.IsUsual;
        _apply.Disabled = mix.IsUsual && !_wasApplied;
        foreach (var row in _lights)
        {
            row.Take(mix);
        }
    }

    private sealed partial class Row : VBoxContainer
    {
        private readonly MixedLight _light;
        private readonly ValueSlider _brightness;
        private readonly ColorField _color;
        private readonly UiButton _isOn;
        private readonly UiButton _alone;

        public Row(MixedLight light, PopoverLayer popovers, Action<Func<LightGain, LightGain>> change, Action alone)
        {
            _light = light;
            _brightness = new ValueSlider(light.Name, light.Kind == LightKind.Itself
                ? "What is behind the scene, and what shines by itself. It can only be changed in the image."
                : "How many times as bright as it was rendered.", 0, LightGain.Most, 0.01, 2);
            _brightness.Changed += value => change(gain => gain with { Brightness = (float)Math.Clamp(value, 0, LightGain.Most) });
            _brightness.Cleared += () => change(gain => gain with { Brightness = 1 });
            _color = new ColorField(popovers, "Color").Grow();
            _color.Changed += color => change(gain => gain with { Color = color.ToLowerInvariant() });
            _color.Cleared += () => change(gain => gain with { Color = LightGain.White });
            _isOn = UiButton.OfIcon("eye", $"Turn {light.Name} on or off");
            _isOn.Pressed += () => change(gain => gain with { IsOff = !gain.IsOff });
            _alone = UiButton.OfIcon("target", $"Show only {light.Name}");
            _alone.Pressed += alone;
            this.Gap(2).With(_brightness, new HBoxContainer().Gap(4).With(_isOn, _alone, _color));
        }

        public void Take(LightMix mix)
        {
            var gain = mix.Of(_light.Name);
            (_brightness.Value, _brightness.CanReset) = (gain.Brightness, gain.Brightness != 1);
            (_color.Value, _color.CanReset) = (gain.Color, gain.Color != LightGain.White);
            _isOn.Show(string.Empty, gain.IsOff ? "eye-off" : "eye", ButtonKind.Quiet);
            _alone.Show(string.Empty, "target", mix.Alone == _light.Name ? ButtonKind.Primary : ButtonKind.Quiet);
            Modulate = Modulate with { A = mix.Counted(_light.Name).IsOff ? 0.5f : 1 };
        }
    }
}
