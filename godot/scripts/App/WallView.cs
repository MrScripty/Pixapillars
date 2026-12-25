using Godot;
using Pixapillars.Library;
using Pixapillars.Ui;

namespace Pixapillars.App;

/// <summary>
/// The endless wall of the open images. Only tiles near the visible part exist,
/// however many there are. New images arrive at the top; when the user has scrolled
/// down, what they are looking at stays where it is.
/// </summary>
public partial class WallView : Control
{
    public const float MinimumRow = 120;
    public const float MaximumRow = 460;
    private const float Gap = 8;
    private const float Margin = 20;
    private const float WheelStep = 150;
    private const float CornerArea = 44;
    private const float DragStart = 6;
    private static readonly TimeSpan JustMade = TimeSpan.FromSeconds(10);
    private readonly Studio _studio;
    private readonly WallLayout _layout = new();
    private readonly Dictionary<string, WallTile> _tiles = new(StringComparer.Ordinal);
    private readonly Stack<WallTile> _spares = new();
    private readonly Control _content = new() { MouseFilter = MouseFilterEnum.Ignore };
    private readonly DevelopingTile _developing = new() { Visible = false };
    private readonly WallScrollBar _bar = new();
    private readonly HashSet<string> _known = new(StringComparer.Ordinal);
    private IReadOnlyList<GalleryImage> _images = [];
    private IPictureSet? _set;
    private int _view;
    private float _rowHeight = 260;
    private float _scroll;
    private float _scrollTarget;
    private float _arrangedWidth;
    private string? _hovered;
    private string? _focused;
    private bool _draggingBar;
    private readonly TileTurner _turner;
    private string? _pressed;
    private Vector2 _pressedAt;
    private bool _turning;

    public WallView(Studio studio)
    {
        _studio = studio;
        ClipContents = true;
        FocusMode = FocusModeEnum.All;
        AccessibilityName = "Images";
        AddChild(_content);
        _content.AddChild(_developing);
        AddChild(_bar);
        _turner = new TileTurner(studio.Store);
        AddChild(_turner);
        Resized += () => Arrange(animate: false);
        studio.WallChanged += Refresh;
        studio.Changed += RefreshDeveloping;
        studio.Selection.Changed += UpdateTiles;
    }

    /// <summary>The user opened an image; the rectangle is where its tile is on screen.</summary>
    public event Action<GalleryImage>? Opened;

    /// <summary>The user wants to put the selected images in a group.</summary>
    public event Action? GroupAsked;

    public IReadOnlyList<GalleryImage> Images => _images;

    public float RowHeight
    {
        get => _rowHeight;
        set
        {
            var next = Math.Clamp(value, MinimumRow, MaximumRow);
            if (next == _rowHeight)
            {
                return;
            }

            // Keep the first visible image in view while everything changes size.
            var (_, first) = _layout.Between(_scroll, _scroll + 1);
            _rowHeight = next;
            Arrange(animate: false);
            if (_scroll > 1 && first >= 0)
            {
                ScrollTo(_layout[first].Y, atOnce: true);
            }
        }
    }

    private float Limit => Math.Max(0, _layout.Height + (2 * Margin) - Size.Y);

    private bool ShowsDeveloping => _studio.Run is { } run && run is { Plan.Sources: null, Shape: null }
        && run.Set == _set && !_studio.Sorting.IsFiltered;

    /// <summary>Where an image's tile is on screen, or null when it isn't visible.</summary>
    public Rect2? ScreenRect(string imageId)
    {
        if (!_tiles.TryGetValue(imageId, out var tile))
        {
            return null;
        }

        var place = tile.GetGlobalRect();
        return GetGlobalRect().Intersects(place) ? place : null;
    }

    /// <summary>Where the tiles near the visible part are on screen, with the one being made under an empty name.</summary>
    public void CopyTiles(Dictionary<string, TileRect> tiles)
    {
        tiles.Clear();
        var origin = _content.GlobalPosition;
        foreach (var (id, tile) in _tiles)
        {
            tiles[id] = new TileRect(origin.X + tile.Position.X, origin.Y + tile.Position.Y, tile.Size.X, tile.Size.Y);
        }

        if (_developing.Visible)
        {
            var place = _developing.Position + origin;
            tiles[string.Empty] = new TileRect(place.X, place.Y, _developing.Size.X, _developing.Size.Y);
        }
    }

    /// <summary>Moves the keyboard's place to an image and brings it into view, for example after the viewer moved on.</summary>
    public void FocusOn(string imageId)
    {
        _focused = imageId;
        var index = IndexOf(imageId);
        if (index >= 0)
        {
            Reveal(index);
        }

        UpdateTiles();
    }

