using Godot;
using Pixapillars.Scenes;
using Pixapillars.Tracking;
using Pixapillars.Ui;

namespace Pixapillars.App;

/// <summary>All shots of a scene as pictures in their order, with what happens in them.</summary>
public sealed partial class BoardView : PanelContainer
{
    private const string AnyStatus = "any";
    private const string Empty = "The board shows the shots of this scene. Add one for each picture of the story: a view of the scene, an image, a video, or a drawing on paper.\n\nYou can also drop images and videos here.";
    private static readonly float[] Widths = [190, 270, 400];
    private readonly Studio _studio;
    private readonly SceneDesk _desk;
    private readonly ShotPictures _pictures;
    private readonly HFlowContainer _cards = new();
    private readonly Label _total = Layouts.Text(string.Empty, 14, Palette.Muted);
    private readonly Label _empty = Layouts.Paragraph(string.Empty, 15);

    private readonly PopoverLayer _popovers;
    private readonly Dropdown _status;
    private readonly Segmented _size = new("Size of the pictures", ("Small", null), ("Medium", null), ("Large", null));
    private string[] _shown = [];
    private string _filter = AnyStatus;
    private float _width;

    public BoardView(Studio studio, ShotPictures pictures, PopoverLayer popovers)
    {
        (_studio, _desk, _pictures, _popovers) = (studio, studio.Desk, pictures, popovers);
        _status = new Dropdown(popovers, "Status") { CustomMinimumSize = new Vector2(170, 36) };
        _status.Chosen += value =>
        {
            _filter = value;
            Refresh();
        };
        var all = new UiButton("Whole project", "tag") { TooltipText = "All shots and assets of the project, with their statuses" };
        all.Pressed += () => ProjectAsked?.Invoke();
        AddThemeStyleboxOverride("panel", Boxes.Round(Palette.Wall, 0));
        _cards.AddThemeConstantOverride("h_separation", 16);
        _cards.AddThemeConstantOverride("v_separation", 18);
        var add = new UiButton("Add shot", "plus", ButtonKind.Filled);
        add.Pressed += () => Sections.OpenList(popovers, add, 230,
        [
            ("View of the scene", "camera", () => Add(ShotContent.Scene)),
            ("Paper to draw on", "pen", () => Add(ShotContent.Paper)),
        ]);
        var export = new UiButton("Export board", "folder");
        export.Pressed += () => Sections.OpenList(popovers, export, 230,
        [
            ("PDF to print or send", "copy", () => ExportAsked?.Invoke(true)),
            ("PNG pages", "image", () => ExportAsked?.Invoke(false)),
        ]);
        _size.Chosen += index => studio.ChangePreferences(preferences => preferences with { BoardSize = index });
        _total.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        var bar = new HBoxContainer().Gap(10).With(_total.Grow(), all, _status, _size, add, export);
        var scroll = new ScrollContainer { HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled, FollowFocus = true }.Grow(vertical: true);
        scroll.AddChild(Layouts.Pad(new VBoxContainer().With(_empty, _cards.Grow()).Grow(), 20, 4, 20, 20).Grow());
        AddChild(new VBoxContainer().Gap(0).With(Layouts.Pad(bar, 20, 12, 20, 12), scroll));
        _desk.Changed += Refresh;
        studio.Changed += Refresh;
        studio.Tracker.Changed += Refresh;
        pictures.Changed += Redraw;
        VisibilityChanged += Refresh;
    }

    /// <summary>The user wants the board as a file: as a PDF, or as images.</summary>
    public event Action<bool>? ExportAsked;

    /// <summary>The user wants to see the work on the whole project.</summary>
    public event Action? ProjectAsked;

    /// <summary>The user wants to work on the open shot in the scene.</summary>
    public event Action? SceneAsked;

    /// <summary>Adds a shot after the open one and goes into it.</summary>
    public void Add(ShotContent content)
    {
        _desk.KeepShot(_desk.NextName);
        if (content != ShotContent.Scene)
        {
            _desk.ChangeShot((shot, _) => shot with { Shows = content });
        }
    }

