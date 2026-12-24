using Godot;
using Pixapillars.Crawl;
using Pixapillars.Library;
using Pixapillars.Ui;

namespace Pixapillars.App;

/// <summary>One image on the wall, shown as its 3D model once it has one.</summary>
public partial class WallTile : Control
{
    private const float DevelopSeconds = 1.5f;
    private static readonly Lazy<Shader> Shader = new(() => GD.Load<Shader>("res://shaders/tile.gdshader"));
    private static readonly Lazy<Texture2D> Blank = new(() =>
    {
        using var image = Image.CreateEmpty(1, 1, false, Image.Format.Rgb8);
        return ImageTexture.CreateFromImage(image);
    });

    private readonly ShaderMaterial _material = new() { Shader = Shader.Value };
    private readonly Heart _heart = new();
    private readonly Pick _pick = new();
    private readonly ShapeMark _mark = new();
    private Rect2 _target;
    private Texture2D? _photo;
    private Texture2D? _live;
    private bool _hovered;
    private bool _focused;
    private float _hover;
    private float _ring;
    private float _loaded;
    private float _develop = 1;

    public WallTile()
    {
        MouseFilter = MouseFilterEnum.Ignore;
        Material = _material;
        AddChild(_mark.Fill());
        AddChild(_heart);
        AddChild(_pick);
        _material.SetShaderParameter("safelight", new Vector3(Palette.Safelight.R, Palette.Safelight.G, Palette.Safelight.B));
        _material.SetShaderParameter("paper", new Vector3(Palette.Raised.R, Palette.Raised.G, Palette.Raised.B));
    }

    public Rect2 Rect => new(Position, Size);

    public void Reset(Rect2 place, bool develops)
    {
        (_target, _photo, _live, _hovered, _focused) = (place, null, null, false, false);
        (_hover, _ring, _loaded) = (0, 0, develops ? 1 : 0);
        _develop = develops && !Motion.Reduced ? 0 : 1;
        Position = place.Position;
        Size = place.Size;
        Visible = true;
        SetProcess(true);
    }

    public void MoveTo(Rect2 place, bool animate)
    {
        _target = place;
        if (!animate)
        {
            Position = place.Position;
            Size = place.Size;
        }

        SetProcess(true);
    }

    public void Shift(float y)
    {
        Position += new Vector2(0, y);
        _target.Position += new Vector2(0, y);
    }

    /// <summary>
    /// Shows its current state. The run is given only while it works on this
    /// image. While the user is selecting, every tile offers to be picked.
    /// </summary>
    public void Show(Texture2D? photo, GalleryImage image, ActiveRun? run, bool hovered, bool focused, bool selected, bool selecting)
    {
        if (photo is not null && _photo != photo)
        {
            _photo = photo;
            _material.SetShaderParameter("photo", _live ?? photo);
        }

        (_hovered, _focused) = (hovered, focused);
        _heart.Show(image.Favorite, hovered);
        _pick.Show(selected, hovered || selecting);
        _mark.Show(image.Shape is not null, run);
        SetProcess(true);
    }

    /// <summary>Shows a picture that moves in the place of the drawn one, or the drawn one again.</summary>
    public void ShowLive(Texture2D? live)
    {
        if (_live != live)
        {
            _live = live;
            _material.SetShaderParameter("photo", (live ?? _photo)!);
        }
    }

    public override void _Process(double delta)
    {
        var place = Motion.Approach(Rect, _target, delta, Motion.Smooth);
        Position = place.Position;
        Size = place.Size;
        _hover = Motion.Approach(_hover, _hovered ? 1 : 0, delta, Motion.Quick);
        _ring = Motion.Approach(_ring, _focused ? 1 : 0, delta, Motion.Quick);
        _loaded = Motion.Approach(_loaded, _photo is null ? 0 : 1, delta, Motion.Smooth);
        if (_photo is not null && _develop < 1)
        {
            _develop = Math.Min(1, _develop + ((float)delta / DevelopSeconds));
        }

        _material.SetShaderParameter("size", Size);
        _material.SetShaderParameter("hover", _hover);
        _material.SetShaderParameter("ring", _ring);
        _material.SetShaderParameter("loaded", _loaded);
        _material.SetShaderParameter("develop", _develop);
        _heart.Position = new Vector2(Size.X - 44, 0);
        _pick.Size = Size;
        QueueRedraw();

        var settled = _photo is null ? _loaded == 0 : _loaded == 1 && _develop >= 1;
        if (settled && place == _target && _hover == (_hovered ? 1 : 0) && _ring == (_focused ? 1 : 0))
        {
            SetProcess(false);
        }
    }

