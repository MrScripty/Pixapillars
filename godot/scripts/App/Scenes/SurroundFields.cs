using Godot;
using Pixapillars.Scenes;
using Pixapillars.Ui;

namespace Pixapillars.App;

/// <summary>The panorama that lights the scene from all around.</summary>
public sealed partial class SurroundFields : VBoxContainer
{
    private const string Studio = "";
    private const string Add = "/";
    private readonly Studio _studio;
    private readonly SceneDesk _desk;
    private readonly FilePicker _files;
    private readonly Dropdown _choice;
    private readonly ValueSlider _turn;
    private readonly UiButton _aim = new("Aim main light at its sun") { TooltipText = "Turns the main light to where the panorama is brightest, so that shadows fall the right way" };

    public SurroundFields(Studio studio, PopoverLayer popovers, SliderSet<Lighting> sliders)
    {
        (_studio, _desk) = (studio, studio.Desk);
        _files = new FilePicker("Choose a panorama", ("Panoramas", Surrounds.Extensions));
        _choice = new Dropdown(popovers, "Light from around");
        _turn = sliders.Add("Turn", "Turns the panorama around the scene, in degrees.", (-180, 180), 1, 0, light => light.SurroundTurn, (light, value) => light with { SurroundTurn = value });
        this.Gap(10).With(new VBoxContainer().Gap(4).With(Layouts.Text("Light from around", 14, Palette.Muted), _choice), _turn, _aim, _files);
        _choice.Chosen += file =>
        {
            if (file == Add)
            {
                _files.Ask();
                Refresh();
            }
            else
            {
                Use(file.Length == 0 ? null : file);
            }
        };
        _files.Chosen += paths => _ = AddAsync(paths[0]);
        _aim.Pressed += () => _ = AimAsync();
    }

    public void Refresh()
    {
        var light = _desk.Scene!.Light;
        var choices = _studio.Surrounds.List().Select(file => new Choice(file, Path.GetFileNameWithoutExtension(file), Section: "Panoramas"))
            .Prepend(new Choice(Studio, "Studio", "Softboxes in a plain room"))
            .Append(new Choice(Add, "Add a panorama…", "An HDR or EXR file, or an image", Section: "Panoramas"))
            .ToArray();
        _choice.Show(choices, light.Surround ?? Studio, light.Surround is { } file ? $"{Path.GetFileNameWithoutExtension(file)} is missing" : string.Empty);
        _turn.Visible = _aim.Visible = light.Surround is not null;
    }

    /// <summary>Keeps a copy of a file and lights the scene with it.</summary>
    public async Task AddAsync(string path)
    {
        try
        {
            Use(await _studio.Surrounds.AddAsync(path));
        }
        catch (Exception error) when (error is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            _studio.Say(error.Message);
        }
    }

    private void Use(string? file) => _desk.ChangeLight(light => light with
    {
        Surround = file,
        Behind = file is null && light.Behind == Backdrop.Surround ? Backdrop.Color : light.Behind == Backdrop.Sky && file is not null ? Backdrop.Surround : light.Behind,
    });

    private async Task AimAsync()
    {
        if (_desk.Scene?.Light.Surround is { } file && await _studio.Surrounds.ReadAsync(file) is { } around)
        {
            _desk.ChangeLight(light => light with { SunTurn = MathF.Round(Panorama.Wrap(around.BrightTurn + light.SurroundTurn)), SunHeight = MathF.Round(around.BrightHeight) });
        }
    }
}
