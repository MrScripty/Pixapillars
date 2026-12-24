using Godot;
using Pixapillars.Generation;
using Pixapillars.Pumas;
using Pixapillars.Ui;

namespace Pixapillars.App;

/// <summary>The model that turns images into 3D models, and the settings it offers.</summary>
public partial class ShapeSetup : VBoxContainer
{
    private const int MostSegments = 5;
    private readonly Studio _studio;
    private readonly VBoxContainer _settings = new VBoxContainer().Gap(20);
    private readonly Segmented _surface = new(
        "Surface", ("Textured", "With the colours and materials of the image"), ("Plain", "Only the form, without colours"));

    private readonly HBoxContainer _detailSlot = new();
    private readonly VBoxContainer _detailGroup;
    private readonly VBoxContainer _backgroundGroup;
    private readonly VBoxContainer _unwrapGroup;
    private readonly VBoxContainer _formatGroup;
    private readonly HBoxContainer _files = new HBoxContainer().Gap(12);
    private readonly Dropdown _background;
    private readonly Dropdown _unwrap;
    private readonly Dropdown _format;
    private NumericOption? _detailFor;

    public ShapeSetup(Studio studio, PopoverLayer popovers)
    {
        _studio = studio;
        _background = new Dropdown(popovers, "Background removal");
        _unwrap = new Dropdown(popovers, "Texture layout");
        _format = new Dropdown(popovers, "Texture file");
        _detailGroup = SetupPanel.Group("Detail", _detailSlot);
        _backgroundGroup = SetupPanel.Group("Background removal", _background);
        _unwrapGroup = SetupPanel.Group("Texture layout", _unwrap).Grow();
        _formatGroup = SetupPanel.Group("Texture file", _format).Grow();
        _files.With(_unwrapGroup, _formatGroup);
        this.Gap(20).With(
            SetupPanel.Group("Image to 3D model", new ModelPicker(studio, popovers, ModelJob.Shapes, "Image to 3D model")),
            _settings.With(SetupPanel.Group("Surface", _surface), _detailGroup, _backgroundGroup, _files));
        _surface.Chosen += index => _studio.ChangeShapeSettings(settings => settings with { Textured = index == 0 });
        _background.Chosen += value => _studio.ChangeShapeSettings(settings => settings with { Background = SetupPanel.Chosen(value) });
        _unwrap.Chosen += value => _studio.ChangeShapeSettings(settings => settings with { Unwrap = SetupPanel.Chosen(value) });
        _format.Chosen += value => _studio.ChangeShapeSettings(settings => settings with { TextureFormat = SetupPanel.Chosen(value) });
        studio.Changed += Refresh;
    }

    private void Refresh()
    {
        _settings.Visible = _studio.ShapeSettings is not null;
        if (_studio is not { ShapeSettings: { } settings, ShapeModel: { } model })
        {
            return;
        }

        _surface.Selected = settings.Textured ? 0 : 1;
        _detailGroup.Visible = model.Resolution is not null;
        if (model.Resolution is { } resolution)
        {
            ShowDetail(resolution, settings.Resolution ?? 0);
        }

        _backgroundGroup.Visible = model.Background is not null;
        _unwrapGroup.Visible = model.Unwrap is not null && settings.Textured;
        _formatGroup.Visible = model.TextureFormat is not null && settings.Textured;
        _files.Visible = _unwrapGroup.Visible || _formatGroup.Visible;
        SetupPanel.Show(_background, model.Background, settings.Background, value => value switch
        {
            "matting" => "Cut out with a model",
            "threshold" => "By brightness",
            _ => null,
        });
        SetupPanel.Show(_unwrap, model.Unwrap, settings.Unwrap, value => value switch
        {
            "atlas" => "Atlas",
            "box" => "Box",
            _ => null,
        });
        SetupPanel.Show(_format, model.TextureFormat, settings.TextureFormat, value => value switch
        {
            "webp" => "WebP, smaller",
            "png" => "PNG",
            _ => null,
        });
    }

    /// <summary>Few possible values are shown side by side; many need a slider.</summary>
    private void ShowDetail(NumericOption option, int value)
    {
        var step = option.MultipleOf ?? 1;
        var count = (int)((option.Maximum - option.Minimum) / step) + 1;
        if (_detailFor != option)
        {
            _detailFor = option;
            foreach (var old in _detailSlot.GetChildren())
            {
                _detailSlot.RemoveChild(old);
                old.QueueFree();
            }

            if (count is > 1 and <= MostSegments)
            {
                var levels = new Segmented("Detail", Enumerable.Range(0, count)
                    .Select(index => (((int)(option.Minimum + (index * step))).ToString(System.Globalization.CultureInfo.InvariantCulture), (string?)null))
                    .ToArray());
                levels.TooltipText = "More detail takes much longer";
                levels.Chosen += index => _studio.ChangeShapeSettings(settings => settings with { Resolution = (int)(option.Minimum + (index * step)) });
                _detailSlot.AddChild(levels.Grow());
            }
            else
            {
                var slider = new ValueSlider("Resolution", "More detail takes much longer.", option.Minimum, option.Maximum, step, 0);
                slider.Changed += next => _studio.ChangeShapeSettings(settings => settings with { Resolution = (int)next });
                _detailSlot.AddChild(slider.Grow());
            }
        }

        switch (_detailSlot.GetChild(0))
        {
            case Segmented levels:
                levels.Selected = (int)Math.Round((value - option.Minimum) / step);
                break;
            case ValueSlider slider:
                slider.Value = value;
                break;
        }
    }
}