    public override void _Draw() => DrawTextureRect(Blank.Value, new Rect2(Vector2.Zero, Size), false);

    /// <summary>Says that an image is a 3D model, or how far it is from becoming one.</summary>
    private sealed partial class ShapeMark : Control
    {
        private const float CaptionShade = 92;
        private readonly StyleBoxFlat _badge = Boxes.Round(new Color(0, 0, 0, 0.5f), 6);
        private readonly RunCaption _caption = new() { Visible = false };
        private bool _isShape;

        public ShapeMark()
        {
            MouseFilter = MouseFilterEnum.Ignore;
            AddChild(_caption.Fill());
        }

        public void Show(bool isShape, ActiveRun? run)
        {
            _caption.Run = run;
            if (_isShape != isShape || _caption.Visible != run is not null)
            {
                _isShape = isShape;
                _caption.Visible = run is not null;
                QueueRedraw();
            }
        }

        public override void _Draw()
        {
            if (_caption.Visible)
            {
                // Dark enough for the words on any image, and only where they are.
                var shade = Math.Min(Size.Y, CaptionShade);
                Color dark = new(0, 0, 0, 0.82f), clear = new(0, 0, 0, 0);
                DrawPolygon(
                    [new Vector2(0, Size.Y - shade), new Vector2(Size.X, Size.Y - shade), Size, new Vector2(0, Size.Y)],
                    [clear, clear, dark, dark]);
            }
            else if (_isShape)
            {
                DrawStyleBox(_badge, new Rect2(9, Size.Y - 31, 32, 22));
                this.DrawText("3D", 16, 24, Fonts.Medium, 13, Palette.Text, Size.Y - 20);
            }
        }
    }

    /// <summary>The circle that picks an image, and the frame and check mark of a picked one.</summary>
    private sealed partial class Pick : Control
    {
        private readonly StyleBoxFlat _frame = Boxes.Outline(Palette.Text, 8, 3);
        private bool _picked;
        private bool _offered;
        private float _shown;
        private float _fill;

        public Pick() => MouseFilter = MouseFilterEnum.Ignore;

        public void Show(bool picked, bool offered)
        {
            (_picked, _offered) = (picked, offered);
            SetProcess(true);
        }

        public override void _Process(double delta)
        {
            var target = _picked || _offered ? 1 : 0;
            _shown = Motion.Approach(_shown, target, delta, Motion.Quick);
            _fill = Motion.Approach(_fill, _picked ? 1 : 0, delta, Motion.Quick);
            QueueRedraw();
            if (_shown == target && _fill == (_picked ? 1 : 0))
            {
                SetProcess(false);
            }
        }

        public override void _Draw()
        {
            if (_shown <= 0.01f)
            {
                return;
            }

            if (_fill > 0.01f)
            {
                _frame.BorderColor = Palette.Text with { A = _fill };
                DrawStyleBox(_frame, new Rect2(Vector2.Zero, Size));
            }

            var center = new Vector2(22, 22);
            DrawCircle(center, 11, new Color(0, 0, 0, 0.5f * _shown), filled: true, antialiased: true);
            DrawArc(center, 10, 0, Mathf.Tau, 40, Palette.Text with { A = _shown }, 1.7f, antialiased: true);
            if (_fill > 0.01f)
            {
                DrawCircle(center, 11, Palette.Text with { A = _fill }, filled: true, antialiased: true);
                this.DrawIcon("check", center, 16, Palette.Panel with { A = _fill });
            }
        }
    }