    private void Refresh()
    {
        if (!IsVisibleInTree() || _desk.Whole is not { } scene)
        {
            return;
        }

        var width = Widths[Math.Clamp(_studio.Preferences.BoardSize, 0, Widths.Length - 1)];
        _size.Selected = Array.IndexOf(Widths, width);
        _total.Text = scene.Shots.Count == 0 ? string.Empty : $"{Words.Count(scene.Shots.Count, "shot", "shots")}, {Timeline.Code(_desk.Timeline.Length, scene.FrameRate)} long";
        var states = scene.Shots.ToDictionary(shot => shot.Id, shot => _studio.Tracker.Of(_desk.Project!, scene, shot).Progress);
        _status.Visible = scene.Shots.Count > 0;
        _status.Show([new Choice(AnyStatus, "Every status"), .. ProgressLook.All.Select(progress => new Choice($"{progress}", $"{progress.Name()} ({states.Values.Count(state => state == progress)})"))], _filter, string.Empty);
        var next = scene.Shots.Select(shot => shot.Id).Where(id => _filter == AnyStatus || $"{states[id]}" == _filter).ToArray();
        _empty.Visible = next.Length == 0;
        _empty.Text = scene.Shots.Count == 0 ? Empty : "No shot has this status.";
        if (!next.SequenceEqual(_shown) || width != _width)
        {
            var focused = _cards.GetChildren().OfType<Card>().FirstOrDefault(card => card.HasFocus())?.Id;
            (_shown, _width) = (next, width);
            foreach (var old in _cards.GetChildren())
            {
                _cards.RemoveChild(old);
                old.QueueFree();
            }

            _cards.With(next.Select(id => new Card(this, id, width)).ToArray<Control>());
            _cards.GetChildren().OfType<Card>().FirstOrDefault(card => card.Id == focused)?.GrabFocus();
        }

        Redraw();
    }

    private void Redraw()
    {
        if (IsVisibleInTree())
        {
            foreach (var card in _cards.GetChildren().OfType<Card>())
            {
                card.Follow();
            }
        }
    }

    /// <summary>One shot. It is picked with a click, opened with two, and dragged to another place.</summary>
    private sealed partial class Card : Button
    {
        private const float WordsHeight = 78;
        private const float Inset = 6;
        private readonly BoardView _board;
        private readonly SceneDesk _desk;
        private readonly float _pictureHeight;
        private readonly ProgressButton _progress;
        private int _notes;
        private Shot? _shot;
        private int _number;
        private bool _isOpen;
        private bool? _dropsAfter;
        private float _hover;

        public Card(BoardView board, string id, float width)
        {
            (_board, _desk, Id) = (board, board._desk, id);
            _pictureHeight = MathF.Round((width - (2 * Inset)) / _desk.Whole!.FrameShape.Aspect);
            CustomMinimumSize = new Vector2(width, _pictureHeight + WordsHeight + (2 * Inset));
            MouseDefaultCursorShape = CursorShape.PointingHand;
            Pressed += () => _desk.Enter(id);
            _progress = new ProgressButton(board._popovers, isOnPicture: true) { Position = new Vector2(Inset + 6, Inset + 6) };
            _progress.Chosen += progress => board._studio.Tracker.Try(() => board._studio.Tracker.SetAsync(_desk.Project!, _desk.Whole!.Id, id, progress, board._studio.Tracker.Me));
            AddChild(_progress);
            Follow();
        }

        public string Id { get; }

        public void Follow()
        {
            if (_desk.Whole?.FindShot(Id) is not { } shot)
            {
                return;
            }

            (_shot, _number, _isOpen) = (shot, _desk.Timeline.Find(Id)!.Index + 1, _desk.OpenShot?.Id == Id);
            var (progress, hasChanged) = _board._studio.Tracker.Of(_desk.Project!, _desk.Whole!, shot);
            _notes = _board._studio.Tracker.OpenNotes(_desk.Project!, new ShotName(_desk.Whole!.Id, Id));
            _progress.Show(progress, hasChanged, !_board._studio.Tracker.IsLocked(_desk.Project!));
            AccessibilityName = $"{_number}, {shot.Name}, {progress.Name()}, {Words.Count(_notes, "open note", "open notes")}, {Length(shot)}{(shot.Action.Length > 0 ? $", {shot.Action}" : string.Empty)}{(_isOpen ? ", open" : string.Empty)}";
            QueueRedraw();
        }

        public override void _Process(double delta)
        {
            var hover = Motion.Approach(_hover, IsHovered() ? 1 : 0, delta, Motion.Quick);
            if (hover != _hover)
            {
                _hover = hover;
                QueueRedraw();
            }
        }

        public override void _Notification(int what)
        {
            if (what == NotificationDragEnd || what == NotificationMouseExit || what == NotificationFocusEnter || what == NotificationFocusExit)
            {
                _dropsAfter = null;
                QueueRedraw();
            }
        }

        public override void _GuiInput(InputEvent @event)
        {
            switch (@event)
            {
                case InputEventMouseButton { Pressed: true, DoubleClick: true, ButtonIndex: MouseButton.Left }:
                    _desk.Enter(Id);
                    _board.SceneAsked?.Invoke();
                    break;
                case InputEventKey { Pressed: true, AltPressed: true, Keycode: Key.Left or Key.Right } key:
                    _desk.ChangeShots(scene => Cutting.Move(scene, Id, key.Keycode == Key.Left ? _number - 2 : _number + 1));
                    break;
                case InputEventKey { Pressed: true, Echo: false, Keycode: Key.Delete }:
                    _desk.ForgetShot(Id);
                    break;
                default:
                    return;
            }

            AcceptEvent();
        }