    public override void _Process(double delta)
    {
        if (_studio.Thumbnails.Advance())
        {
            UpdateTiles();
        }

        // Asked each frame because no exit event arrives when something opens over the wall.
        if ((_hovered is not null || _bar.Near) && GetViewport().GuiGetHoveredControl() != this)
        {
            Hover(null);
        }

        if (_scroll != _scrollTarget)
        {
            _scroll = Math.Abs(_scroll - _scrollTarget) < 0.5f
                ? _scrollTarget
                : Motion.Approach(_scroll, _scrollTarget, delta, Motion.Smooth);
            UpdateTiles();
        }

        ShowTurned();
    }

    public override void _GuiInput(InputEvent @event)
    {
        switch (@event)
        {
            case InputEventMouseButton { ButtonIndex: MouseButton.WheelUp, Pressed: true } wheel:
                Wheel(wheel, -1);
                break;
            case InputEventMouseButton { ButtonIndex: MouseButton.WheelDown, Pressed: true } wheel:
                Wheel(wheel, 1);
                break;
            case InputEventPanGesture pan:
                ScrollTo(_scrollTarget + (pan.Delta.Y * 40), atOnce: true);
                break;
            case InputEventMouseButton { ButtonIndex: MouseButton.Left } click:
                Click(click);
                break;
            case InputEventMouseMotion motion when _draggingBar:
                DragBar(motion.Position.Y);
                break;
            case InputEventMouseMotion motion when _pressed is not null:
                DragShape(motion);
                break;
            case InputEventMouseMotion motion:
                Hover(At(motion.Position));
                _bar.Near = motion.Position.X > Size.X - 18;
                break;
            case InputEventKey { Pressed: true } key when Key(key):
                break;
            default:
                return;
        }

        AcceptEvent();
    }

    public override void _Notification(int what)
    {
        if (what == NotificationFocusEnter && HasFocus(true) && _focused is null && _images.Count > 0)
        {
            _focused = _images[^1].Id;
            UpdateTiles();
        }
        else if (what == NotificationFocusExit)
        {
            UpdateTiles();
        }
    }

    private void Wheel(InputEventMouseButton wheel, int direction)
    {
        if (wheel.CtrlPressed)
        {
            var height = RowHeight * (direction < 0 ? 1.12f : 1 / 1.12f);
            RowHeight = height;
            _studio.ChangePreferences(preferences => preferences with { TileHeight = RowHeight });
            return;
        }

        ScrollTo(_scrollTarget + (direction * WheelStep * (wheel.Factor > 0 ? wheel.Factor : 1)));
    }

    private void Click(InputEventMouseButton click)
    {
        if (!click.Pressed)
        {
            _draggingBar = false;
            _bar.Held = false;
            ReleaseShape();
            return;
        }

        GrabFocus(true);
        if (click.Position.X > Size.X - 18 && Limit > 0)
        {
            _draggingBar = _bar.Held = true;
            DragBar(click.Position.Y);
            return;
        }

        if (At(click.Position) is not { } id || _set?.Find(id) is not { } image)
        {
            return;
        }

        _focused = id;
        var tile = _tiles[id].Rect;
        var point = click.Position - _content.Position - tile.Position;
        if (click.ShiftPressed)
        {
            _studio.Selection.ExtendTo(id);
        }
        else if (click.CtrlPressed || (point.X < CornerArea && point.Y < CornerArea))
        {
            _studio.Selection.Toggle(id);
        }
        else if (point.X > tile.Size.X - CornerArea && point.Y < CornerArea)
        {
            _ = _studio.SetFavoriteAsync([image], !image.Favorite);
        }
        else if (image.Shape is not null)
        {
            // It may become a drag that spins the model, so what a click does waits until the button is up.
            (_pressed, _pressedAt, _turning) = (id, click.Position, false);
            _turner.Hold();
        }
        else
        {
            Activate(image);
        }

        UpdateTiles();
    }

    private void Activate(GalleryImage image)
    {
        if (_studio.Selection.IsActive)
        {
            // While picking images, a click anywhere on one picks it.
            _studio.Selection.Toggle(image.Id);
        }
        else
        {
            Opened?.Invoke(image);
        }
    }

    private void DragShape(InputEventMouseMotion motion)
    {
        if (!_turning && motion.Position.DistanceTo(_pressedAt) >= DragStart)
        {
            _turning = true;
            MouseDefaultCursorShape = CursorShape.Drag;
        }

        if (_turning && _turner.ImageId == _pressed)
        {
            _turner.Turn(motion.Relative);
        }
    }

    private void ReleaseShape()
    {
        if (_pressed is not { } id)
        {
            return;
        }

        _pressed = null;
        _turner.Release();
        MouseDefaultCursorShape = _hovered is null ? CursorShape.Arrow : CursorShape.PointingHand;
        if (!_turning && _set?.Find(id) is { } image)
        {
            Activate(image);
        }
    }