    private sealed partial class Heart : Control
    {
        private bool _favorite;
        private bool _offered;
        private float _shown;
        private float _pop;

        public Heart()
        {
            MouseFilter = MouseFilterEnum.Ignore;
            Size = new Vector2(44, 44);
        }

        public void Show(bool favorite, bool offered)
        {
            if (favorite && !_favorite && offered)
            {
                _pop = 1;
            }

            (_favorite, _offered) = (favorite, offered);
            SetProcess(true);
        }

        public override void _Process(double delta)
        {
            var target = _favorite || _offered ? 1 : 0;
            _shown = Motion.Approach(_shown, target, delta, Motion.Quick);
            _pop = Motion.Approach(_pop, 0, delta, Motion.Smooth);
            QueueRedraw();
            if (_shown == target && _pop == 0)
            {
                SetProcess(false);
            }
        }

        public override void _Draw()
        {
            if (_shown <= 0.01f)
            {
                return;
            }

            var center = Size / 2;
            DrawCircle(center, 15, new Color(0, 0, 0, 0.5f * _shown), filled: true, antialiased: true);
            this.DrawIcon(
                _favorite ? "heart-full" : "heart",
                center,
                18 + (_pop * 8),
                (_favorite ? Palette.Safelight : Palette.Text) with { A = _shown });
        }
    }
}

/// <summary>
/// The image being made. Pumas doesn't report progress for images, so the
/// caterpillar eats its way across at the pace of the previous ones.
/// </summary>
public partial class DevelopingTile : Control
{
    private static readonly Lazy<Shader> Shader = new(() => GD.Load<Shader>("res://shaders/developing.gdshader"));
    private readonly ShaderMaterial _material = new() { Shader = Shader.Value };
    private readonly ColorRect _paper = new() { MouseFilter = MouseFilterEnum.Ignore };
    private readonly RunCaption _caption = new();
    private Rect2 _target;
    private ActiveRun? _run;
    private float _shown;

    public DevelopingTile()
    {
        MouseFilter = MouseFilterEnum.Ignore;
        _paper.Material = _material;
        AddChild(_paper.Fill());
        AddChild(_caption.Fill());
        _material.SetShaderParameter("safelight", new Vector3(Palette.Safelight.R, Palette.Safelight.G, Palette.Safelight.B));
        VisibilityChanged += () => SetProcess(Visible);
    }

    public void Show(ActiveRun run)
    {
        if (_run?.Seed != run.Seed)
        {
            // Another image: its tile opens fresh in the first place.
            _shown = 0;
            _material.SetShaderParameter("seed", run.Seed % 97);
        }

        _run = run;
        _caption.Run = run;
    }

    public void MoveTo(Rect2 place, bool animate)
    {
        _target = place;
        if (!animate || Motion.Reduced)
        {
            Position = place.Position;
            Size = place.Size;
        }
        else if (_shown == 0)
        {
            Position = place.Position;
            Size = place.Size;
        }
    }

    public void Shift(float y)
    {
        Position += new Vector2(0, y);
        _target.Position += new Vector2(0, y);
    }

    public override void _Process(double delta)
    {
        if (_run is null)
        {
            return;
        }

        var place = Motion.Approach(new Rect2(Position, Size), _target, delta, Motion.Smooth);
        Position = place.Position;
        Size = place.Size;
        _shown = Motion.Approach(_shown, 1, delta, Motion.Smooth * 0.6f);
        Modulate = new Color(1, 1, 1, _shown);
        _material.SetShaderParameter("size", Size);
        _material.SetShaderParameter("clock", _caption.Clock);
        _material.SetShaderParameter("progress", RunCaption.Progress(_run));
    }
}

/// <summary>How far the current image or 3D model is, told by a caterpillar and in words.</summary>
public partial class RunCaption : Control
{
    private float _progress;

    public RunCaption() => MouseFilter = MouseFilterEnum.Ignore;

    public ActiveRun? Run { get; set; }

    public double Clock { get; private set; }

