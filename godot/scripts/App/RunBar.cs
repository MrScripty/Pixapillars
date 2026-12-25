using Godot;
using Pixapillars.Crawl;
using Pixapillars.Library;
using Pixapillars.Pumas;
using Pixapillars.Ui;

namespace Pixapillars.App;

/// <summary>The one main action, always in the same place, and what it is doing.</summary>
public partial class RunBar : VBoxContainer
{
    private readonly Studio _studio;
    private readonly UiButton _button = new("Start", "play", ButtonKind.Primary, 48);
    private readonly Label _status = Layouts.Paragraph(string.Empty, 13);

    public RunBar(Studio studio)
    {
        _studio = studio;
        this.Gap(10);
        _status.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        _status.MaxLinesVisible = 4;
        _status.HorizontalAlignment = HorizontalAlignment.Center;
        _status.MouseFilter = MouseFilterEnum.Stop;
        _button.TooltipText = "Ctrl+Enter";
        _button.Pressed += Toggle;
        this.With(_status, _button);
        studio.Changed += Refresh;
    }

    public void Toggle()
    {
        if (_studio.Run is null)
        {
            _studio.Start();
        }
        else
        {
            _studio.Stop();
        }
    }

    private void Refresh()
    {
        var run = _studio.Run;
        var reason = _studio.CannotStart;
        if (run is null)
        {
            _button.Show("Start", "play", ButtonKind.Primary);
            _button.Disabled = reason is not null;
            _status.Text = _studio.RunProblem ?? reason ?? Estimate();
        }
        else
        {
            _button.Show(run.Stopping ? "Stopping" : "Stop", "stop", ButtonKind.Filled);
            _button.Disabled = run.Stopping;
            _status.Text = Describe(run);
        }

        _status.TooltipText = _status.Text;
        _status.AddThemeColorOverride("font_color", run is null && _studio.RunProblem is not null ? Palette.Danger : Palette.Muted);
    }

    private string Describe(ActiveRun run)
    {
        var made = run.Plan.Expected is { } expected
            ? $"{run.Made:N0} of {Words.Count(expected, run.Noun.One, run.Noun.Many)} made"
            : $"{run.Made:N0} made";
        if (run.WaitingFor is not null)
        {
            return $"{made}, waiting for Pumas";
        }

        if (IsChanged(run))
        {
            return $"{made}, changes apply to the next run";
        }

        // With both, each result takes as long as its image and its 3D model together, which isn't known yet.
        return run.EstimatedSeconds is { } seconds && (run.Plan.Pictures is null || run.Plan.Shapes is null)
            ? $"{made}, {Words.Duration(seconds)} each"
            : made;
    }

    /// <summary>Whether the panel asks for something else than the run is making.</summary>
    private bool IsChanged(ActiveRun run)
    {
        if (run.Plan is not { Sources: null, Pictures: { } pictures })
        {
            // Such a run is a finished list, often started from the viewer; the panel is about the next one.
            return false;
        }

        var preferences = _studio.Preferences;
        var shapes = preferences.Making == MakeMode.Shapes;
        return _studio.UsesShown
            || pictures.Prompt != preferences.Prompt.Trim()
            || run.Plan.Limit != preferences.Limit
            || pictures.SeedMode != preferences.SeedMode
            || (_studio.Model is { } model && model.Key != pictures.Model.Key)
            || (_studio.Settings is { } settings && settings != pictures.Settings)
            || shapes != run.Plan.Shapes is not null
            || (shapes && _studio.ShapeSettings is { } shapeSettings && shapeSettings != run.Plan.Shapes!.Settings);
    }

    private string Estimate()
    {
        var (one, many) = _studio.Preferences.Making == MakeMode.Shapes ? ("3D model", "3D models") : ("image", "images");
        if (_studio.UsesShown)
        {
            var from = _studio.Selection.IsActive ? "from the selection" : "from the images shown";
            return $"Makes {Words.Count(_studio.Sources.Count, one, many)} {from}";
        }

        return _studio.Preferences.Limit is { } limit ? $"Makes {Words.Count(limit, one, many)}" : $"Keeps making {many} until you stop";
    }
}

/// <summary>The app's name and whether Pumas is there.</summary>
public partial class Brand : HBoxContainer
{
    private readonly Studio _studio;
    private readonly Link _link = new();
    private readonly Mark _mark = new();

    public Brand(Studio studio)
    {
        _studio = studio;
        var settings = UiButton.OfIcon("settings", "Settings (Ctrl+,)");
        settings.Pressed += () => SettingsAsked?.Invoke();
        this.Gap(10).With(
            _mark,
            Layouts.Text("Pixapillars", 18, null, Fonts.Strong).Grow(),
            _link,
            settings);
        studio.Changed += Refresh;
    }

    public event Action? SettingsAsked;

    /// <summary>Whether the caterpillar has left the logo.</summary>
    public bool CaterpillarAway
    {
        get => _mark.Away;
        set => _mark.Away = value;
    }

    /// <summary>The middle of the caterpillar's last segment when it is in the logo.</summary>
    public Vector2 CaterpillarHome => _mark.GlobalPosition + new Vector2(4, 15);

    private void Refresh()
    {
        var pumas = _studio.Pumas;
        _link.Show(
            pumas.State,
            pumas.State switch
            {
                ConnectionState.Connected => "Pumas",
                ConnectionState.Searching => "Connecting",
                _ => "No Pumas",
            },
            pumas.State == ConnectionState.Connected
                ? $"Connected to version {pumas.Endpoint!.Version} at {pumas.Endpoint.BaseUri.Authority}\n{pumas.Endpoint.LibraryRoot}"
                : pumas.Problem ?? string.Empty);
    }

    /// <summary>The caterpillar's place. Only its track is there while it is out on the wall.</summary>
    private sealed partial class Mark : Control
    {
        private bool _away;

        public Mark()
        {
            CustomMinimumSize = new Vector2(58, 24);
            MouseFilter = MouseFilterEnum.Ignore;
        }

        public bool Away
        {
            get => _away;
            set
            {
                if (_away != value)
                {
                    _away = value;
                    QueueRedraw();
                }
            }
        }

        public override void _Draw()
        {
            if (!_away)
            {
                Caterpillar.Body(this, new Vector2(0, 11), Wanderer.RestClock, 1);
                return;
            }

            for (var x = 0; x < Size.X; x += 6)
            {
                DrawRect(new Rect2(x, 17, 3, 2), Palette.Text with { A = 0.2f });
            }
        }
    }

    private sealed partial class Link : Control
    {
        private ConnectionState _state;
        private string _text = string.Empty;

        public void Show(ConnectionState state, string text, string details)
        {
            (_state, _text, TooltipText, AccessibilityName) = (state, text, details, text);
            CustomMinimumSize = new Vector2(MathF.Ceiling(Fonts.Regular.GetStringSize(text, fontSize: 13).X) + 18, 24);
            QueueRedraw();
        }

        public override void _Draw()
        {
            var center = new Vector2(5, Size.Y / 2);
            if (_state == ConnectionState.Connected)
            {
                DrawCircle(center, 4, new Color("7fd99a"), filled: true, antialiased: true);
            }
            else
            {
                // A hollow dot, so the state doesn't depend on colour.
                DrawArc(center, 3.5f, 0, Mathf.Tau, 24, Palette.Muted, 1.5f, antialiased: true);
            }

            this.DrawText(_text, 14, Size.X - 13, Fonts.Regular, 13, Palette.Muted);
        }
    }
}
