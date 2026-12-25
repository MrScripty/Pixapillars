using Godot;
using Pixapillars.Scenes;
using Pixapillars.Ui;

namespace Pixapillars.App;

/// <summary>Which rule is worked on, and what it is about. Its look is set with the sliders below.</summary>
public sealed partial class RuleFields : VBoxContainer
{
    private static readonly (RuleField Field, string Label)[] Fields =
    [
        (RuleField.Anything, "Name, group, prompt or label"),
        (RuleField.Name, "Name in the scene"),
        (RuleField.Group, "Group"),
        (RuleField.Prompt, "Prompt"),
        (RuleField.Labels, "Label from sorting"),
    ];

    private readonly SceneDesk _desk;
    private readonly PopoverLayer _popovers;
    private readonly Dropdown _rules;
    private readonly LineEdit _words = new()
    {
        AccessibilityName = "Words",
        PlaceholderText = "teapot, kettle",
        TooltipText = "Every object about one of these. Commas mean or; several words between commas must all be there.",
        MaxLength = LookRule.LongestWords,
        CustomMinimumSize = new Vector2(0, 36),
    };

    private readonly Dropdown _where;
    private readonly SwitchRow _on = new("In use");
    private readonly UiButton _matches = new(string.Empty, null, ButtonKind.Quiet) { TooltipText = "Select them" };
    private readonly UiButton _first = new("Put first") { TooltipText = "Where two rules set the same, the first one wins" };
    private readonly Control _fields;
    private readonly UiButton _copy = new("Copy from a scene");
    private string? _shown;

    public RuleFields(SceneDesk desk, PopoverLayer popovers)
    {
        (_desk, _popovers) = (desk, popovers);
        _rules = new Dropdown(popovers, "Rule");
        _where = new Dropdown(popovers, "Look in");
        _where.Show(Fields.Select(field => new Choice(field.Field.ToString(), field.Label)).ToArray(), RuleField.Anything.ToString(), string.Empty);
        var add = new UiButton("New rule", "plus");
        add.Pressed += () =>
        {
            desk.AddRule(string.Empty);
            _words.GrabFocus();
        };
        var remove = new UiButton("Delete rule", null, ButtonKind.Danger);
        remove.Pressed += () => desk.RemoveRule(desk.Rule!.Id);
        _first.Pressed += () => desk.PutRuleFirst(desk.Rule!.Id);
        _copy.Pressed += OpenScenes;
        _rules.Chosen += desk.PickRule;
        _words.TextChanged += text => desk.ChangeRule(desk.Rule!.Id, rule => rule with { Words = text }, "rule words");
        _words.TextSubmitted += _ => _words.ReleaseFocus();
        _words.FocusExited += desk.Settle;
        _where.Chosen += value => desk.ChangeRule(desk.Rule!.Id, rule => rule with { Where = Enum.Parse<RuleField>(value) });
        _on.Pressed += () => desk.ChangeRule(desk.Rule!.Id, rule => rule with { IsOff = !_on.ButtonPressed });
        _matches.Pressed += () => desk.Select(desk.Matches(desk.Rule!).Select(piece => piece.Id).ToArray(), add: false, remove: false);
        _fields = new VBoxContainer().Gap(10).With(
            _rules,
            Labelled("About", _words),
            Labelled("Look in", _where),
            _matches,
            _on,
            Sections.Rows(2, _first, remove));
        this.Gap(10).With(add, _copy, _fields);
    }

    public new void Show()
    {
        var rules = _desk.Scene!.Rules;
        var rule = _desk.Rule;
        _fields.Visible = rule is not null;
        _copy.Visible = rule is null && ScenesWithRules().Any();
        if (rule is null)
        {
            _shown = null;
            return;
        }

        _rules.Visible = rules.Count > 1;
        _first.Disabled = rules[0].Id == rule.Id;
        _rules.Show(rules.Select(item => new Choice(item.Id, item.Words.Trim().Length == 0 ? "New rule" : item.Words, item.IsOff ? "Off" : null)).ToArray(), rule.Id, string.Empty);

        // Typing goes on where the caret is; only another rule or an undo changes the text.
        if (_words.Text != rule.Words && (!_words.HasFocus() || _shown != rule.Id || !_words.IsEditing()))
        {
            _words.Text = rule.Words;
        }

        _shown = rule.Id;
        _where.Show(Fields.Select(field => new Choice(field.Field.ToString(), field.Label)).ToArray(), rule.Where.ToString(), string.Empty);
        _on.SetPressedNoSignal(!rule.IsOff);
        var count = _desk.Matches(rule).Count;
        _matches.Show(rule.IsOff ? "Switched off" : count == 0 ? "Finds nothing in this scene" : $"Finds {Words.Count(count, "object", "objects")}", null, ButtonKind.Quiet);
        _matches.Disabled = count == 0;
    }

    private static Control Labelled(string label, Control field) => new VBoxContainer().Gap(4).With(Layouts.Text(label, 14, Palette.Muted), field);

    private IEnumerable<(string Project, Scene Scene)> ScenesWithRules() => _desk.Projects
        .SelectMany(project => project.Scenes.Select(scene => (project.Name, scene)))
        .Where(item => item.scene.Id != _desk.Scene!.Id && item.scene.Rules.Count > 0);

    private void OpenScenes() => Sections.OpenList(_popovers, _copy, GroupMenu.Width, ScenesWithRules()
        .Select(item => ($"{item.Scene.Name}, {Words.Count(item.Scene.Rules.Count, "rule", "rules")}", (string?)"scene", (Action)(() => _desk.CopyRules(item.Scene)))));
}
