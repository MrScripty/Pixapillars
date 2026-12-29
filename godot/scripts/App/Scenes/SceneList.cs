using Godot;
using Pixapillars.Scenes;
using Pixapillars.Ui;

namespace Pixapillars.App;

/// <summary>Everything in the scene by name, under the groups it came from.</summary>
public sealed partial class SceneList : VBoxContainer
{
    private readonly SceneDesk _desk;
    private readonly VBoxContainer _rows = new VBoxContainer().Gap(1);
    private readonly Label _empty = Layouts.Paragraph("Nothing yet.", 13);

    public SceneList(SceneDesk desk)
    {
        _desk = desk;
        this.With(_empty, _rows);
        desk.Changed += Refresh;
        VisibilityChanged += Refresh;
    }

    private void Refresh()
    {
        if (!IsVisibleInTree() || _desk.Scene is not { } scene)
        {
            return;
        }

        // The order of the groups in the project, then what is from none.
        var order = _desk.Project!.Groups.Select(group => (string?)group.Id).ToList();
        var lines = scene.Pieces
            .GroupBy(piece => order.Contains(piece.Group) ? piece.Group : null)
            .OrderBy(group => group.Key is null ? int.MaxValue : order.IndexOf(group.Key))
            .SelectMany(group => group.Key is null
                ? group.Select(OfOne)
                : group.Select(OfOne).Prepend((Title: _desk.GroupName(group.Key), Pieces: group.ToArray())))
            .ToArray();
        _empty.Visible = lines.Length == 0;
        while (_rows.GetChildCount() > lines.Length)
        {
            var last = _rows.GetChild(_rows.GetChildCount() - 1);
            _rows.RemoveChild(last);
            last.QueueFree();
        }

        while (_rows.GetChildCount() < lines.Length)
        {
            _rows.AddChild(new Line(_desk));
        }

        for (var index = 0; index < lines.Length; index++)
        {
            ((Line)_rows.GetChild(index)).Show(lines[index].Title, lines[index].Pieces);
        }

        static (string? Title, IReadOnlyList<Piece> Pieces) OfOne(Piece piece) => (null, [piece]);
    }

    /// <summary>One object, or a group with all of its objects.</summary>
    private sealed partial class Line : Button
    {
        private readonly SceneDesk _desk;
        private readonly StyleBoxFlat _box = Boxes.Round(Colors.Transparent, 7);
        private readonly UiButton _eye = UiButton.OfIcon("eye", "Hide");
        private IReadOnlyList<Piece> _pieces = [];
        private string? _title;
        private bool _selected;
        private bool _missing;
        private float _hover;

        public Line(SceneDesk desk)
        {
            _desk = desk;
            CustomMinimumSize = new Vector2(0, 32);
            MouseDefaultCursorShape = CursorShape.PointingHand;
            (_eye.AnchorLeft, _eye.AnchorRight) = (1, 1);
            (_eye.OffsetLeft, _eye.OffsetRight, _eye.OffsetTop, _eye.OffsetBottom) = (-32, -2, 1, 31);
            _eye.CustomMinimumSize = new Vector2(30, 30);
            AddChild(_eye);
            Pressed += Select;
            _eye.Pressed += () =>
            {
                var hide = _pieces.Any(piece => !piece.Hidden);
                var ids = _pieces.Select(piece => piece.Id).ToHashSet(StringComparer.Ordinal);
                desk.Change(scene => scene.With(piece => ids.Contains(piece.Id), piece => piece with { Hidden = hide }));
            };
        }

        public void Show(string? title, IReadOnlyList<Piece> pieces)
        {
            (_title, _pieces) = (title, pieces);
            _selected = pieces.All(piece => _desk.IsSelected(piece.Id));
            _missing = title is null && pieces[0] is { Picture: { } name } piece
                && (_desk.Find(name) is not { } image || (piece.Kind == PieceKind.Shape && image.Shape is null));
            var hidden = pieces.All(piece => piece.Hidden);
            _eye.Show(string.Empty, hidden ? "eye-off" : "eye", ButtonKind.Quiet);
            _eye.TooltipText = _eye.AccessibilityName = hidden ? "Show" : "Hide";
            _eye.Modulate = new Color(1, 1, 1, hidden ? 1 : 0.55f);
            Modulate = new Color(1, 1, 1, hidden ? 0.6f : 1);
            AccessibilityName = title is null ? pieces[0].Name : $"Group {title}";
            TooltipText = _missing ? "Its image or 3D model was deleted" : string.Empty;
            QueueRedraw();
        }

        public override void _Process(double delta)
        {
            var next = Motion.Approach(_hover, IsHovered() || HasFocus(true) ? 1 : 0, delta, Motion.Quick);
            if (next != _hover)
            {
                _hover = next;
                QueueRedraw();
            }
        }

        public override void _Draw()
        {
            _box.BgColor = _selected ? Palette.Lifted : Palette.Raised with { A = _hover };
            DrawStyleBox(_box, new Rect2(Vector2.Zero, Size));
            var left = 10f;
            if (_title is null)
            {
                var piece = _pieces[0];
                left = piece.Group is null ? 10 : 20;
                var icon = piece.Kind switch { PieceKind.Shape => "cube", PieceKind.Picture => "image", _ => piece.Lamp!.Kind switch { LampKind.Spot => "spot", LampKind.Panel => "panel", LampKind.Disc => "disc", LampKind.Tube => "tube", _ => "lamp" } };
                if (piece.Block is { } block && !_missing)
                {
                    DrawCircle(new Vector2(left + 8, Size.Y / 2), 5.5f, new Color(block.Color), antialiased: true);
                }
                else
                {
                    this.DrawIcon(icon, new Vector2(left + 8, Size.Y / 2), 16, _missing ? Palette.Danger : Palette.Muted);
                }

                this.DrawText(piece.Name, left + 24, Size.X - left - 58, Fonts.Regular, 14, _missing ? Palette.Danger : Palette.Text);
            }
            else
            {
                this.DrawText(_title, left, Size.X - left - 34, Fonts.Medium, 14, Palette.Text);
            }

            this.DrawFocusRing(HasFocus(true) ? 1 : 0, 7);
        }

        private void Select()
        {
            var more = Input.IsKeyPressed(Key.Shift) || Input.IsKeyPressed(Key.Ctrl);
            for (var index = 0; index < _pieces.Count; index++)
            {
                _desk.Select(_pieces[index].Id, more || index > 0);
            }
        }
    }
}
