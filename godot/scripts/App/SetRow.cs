using Godot;
using Pixapillars.Library;
using Pixapillars.Ui;

namespace Pixapillars.App;

/// <summary>A wall, group, project or scene in a list: its cover, its name and how much is in it.</summary>
public partial class SetRow : Button
{
    private const float Cover = 52;
    private static readonly Lazy<Shader> Shader = new(() => GD.Load<Shader>("res://shaders/tile.gdshader"));
    private readonly Studio _studio;
    private readonly float _right;
    private readonly StyleBoxFlat _box = Boxes.Round(Colors.Transparent, 10);
    private readonly ShaderMaterial _material = new() { Shader = Shader.Value };
    private readonly TextureRect _cover;
    private GalleryImage? _coverImage;
    private string _name = string.Empty;
    private string _facts = string.Empty;
    private bool _running;
    private float _hover;
    private float _focus;

    /// <param name="studio">The app's state.</param>
    /// <param name="right">The space to leave free at the right, for a button on top of the row.</param>
    public SetRow(Studio studio, float right = 0)
    {
        _studio = studio;
        _right = right;
        CustomMinimumSize = new Vector2(0, 68);
        MouseDefaultCursorShape = CursorShape.PointingHand;
        _material.SetShaderParameter("size", new Vector2(Cover, Cover));
        _material.SetShaderParameter("radius", 7f);
        _material.SetShaderParameter("loaded", 1f);
        _cover = new TextureRect
        {
            Material = _material,
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            Position = new Vector2(8, 8),
            Size = new Vector2(Cover, Cover),
            MouseFilter = MouseFilterEnum.Ignore,
            Visible = false,
        };
        AddChild(_cover);
    }

    public IPictureSet? Shown { get; private set; }

    /// <summary>The end says when a wall was used last or how many groups a project has.</summary>
    public void Show(IPictureSet set, string name, string? end)
    {
        Shown = set;
        var images = set.Images;
        var shapes = images.Count(image => image.Shape is not null);
        _running = _studio.Run?.Set == set;
        _name = name.ReplaceLineEndings(" ");
        _facts = string.Join(", ", new[]
        {
            $"{Words.Count(images.Count, "image", "images")}{(shapes > 0 ? $" ({shapes:N0} in 3D)" : string.Empty)}",
            _running ? "running now" : end,
        }.OfType<string>());
        _coverImage = images.LastOrDefault(image => image.Favorite) ?? images.LastOrDefault();
        AccessibilityName = $"{_name}, {_facts}";
        TooltipText = name.Length > 34 ? name : string.Empty;
        QueueRedraw();
    }

    /// <summary>Shows a scene, which has a sign instead of a cover.</summary>
    public void ShowScene(string name, string facts)
    {
        (Shown, _running, _name, _facts, _coverImage) = (null, false, name, facts, null);
        AccessibilityName = $"{_name}, {_facts}";
        TooltipText = name.Length > 34 ? name : string.Empty;
        QueueRedraw();
    }

    public override void _Process(double delta)
    {
        if (!IsVisibleInTree())
        {
            return;
        }

        UpdateCover();
        var before = (_hover, _focus);
        _hover = Motion.Approach(_hover, IsHovered() ? 1 : 0, delta, Motion.Quick);
        _focus = Motion.Approach(_focus, HasFocus(true) ? 1 : 0, delta, Motion.Quick);
        if (before != (_hover, _focus))
        {
            QueueRedraw();
        }
    }

    public override void _Draw()
    {
        var open = Shown is not null && _studio.Open == Shown;
        _box.BgColor = open ? Palette.Raised.Lerp(Palette.Lifted, _hover * 0.6f) : Palette.Raised with { A = _hover * 0.8f };
        DrawStyleBox(_box, new Rect2(Vector2.Zero, Size));
        if (!_cover.Visible)
        {
            DrawStyleBox(Boxes.Round(Palette.Lifted, 7), new Rect2(8, 8, Cover, Cover));
            if (Shown is null)
            {
                this.DrawIcon("scene", new Vector2(8 + (Cover / 2), 8 + (Cover / 2)), 28, Palette.Text);
            }
        }

        var left = Cover + 22;
        var width = Size.X - left - 12 - _right;
        this.DrawText(_name, left, width, Fonts.Medium, 14, Palette.Text, 24);
        this.DrawText(_facts, left, width, Fonts.Regular, 13, _running ? Palette.Safelight : Palette.Muted, 45);
        this.DrawFocusRing(_focus, 10);
    }

    /// <summary>Covers load only for rows on screen, so a long list stays light.</summary>
    private void UpdateCover()
    {
        if (_coverImage is not { } image || !GetViewportRect().Intersects(GetGlobalRect()))
        {
            _cover.Visible = _cover.Visible && _coverImage is not null;
            return;
        }

        // Asked again every frame, because the image stands in until its 3D model is drawn.
        if (_studio.Thumbnails.Get(image.Wall, image, () => IsInstanceValid(this)) is { } texture && (texture != _cover.Texture || !_cover.Visible))
        {
            var edge = Math.Min(texture.GetWidth(), texture.GetHeight());
            _material.SetShaderParameter("photo", texture);
            _material.SetShaderParameter("crop", new Vector2((float)edge / texture.GetWidth(), (float)edge / texture.GetHeight()));
            _cover.Texture = texture;
            _cover.Visible = true;
        }
    }
}
