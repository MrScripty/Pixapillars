using Godot;
using Pixapillars.Pumas;
using Pixapillars.Ui;

namespace Pixapillars.App;

/// <summary>What an empty wall or group says: what is missing and the button that fixes it.</summary>
public partial class WallGuide : CenterContainer
{
    private static readonly string[] Examples =
    [
        "A glass greenhouse on a cliff at dawn, mist rolling through tropical plants, cinematic light",
        "Risograph poster of a night train crossing a desert, three inks, visible grain",
        "Close-up portrait of an old lighthouse keeper, soft window light, 85mm film photo",
    ];

    private readonly Studio _studio;
    private readonly VBoxContainer _box = new VBoxContainer().Gap(14);
    private readonly Mark _mark = new();
    private readonly Label _title = Layouts.Text(string.Empty, 24, null, Fonts.Strong);
    private readonly Label _body = Layouts.Paragraph(string.Empty, 15);
    private readonly VBoxContainer _actions = new VBoxContainer().Gap(8);
    private (Situation, string?, string?, int) _shown;

    public WallGuide(Studio studio)
    {
        _studio = studio;
        MouseFilter = MouseFilterEnum.Ignore;
        _box.CustomMinimumSize = new Vector2(440, 0);
        AddChild(_box.With(_mark, _title, _body, Layouts.Pad(_actions, 0, 6, 0, 0)));
        studio.Changed += Refresh;
        studio.WallChanged += Refresh;
    }

    /// <summary>The user picked an example prompt.</summary>
    public event Action? PromptChosen;

    private enum Situation
    {
        None,
        Searching,
        NotFound,
        NoModel,
        Loading,
        Ready,
        EmptyGroup,
        NoFavorites,
        NoMatches,
    }

    private void Refresh()
    {
        var situation = Current();
        Visible = situation != Situation.None;
        _mark.Moving = Visible && situation is Situation.Searching or Situation.Loading;
        var detail = situation switch
        {
            Situation.NotFound => _studio.Pumas.Problem,
            Situation.Loading => _studio.Models.Loading,
            Situation.NoModel => _studio.Models.Problem(ModelJob.Pictures),
            _ => null,
        };
        var state = (situation, detail ?? (situation == Situation.EmptyGroup ? _studio.Open!.Title : null), _studio.Pumas.ChosenAddress, _studio.Models.Installed(ModelJob.Pictures).Count());
        if (state == _shown)
        {
            return;
        }

        // Typing an address must survive the regular checks in the background.
        _shown = state;
        foreach (var child in _actions.GetChildren())
        {
            _actions.RemoveChild(child);
            child.QueueFree();
        }

        switch (situation)
        {
            case Situation.Searching:
                Say("Looking for Pumas Library", "Pixapillars uses the image models that Pumas runs on this computer.");
                break;
            case Situation.NotFound:
                ShowNotFound(detail);
                break;
            case Situation.Loading:
                Say(detail!, "Large models can take a minute or two.");
                break;
            case Situation.NoModel:
                ShowModels(detail);
                break;
            case Situation.NoFavorites:
                Say("No favorites here yet", "Point at an image and choose the heart to keep track of it.");
                break;
            case Situation.NoMatches:
                Say("No images match", "Nothing here fits everything you chose.");
                var all = new UiButton("Show all images");
                all.Pressed += _studio.Sorting.ShowAll;
                _actions.AddChild(all);
                break;
            case Situation.EmptyGroup:
                Say(
                    _studio.Open is Library.Project ? "This project is empty" : "This group is empty",
                    "Open a wall, select the images you want with the circle in their corner, then choose Add to group.");
                break;
            case Situation.Ready:
                Say("What should fill this wall?", "Describe an image and start. New images keep coming until you stop.");
                foreach (var example in Examples)
                {
                    _actions.AddChild(new ExampleButton(example, () =>
                    {
                        _studio.ChangePreferences(preferences => preferences with { Prompt = example });
                        PromptChosen?.Invoke();
                    }));
                }

                break;
        }
    }

    private Situation Current()
    {
        var open = _studio.Open;
        var sorting = _studio.Sorting;
        if (open?.Images is { Count: > 0 } images)
        {
            // While a search is worked out there is nothing to say yet.
            return sorting.Shown.Count > 0 || sorting.Search is not null ? Situation.None
                : sorting.FavoritesOnly && !images.Any(image => image.Favorite) ? Situation.NoFavorites
                : Situation.NoMatches;
        }

        if (_studio.Run is { } run && run.Set == open)
        {
            return Situation.None;
        }

        if (open is Library.PictureGroup or Library.Project)
        {
            return Situation.EmptyGroup;
        }

        return _studio.Pumas.State switch
        {
            ConnectionState.Searching => Situation.Searching,
            ConnectionState.NotFound => Situation.NotFound,
            _ when _studio.Models.LoadingFor == ModelJob.Pictures => Situation.Loading,
            _ when _studio.Model is null => Situation.NoModel,
            _ => Situation.Ready,
        };
    }

    private void Say(string title, string body)
    {
        _title.Text = title;
        _body.Text = body;
    }

