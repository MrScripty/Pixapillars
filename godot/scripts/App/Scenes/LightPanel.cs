using Godot;
using Pixapillars.Library;
using Pixapillars.Scenes;
using Pixapillars.Ui;

namespace Pixapillars.App;

/// <summary>The light of the scene, its floor and what is behind it.</summary>
public sealed partial class LightPanel : VBoxContainer
{
    private static readonly Lighting Neutral = Presets.Start;
    private readonly Studio _studio;
    private readonly SceneDesk _desk;
    private readonly PopoverLayer _popovers;
    private readonly SliderSet<Lighting> _sliders;
    private readonly Segmented _behind = new("Backdrop", ("Color", null), ("Sky", null), ("Image", null), ("Around", "The panorama that lights the scene"));
    private readonly ColorField _backdropColor;
    private readonly UiButton _backdropPicture = new("Choose image", "image");
    private readonly SurroundFields _surround;
    private readonly LinkField _link;
    private readonly SwitchRow _floor = new("Floor");
    private readonly ColorField _floorColor;
    private readonly ValueSlider _shine;
    private readonly SwitchRow _exact = new("Exact image colors", "Shows colors just as they are in the images. Light that is too bright then turns white abruptly.");

    public LightPanel(Studio studio, PopoverLayer popovers)
    {
        var desk = studio.Desk;
        (_studio, _desk, _popovers) = (studio, desk, popovers);
        _sliders = new SliderSet<Lighting>(desk.ChangeLight, desk.Settle);
        _backdropColor = new ColorField(popovers, "Backdrop color");
        _floorColor = new ColorField(popovers, "Floor color");
        var start = new UiButton("Light setups", "chevron") { TooltipText = "Start from a ready-made light" };
        start.Pressed += () => Sections.OpenList(popovers, start, GroupMenu.Width, Presets.Lights.Select(preset =>
            (preset.Name, (string?)null, (Action)(() => desk.ChangeLight(light => preset.Light with { Link = light.Link })))));
        _shine = Slider("Floor shine", "How much the floor mirrors.", (0, 1), light => light.FloorShine, (light, value) => light with { FloorShine = value });

        _surround = new SurroundFields(studio, popovers, _sliders);
        _link = new LinkField(desk, popovers, isMain: true);

        this.Gap(22).With(
            start,
            Sections.Section(
                "Main light",
                Slider("Direction", "Where it comes from, in degrees around the scene.", (-180, 180), light => light.SunTurn, (light, value) => light with { SunTurn = value }, 1),
                Slider("Height", "Low like an evening sun or from right above.", (0, 90), light => light.SunHeight, (light, value) => light with { SunHeight = value }, 1),
                Slider("Strength", "How bright it is.", (0, 8), light => light.Sun, (light, value) => light with { Sun = value }),
                Slider("Warmth", "In Kelvin: a candle has 1900, daylight 5600, a blue sky 10000.", (1500, 15000), light => light.Warmth, (light, value) => light with { Warmth = value }, 50),
                Slider("Softness", "Soft shadows of a large lamp or hard ones of a small one.", (0, 1), light => light.Softness, (light, value) => light with { Softness = value }),
                _link),
            Sections.Section(
                "Surroundings",
                Slider("Fill light", "Light from all around, which brightens shadows.", (0, 4), light => light.Surroundings, (light, value) => light with { Surroundings = value }),
                Slider("Bounced light", "Light that surfaces throw on each other, in their colors. They also mirror each other then.", (0, 2), light => light.Bounce, (light, value) => light with { Bounce = value }),
                _surround,
                Layouts.Text("Behind it all", 14, Palette.Muted),
                _behind,
                _backdropColor,
                _backdropPicture,
                _floor,
                _floorColor,
                _shine),
            Sections.Section(
                "Exposure",
                Slider("Brightness", "In stops: one more is twice as bright.", (-4, 4), light => light.Exposure, (light, value) => light with { Exposure = value }),
                Slider("Bloom", "Light that spills from bright places.", (0, 1), light => light.Bloom, (light, value) => light with { Bloom = value }),
                _exact));

        _behind.Chosen += index =>
        {
            var behind = (Backdrop)index;
            if (behind == Backdrop.Surround && desk.Scene?.Light.Surround is null)
            {
                studio.Say("Choose a panorama under Light from around first.");
            }
            else if (behind != Backdrop.Picture || desk.Scene?.Light.BackdropPicture is not null)
            {
                desk.ChangeLight(light => light with { Behind = behind });
            }
            else
            {
                ChoosePicture(_behind);
            }

            Refresh();
        };
        _backdropColor.Changed += color => desk.ChangeLight(light => light with { BackdropColor = color }, "backdrop");
        _backdropPicture.Pressed += () => ChoosePicture(_backdropPicture);
        _floor.Pressed += () => desk.ChangeLight(light => light with { Floor = _floor.ButtonPressed });
        _floorColor.Changed += color => desk.ChangeLight(light => light with { FloorColor = color }, "floor");
        _exact.Pressed += () => desk.ChangeLight(light => light with { ExactColors = _exact.ButtonPressed });
        desk.Changed += Refresh;
        VisibilityChanged += Refresh;
    }

    private ValueSlider Slider(
        string label, string help, (double, double) range, Func<Lighting, float> get, Func<Lighting, float, Lighting> set, double step = 0.01) =>
        _sliders.Add(label, help, range, step, step < 1 ? 2 : 0, get, set);

    /// <summary>Offers all images of the project.</summary>
    private void ChoosePicture(Control anchor)
    {
        const int Columns = 4;
        const float Edge = 60;
        var grid = new GridContainer { Columns = Columns };
        foreach (var image in _desk.Project!.Images.Reverse())
        {
            var tile = new PictureTile(_studio, image, Edge, asImage: true) { AccessibilityName = $"Image {image.Number}" };
            tile.Pressed += () =>
            {
                _popovers.Close();
                _desk.ChangeLight(light => light with { Behind = Backdrop.Picture, BackdropPicture = new PictureName(image.Wall.Id, image.Id) });
            };
            grid.AddChild(tile);
        }

        if (grid.GetChildCount() == 0)
        {
            _popovers.Open(anchor, Layouts.Pad(Layouts.Paragraph("Add images to a group of this project first."), 8, 8, 8, 8), null, GroupMenu.Width);
            return;
        }

        _popovers.Open(anchor, Layouts.Pad(grid, 6, 6, 6, 6), (Control)grid.GetChild(0), (Columns * (Edge + 4)) + 32);
    }

    /// <summary>Adds a panorama and lights the scene with it.</summary>
    public Task UsePanoramaAsync(string path) => _surround.AddAsync(path);

    private void Refresh()
    {
        if (!IsVisibleInTree() || _desk.Scene?.Light is not { } light)
        {
            return;
        }

        _sliders.Show(light, Neutral);
        _surround.Refresh();
        _link.Show(light.Link);
        _behind.Selected = (int)light.Behind;
        _backdropColor.Visible = light.Behind == Backdrop.Color;
        _backdropColor.Value = light.BackdropColor;
        _backdropPicture.Visible = light.Behind == Backdrop.Picture;
        _floor.SetPressedNoSignal(light.Floor);
        _floorColor.Visible = _shine.Visible = light.Floor && light.Behind is not (Backdrop.Picture or Backdrop.Surround);
        _floorColor.Value = light.FloorColor;
        _exact.SetPressedNoSignal(light.ExactColors);
    }
}
