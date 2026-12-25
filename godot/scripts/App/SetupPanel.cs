using Godot;
using Pixapillars.Generation;
using Pixapillars.Library;
using Pixapillars.Pumas;
using Pixapillars.Ui;

namespace Pixapillars.App;

/// <summary>Everything that decides what is made: images or 3D models, from what, and with which model and settings.</summary>
public partial class SetupPanel : VBoxContainer
{
    private const string Automatic = "";
    private static readonly int?[] Limits = [null, 10, 50, 100, 500];
    private readonly Studio _studio;
    private readonly Segmented _making = new("Make", ("Images", null), ("3D models", null));
    private readonly Segmented _source = new(
        "Make them from", ("A prompt", "Make new images"), ("Images shown", "Work on the images of the open wall, group or project"));

    private readonly Label _sourceNote = Layouts.Paragraph(string.Empty);

    private readonly VBoxContainer _images = new VBoxContainer().Gap(20);
    private readonly ShapeSetup _shapes;
    private readonly VBoxContainer _promptGroup;
    private readonly TextEdit _prompt = PromptField("Prompt", "Describe the image", 132);
    private readonly TextEdit _change = PromptField("Change", "Make it out of rusty iron", 92);

    private readonly Label _promptProblem = Layouts.Paragraph(string.Empty, 13, Palette.Danger);
    private readonly VBoxContainer _settings = new VBoxContainer().Gap(20);
    private readonly VBoxContainer _sizeGroup;
    private readonly VBoxContainer _limitGroup;
    private readonly Segmented _shape;
    private readonly Segmented _size;
    private readonly NumberField _width = new("Width in pixels");
    private readonly NumberField _height = new("Height in pixels");
    private readonly ValueSlider _steps = new("Steps", "More steps refine the image and take longer.", 1, 60, 1, 0);
    private readonly ValueSlider _guidance = new("Guidance", "How strictly the image follows the prompt.", 0, 12, 0.1, 2);
    private readonly HBoxContainer _methods = new HBoxContainer().Gap(12);
    private readonly VBoxContainer _samplerGroup;
    private readonly VBoxContainer _schedulerGroup;
    private readonly Dropdown _sampler;
    private readonly Dropdown _scheduler;
    private readonly Segmented _seedMode = new("Seed", ("New each time", "A different random seed for every image"), ("Count up", "Start at a seed and add one per image"));
    private readonly HBoxContainer _seedRow = new();
    private readonly NumberField _seed = new("First seed", width: 128) { DragRange = (0, uint.MaxValue) };
    private readonly Segmented _limit = new(
        "How many",
        ("Until I stop", "Keep going until you stop"), ("10", null), ("50", null), ("100", null), ("500", null));

