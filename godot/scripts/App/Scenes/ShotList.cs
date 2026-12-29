using Godot;
using Pixapillars.Library;
using Pixapillars.Scenes;
using Pixapillars.Tracking;
using Pixapillars.Ui;

namespace Pixapillars.App;

/// <summary>The shots of the scene. In an open one, switches say what it has for itself rather than sharing it with the others.</summary>
public sealed partial class ShotList : VBoxContainer
{
    private readonly SceneDesk _desk;
    private readonly Tracker _tracker;
    private readonly PopoverLayer _popovers;
    private readonly VBoxContainer _rows = new VBoxContainer().Gap(1);
    private readonly Label _empty = Layouts.Paragraph("Save a view to come back to it, or to give it a light and look of its own.", 13);
    private readonly VBoxContainer _own = new VBoxContainer().Gap(0);
    private readonly SwitchRow _light = new("Own light", "Changes to the light and lamps stay in this shot.");
    private readonly SwitchRow _looks = new("Own looks", "Changes to looks and rules stay in this shot.");
    private readonly SwitchRow _color = new("Own color", "Changes to the color grading stay in this shot.");
    private readonly UiButton _view = new("Use this view") { TooltipText = "The camera has moved. Makes this the view of the shot." };
    private IReadOnlyList<(string, string, Progress)> _shown = [];
    private string? _open;

    public ShotList(Studio studio, PopoverLayer popovers)
    {
        var desk = studio.Desk;
        (_desk, _tracker, _popovers) = (desk, studio.Tracker, popovers);
        var add = UiButton.OfIcon("plus", "Save this view as a shot");
        add.CustomMinimumSize = new Vector2(30, 30);
        add.Pressed += () => AskForName(add);
        _light.Pressed += () => desk.ChangeShot((shot, seen) => shot.WithOwnLight(seen, _light.ButtonPressed));
        _looks.Pressed += () => desk.ChangeShot((shot, seen) => shot.WithOwnLooks(seen, _looks.ButtonPressed));
        _color.Pressed += () => desk.ChangeShot((shot, seen) => shot.WithOwnGrade(seen, _color.ButtonPressed));
        _view.Pressed += () => desk.UseView();
        this.Gap(6).With(
            new HBoxContainer().Gap(4).With(Layouts.Text("Shots", 15, font: Fonts.Strong).Grow(), add),
            _empty,
            _rows,
            _own.With(_light, _looks, _color, _view));
        desk.Changed += Refresh;
        studio.Tracker.Changed += Refresh;
        VisibilityChanged += Refresh;
    }

    private void Refresh()
    {
        if (!IsVisibleInTree() || _desk.Scene is not { } scene)
        {
            return;
        }

        var open = _desk.OpenShot;
        var next = _desk.Whole!.Shots.Select(shot => (shot.Id, shot.Name, _tracker.Of(_desk.Project!, _desk.Whole!, shot).Progress)).ToArray();
        if (!next.SequenceEqual(_shown) || open?.Id != _open)
        {
            (_shown, _open) = (next, open?.Id);
            foreach (var old in _rows.GetChildren())
            {
                _rows.RemoveChild(old);
                old.QueueFree();
            }

            foreach (var (shot, (_, _, progress)) in scene.Shots.Zip(next))
            {
                _rows.AddChild(Row(shot, progress, shot.Id == open?.Id));
            }
        }

        _empty.Visible = next.Length == 0;
        _own.Visible = open is not null;
        if (open is not null)
        {
            _light.SetPressedNoSignal(open.Light is not null);
            _looks.SetPressedNoSignal(open.Looks is not null);
            _color.SetPressedNoSignal(open.Grade is not null);
            _view.Visible = !_desk.IsThroughCamera;
        }
    }

    private Control Row(Shot shot, Progress progress, bool isOpen)
    {
        var row = new MenuRow(new Choice(shot.Id, shot.Name), isOpen, progress.Icon())
        {
            IconColor = progress.Color(),
            TooltipText = $"{(isOpen ? "Leave this shot" : "Go into this shot")}. {progress.Name()}.",
        };
        row.Pressed += () => _desk.Enter(isOpen ? null : shot.Id);
        var forget = UiButton.OfIcon("trash", $"Delete {shot.Name}");
        forget.CustomMinimumSize = new Vector2(28, 30);
        forget.Pressed += () => _desk.ForgetShot(shot.Id);
        return new HBoxContainer().Gap(0).With(row.Grow(), forget);
    }

    private void AskForName(Control anchor)
    {
        var form = new NameForm(
            "Save shot",
            ProjectStore.LongestName,
            names =>
            {
                _popovers.Close();
                _desk.KeepShot(names[0]);
                return Task.FromResult<string?>(null);
            },
            ("Name", _desk.NextName, "From above"));
        _popovers.Open(anchor, Layouts.Pad(form, 8, 8, 8, 8), form.First, GroupMenu.Width);
    }
}
