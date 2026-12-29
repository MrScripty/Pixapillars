using Godot;
using Pixapillars.Scenes;
using Pixapillars.Ui;

namespace Pixapillars.App;

/// <summary>Which rule is worked on, and what it is about. What it changes is set with the sliders below.</summary>
public sealed partial class RuleFields : VBoxContainer
{
    private readonly SceneDesk _desk;
    private readonly PopoverLayer _popovers;
    private readonly Dropdown _rules;
    private readonly Segmented _kind = new("What the rule changes", ("Surfaces", "The look of objects"), ("Lights", "Lamps and the main light"));
    private readonly Dictionary<string, LightChange> _lights = [];
    private readonly RuleTestField[] _tests;
    private readonly Segmented _any = new("Which conditions must be met", ("All of these", null), ("Any of these", null));
    private readonly UiButton _add = new("Add condition", "plus");
    private readonly SwitchRow _on = new("In use");
    private readonly UiButton _matches = new(string.Empty, null, ButtonKind.Quiet) { TooltipText = "Select them" };
    private readonly UiButton _first = new("Put first") { TooltipText = "Where two rules set the same, the first one wins" };
    private readonly Control _fields;
    private readonly UiButton _copy = new("Copy from a scene");

    public RuleFields(SceneDesk desk, PopoverLayer popovers)
    {
        (_desk, _popovers) = (desk, popovers);
        _rules = new Dropdown(popovers, "Rule");
        _tests = Enumerable.Range(0, LookRule.MostTests).Select(index => new RuleTestField(popovers, index)).ToArray();
        var add = new UiButton("New rule", "plus");
        add.Pressed += () =>
        {
            desk.AddRule(string.Empty);
            _tests[0].Write();
        };
        var remove = new UiButton("Delete rule", null, ButtonKind.Danger);
        remove.Pressed += () => desk.RemoveRule(desk.Rule!.Id);
        _first.Pressed += () => desk.PutRuleFirst(desk.Rule!.Id);
        _copy.Pressed += OpenScenes;
        _rules.Chosen += desk.PickRule;
        for (var index = 0; index < _tests.Length; index++)
        {
            var at = index;
            _tests[at].Changed += (test, kind) => ChangeTests(tests => tests[at] = test, kind);
            _tests[at].Removed += () => ChangeTests(tests => tests.RemoveAt(at));
            _tests[at].Settled += desk.Settle;
        }

        _add.Pressed += () =>
        {
            ChangeTests(tests => tests.Add(new RuleTest(string.Empty)));
            _tests[desk.Rule!.Tests.Count - 1].Write();
        };
        _any.Chosen += index => desk.ChangeRule(desk.Rule!.Id, rule => rule with { TakesAny = index == 1 ? true : null });
        _kind.Chosen += index =>
        {
            if (desk.Rule is not { } rule || index == (rule.Light is null ? 0 : 1))
            {
                return;
            }

            // Going back and forth loses nothing.
            if (rule.Light is { } light)
            {
                _lights[rule.Id] = light;
            }

            desk.ChangeRule(rule.Id, now => now with { Light = index == 1 ? _lights.GetValueOrDefault(rule.Id, LightChange.None) : null });
        };
        _on.Pressed += () => desk.ChangeRule(desk.Rule!.Id, rule => rule with { IsOff = !_on.ButtonPressed });
        _matches.Pressed += () => desk.Select(desk.Matches(desk.Rule!).Select(piece => piece.Id).ToArray(), add: false, remove: false);
        _fields = new VBoxContainer().Gap(10).With(
            _rules,
            _kind,
            _any,
            new VBoxContainer().Gap(12).With(_tests),
            _add,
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
            return;
        }

        _rules.Visible = rules.Count > 1;
        _first.Disabled = rules[0].Id == rule.Id;
        _rules.Show(rules.Select(item => new Choice(item.Id, item.Title.Length == 0 ? "New rule" : item.Title, item.IsOff ? "Off" : null)).ToArray(), rule.Id, string.Empty);

        var tests = rule.Tests;
        for (var index = 0; index < _tests.Length; index++)
        {
            _tests[index].Visible = index < tests.Count;
            if (index < tests.Count)
            {
                _tests[index].Show(rule.Id, tests[index], tests.Count == 1, rule.Light is not null);
            }
        }

        _kind.Selected = rule.Light is null ? 0 : 1;
        _any.Visible = tests.Count > 1;
        _any.Selected = rule.TakesAny == true ? 1 : 0;
        _add.Disabled = tests.Count == LookRule.MostTests;
        _on.SetPressedNoSignal(!rule.IsOff);
        var lamps = _desk.Matches(rule).Count;
        var count = lamps + (rule.Light is not null && rule.Matches(LookRule.MainLight) ? 1 : 0);
        var found = rule.Light is null ? Words.Count(count, "object", "objects") : Words.Count(count, "light", "lights");
        _matches.Show(rule.IsOff ? "Switched off" : count == 0 ? "Finds nothing in this scene" : $"Finds {found}", null, ButtonKind.Quiet);
        _matches.Disabled = lamps == 0;
    }

    private void ChangeTests(Action<List<RuleTest>> change, string? kind = null) => _desk.ChangeRule(_desk.Rule!.Id, rule =>
    {
        var tests = rule.Tests.ToList();
        change(tests);
        return rule.With(tests);
    }, kind);

    private IEnumerable<(string Project, Scene Scene)> ScenesWithRules() => _desk.Projects
        .SelectMany(project => project.Scenes.Select(scene => (project.Name, scene)))
        .Where(item => item.scene.Id != _desk.Scene!.Id && item.scene.Rules.Count > 0);

    private void OpenScenes() => Sections.OpenList(_popovers, _copy, GroupMenu.Width, ScenesWithRules()
        .Select(item => ($"{item.Scene.Name}, {Words.Count(item.Scene.Rules.Count, "rule", "rules")}", (string?)"scene", (Action)(() => _desk.CopyRules(item.Scene)))));
}