    /// <summary>Has the model under the pointer ready to turn, and shows it in its tile.</summary>
    private void ShowTurned()
    {
        // The button can come up while something else has the pointer.
        if (_pressed is not null && (!IsVisibleInTree() || !Input.IsMouseButtonPressed(MouseButton.Left)))
        {
            _pressed = null;
            _turner.Release();
        }

        var id = _pressed ?? _hovered;
        _turner.Want(id is null ? null : _set?.Find(id), haste: _pressed is not null);
        foreach (var (imageId, tile) in _tiles)
        {
            var isLive = imageId == _turner.ImageId && _set?.Find(imageId) is { } image && _turner.IsReady(image);
            tile.ShowLive(isLive ? _turner.Picture : null);
            if (isLive)
            {
                _turner.Fit(tile.Size);
            }
        }
    }

    private bool Key(InputEventKey pressed)
    {
        var key = pressed.Keycode;
        if (pressed.CtrlPressed)
        {
            if (key == Godot.Key.A)
            {
                _studio.Selection.PickAll();
            }

            return key == Godot.Key.A;
        }

        var page = Size.Y * 0.9f;
        switch (key)
        {
            case Godot.Key.Pagedown:
                ScrollTo(_scrollTarget + page);
                return true;
            case Godot.Key.Pageup:
                ScrollTo(_scrollTarget - page);
                return true;
            case Godot.Key.Home:
                ScrollTo(0);
                return true;
            case Godot.Key.End:
                ScrollTo(Limit);
                return true;
            case Godot.Key.Escape when _studio.Selection.IsActive:
                _studio.Selection.Clear();
                return true;
            case Godot.Key.F when _studio.Selection.Images is { Count: > 0 } picked:
                _ = _studio.SetFavoriteAsync(picked, !picked.All(image => image.Favorite));
                return true;
            case Godot.Key.Delete when _studio.Selection.Images is { Count: > 0 } picked:
                _ = _studio.RemoveAsync(picked);
                return true;
        }

        var index = IndexOf(_focused);
        if (index < 0)
        {
            return false;
        }

        var image = _images[index];
        switch (key)
        {
            case Godot.Key.Left:
                Move(Math.Min(_images.Count - 1, index + 1));
                return true;
            case Godot.Key.Right:
                Move(Math.Max(0, index - 1));
                return true;
            case Godot.Key.Up:
            case Godot.Key.Down:
                Move(Math.Min(_images.Count - 1, _layout.Vertical(index, key == Godot.Key.Up ? -1 : 1)));
                return true;
            case Godot.Key.Enter:
                Opened?.Invoke(image);
                return true;
            case Godot.Key.Space when pressed.ShiftPressed:
                _studio.Selection.ExtendTo(image.Id);
                return true;
            case Godot.Key.Space:
                _studio.Selection.Toggle(image.Id);
                return true;
            case Godot.Key.G:
                if (!_studio.Selection.IsActive)
                {
                    _studio.Selection.Toggle(image.Id);
                }

                GroupAsked?.Invoke();
                return true;
            case Godot.Key.F:
                _ = _studio.SetFavoriteAsync([image], !image.Favorite);
                return true;
            case Godot.Key.Delete:
                Move(index > 0 ? index - 1 : Math.Min(1, _images.Count - 1));
                _ = _studio.RemoveAsync([image]);
                return true;
            default:
                return false;
        }

        void Move(int next)
        {
            _focused = _images[next].Id;
            Reveal(next);
            UpdateTiles();
        }
    }

    private void Refresh()
    {
        if (_set != _studio.Open)
        {
            _set = _studio.Open;
            _known.Clear();
            _known.UnionWith(_set?.Images.Select(image => image.Id) ?? []);
            _focused = null;
            Recycle(_tiles.Keys.ToArray());
            ScrollTo(0, atOnce: true);
        }

        if (_view != _studio.Sorting.View)
        {
            _view = _studio.Sorting.View;
            ScrollTo(0, atOnce: true);
        }

        _images = _studio.Sorting.Shown;
        Arrange(animate: true);
    }

    private void RefreshDeveloping()
    {
        if (_developing.Visible != ShowsDeveloping)
        {
            Arrange(animate: true);
        }

        if (ShowsDeveloping)
        {
            _developing.Show(_studio.Run!);
        }
        else if (_studio.Run?.Source is not null)
        {
            UpdateTiles();
        }
    }

    private int IndexOf(string? imageId)
    {
        for (var index = 0; index < _images.Count; index++)
        {
            if (_images[index].Id == imageId)
            {
                return index;
            }
        }

        return -1;
    }

