using Godot;
using Pixapillars.Grading;
using Pixapillars.Scenes;
using Pixapillars.Ui;

namespace Pixapillars.App;

/// <summary>Color grading, worked out by Crispen: of the finished picture, or of the surfaces of a group or an object.</summary>
public sealed partial class GradePanel : VBoxContainer
{
    private readonly SceneDesk _desk;
    private readonly Grader _grader;
    private readonly Segmented _reach = new("Change the color of", ("Picture", "The finished picture"), ("Group", null), ("Object", null)) { Selected = 0 };
    private readonly Label _about = Layouts.Paragraph(string.Empty, 13);
    private readonly Label _problem = Layouts.Paragraph(string.Empty, 13, Palette.Danger);
    private readonly VBoxContainer _controls = new VBoxContainer().Gap(22);
    private readonly SliderSet<Grade> _sliders;
    private readonly List<(GradeWheel Wheel, Func<Grade, Wheel> Get)> _wheels = [];
    private readonly Control _finish;
    private readonly UiButton _clear = new("Clear all");
    private int _objects;

    public GradePanel(SceneDesk desk, Grader grader)
    {
        (_desk, _grader) = (desk, grader);
        _sliders = new SliderSet<Grade>(Change, desk.Settle);
        _finish = Sections.Section(
            "Finish",
            Layouts.Paragraph("You see these in the rendered image, not here.", 13),
            Slider("Detail", "Contrast of fine structures.", (-1, 1), grade => grade.Detail, (grade, value) => grade with { Detail = value }),
            Slider("Sharpness", "Crisper edges.", (0, 2), grade => grade.Sharpness, (grade, value) => grade with { Sharpness = value }),
            Slider("Mist", "A soft glow like that of a mist filter on the lens.", (0, 1), grade => grade.Mist, (grade, value) => grade with { Mist = value }),
            Slider("Film grain", "The fine noise of film.", (0, 1), grade => grade.Grain, (grade, value) => grade with { Grain = value }));
        _clear.Pressed += () => Change(_ => Grade.Neutral, null);
        _controls.With(
            Sections.Section(
                null,
                Slider("Temperature", "Cooler or warmer, in Kelvin.", (-4000, 4000), grade => grade.Temperature, (grade, value) => grade with { Temperature = value }, 10),
                Slider("Tint", "Toward green or magenta.", (-100, 100), grade => grade.Tint, (grade, value) => grade with { Tint = value }, 1),
                Slider("Contrast", "The distance between dark and light.", (0, 2), grade => grade.Contrast, (grade, value) => grade with { Contrast = value }),
                Slider("Saturation", "From grey to strong colors.", (0, 2), grade => grade.Saturation, (grade, value) => grade with { Saturation = value }),
                Slider("Color boost", "Strengthens colors that are weak.", (-1, 1), grade => grade.ColorBoost, (grade, value) => grade with { ColorBoost = value }),
                Slider("Hue", "Turns all colors around the wheel, in degrees.", (-180, 180), grade => grade.Hue, (grade, value) => grade with { Hue = value }, 1),
                Slider("Shadows", "Brightens or darkens what is dark.", (-1, 1), grade => grade.Shadows, (grade, value) => grade with { Shadows = value }),
                Slider("Highlights", "Brightens or darkens what is bright.", (-1, 1), grade => grade.Highlights, (grade, value) => grade with { Highlights = value })),
            Sections.Section(
                "Wheels",
                Sections.Rows(
                    2,
                    Wheel("Lift", "Dark parts. Drag toward a color.", grade => grade.Lift, (grade, wheel) => grade with { Lift = wheel }),
                    Wheel("Gamma", "Middle tones. Drag toward a color.", grade => grade.Gamma, (grade, wheel) => grade with { Gamma = wheel }),
                    Wheel("Gain", "Bright parts. Drag toward a color.", grade => grade.Gain, (grade, wheel) => grade with { Gain = wheel }),
                    Wheel("Offset", "Everything evenly. Drag toward a color.", grade => grade.Offset, (grade, wheel) => grade with { Offset = wheel }))),
            _finish,
            _clear);
        this.Gap(12).With(_reach, _about, _problem, _controls);
        _reach.Chosen += _ => Refresh();
        desk.Changed += Refresh;
        grader.Changed += Refresh;
        VisibilityChanged += Refresh;
    }

    private Reach Reach => (Reach)_reach.Selected;

    /// <summary>What is set at the chosen reach, or null when a wider one applies.</summary>
    private Grade? Own => Reach == Reach.Everything ? _desk.Scene?.Grade : _desk.OwnLook(Reach).Grade;

    private Grade Inherited => Reach == Reach.Everything ? Grade.Neutral : _desk.WiderLook(Reach).Grade ?? Grade.Neutral;

    private ValueSlider Slider(string label, string help, (double, double) range, Func<Grade, float> get, Func<Grade, float, Grade> set, double step = 0.01) =>
        _sliders.Add(label, help, range, step, step < 1 ? 2 : 0, get, set);

    private GradeWheel Wheel(string label, string help, Func<Grade, Wheel> get, Func<Grade, Wheel, Grade> set)
    {
        var wheel = new GradeWheel(label, help);
        wheel.Changed += value => Change(grade => set(grade, value), label);
        wheel.Settled += _desk.Settle;
        _wheels.Add((wheel, get));
        return wheel;
    }

    private void Change(Func<Grade, Grade> change, string? kind)
    {
        if (Reach == Reach.Everything)
        {
            _desk.ChangeGrade(change, kind);
            return;
        }

        // A group or an object starts from what applied to it before, and goes back to that when cleared.
        var inherited = Inherited;
        _desk.ChangeLook(
            Reach,
            look => change(look.Grade ?? inherited) is var grade && (kind is null || grade == inherited) ? look with { Grade = null } : look with { Grade = change(look.Grade ?? inherited) },
            $"grade {kind}");
    }

    private void Refresh()
    {
        if (!IsVisibleInTree() || _desk.Scene is null)
        {
            return;
        }

        var objects = _desk.Selected.Count(piece => piece.Kind != PieceKind.Lamp);
        _reach.Selected = objects == 0 ? 0 : _reach.Selected;
        _objects = objects;
        var group = _desk.GroupName(_desk.Current?.Group);
        _about.Text = Reach switch
        {
            Reach.Everything when _objects == 0 => "The whole picture as it is rendered. Select an object to grade it or its group alone.",
            Reach.Everything => "The whole picture as it is rendered.",
            Reach.Group when group is null => "This object isn't from a group of the project.",
            Reach.Group => $"The surface colors of all objects from {group}.",
            _ => "The surface colors of the selected objects.",
        };
        _controls.Visible = _grader.IsAvailable && (Reach != Reach.Group || group is not null);
        _problem.Visible = _grader.Problem is not null;
        _problem.Text = _grader.IsAvailable
            ? $"{_grader.Problem}. The picture doesn't show the last change."
            : $"Color grading needs Crispen, which wasn't found. Build it, then start Pixapillars with {CrispenClient.ProgramVariable} set to the crispen-rpc program.";
        _finish.Visible = Reach == Reach.Everything;
        var applies = Own ?? Inherited;
        _sliders.Show(applies, Inherited);
        foreach (var (wheel, get) in _wheels)
        {
            wheel.Value = get(applies);
        }

        _clear.Disabled = applies == Inherited;
    }
}
