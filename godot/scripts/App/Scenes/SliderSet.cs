using Godot;
using Pixapillars.Ui;

namespace Pixapillars.App;

/// <summary>
/// Sliders for the numbers of one record. Each shows what applies, and offers
/// a reset where something is set.
/// </summary>
/// <param name="change">Applies an edit; the text names the setting, so that a drag is one step to undo.</param>
/// <param name="settle">Called when a handle is let go.</param>
public sealed class SliderSet<T>(Action<Func<T, T>, string> change, Action settle)
    where T : notnull
{
    private readonly List<Action<T, T>> _refresh = [];

    /// <summary>A setting that is always there and has a neutral value.</summary>
    public ValueSlider Add(
        string label, string help, (double Low, double High) range, double step, int decimals, Func<T, float> get, Func<T, float, T> set) =>
        Add(label, help, range, step, decimals, record => get(record), (record, value) => set(record, value ?? 0), inherits: false);

    /// <summary>A setting that can be left to a wider record by being null.</summary>
    public ValueSlider AddInherited(
        string label, string help, (double Low, double High) range, double step, int decimals, Func<T, float?> get, Func<T, float?, T> set) =>
        Add(label, help, range, step, decimals, get, set, inherits: true);

    /// <summary>Shows a record, and for what it leaves open a wider or neutral one.</summary>
    public void Show(T own, T wider)
    {
        foreach (var refresh in _refresh)
        {
            refresh(own, wider);
        }
    }

    private ValueSlider Add(
        string label, string help, (double Low, double High) range, double step, int decimals, Func<T, float?> get, Func<T, float?, T> set, bool inherits)
    {
        var slider = new ValueSlider(label, help, range.Low, range.High, step, decimals);
        float? neutral = null;
        slider.Changed += value => change(record => set(record, (float)Math.Clamp(value, range.Low, range.High)), label);
        slider.Settled += settle;
        slider.Cleared += () =>
        {
            change(record => set(record, inherits ? null : neutral), label);
            settle();
        };
        _refresh.Add((own, wider) =>
        {
            neutral = get(wider);
            var value = get(own);
            slider.Value = value ?? neutral ?? 0;
            slider.CanReset = inherits ? value is not null : value != neutral;
        });
        return slider;
    }
}

/// <summary>A part of a panel under a heading.</summary>
public static class Sections
{
    public static VBoxContainer Section(string? title, params Control[] controls)
    {
        var box = new VBoxContainer().Gap(10);
        if (title is not null)
        {
            box.AddChild(Layouts.Text(title, 15, Palette.Text, Fonts.Strong));
        }

        return box.With(controls);
    }

    /// <summary>Buttons that fill rows of the given number.</summary>
    public static GridContainer Rows(int columns, params Control[] controls)
    {
        var grid = new GridContainer { Columns = columns };
        grid.AddThemeConstantOverride("h_separation", 6);
        grid.AddThemeConstantOverride("v_separation", 6);
        return grid.With(controls.Select(control => control.Grow()).ToArray());
    }

    /// <summary>Opens a list of presets below a button.</summary>
    public static void OpenList(PopoverLayer popovers, Control anchor, float width, IEnumerable<(string Label, string? Icon, Action Chosen)> choices)
    {
        var list = new VBoxContainer().Gap(1);
        foreach (var (label, icon, chosen) in choices)
        {
            var row = new MenuRow(new Choice(label, label), icon: icon);
            row.Pressed += () =>
            {
                popovers.Close();
                chosen();
            };
            list.AddChild(row);
        }

        popovers.Open(anchor, list, null, width);
    }
}