    private void Arrange(bool animate)
    {
        var width = Size.X - (2 * Margin);
        var before = _layout.Height;
        var aspects = _images.Select(image => image.Aspect).ToList();
        var developing = ShowsDeveloping;
        if (developing)
        {
            var settings = _studio.Run!.Plan.Pictures!.Settings;
            aspects.Add((double)settings.Width / settings.Height);
        }

        _layout.Arrange(aspects, width, _rowHeight, Gap);
        var grown = _layout.Height - before;
        if (animate && _arrangedWidth == width && _scroll > 1 && grown != 0)
        {
            // Stay at the same distance from the bottom, so nothing jumps under the reader.
            _scroll = Math.Clamp(_scroll + grown, 0, Limit);
            _scrollTarget = Math.Clamp(_scrollTarget + grown, 0, Limit);
            foreach (var tile in _tiles.Values)
            {
                tile.Shift(grown);
            }

            _developing.Shift(grown);
        }

        _arrangedWidth = width;
        _scrollTarget = Math.Clamp(_scrollTarget, 0, Limit);
        _scroll = Math.Clamp(_scroll, 0, Limit);
        var appearing = developing && !_developing.Visible;
        _developing.Visible = developing;
        if (developing)
        {
            _developing.Show(_studio.Run!);
            _developing.MoveTo(ToRect(_layout[_layout.Count - 1]), animate && !appearing);
        }

        UpdateTiles(animate);
    }

    private void UpdateTiles() => UpdateTiles(animate: true);

    private void UpdateTiles(bool animate)
    {
        _content.Position = new Vector2(Margin, MathF.Round(Margin - _scroll));
        _bar.Show(Size, _scroll, Limit);
        var ahead = Size.Y * 0.5f;
        var (first, last) = _layout.Between(_scroll - Margin - ahead, _scroll + Size.Y + ahead);
        last = Math.Min(last, _images.Count - 1);

        var gone = new HashSet<string>(_tiles.Keys);
        for (var index = first; index <= last; index++)
        {
            var image = _images[index];
            gone.Remove(image.Id);
            var place = ToRect(_layout[index]);
            var isNew = _known.Add(image.Id) && DateTimeOffset.Now - image.MadeAt < JustMade;
            if (!_tiles.TryGetValue(image.Id, out var tile))
            {
                tile = _spares.Count > 0 ? _spares.Pop() : NewTile();

                // A finished image starts where it was being made and slides to its place.
                var start = !isNew ? place
                    : image.Change is { } change ? _tiles.GetValueOrDefault(change.Of)?.Rect ?? place
                    : _studio.Run?.Set == _set && _developing.Size.X > 0 ? new Rect2(_developing.Position, _developing.Size)
                    : place;
                tile.Reset(start, develops: isNew);
                _tiles[image.Id] = tile;
            }

            tile.MoveTo(place, animate);
            tile.Show(
                _studio.Thumbnails.Get(image.Wall, image, () => _tiles.ContainsKey(image.Id)),
                image,
                _studio.Run is { } run && run.Source?.Id == image.Id ? run : null,
                hovered: _hovered == image.Id,
                focused: _focused == image.Id && HasFocus(true),
                selected: _studio.Selection.Contains(image.Id),
                selecting: _studio.Selection.IsActive);
        }

        Recycle(gone);
    }

    private WallTile NewTile()
    {
        var tile = new WallTile();
        _content.AddChild(tile);
        return tile;
    }

    private void Recycle(IEnumerable<string> ids)
    {
        foreach (var id in ids)
        {
            if (_tiles.Remove(id, out var tile))
            {
                tile.Visible = false;
                _spares.Push(tile);
            }
        }
    }

    private string? At(Vector2 position)
    {
        var point = position - _content.Position;
        foreach (var (id, tile) in _tiles)
        {
            if (tile.Rect.HasPoint(point))
            {
                return id;
            }
        }

        return null;
    }

    private void Hover(string? id)
    {
        if (id is null)
        {
            _bar.Near = false;
        }

        if (_hovered != id)
        {
            _hovered = id;
            MouseDefaultCursorShape = id is null ? CursorShape.Arrow : CursorShape.PointingHand;
            UpdateTiles();
        }
    }

    private void Reveal(int index)
    {
        var tile = _layout[index];
        if (tile.Y + Margin < _scrollTarget + Margin)
        {
            ScrollTo(tile.Y);
        }
        else if (tile.Bottom + (2 * Margin) > _scrollTarget + Size.Y)
        {
            ScrollTo(tile.Bottom + (2 * Margin) - Size.Y);
        }
    }

    private void ScrollTo(float position, bool atOnce = false)
    {
        _scrollTarget = Math.Clamp(position, 0, Limit);
        if (atOnce)
        {
            _scroll = _scrollTarget;
            UpdateTiles();
        }
    }

    private void DragBar(float y) => ScrollTo((float)(_bar.Ratio(y) * Limit), atOnce: true);

    private static Rect2 ToRect(TileRect tile) => new(tile.X, tile.Y, tile.Width, tile.Height);
}
