using Godot;
using Pixapillars.Ui;

namespace Pixapillars.App;

/// <summary>Says at the bottom how far the work on a USD file is, or offers to install OpenUSD.</summary>
public sealed partial class UsdCard : MarginContainer
{
    private const float CardWidth = 460;
    private readonly UsdDesk _usd;
    private readonly Label _title = Layouts.Text(string.Empty, 15, font: Fonts.Strong);
    private readonly Label _detail = Layouts.Paragraph(string.Empty, 13);
    private readonly Bar _bar = new() { CustomMinimumSize = new Vector2(0, 4) };
    private readonly UiButton _get = new("Get OpenUSD", null, ButtonKind.Primary);
    private readonly UiButton _stop = new("Stop");

    public UsdCard(UsdDesk usd)
    {
        _usd = usd;
        Visible = false;
        MouseFilter = MouseFilterEnum.Ignore;
        AddThemeConstantOverride("margin_bottom", 28);
        var card = new PanelContainer { CustomMinimumSize = new Vector2(CardWidth, 0), SizeFlagsHorizontal = SizeFlags.ShrinkCenter, SizeFlagsVertical = SizeFlags.ShrinkEnd };
        card.AddThemeStyleboxOverride("panel", Boxes.Round(Palette.Raised, 12, 18, 14));
        _title.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        card.AddChild(new VBoxContainer().Gap(8).With(new HBoxContainer().Gap(8).With(_title.Grow(), _get, _stop), _detail, _bar));
        AddChild(card);
        _stop.Pressed += usd.Stop;
        _get.Pressed += () => _ = usd.InstallAsync();
        usd.Changed += Refresh;
    }

    private void Refresh()
    {
        var waits = _usd.Step is null && _usd.Waiting is not null;
        Visible = _usd.Step is not null || waits;
        if (_usd.Step is { } step)
        {
            (_title.Text, _detail.Text) = (step.Title, step.Detail);
            _detail.AutowrapMode = TextServer.AutowrapMode.Off;
            _detail.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
            _bar.Part = step.Part;
        }
        else if (waits)
        {
            _title.Text = MaterialFiles.CanBe(_usd.Waiting!) ? "MaterialX files need OpenUSD" : "USD files need OpenUSD";
            _detail.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            _detail.Text = "It is free and made by Pixar and others. It is downloaded once, about 70 MB, into the folder of Pixapillars.";
        }

        (_bar.Visible, _get.Visible) = (!waits, waits);
        _stop.Show(waits ? "Not now" : "Stop", null, ButtonKind.Filled);
    }

    /// <summary>How much is done. It moves to and fro while that isn't known.</summary>
    private sealed partial class Bar : Control
    {
        private readonly StyleBoxFlat _back = Boxes.Round(Palette.Lifted, 2);
        private readonly StyleBoxFlat _front = Boxes.Round(Palette.Leaf, 2);
        private float _shown;
        private double _time;

        public float? Part { get; set; }

        public override void _Process(double delta)
        {
            if (!IsVisibleInTree())
            {
                (_shown, _time) = (0, 0);
                return;
            }

            _time += delta;
            _shown = Part is { } part ? Motion.Approach(_shown, part, delta, Motion.Quick) : 0;
            QueueRedraw();
        }

        public override void _Draw()
        {
            DrawStyleBox(_back, new Rect2(Vector2.Zero, Size));
            if (Part is not null)
            {
                DrawStyleBox(_front, new Rect2(0, 0, Math.Max(Size.Y, Size.X * _shown), Size.Y));
                return;
            }

            const float Length = 0.25f;
            var at = Motion.Reduced ? 0.5f : (float)(0.5 - (0.5 * Math.Cos(_time * 2)));
            DrawStyleBox(_front, new Rect2(Size.X * at * (1 - Length), 0, Size.X * Length, Size.Y));
        }
    }
}