    /// <summary>
    /// What Pumas reports for a 3D model. For an image, time passed against
    /// the estimate: it slows near the end and never claims to be done.
    /// </summary>
    public static float Progress(ActiveRun run)
    {
        if (run.Shape is { } shape)
        {
            return (float)shape.Fraction;
        }

        if (run.WaitingFor is not null || run.EstimatedSeconds is not { } estimate || estimate <= 0)
        {
            return 0;
        }

        var passed = (DateTimeOffset.Now - run.StartedAt).TotalSeconds / estimate;
        return (float)(passed < 0.9 ? passed : 1 - (0.1 * Math.Exp((0.9 - passed) * 10)));
    }

    public override void _Process(double delta)
    {
        if (Run is null || !IsVisibleInTree())
        {
            _progress = 0;
            return;
        }

        if (!Motion.Reduced)
        {
            Clock += delta;
        }

        // Stages arrive in jumps; the caterpillar walks them.
        var target = Progress(Run);
        _progress = target < _progress ? target : Motion.Approach(_progress, target, delta, Motion.Smooth * 0.2f);
        QueueRedraw();
    }

    public override void _Draw()
    {
        if (Run is null)
        {
            return;
        }

        var left = 16f;
        var width = Size.X - 32;
        var y = Size.Y - 44;
        var estimated = (Run.EstimatedSeconds is not null || Run.Shape is not null) && Run.WaitingFor is null;
        var progress = estimated ? _progress : (float)((Clock * 0.07) % 1);
        Caterpillar.Draw(this, new Vector2(left, y), width, progress, (float)Clock, eats: estimated);
        this.DrawText(Describe(Run), left, width, Fonts.Medium, 13, Palette.Text, Size.Y - 21);
    }

    private static string Describe(ActiveRun run)
    {
        if (run.Stopping)
        {
            return "Stopping";
        }

        if (run.WaitingFor is { } reason)
        {
            var wait = Math.Max(0, (run.WaitingUntil - DateTimeOffset.Now).TotalSeconds);
            return $"{reason}, trying again in {Math.Ceiling(wait):0} s";
        }

        var passed = (DateTimeOffset.Now - run.StartedAt).TotalSeconds;
        if (run.Shape is { } shape)
        {
            var left = Math.Ceiling((run.EstimatedSeconds ?? 0) - passed);
            return left > 0 ? $"{shape.Stage}, about {Words.Duration(left)} left" : $"{shape.Stage}, {Words.Duration(passed)} so far";
        }

        if (run.EstimatedSeconds is not { } estimate)
        {
            return passed >= 8 ? $"The first image takes longest, {Math.Floor(passed):0} s"
                : run.Source is null ? "Starting" : "Changing";
        }

        var remaining = Math.Ceiling(estimate - passed);
        return remaining > 0 ? $"About {Words.Duration(remaining)} left" : "Almost done";
    }
}

/// <summary>The app's mark: a small pixel caterpillar.</summary>
public static class Caterpillar
{
    private const int Segments = Wanderer.Count;
    private const float Block = Wanderer.Block;
    private const float Step = Wanderer.Spacing;
    private const float Pace = 7;
    private const float Swing = 1.5f;

    /// <summary>Draws it along a line; when it eats, the line behind it is gone.</summary>
    public static void Draw(Control control, Vector2 start, float width, float progress, float clock, bool eats)
    {
        var length = Segments * Step;
        var tail = start.X + (progress * (width - length));
        if (eats)
        {
            for (var x = tail + length + 3; x < start.X + width; x += 6)
            {
                control.DrawRect(new Rect2(x, start.Y + Block - 2, 3, 2), Palette.Text with { A = 0.35f });
            }
        }

        Body(control, new Vector2(tail, start.Y), clock, 1);
    }

    /// <summary>
    /// A ripple runs from tail to head. Each segment swings forward while it
    /// is lifted and is carried back while it stands on the ground.
    /// </summary>
    public static void Body(Control control, Vector2 position, float clock, float scale)
    {
        for (var index = 0; index < Segments; index++)
        {
            var (reach, lift) = Stride(index, clock);
            var block = new Rect2(
                position + (new Vector2((index * Step) + reach, -lift) * scale),
                new Vector2(Block, Block) * scale);
            var head = index == Segments - 1;
            control.DrawRect(block, Shade(index));
            if (head)
            {
                control.DrawRect(new Rect2(block.Position + (new Vector2(4.5f, 2) * scale), new Vector2(2, 2.5f) * scale), Palette.OnLeaf);
            }
        }
    }