    private void ShowNotFound(string? problem)
    {
        var chosen = _studio.Pumas.ChosenAddress;
        Say(
            chosen is null ? "Pumas Library isn't running" : $"Nothing usable at {chosen}",
            chosen is null
                ? "Open it and Pixapillars connects by itself."
                : $"{problem} Check the address, or let Pixapillars find Pumas by itself.");
        var row = new HBoxContainer().Gap(8);
        if (PumasLocator.DesktopApp is { } app && chosen is null)
        {
            var open = new UiButton("Open Pumas Library", null, ButtonKind.Primary);
            open.Pressed += () =>
            {
                if (OS.CreateProcess(app, []) < 0)
                {
                    _body.Text = "Pumas Library couldn't be opened from here. Open it from your applications menu.";
                }

                open.Disabled = true;
                open.Show("Opening Pumas Library", null, ButtonKind.Primary);
            };
            row.AddChild(open);
        }

        var again = new UiButton(chosen is null ? "Check again" : "Find automatically");
        again.Pressed += () => Connect(null);
        row.AddChild(again);

        var address = new LineEdit
        {
            PlaceholderText = "Or enter its address, like 127.0.0.1:8080",
            Text = chosen ?? string.Empty,
            CustomMinimumSize = new Vector2(0, 36),
            AccessibilityName = "Pumas address",
        }.Grow();
        address.TextSubmitted += Connect;
        var connect = new UiButton("Connect");
        connect.Pressed += () => Connect(address.Text);
        _actions.With(row, Layouts.Pad(new HBoxContainer().Gap(8).With(address, connect), 0, 10, 0, 0));
    }

    private void ShowModels(string? problem)
    {
        var installed = _studio.Models.Installed(ModelJob.Pictures).ToArray();
        if (installed.Length == 0)
        {
            Say("No image model is loaded", "Load a text-to-image model in Pumas Library, such as FLUX.3. It appears here as soon as it is ready.");
            return;
        }

        Say(
            problem is null ? "Load a model to begin" : "The model didn't load",
            problem ?? "These text-to-image models are installed in Pumas. Loading one puts it in graphics memory.");
        foreach (var model in installed.Take(4))
        {
            var button = new UiButton($"Load {model.DisplayName}", null, model == installed[0] ? ButtonKind.Primary : ButtonKind.Filled, 40)
            {
                TooltipText = model.NeedsFlux3Setup
                    ? "Also registers the text encoder and VAE that FLUX.3 needs in your Pumas library"
                    : string.Empty,
            };
            button.Pressed += () => _ = _studio.Models.LoadAsync(model);
            _actions.AddChild(button);
        }

        if (installed.Length > 4)
        {
            _actions.AddChild(Layouts.Paragraph($"{installed.Length - 4} more are in the model list on the left.", 13));
        }
    }

    private void Connect(string? address)
    {
        var chosen = string.IsNullOrWhiteSpace(address) ? null : address.Trim();
        _studio.ChangePreferences(preferences => preferences with { PumasAddress = chosen });
        _studio.Pumas.Retry(chosen);
    }

    private sealed partial class Mark : Control
    {
        private double _clock = 0.35;

        public Mark()
        {
            CustomMinimumSize = new Vector2(0, 40);
            MouseFilter = MouseFilterEnum.Ignore;
        }

        public bool Moving { get; set; }

        public override void _Process(double delta)
        {
            if (Moving && !Motion.Reduced && IsVisibleInTree())
            {
                _clock += delta;
                QueueRedraw();
            }
        }

        public override void _Draw() => Caterpillar.Body(this, new Vector2(0, 18), (float)_clock, 2);
    }

    /// <summary>An example prompt, shown in full and used when pressed.</summary>
    private sealed partial class ExampleButton : Button
    {
        private readonly StyleBoxFlat _box = Boxes.Round(Palette.Panel, 10);
        private float _hover;
        private float _focus;

        public ExampleButton(string example, Action choose)
        {
            AccessibilityName = $"Use example: {example}";
            MouseDefaultCursorShape = CursorShape.PointingHand;
            CustomMinimumSize = new Vector2(440, 62);
            var label = Layouts.Paragraph(example, 14, Palette.Text);
            label.MouseFilter = MouseFilterEnum.Ignore;
            var margin = Layouts.Pad(label, 14, 8, 14, 8);
            margin.MouseFilter = MouseFilterEnum.Ignore;
            AddChild(margin.Fill());
            Pressed += choose;
        }

        public override void _Process(double delta)
        {
            var before = (_hover, _focus);
            _hover = Motion.Approach(_hover, IsHovered() ? 1 : 0, delta, Motion.Quick);
            _focus = Motion.Approach(_focus, HasFocus(true) ? 1 : 0, delta, Motion.Quick);
            if (before != (_hover, _focus))
            {
                QueueRedraw();
            }
        }

        public override void _Draw()
        {
            _box.BgColor = Palette.Panel.Lerp(Palette.Raised, _hover);
            DrawStyleBox(_box, new Rect2(Vector2.Zero, Size));
            this.DrawFocusRing(_focus, 10);
        }
    }
}
