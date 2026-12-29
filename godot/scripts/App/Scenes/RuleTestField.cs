using Godot;
using Pixapillars.Scenes;
using Pixapillars.Ui;

namespace Pixapillars.App;

/// <summary>One condition of a rule: where to look, whether the words must be there, and the words.</summary>
public sealed partial class RuleTestField : VBoxContainer
{
    private static readonly Choice[] Fields =
    [
        new(nameof(RuleField.Anything), "Any text", "Name, group, prompt or label"),
        new(nameof(RuleField.Name), "Name", "In the scene"),
        new(nameof(RuleField.Group), "Group"),
        new(nameof(RuleField.Prompt), "Prompt"),
        new(nameof(RuleField.Labels), "Label", "From sorting"),
        new(nameof(RuleField.Kind), "Kind", "3D model, image, bulb, spot, panel, disc, tube or main light"),
    ];

    private static readonly Choice[] Senses = [new("is", "has"), new("not", "has not")];

    private readonly Dropdown _where;
    private readonly Dropdown _sense;
    private readonly UiButton _remove = UiButton.OfIcon("close", "Remove this condition");
    private readonly LineEdit _words = new()
    {
        AccessibilityName = "Words",
        TooltipText = "Commas mean or; several words between commas must all be there.",
        MaxLength = LookRule.LongestWords,
        CustomMinimumSize = new Vector2(0, 36),
    };

    private RuleTest _test = new(string.Empty);
    private string? _shown;

    public RuleTestField(PopoverLayer popovers, int index)
    {
        _where = new Dropdown(popovers, $"Condition {index + 1}, look in");
        _sense = new Dropdown(popovers, $"Condition {index + 1}, has or has not");
        _where.Chosen += value => Changed?.Invoke(_test with { Where = Enum.Parse<RuleField>(value) }, null);
        _sense.Chosen += value => Changed?.Invoke(_test with { IsNot = value == "not" }, null);
        _words.TextChanged += text => Changed?.Invoke(_test with { Words = text }, $"rule words {index}");
        _words.TextSubmitted += _ => _words.ReleaseFocus();
        _words.FocusExited += () => Settled?.Invoke();
        _remove.CustomMinimumSize = new Vector2(30, 30);
        _remove.SizeFlagsVertical = SizeFlags.ShrinkCenter;
        _remove.Pressed += () => Removed?.Invoke();
        this.Gap(6).With(new HBoxContainer().Gap(6).With(_where.Grow(), _sense.Grow(), _remove), _words);
    }

    /// <summary>The condition as it is wanted, and what kind of typing it belongs to.</summary>
    public event Action<RuleTest, string?>? Changed;

    public event Action? Settled;

    public event Action? Removed;

    public void Write() => _words.GrabFocus();

    public void Show(string rule, RuleTest test, bool isOnly, bool forLights)
    {
        // Typing goes on where the caret is; only another rule or an undo changes the text.
        if (_words.Text != test.Words && (!_words.HasFocus() || _shown != rule || !_words.IsEditing()))
        {
            _words.Text = test.Words;
        }

        var (words, kinds) = forLights ? ("key, rim", "spot, panel") : ("teapot, kettle", "3D, image");
        (_test, _shown) = (test, rule);
        _words.PlaceholderText = test.Where == RuleField.Kind ? kinds : words;
        _where.Show(Fields, test.Where.ToString(), string.Empty);
        _sense.Show(Senses, test.IsNot ? "not" : "is", string.Empty);
        _remove.Visible = !isOnly;
    }
}