    /// <summary>Draws it anywhere and at any angle, with an edge that keeps it visible on photos.</summary>
    public static void Free(Control control, Wanderer wanderer)
    {
        var scale = wanderer.Scale;
        var edge = (scale - 1) / (Wanderer.WallScale - 1);
        Span<Vector2> centers = stackalloc Vector2[Segments];
        for (var index = 0; index < Segments; index++)
        {
            var place = wanderer.Segments[index];
            var (reach, lift) = Stride(index, wanderer.Clock);
            var moved = place.Position + (((place.Forward * reach) + (place.Up * lift)) * scale * wanderer.Ripple);
            centers[index] = new Vector2(moved.X, moved.Y);
            control.DrawSetTransform(centers[index], MathF.Atan2(place.Forward.Y, place.Forward.X));
            control.DrawRect(Centered(new Vector2(Block, Block) * scale).Grow(1.5f), Palette.OnLeaf with { A = 0.55f * edge }, antialiased: true);
        }

        for (var index = 0; index < Segments; index++)
        {
            var place = wanderer.Segments[index];
            control.DrawSetTransform(centers[index], MathF.Atan2(place.Forward.Y, place.Forward.X));
            control.DrawRect(Centered(new Vector2(Block, Block) * scale), Shade(index), antialiased: true);
        }

        var head = wanderer.Segments[^1];
        var eye = ((head.Forward * 1.5f) + (head.Up * 0.75f)) * scale;
        control.DrawSetTransform(centers[^1] + new Vector2(eye.X, eye.Y), MathF.Atan2(head.Forward.Y, head.Forward.X));
        control.DrawRect(Centered(new Vector2(2, 2.5f) * scale), Palette.OnLeaf, antialiased: true);
        control.DrawSetTransform(Vector2.Zero);
    }

    private static Rect2 Centered(Vector2 size) => new(-size / 2, size);

    private static (float Reach, float Lift) Stride(int index, float clock)
    {
        var phase = (clock * Pace) - (index * 1.05f);
        return (-MathF.Cos(phase) * Swing, Math.Max(0, MathF.Sin(phase)) * 5);
    }

    private static Color Shade(int index) =>
        index == Segments - 1 ? Palette.Leaf : Palette.Leaf.Darkened(0.1f + (0.07f * (Segments - 1 - index)));
}

public partial class WallScrollBar : Control
{
    private readonly StyleBoxFlat _box = Boxes.Round(Palette.Lifted, 4);
    private float _position;
    private float _limit;
    private float _active;

    public WallScrollBar() => MouseFilter = MouseFilterEnum.Ignore;

    public bool Near { get; set; }

    public bool Held { get; set; }

    private float Handle => Math.Max(44, Size.Y * Size.Y / (Size.Y + _limit));

    public void Show(Vector2 view, float position, float limit)
    {
        Position = new Vector2(view.X - 14, 0);
        Size = new Vector2(14, view.Y);
        (_position, _limit) = (position, limit);
        QueueRedraw();
    }

    public double Ratio(float y) => Math.Clamp((y - 6 - (Handle / 2)) / (Size.Y - 12 - Handle), 0, 1);

    public override void _Process(double delta)
    {
        var next = Motion.Approach(_active, Near || Held ? 1 : 0, delta, Motion.Quick);
        if (next != _active)
        {
            _active = next;
            QueueRedraw();
        }
    }

    public override void _Draw()
    {
        if (_limit <= 0)
        {
            return;
        }

        var width = 5 + (_active * 3);
        var y = 6 + (_position / _limit * (Size.Y - 12 - Handle));
        _box.BgColor = Palette.Lifted.Lerp(Palette.Muted, _active);
        DrawStyleBox(_box, new Rect2(Size.X - 4 - width, y, width, Handle));
    }
}
