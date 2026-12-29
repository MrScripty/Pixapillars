using Godot;
using Pixapillars.Pumas;
using Pixapillars.Ui;

namespace Pixapillars.App;

/// <summary>Which model does each job, what happens to new images, and where Pumas is.</summary>
public partial class SettingsSheet : Control
{
    private const float SheetWidth = 580;
    private readonly Studio _studio;
    private readonly PanelContainer _sheet = new();
    private readonly SwitchRow _labels = new("Label new images as they are made");
    private readonly SwitchRow _index = new("Make new images searchable as they are made", "Otherwise a wall is prepared when you first search it");
    private readonly Label _connection = Layouts.Paragraph(string.Empty, 13);
    private readonly LineEdit _address = new() { PlaceholderText = "127.0.0.1:8080", AccessibilityName = "Pumas address" };
    private readonly LineEdit _name = new() { PlaceholderText = "Me", AccessibilityName = "Your name", MaxLength = Tracking.Author.LongestName };
    private readonly SwitchRow _agents = new("Let agents work here", "Programs such as Claude Code can then read shots and notes, look at pictures, change scenes, keep versions and reply");
    private readonly Label _agentState = Layouts.Paragraph(string.Empty, 13);
    private readonly UiButton _copyClaude = new("Copy for Claude Code", "copy") { TooltipText = "Copies a command that adds Pixapillars to Claude Code. Paste it in a terminal" };
    private readonly UiButton _copyCommand = new("Copy command") { TooltipText = "Copies the command that other agents have to start as a local MCP server" };
    private readonly HBoxContainer _agentButtons = new HBoxContainer().Gap(8);
    private readonly UiButton _automatic = new("Find automatically");
    private float _shown;

    public SettingsSheet(Studio studio, PopoverLayer popovers)
    {
        _studio = studio;
        Visible = false;
        AccessibilityName = "Settings";
        var close = UiButton.OfIcon("close", "Close (Esc)");
        close.Pressed += Close;
        var connect = new UiButton("Connect");
        connect.Pressed += () => Connect(_address.Text);
        _address.TextSubmitted += Connect;
        _automatic.Pressed += () => Connect(null);
        _name.TextChanged += text => _studio.ChangePreferences(preferences => preferences with { AuthorName = text });
        _labels.Toggled += on => _studio.ChangePreferences(preferences => preferences with { LabelsNewPictures = on });
        _agents.Toggled += on => _studio.ChangePreferences(preferences => preferences with { LetsAgentsIn = on });
        _copyClaude.Pressed += () => Copy(_studio.Agents.ClaudeCommand);
        _copyCommand.Pressed += () => Copy(_studio.Agents.Command);
        _index.Toggled += on => _studio.ChangePreferences(preferences => preferences with { IndexesNewPictures = on });

        var models = new VBoxContainer().Gap(18).With(
            Model("Images", "Turns a prompt into an image", ModelJob.Pictures),
            Model("3D models", "Turns an image into a 3D model", ModelJob.Shapes),
            Model("Videos", "Turns the picture of a shot into a video", ModelJob.Videos),
            Model("Labels", "Answers questions about images", ModelJob.Labels),
            Model("Search", "Compares images with words and with each other", ModelJob.Search));
        var content = new VBoxContainer().Gap(30).With(
            Section("Models", models),
            Section("New images", new VBoxContainer().Gap(2).With(_labels, _index)),
            Section("You", new HBoxContainer().Gap(20).With(
                new VBoxContainer { CustomMinimumSize = new Vector2(200, 0) }.Gap(2).With(Layouts.Text("Your name", 14, null, Fonts.Medium), Layouts.Paragraph("Stands beside your versions and notes", 13)),
                _name.Grow())),
            Section("Agents", new VBoxContainer().Gap(10).With(_agents, _agentState, _agentButtons.With(_copyClaude, _copyCommand))),
            Section(
                "Pumas Library",
                new VBoxContainer().Gap(10).With(
                    _connection,
                    new HBoxContainer().Gap(8).With(_address.Grow(), connect, _automatic))));
        var scroll = new ScrollContainer { HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled, FollowFocus = true }.Grow(vertical: true);
        scroll.AddChild(Layouts.Pad(content, 28, 4, 28, 28).Grow());

        var box = Boxes.Round(Palette.Panel, 16);
        box.ShadowColor = new Color(0, 0, 0, 0.45f);
        box.ShadowSize = 28;
        _sheet.AddThemeStyleboxOverride("panel", box);
        _sheet.AddChild(new VBoxContainer().Gap(0).With(
            Layouts.Pad(new HBoxContainer().With(Layouts.Text("Settings", 20, null, Fonts.Strong).Grow(), close), 28, 20, 20, 14),
            scroll));
        AddChild(_sheet);
        Resized += Arrange;
        studio.Changed += Refresh;
        studio.Agents.Visited += Refresh;

        VBoxContainer Section(string title, Control body) => new VBoxContainer().Gap(12).With(Layouts.Text(title, 16, null, Fonts.Strong), body);

        HBoxContainer Model(string name, string purpose, ModelJob job)
        {
            var help = Layouts.Paragraph(purpose, 13);
            var words = new VBoxContainer { CustomMinimumSize = new Vector2(200, 0) }.Gap(2).With(Layouts.Text(name, 14, null, Fonts.Medium), help);
            return new HBoxContainer().Gap(20).With(words, new ModelPicker(studio, popovers, job, $"Model for {name.ToLowerInvariant()}").Grow());
        }
    }

