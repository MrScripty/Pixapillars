using Godot;
using Pixapillars.Ui;

namespace Pixapillars.App;

/// <summary>The brush that refines what is cut out of an image. It works on an image that is shown alone.</summary>
public sealed partial class BrushFields : VBoxContainer
{
    private readonly SceneDesk _desk;
    private readonly UiButton _begin = new("Refine with a brush", "brush") { TooltipText = "Shows only this image, to paint what is cut away and what stays (/)" };
    private readonly VBoxContainer _controls = new VBoxContainer().Gap(8);
    private readonly Segmented _way = new("Brush", ("Cut away", "Ctrl brings back meanwhile. X switches."), ("Bring back", "Ctrl cuts away meanwhile. X switches."));
    private readonly ValueSlider _size = new("Brush size", "In pixels of the screen, so zooming in makes it finer. Also with [ and ].", BrushSettings.Smallest, BrushSettings.Largest, 1, 0);
    private readonly SwitchRow _matches = new("Only similar colors", "Paints only what has about the color you begin on, such as background between branches.");
    private readonly SwitchRow _shows = new("Show what is cut in red", "Otherwise you see through it.");
    private readonly UiButton _clear = new("Clear strokes") { TooltipText = "Takes back everything painted on this image. What Cut out does stays." };

    public BrushFields(SceneDesk desk)
    {
        _desk = desk;
        var done = new UiButton("Done") { TooltipText = "Shows the whole scene again (/)" };
        done.Pressed += () => desk.ShowAlone(false);
        _begin.Pressed += () => desk.ShowAlone(true);
        _way.Chosen += index => desk.UseBrush(brush => brush with { Keeps = index == 1 });
        _size.Changed += value => desk.UseBrush(brush => brush.Sized((float)value));
        _matches.Pressed += () => desk.UseBrush(brush => brush with { MatchesColor = _matches.ButtonPressed });
        _shows.Pressed += () => desk.UseBrush(brush => brush with { ShowsCut = _shows.ButtonPressed });
        _clear.Pressed += () => desk.ChangeSelected(piece => piece with { Strokes = [] });
        this.With(_begin, _controls.With(_way, _size, _matches, _shows, Sections.Rows(2, _clear, done)));
    }

    public void Show(Pixapillars.Scenes.Piece piece)
    {
        _begin.Visible = !_desk.CanBrush;
        _controls.Visible = _desk.CanBrush;
        _way.Selected = !_desk.IsBrushing || _desk.IsMarking ? -1 : _desk.Brush.Keeps ? 1 : 0;
        _size.Value = _desk.Brush.Size;
        _matches.SetPressedNoSignal(_desk.Brush.MatchesColor);
        _shows.SetPressedNoSignal(_desk.Brush.ShowsCut);
        _clear.Disabled = piece.Strokes.Count == 0;
    }
}
