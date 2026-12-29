using Godot;
using Pixapillars.Tracking;
using Pixapillars.Ui;

namespace Pixapillars.App;

/// <summary>What each status is called and looks like. It has a shape as well as a color.</summary>
public static class ProgressLook
{
    public static IReadOnlyList<Progress> All { get; } = [Progress.ToDo, Progress.InProgress, Progress.Review, Progress.Approved];

    public static string Name(this Progress progress) => progress switch
    {
        Progress.InProgress => "In progress",
        Progress.Review => "Needs review",
        Progress.Approved => "Approved",
        _ => "To do",
    };

    public static string Icon(this Progress progress) => progress switch
    {
        Progress.InProgress => "progress-doing",
        Progress.Review => "progress-review",
        Progress.Approved => "progress-approved",
        _ => "progress-todo",
    };

    public static Color Color(this Progress progress) => progress switch
    {
        Progress.InProgress => Palette.Working,
        Progress.Review => Palette.Looking,
        Progress.Approved => Palette.Leaf,
        _ => Palette.Muted,
    };
}

/// <summary>Shows a status and lets the user choose another one.</summary>
public sealed partial class ProgressButton : Button
{
    private const float ListWidth = 210;
    private readonly PopoverLayer _popovers;
    private readonly StyleBoxFlat _box;
    private readonly bool _isOnPicture;
    private Progress _progress;
    private bool _hasChanged;
    private float _hover;

    /// <param name="popovers">Where the list opens.</param>
    /// <param name="isOnPicture">Whether it lies on a picture and has to stand out from it.</param>
    public ProgressButton(PopoverLayer popovers, bool isOnPicture = false)
    {
        (_popovers, _isOnPicture) = (popovers, isOnPicture);
        _box = Boxes.Round(Palette.Raised, isOnPicture ? 7 : 9);
        MouseDefaultCursorShape = CursorShape.PointingHand;
        Pressed += Open;
        Show(Progress.ToDo, false);
    }

    public event Action<Progress>? Chosen;

    /// <summary>The list opens. What it is about may be shown elsewhere by the time something is chosen.</summary>
    public event Action? Opening;

    private string Label => _hasChanged ? "Changed since approved" : _progress.Name();

    private float TextLeft => _isOnPicture ? 25 : 34;

    private int FontSize => _isOnPicture ? 13 : 14;

    public void Show(Progress progress, bool hasChanged, bool canChange = true)
    {
        (_progress, _hasChanged, Disabled) = (progress, hasChanged, !canChange);
        AccessibilityName = $"Status: {Label}";
        TooltipText = hasChanged ? "It was approved and is different now. Undo the change to have the approval back." : canChange ? "Change the status" : string.Empty;
        CustomMinimumSize = new Vector2(MathF.Ceiling(Fonts.Medium.GetStringSize(Label, fontSize: FontSize).X) + TextLeft + (_isOnPicture ? 10 : 14), _isOnPicture ? 26 : 36);
        if (_isOnPicture)
        {
            Size = CustomMinimumSize;
        }

        QueueRedraw();
    }

    public override void _Process(double delta)
    {
        var next = Motion.Approach(_hover, !Disabled && IsHovered() ? 1 : 0, delta, Motion.Quick);
        if (next != _hover)
        {
            _hover = next;
            QueueRedraw();
        }
    }

    public override void _Notification(int what)
    {
        if (what == NotificationFocusEnter || what == NotificationFocusExit)
        {
            QueueRedraw();
        }
    }

    public override void _Draw()
    {
        _box.BgColor = _isOnPicture ? new Color("1c1c1c").Lerp(Palette.Lifted, _hover) with { A = 0.88f } : Palette.Raised.Lerp(Palette.Lifted, _hover);
        DrawStyleBox(_box, new Rect2(Vector2.Zero, Size));
        this.DrawIcon(_progress.Icon(), new Vector2(_isOnPicture ? 13 : 18, Size.Y / 2), _isOnPicture ? 17 : 19, _progress.Color());
        this.DrawText(Label, TextLeft, Size.X - TextLeft - 4, Fonts.Medium, FontSize, Palette.Text);
        this.DrawFocusRing(HasFocus(true) ? 1 : 0, _isOnPicture ? 7 : 9);
    }

    private void Open()
    {
        Opening?.Invoke();
        var list = new VBoxContainer().Gap(1);
        MenuRow? current = null;
        foreach (var progress in ProgressLook.All)
        {
            var isCurrent = progress == _progress && !_hasChanged;
            var row = new MenuRow(new Choice(progress.Name(), progress.Name()), isCurrent, progress.Icon()) { IconColor = progress.Color() };
            row.Pressed += () =>
            {
                _popovers.Close();
                Chosen?.Invoke(progress);
            };
            list.AddChild(row);
            current = isCurrent ? row : current;
        }

        _popovers.Open(this, list, current, ListWidth);
    }
}