        public override Variant _GetDragData(Vector2 atPosition)
        {
            if (_board._pictures.Find(Id) is { } picture)
            {
                var size = new Vector2(150, 150f * picture.GetHeight() / picture.GetWidth());
                SetDragPreview(new Control().With(new TextureRect { Texture = picture, ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, Size = size, Position = -size / 2, Modulate = new Color(1, 1, 1, 0.85f) }));
            }

            return $"shot {Id}";
        }

        public override bool _CanDropData(Vector2 atPosition, Variant data)
        {
            if (data.VariantType != Variant.Type.String || !data.AsString().StartsWith("shot ", StringComparison.Ordinal))
            {
                return false;
            }

            _dropsAfter = atPosition.X > Size.X / 2;
            QueueRedraw();
            return true;
        }

        public override void _DropData(Vector2 atPosition, Variant data)
        {
            _dropsAfter = null;
            _desk.ChangeShots(scene => Cutting.Move(scene, data.AsString()[5..], atPosition.X > Size.X / 2 ? _number : _number - 1));
        }

        public override void _Draw()
        {
            if (_shot is not { } shot)
            {
                return;
            }

            DrawStyleBox(Boxes.Round(_isOpen ? Palette.Raised : Palette.Panel.Lerp(Palette.Raised, _hover * 0.6f), 9), new Rect2(Vector2.Zero, Size));
            var place = new Rect2(Inset, Inset, Size.X - (2 * Inset), _pictureHeight);
            if (_board._pictures.Find(Id) is { } picture)
            {
                DrawTextureRect(picture, place, tile: false);
            }
            else
            {
                DrawRect(place, Palette.Wall);
            }

            if (_notes > 0)
            {
                var count = $"{_notes}";
                var chip = 34 + Fonts.Medium.GetStringSize(count, fontSize: 13).X;
                var badge = new Rect2(place.End.X - chip - 6, place.Position.Y + 6, chip, 26);
                DrawStyleBox(Boxes.Round(new Color("1c1c1c") with { A = 0.88f }, 7), badge);
                this.DrawIcon("note", badge.Position + new Vector2(14, 13.5f), 17, Palette.Safelight);
                this.DrawText(count, badge.Position.X + 25, 40, Fonts.Medium, 13, Palette.Text, badge.GetCenter().Y);
            }

            var x = Inset + 6;
            var width = Size.X - (2 * x);
            var y = place.End.Y + 17;
            var length = Length(shot);
            var lengthWidth = Fonts.Regular.GetStringSize(length, fontSize: 13).X;
            var number = $"{_number}";
            var numberWidth = Fonts.Strong.GetStringSize(number, fontSize: 14).X;
            this.DrawText(number, x, numberWidth + 2, Fonts.Strong, 14, Palette.Text, y);
            this.DrawText(shot.Name, x + numberWidth + 9, width - lengthWidth - numberWidth - 20, Fonts.Medium, 14, Palette.Text, y);
            this.DrawText(length, Size.X - x - lengthWidth, lengthWidth + 2, Fonts.Regular, 13, Palette.Muted, y);
            DrawWords(shot, new Vector2(x, y + 12), width);
            if (_isOpen)
            {
                DrawStyleBox(Boxes.Outline(Palette.Text with { A = 0.85f }, 9, 1), new Rect2(Vector2.Zero, Size));
            }

            if (_dropsAfter is { } after)
            {
                DrawRect(new Rect2(after ? Size.X - 3 : 0, 0, 3, Size.Y), Palette.Safelight);
            }

            this.DrawFocusRing(HasFocus(true) ? 1 : 0, 9);
        }

        private string Length(Shot shot) => $"{shot.Length / (double)_desk.Timeline.Rate:0.0} s";

        /// <summary>What happens and what is said, in the lines there is room for.</summary>
        private void DrawWords(Shot shot, Vector2 at, float width)
        {
            var words = string.Join('\n', new[] { shot.Action, shot.Dialogue.Length > 0 ? $"“{shot.Dialogue}”" : string.Empty }.Where(text => text.Length > 0));
            if (words.Length == 0)
            {
                return;
            }

            using var paragraph = new TextParagraph { Width = width, MaxLinesVisible = 3, TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis };
            paragraph.AddString(words, Fonts.Regular, 13);
            paragraph.Draw(GetCanvasItem(), at, Palette.Muted);
        }
    }
}