    public SetupPanel(Studio studio, PopoverLayer popovers)
    {
        _studio = studio;
        this.Gap(20);
        _sampler = new Dropdown(popovers, "Sampler");
        _scheduler = new Dropdown(popovers, "Scheduler");
        _shape = new Segmented("Shape", AspectRatio.Common.Select(ratio => (ratio.Name, (string?)null)).ToArray(), DrawShape);
        _size = new Segmented("Size", SizePreset.Common.Select(preset => (preset.Name, (string?)$"About {preset.Edge} × {preset.Edge} pixels")).ToArray());
        _samplerGroup = Group("Sampler", _sampler).Grow();
        _schedulerGroup = Group("Scheduler", _scheduler).Grow();
        _methods.With(_samplerGroup, _schedulerGroup);

        var swap = UiButton.OfIcon("swap", "Swap width and height");
        swap.Pressed += () => _studio.ChangeSettings(settings => settings with { Width = settings.Height, Height = settings.Width });
        var pixels = new HBoxContainer().Gap(8).With(
            Layouts.Text("Pixels", 14, Palette.Muted).Grow(),
            _width,
            Layouts.Text("×", 14, Palette.Muted),
            _height,
            swap);
        _seedRow.With(Layouts.Text("First seed", 14, Palette.Muted).Grow(), _seed);
        var reset = new UiButton("Reset to model defaults", null, ButtonKind.Quiet);
        reset.Pressed += studio.ResetSettings;

        _sizeGroup = Group("Shape and size", _shape, _size, pixels);
        _limitGroup = Group("How many", _limit);
        _settings.With(
            _sizeGroup,
            _limitGroup,
            _steps,
            _guidance,
            _methods,
            Group("Seed", _seedMode, _seedRow),
            reset);
        _images.With(Group("Prompt to image", new ModelPicker(studio, popovers, ModelJob.Pictures, "Prompt to image")), _settings);
        _shapes = new ShapeSetup(studio, popovers);
        _promptGroup = new VBoxContainer().Gap(8).With(_prompt, _change, _promptProblem);
        this.With(Group("Make", _making), Group("From", _source), _sourceNote, _promptGroup, _shapes, _images);

        _prompt.TextChanged += () => _studio.ChangePreferences(preferences => preferences with { Prompt = _prompt.Text });
        _change.TextChanged += () => _studio.ChangePreferences(preferences => preferences with { ChangePrompt = _change.Text });
        _prompt.GuiInput += @event => SkipTabs(_prompt, @event);
        _change.GuiInput += @event => SkipTabs(_change, @event);
        _making.Chosen += index => _studio.ChangePreferences(preferences => preferences with { Making = (MakeMode)index });
        _source.Chosen += index => _studio.ChangePreferences(preferences => preferences.Making == MakeMode.Shapes
            ? preferences with { ShapesFromWall = index == 1 }
            : preferences with { ChangesShown = index == 1 });
        _shape.Chosen += index => ChangeSize(AspectRatio.Common[index], null);
        _size.Chosen += index => ChangeSize(null, SizePreset.Common[index]);
        _width.Entered += value => _studio.ChangeSettings(settings => settings with { Width = ToInt(value) });
        _height.Entered += value => _studio.ChangeSettings(settings => settings with { Height = ToInt(value) });
        _steps.Changed += value => _studio.ChangeSettings(settings => settings with { Steps = ToInt(value) });
        _guidance.Changed += value => _studio.ChangeSettings(settings => settings with { Guidance = Math.Round(value, 2) });
        _sampler.Chosen += value => _studio.ChangeSettings(settings => settings with { Sampler = Chosen(value) });
        _scheduler.Chosen += value => _studio.ChangeSettings(settings => settings with { Scheduler = Chosen(value) });
        _seedMode.Chosen += index => _studio.ChangePreferences(preferences => preferences with { SeedMode = (SeedMode)index });
        _seed.Entered += value => _studio.ChangePreferences(preferences => preferences with { FirstSeed = (uint)Math.Clamp(value, 0, uint.MaxValue) });
        _limit.Chosen += index => _studio.ChangePreferences(preferences => preferences with { Limit = Limits[index] });
        studio.Changed += Refresh;
    }

    public void FocusPrompt() => _prompt.GrabFocus();

    /// <summary>Gets ready to change the selected or shown images: the user only has to say how.</summary>
    public void AskForChange()
    {
        _studio.ChangePreferences(preferences => preferences with { Making = MakeMode.Pictures, ChangesShown = true });
        _change.GrabFocus();
    }

    /// <summary>Lists a setting's values, in words where this app knows them. Without a declared default the runtime chooses, and that stays a choice.</summary>
    public static void Show(Dropdown dropdown, ChoiceOption? option, string? value, Func<string, string?>? words = null)
    {
        Choice[] choices = option is null
            ? []
            : (option.Default is null ? [new Choice(Automatic, "Automatic")] : Array.Empty<Choice>())
                .Concat(option.Values.Select(item => new Choice(item, words?.Invoke(item) ?? (item == "auto" ? "Automatic" : item))))
                .ToArray();
        dropdown.Show(choices, value ?? Automatic, "Automatic");
    }

    /// <summary>The setting a chosen entry stands for; null leaves it to the runtime.</summary>
    public static string? Chosen(string value) => value == Automatic ? null : value;

    public static VBoxContainer Group(string title, params Control[] children)
    {
        var group = new VBoxContainer().Gap(8);
        group.AddChild(Layouts.Text(title, 14, Palette.Muted));
        return group.With(children);
    }

    public static TextEdit PromptField(string meaning, string placeholder, float height) => new()
    {
        PlaceholderText = placeholder,
        WrapMode = TextEdit.LineWrappingMode.Boundary,
        ScrollFitContentHeight = true,
        ContextMenuEnabled = true,
        CustomMinimumSize = new Vector2(0, height),
        AccessibilityName = meaning,
    };

    private static int ToInt(double value) => (int)Math.Clamp(Math.Round(value), int.MinValue, int.MaxValue);

    private static void DrawShape(Control control, int index, Color color)
    {
        var ratio = AspectRatio.Common[index].Value;
        var size = new Vector2((float)Math.Sqrt(ratio), (float)(1 / Math.Sqrt(ratio))) * 14;
        var box = Boxes.Outline(color, 2, 2);
        control.DrawStyleBox(box, new Rect2((new Vector2(control.Size.X, 32) - size) / 2, size));
    }

