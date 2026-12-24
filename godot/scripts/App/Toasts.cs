using Godot;
using Pixapillars.Ui;

namespace Pixapillars.App;

/// <summary>Short messages at the bottom of the wall that leave on their own.</summary>
public partial class Toasts : Control
{
    private const int MaxShown = 3;
    private readonly List<Toast> _toasts = [];

    public Toasts() => MouseFilter = MouseFilterEnum.Ignore;

    /// <summary>Where messages are centred, set by the layout.</summary>
    public Rect2 Area { get; set; }

    public void Say(string message)
    {
        if (_toasts.LastOrDefault(toast => !toast.Leaving) is { } last && last.Message == message)
        {
            last.Renew();
            return;
        }

        var toast = new Toast(message);
        AddChild(toast);
        toast.ResetSize();
        _toasts.Add(toast);
        foreach (var old in _toasts.Where(item => !item.Leaving).SkipLast(MaxShown))
        {
            old.Leaving = true;
        }

        Place(toast, 0, atOnce: true);
    }

    public override void _Process(double delta)
    {
        var offset = 0f;
        for (var index = _toasts.Count - 1; index >= 0; index--)
        {
            var toast = _toasts[index];
            if (toast.Gone)
            {
                _toasts.RemoveAt(index);
                toast.QueueFree();
                continue;
            }

            Place(toast, offset, atOnce: false);
            if (!toast.Leaving)
            {
                offset += toast.Size.Y + 8;
            }
        }
    }

    private void Place(Toast toast, float offset, bool atOnce)
    {
        var x = Area.GetCenter().X - (toast.Size.X / 2);
        toast.MoveTo(new Vector2(x, Area.End.Y - 24 - toast.Size.Y - offset), atOnce);
    }

    private sealed partial class Toast : PanelContainer
    {
        private float _shown;
        private double _age;
        private double _life;
        private Vector2 _target;

        public Toast(string message)
        {
            Message = message;
            Modulate = Colors.Transparent;
            MouseFilter = MouseFilterEnum.Ignore;
            AccessibilityLive = DisplayServer.AccessibilityLiveMode.Polite;
            var box = Boxes.Round(new Color("111111"), 10, 16, 11);
            box.ShadowColor = new Color(0, 0, 0, 0.35f);
            box.ShadowSize = 12;
            box.ShadowOffset = new Vector2(0, 4);
            AddThemeStyleboxOverride("panel", box);
            var label = Layouts.Paragraph(message, 14, Palette.Text);
            var width = Fonts.Regular.GetStringSize(message, fontSize: 14).X;
            label.CustomMinimumSize = new Vector2(Math.Min(460, width + 4), 0);
            AddChild(label);

            // Longer messages stay long enough to read.
            _life = Math.Clamp(2.5 + (message.Length * 0.05), 3.5, 10);
        }

        public string Message { get; }

        public bool Leaving { get; set; }

        public bool Gone => Leaving && _shown <= 0;

        public void Renew() => _age = 0;

        public void MoveTo(Vector2 target, bool atOnce)
        {
            _target = target;
            if (atOnce)
            {
                Position = target + new Vector2(0, 14);
            }
        }

        public override void _Process(double delta)
        {
            _age += delta;
            Leaving |= _age > _life;
            _shown = Motion.Approach(_shown, Leaving ? 0 : 1, delta, Motion.Smooth);
            Modulate = new Color(1, 1, 1, _shown);
            var place = Motion.Approach(new Rect2(Position, Vector2.Zero), new Rect2(_target, Vector2.Zero), delta, Motion.Smooth);
            Position = place.Position;
        }
    }
}
