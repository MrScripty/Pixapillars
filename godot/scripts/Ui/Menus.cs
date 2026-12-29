using Godot;

namespace Pixapillars.Ui;

/// <summary>One line of a floating list.</summary>
public partial class MenuRow : Button
{
    private readonly StyleBoxFlat _box = Boxes.Round(Colors.Transparent, 7);
    private readonly Choice _choice;
    private readonly bool _isCurrent;
    private readonly string? _icon;
    private float _hover;

    /// <summary>For an icon that means something by its color.</summary>
    public Color? IconColor { get; init; }

    public MenuRow(Choice choice, bool isCurrent = false, string? icon = null)
    {
        _choice = choice;
        _isCurrent = isCurrent;
        _icon = icon;
        Disabled = !choice.Enabled;
        FocusMode = choice.Enabled ? FocusModeEnum.All : FocusModeEnum.Accessibility;
        AccessibilityName = choice.Detail is null ? choice.Label : $"{choice.Label}, {choice.Detail}";
        CustomMinimumSize = new Vector2(0, choice.Detail is null ? 34 : 50);
        MouseDefaultCursorShape = choice.Enabled ? CursorShape.PointingHand : CursorShape.Arrow;
    }

    public override void _Process(double delta)
    {
        var next = Motion.Approach(_hover, !Disabled && (IsHovered() || HasFocus()) ? 1 : 0, delta, Motion.Quick * 1.4f);
        if (next != _hover)
        {
            _hover = next;
            QueueRedraw();
        }
    }

    public override void _Draw()
    {
        _box.BgColor = Palette.Lifted.Lightened(0.05f) with { A = _hover };
        DrawStyleBox(_box, new Rect2(Vector2.Zero, Size));
        var color = Disabled ? Palette.Faint : Palette.Text;
        var left = _icon is null ? 10 : 36;
        var width = Size.X - left - 32;
        if (_icon is not null)
        {
            this.DrawIcon(_icon, new Vector2(20, Size.Y / 2), 18, Disabled ? Palette.Faint : IconColor ?? Palette.Muted);
        }

        if (_choice.Detail is null)
        {
            this.DrawText(_choice.Label, left, width, Fonts.Regular, 14, color);
        }
        else
        {
            this.DrawText(_choice.Label, left, width, Fonts.Medium, 14, color, 17);
            this.DrawText(_choice.Detail, left, width, Fonts.Regular, 12, Disabled ? Palette.Faint : Palette.Muted, 35);
        }

        if (_isCurrent)
        {
            this.DrawIcon("check", new Vector2(Size.X - 18, Size.Y / 2), 18, Palette.Text);
        }
    }
}

/// <summary>Asks for one or two names in a floating panel. Enter moves on and then answers.</summary>
public partial class NameForm : VBoxContainer
{
    private readonly LineEdit[] _fields;
    private readonly Label _problem = Layouts.Paragraph(string.Empty, 13, Palette.Danger);
    private readonly Func<string[], Task<string?>> _answer;

    /// <summary>The answer returns what is wrong with the names, or null when it took them.</summary>
    public NameForm(string action, int longest, Func<string[], Task<string?>> answer, params (string Label, string Text, string Example)[] fields)
    {
        _answer = answer;
        this.Gap(8);
        _fields = fields.Select(field => new LineEdit
        {
            Text = field.Text,
            PlaceholderText = field.Example,
            AccessibilityName = field.Label,
            MaxLength = longest,
            SelectAllOnFocus = true,
            KeepEditingOnTextSubmit = true,
            CustomMinimumSize = new Vector2(0, 36),
        }).ToArray();
        for (var index = 0; index < fields.Length; index++)
        {
            var next = index + 1;
            _fields[index].AddThemeStyleboxOverride("normal", Boxes.Round(Palette.Panel, 9, 12, 7));
            _fields[index].TextSubmitted += _ =>
            {
                if (next < _fields.Length)
                {
                    _fields[next].GrabFocus(true);
                }
                else
                {
                    Submit();
                }
            };
            this.With(Layouts.Text(fields[index].Label, 13, Palette.Muted), _fields[index]);
        }

        var button = new UiButton(action, null, ButtonKind.Primary);
        button.Pressed += Submit;
        _problem.Visible = false;
        this.With(_problem, button);
    }

    /// <summary>The first field that still needs a name, or the last one.</summary>
    public Control First => _fields.FirstOrDefault(field => field.Text.Length == 0) ?? _fields[^1];

    private async void Submit()
    {
        var problem = _fields.FirstOrDefault(field => field.Text.Trim().Length == 0) is { } empty
            ? $"Enter a name for the {empty.AccessibilityName.ToLowerInvariant()}."
            : await _answer(_fields.Select(field => field.Text.Trim()).ToArray());
        if (problem is not null && IsInstanceValid(this) && IsInsideTree())
        {
            _problem.Text = problem;
            _problem.Visible = true;
        }
    }
}