    /// <summary>Tab moves on to the next control instead of typing a tab.</summary>
    public static void SkipTabs(TextEdit field, InputEvent @event)
    {
        if (@event is InputEventKey { Pressed: true, Keycode: Key.Tab } key)
        {
            (key.ShiftPressed ? field.FindPrevValidFocus() : field.FindNextValidFocus())?.GrabFocus();
            field.AcceptEvent();
        }
    }

    private void ChangeSize(AspectRatio? aspect, SizePreset? preset)
    {
        if (_studio is not { Model: { } model, Settings: { } current })
        {
            return;
        }

        // A typed size matches no preset; keep the nearest one for the half that wasn't chosen.
        var (matchedAspect, matchedPreset) = ImageSize.Match(model, current.Width, current.Height);
        var ratio = (double)current.Width / current.Height;
        var edge = Math.Sqrt((double)current.Width * current.Height);
        aspect ??= matchedAspect ?? AspectRatio.Common.MinBy(item => Math.Abs(Math.Log(item.Value / ratio)))!;
        preset ??= matchedPreset ?? SizePreset.Common.MinBy(item => Math.Abs(item.Edge - edge))!;
        var (width, height) = ImageSize.For(model, aspect, preset);
        _studio.ChangeSettings(settings => settings with { Width = width, Height = height });
    }

    private void Refresh()
    {
        var preferences = _studio.Preferences;
        if (_prompt.Text != preferences.Prompt)
        {
            _prompt.Text = preferences.Prompt;
        }

        if (_change.Text != preferences.ChangePrompt)
        {
            _change.Text = preferences.ChangePrompt;
        }

        var makesShapes = preferences.Making == MakeMode.Shapes;
        var usesShown = _studio.UsesShown;
        var prompt = usesShown ? preferences.ChangePrompt : preferences.Prompt;
        var excess = _studio.Model?.MaxPromptCharacters is { } limit ? prompt.Trim().Length - limit : 0;
        _promptProblem.Visible = excess > 0;
        _promptProblem.Text = $"{excess:N0} characters too long for this model.";
        _making.Selected = (int)preferences.Making;
        _source.Selected = usesShown ? 1 : 0;
        _shapes.Visible = makesShapes;
        _sourceNote.Visible = usesShown;
        var which = _studio.Selection.IsActive ? "the selected images" : "the images shown";
        _sourceNote.Text = makesShapes
            ? $"Turns {which} into 3D models, one after another. Images that already have one are left out."
            : $"Makes a new version of {which}, one after another. The originals stay as they are.";
        _promptGroup.Visible = _images.Visible = !(makesShapes && usesShown);
        _prompt.Visible = !usesShown;
        _change.Visible = usesShown;
        _sizeGroup.Visible = _limitGroup.Visible = !usesShown;
        _seedMode.Selected = (int)preferences.SeedMode;
        _seedRow.Visible = preferences.SeedMode == SeedMode.Sequence;
        _seed.Value = preferences.FirstSeed;
        _limit.Selected = Array.IndexOf(Limits, preferences.Limit);

        // Settings are only shown once a model has said what it offers.
        _settings.Visible = _studio.Settings is not null;
        if (_studio is not { Settings: { } settings, Model: { } model })
        {
            return;
        }

        var (aspect, preset) = ImageSize.Match(model, settings.Width, settings.Height);
        _shape.Selected = aspect is null ? -1 : AspectRatio.Common.ToList().IndexOf(aspect);
        _size.Selected = preset is null ? -1 : SizePreset.Common.ToList().IndexOf(preset);
        _width.DragRange = (model.Width.Minimum, model.Width.Maximum);
        _height.DragRange = (model.Height.Minimum, model.Height.Maximum);
        _width.Value = settings.Width;
        _height.Value = settings.Height;
        _steps.Visible = settings.Steps is not null;
        _steps.Value = settings.Steps ?? 0;
        _guidance.Visible = settings.Guidance is not null;
        _guidance.Value = settings.Guidance ?? 0;
        _samplerGroup.Visible = model.Sampler is not null;
        _schedulerGroup.Visible = model.Scheduler is not null;
        _methods.Visible = model.Sampler is not null || model.Scheduler is not null;
        Show(_sampler, model.Sampler, settings.Sampler);
        Show(_scheduler, model.Scheduler, settings.Scheduler);
    }
}