    /// <summary>Raised when it opens and closes, so what is behind it can be switched off.</summary>
    public event Action<bool>? Toggled;

    public bool IsOpen { get; private set; }

    public void Open()
    {
        IsOpen = Visible = true;
        MouseFilter = MouseFilterEnum.Stop;
        _address.Text = _studio.Preferences.PumasAddress ?? string.Empty;
        _name.Text = _studio.Preferences.AuthorName;
        Refresh();
        Toggled?.Invoke(true);
        _sheet.FindNextValidFocus()?.GrabFocus(true);
    }

    public void Close()
    {
        if (IsOpen)
        {
            IsOpen = false;
            MouseFilter = MouseFilterEnum.Ignore;
            Toggled?.Invoke(false);
        }
    }

    public override void _Process(double delta)
    {
        if (!Visible)
        {
            return;
        }

        var next = Motion.Approach(_shown, IsOpen ? 1 : 0, delta, Motion.Quick);
        if (next != _shown)
        {
            _shown = next;
            _sheet.Modulate = new Color(1, 1, 1, _shown);
            var scale = Mathf.Lerp(0.98f, 1, _shown);
            _sheet.Scale = new Vector2(scale, scale);
            QueueRedraw();
        }

        Visible = IsOpen || _shown > 0;
    }

    public override void _Draw() => DrawRect(new Rect2(Vector2.Zero, Size), new Color(0, 0, 0, 0.55f * _shown));

    public override void _GuiInput(InputEvent @event)
    {
        if (@event is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left })
        {
            Close();
            AcceptEvent();
        }
    }

    public override void _UnhandledKeyInput(InputEvent @event)
    {
        if (IsOpen && @event.IsActionPressed("ui_cancel"))
        {
            Close();
            GetViewport().SetInputAsHandled();
        }
    }

    private void Arrange()
    {
        var size = new Vector2(Math.Min(SheetWidth, Size.X - 40), Math.Min(760, Size.Y - 48));
        _sheet.Size = size;
        _sheet.Position = ((Size - size) / 2).Round();
        _sheet.PivotOffset = size / 2;
    }

    private void Copy(string command)
    {
        DisplayServer.ClipboardSet(command);
        _studio.Say("Copied. Paste it in a terminal or in the settings of your agent.");
    }

    private void Refresh()
    {
        if (!IsOpen)
        {
            return;
        }

        var pumas = _studio.Pumas;
        _labels.SetPressedNoSignal(_studio.Preferences.LabelsNewPictures);
        _index.SetPressedNoSignal(_studio.Preferences.IndexesNewPictures);
        var agents = _studio.Agents;
        _agents.SetPressedNoSignal(_studio.Preferences.LetsAgentsIn);
        _agentButtons.Visible = agents.IsOpen;
        _agentState.Text = !_studio.Preferences.LetsAgentsIn ? "They can't approve shots or resolve notes, and what is approved can't be changed by them. Only programs on this computer that run as you can connect."
            : agents.Problem
            ?? (agents.Last is var (client, at) ? $"{client} was here last, at {at:t}." : "Nobody was here since Pixapillars was opened. Add it to your agent as a local MCP server with one of these commands.");
        _automatic.Visible = pumas.ChosenAddress is not null;
        _connection.Text = pumas.State switch
        {
            ConnectionState.Connected => $"Connected to version {pumas.Endpoint!.Version} at {pumas.Endpoint.BaseUri.Authority}. "
                + "Enter an address only if Pixapillars should use another one.",
            ConnectionState.Searching => "Looking for Pumas Library.",
            _ => pumas.Problem ?? "Pumas Library isn't running.",
        };
    }

    private void Connect(string? address)
    {
        var chosen = string.IsNullOrWhiteSpace(address) ? null : address.Trim();
        _address.Text = chosen ?? string.Empty;
        _studio.ChangePreferences(preferences => preferences with { PumasAddress = chosen });
        _studio.Pumas.Retry(chosen);
    }
}
