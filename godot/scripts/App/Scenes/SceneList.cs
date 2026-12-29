using Godot;
using Pixapillars.Scenes;
using Pixapillars.Ui;
using Pixapillars.Usd;

namespace Pixapillars.App;

/// <summary>Everything in the scene by name, under the groups it came from. What came from a USD file is under what it is in there.</summary>
public sealed partial class SceneList : VBoxContainer
{
    /// <summary>With more objects than this, only the uppermost ones of a hierarchy are open at first.</summary>
    private const int Many = 40;

    private readonly SceneDesk _desk;

    /// <summary>What the user opened or closed, by its path.</summary>
    private readonly Dictionary<string, bool> _open = new(StringComparer.Ordinal);
    private string? _scene;
    private string? _revealed;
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

        if (_scene != scene.Id)
        {
            (_scene, _revealed) = (scene.Id, null);
            _open.Clear();
        }

        if (_desk.Current is { Prim: { } current } && _revealed != current)
        {
            // What was picked in the scene can be seen here too.
            _revealed = current;
            for (var end = current.LastIndexOf('/'); end > 0; end = current.LastIndexOf('/', end - 1))
            {
                _open[current[..end]] = true;
            }
        }

        var few = scene.Pieces.Count(piece => piece.Prim is not null) <= Many;
        var tree = PrimTree.Lines(scene.Pieces, (path, depth) => _open.TryGetValue(path, out var isOpen) ? isOpen : few || depth == 0);

        // The order of the groups in the project, then what is from none.
        var order = _desk.Project!.Groups.Select(group => (string?)group.Id).ToList();
        var lines = scene.Pieces
            .Where(piece => piece.Prim is null)
            .GroupBy(piece => order.Contains(piece.Group) ? piece.Group : null)
            .OrderBy(group => group.Key is null ? int.MaxValue : order.IndexOf(group.Key))
            .SelectMany(group => group.Key is null
                ? group.Select(OfOne)
                : group.Select(OfOne).Prepend((Title: _desk.GroupName(group.Key), Pieces: group.ToArray())))
            .ToArray();
        var count = tree.Count + lines.Length;
        _empty.Visible = count == 0;
        while (_rows.GetChildCount() > count)
        {
            var last = _rows.GetChild(_rows.GetChildCount() - 1);
            _rows.RemoveChild(last);
            last.QueueFree();
        }

        while (_rows.GetChildCount() < count)
        {
            _rows.AddChild(new Line(_desk, Toggle));
        }

        for (var index = 0; index < count; index++)
        {
            var row = (Line)_rows.GetChild(index);
            if (index < tree.Count)
            {
                row.Show(tree[index]);
            }
            else
            {
                row.Show(lines[index - tree.Count].Title, lines[index - tree.Count].Pieces);
            }
        }

        static (string? Title, IReadOnlyList<Piece> Pieces) OfOne(Piece piece) => (null, [piece]);
    }

    private void Toggle(PrimLine line)
    {
        _open[line.Path] = !line.IsOpen;
        Refresh();
    }

    /// <summary>One object, or a group with all of its objects.</summary>
    private sealed partial class Line : Button
    {
        private const float Step = 12;
        private const int Deepest = 6;
        private readonly SceneDesk _desk;
        private readonly UiButton _fold = UiButton.OfIcon("chevron", "Close");
        private PrimLine? _prim;
        private readonly StyleBoxFlat _box = Boxes.Round(Colors.Transparent, 7);
        private readonly UiButton _eye = UiButton.OfIcon("eye", "Hide");
        private IReadOnlyList<Piece> _pieces = [];
        private string? _title;
        private bool _selected;
        private bool _missing;
        private float _hover;

        public Line(SceneDesk desk, Action<PrimLine> toggled)
        {
            _desk = desk;
            CustomMinimumSize = new Vector2(0, 32);
            MouseDefaultCursorShape = CursorShape.PointingHand;
            (_eye.AnchorLeft, _eye.AnchorRight) = (1, 1);
            (_eye.OffsetLeft, _eye.OffsetRight, _eye.OffsetTop, _eye.OffsetBottom) = (-32, -2, 1, 31);
            _eye.CustomMinimumSize = new Vector2(30, 30);
            AddChild(_eye);
            _fold.CustomMinimumSize = _fold.Size = new Vector2(24, 30);
            _fold.Visible = false;
            _fold.Pressed += () => toggled(_prim!);
            AddChild(_fold);
            Pressed += Select;
            _eye.Pressed += () =>
            {
                var hide = _pieces.Any(piece => !piece.Hidden);
                var ids = _pieces.Select(piece => piece.Id).ToHashSet(StringComparer.Ordinal);
                desk.Change(scene => scene.With(piece => ids.Contains(piece.Id), piece => piece with { Hidden = hide }));
            };
        }

        /// <summary>A prim of a USD file with everything in it.</summary>
        public void Show(PrimLine line)
        {
            // An object with others in it stands for itself; a click on it selects only that.
            Show(line.Piece is null ? line.Title : null, line.Piece is null ? line.Pieces : [line.Piece], line);
        }

        public void Show(string? title, IReadOnlyList<Piece> pieces, PrimLine? prim = null)
        {
            (_title, _pieces, _prim) = (title, pieces, prim);
            _fold.Visible = prim is { HasInner: true };
            if (prim is { HasInner: true })
            {
                _fold.Position = new Vector2(Left - 25, 1);
                _fold.Show(string.Empty, prim.IsOpen ? "chevron" : "right", ButtonKind.Quiet);
                _fold.TooltipText = _fold.AccessibilityName = prim.IsOpen ? $"Close {prim.Title}" : $"Open {prim.Title}";
            }

            _selected = pieces.All(piece => _desk.IsSelected(piece.Id));
            _missing = title is null && pieces[0] is { Picture: { } name } piece
                && (_desk.Find(name) is not { } image || (piece.Kind == PieceKind.Shape && image.Shape is null));
            var hidden = pieces.All(piece => piece.Hidden);
            _eye.Show(string.Empty, hidden ? "eye-off" : "eye", ButtonKind.Quiet);
            _eye.TooltipText = _eye.AccessibilityName = hidden ? "Show" : "Hide";
            _eye.Modulate = new Color(1, 1, 1, hidden ? 1 : 0.55f);
            Modulate = new Color(1, 1, 1, hidden ? 0.6f : 1);
            AccessibilityName = title is null ? pieces[0].Name : $"Group {title}";
            TooltipText = _missing ? "Its image or 3D model was deleted" : prim?.Path ?? string.Empty;
            QueueRedraw();
        }

        /// <summary>Where its icon or its title begins.</summary>
        private float Left => _prim is { } prim ? 26 + (Math.Min(prim.Depth, Deepest) * Step) : _title is null && _pieces[0].Group is not null ? 20 : 10;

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
            var left = Left;
            if (_title is null)
            {
                var piece = _pieces[0];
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
