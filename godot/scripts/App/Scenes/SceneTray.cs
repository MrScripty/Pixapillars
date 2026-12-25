using Godot;
using Pixapillars.Library;
using Pixapillars.Scenes;
using Pixapillars.Ui;

namespace Pixapillars.App;

/// <summary>The images of the project or the open wall along the bottom, to click or drag into the scene.</summary>
public sealed partial class SceneTray : HBoxContainer
{
    private const float Edge = 76;
    private const string AllGroups = "";
    private const string OnWall = "wall";

    // A wall can have thousands.
    private const int MostOfWall = 200;
    private readonly Studio _studio;
    private readonly Dropdown _groups;
    private readonly UiButton _addAll = new("Add all") { TooltipText = "Adds those that aren't in the scene yet" };
    private readonly HBoxContainer _tiles = new HBoxContainer().Gap(6);
    private readonly Label _empty = Layouts.Paragraph("There are no images yet. Go back, make some in the Create panel, and they appear here.", 13);
    private string? _source;
    private IReadOnlyList<(GalleryImage Image, PictureGroup? Group)> _shown = [];

    public SceneTray(Studio studio, PopoverLayer popovers)
    {
        _studio = studio;
        _groups = new Dropdown(popovers, "Group");
        _groups.Chosen += id =>
        {
            _source = id;
            Refresh();
        };
        _addAll.Pressed += () => studio.Desk.Add(Missing().ToArray());
        var scroll = new ScrollContainer { VerticalScrollMode = ScrollContainer.ScrollMode.Disabled, FollowFocus = true, CustomMinimumSize = new Vector2(0, Edge + 12) }.Grow();
        scroll.AddChild(_tiles);
        var files = new FilePicker("Choose 3D models", ("3D models", ModelFile.Extensions), several: true);
        files.Chosen += paths => _ = ImportAsync(paths);
        var import = new UiButton("Import") { TooltipText = "Brings in 3D models from GLB, glTF and FBX files. You can also drop them on the scene." };
        import.Pressed += files.Ask;
        this.Gap(14).With(
            new VBoxContainer { CustomMinimumSize = new Vector2(170, 0) }.Gap(6).With(_groups, new HBoxContainer().Gap(6).With(_addAll.Grow(), import.Grow())),
            _empty.Grow(),
            scroll,
            files);
        studio.WallChanged += Refresh;
        studio.Desk.Changed += Refresh;
        VisibilityChanged += Refresh;
    }

    /// <summary>The image of a drag that started here, or null for anything else.</summary>
    public static (GalleryImage Image, PictureGroup? Group)? Dragged(Studio studio, Variant data)
    {
        if (data.VariantType != Variant.Type.String || studio.Desk.Project is not { } project)
        {
            return null;
        }

        var id = data.AsString();
        var group = project.Groups.FirstOrDefault(group => group.Contains(id));
        return (group?.Find(id) ?? studio.Open?.Find(id)) is { } image ? (image, group) : null;
    }

    /// <summary>Imports 3D models and puts them in the open scene.</summary>
    public async Task ImportAsync(IReadOnlyList<string> paths)
    {
        var scene = _studio.Desk.Scene?.Id;
        var added = await _studio.Imports.AddAsync(paths);
        if (scene is not null && _studio.Desk.Scene?.Id == scene)
        {
            _studio.Desk.Add(added.Select(image => (image, (PictureGroup?)null)).ToArray());
        }
    }

    private IEnumerable<(GalleryImage Image, PictureGroup? Group)> Missing()
    {
        var there = _studio.Desk.Scene?.Pieces.Select(piece => piece.Picture).ToHashSet() ?? [];
        return _shown.Where(item => !there.Contains(new PictureName(item.Image.Wall.Id, item.Image.Id)));
    }

    private void Refresh()
    {
        if (!IsVisibleInTree() || _studio.Desk.Project is not { } project)
        {
            return;
        }

        var wall = _studio.Open is Wall ? _studio.Sorting.Shown.Reverse().Take(MostOfWall).ToArray() : [];
        var choices = project.Groups.Select(group => new Choice(group.Id, group.Name)).Prepend(new Choice(AllGroups, "All groups")).ToList();
        if (wall.Length > 0)
        {
            choices.Add(new Choice(OnWall, "On the wall", wall.Length == MostOfWall ? $"The newest {MostOfWall}" : null));
        }

        var source = choices.Any(choice => choice.Value == _source) ? _source!
            : wall.Length > 0 && project.Groups.All(group => group.Images.Count == 0) ? OnWall
            : AllGroups;
        _groups.Show(choices, source, "All groups");
        var next = source == OnWall
            ? wall.Select(image => (image, project.Groups.FirstOrDefault(group => group.Contains(image.Id)))).ToArray()
            : project.Groups.Where(group => source == AllGroups || group.Id == source)
                .SelectMany(group => group.Images.Select(image => (image, (PictureGroup?)group))).ToArray();
        _empty.Visible = next.Length == 0;
        var isSame = next.SequenceEqual(_shown);
        _shown = next;
        _addAll.Visible = source != OnWall;
        _addAll.Disabled = !Missing().Any();
        if (isSame)
        {
            return;
        }

        foreach (var old in _tiles.GetChildren())
        {
            _tiles.RemoveChild(old);
            old.QueueFree();
        }

        _tiles.With(next.Select(item => new Tile(_studio, item.Item1, item.Item2)).ToArray<Control>());
    }

    /// <summary>A picture that is added with a click or a drag.</summary>
    private sealed partial class Tile : PictureTile
    {
        private readonly GalleryImage _image;

        public Tile(Studio studio, GalleryImage image, PictureGroup? group)
            : base(studio, image, Edge)
        {
            _image = image;
            TooltipText = $"{image.Name ?? $"{group?.Name ?? "Image"} {image.Number}"}{(image.Shape is null ? string.Empty : ", 3D model")}";
            AccessibilityName = $"Add {TooltipText} to the scene";
            Pressed += () => studio.Desk.Add([(image, group)]);
        }

        public override Variant _GetDragData(Vector2 atPosition)
        {
            if (Picture is { } texture)
            {
                var ghost = new TextureRect
                {
                    Texture = texture,
                    ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
                    StretchMode = TextureRect.StretchModeEnum.KeepAspectCovered,
                    Size = new Vector2(Edge, Edge),
                    Position = new Vector2(-Edge / 2, -Edge / 2),
                    Modulate = new Color(1, 1, 1, 0.85f),
                };
                SetDragPreview(new Control().With(ghost));
            }

            return _image.Id;
        }
    }
}

/// <summary>A square button with a picture. It loads only while it is on screen.</summary>
public partial class PictureTile : Button
{
    private readonly Studio _studio;
    private readonly GalleryImage _image;
    private readonly bool _asImage;
    private readonly ShaderMaterial _material = new() { Shader = GD.Load<Shader>("res://shaders/tile.gdshader") };
    private readonly TextureRect _picture = new() { MouseFilter = MouseFilterEnum.Ignore, ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, Visible = false };
    private float _hover;

    /// <param name="studio">The app's state.</param>
    /// <param name="image">The image to show.</param>
    /// <param name="edge">The length of its sides.</param>
    /// <param name="asImage">Shows the image also when it has a 3D model.</param>
    public PictureTile(Studio studio, GalleryImage image, float edge, bool asImage = false)
    {
        (_studio, _image, _asImage) = (studio, image, asImage);
        CustomMinimumSize = new Vector2(edge, edge);
        MouseDefaultCursorShape = CursorShape.PointingHand;
        _picture.Material = _material;
        _material.SetShaderParameter("size", new Vector2(edge, edge));
        _material.SetShaderParameter("loaded", 1f);
        AddChild(_picture.Fill());
        if (image.Shape is not null && !asImage)
        {
            AddChild(new Mark { MouseFilter = MouseFilterEnum.Ignore }.Fill());
        }
    }

    protected Texture2D? Picture => _picture.Texture;

    public override void _Process(double delta)
    {
        if (!IsVisibleInTree() || !IsOnScreen())
        {
            return;
        }

        _hover = Motion.Approach(_hover, IsHovered() ? 1 : 0, delta, Motion.Quick);
        _material.SetShaderParameter("hover", _hover * 1.6f);
        _material.SetShaderParameter("ring", HasFocus(true) ? 1f : 0f);
        var texture = _asImage
            ? _studio.Thumbnails.GetImage(_image.Wall, _image, () => IsInstanceValid(this))
            : _studio.Thumbnails.Get(_image.Wall, _image, () => IsInstanceValid(this));
        if (texture is not null && texture != _picture.Texture)
        {
            var edge = Math.Min(texture.GetWidth(), texture.GetHeight());
            _material.SetShaderParameter("photo", texture);
            _material.SetShaderParameter("crop", new Vector2((float)edge / texture.GetWidth(), (float)edge / texture.GetHeight()));
            _picture.Texture = texture;
            _picture.Visible = true;
            QueueRedraw();
        }
    }

    public override void _Draw()
    {
        if (!_picture.Visible)
        {
            DrawStyleBox(Boxes.Round(Palette.Lifted, 8), new Rect2(Vector2.Zero, Size));
        }
    }

    private bool IsOnScreen()
    {
        for (var parent = GetParent(); parent is not null; parent = parent.GetParent())
        {
            if (parent is ScrollContainer scroll)
            {
                return scroll.GetGlobalRect().Intersects(GetGlobalRect());
            }
        }

        return true;
    }

    private sealed partial class Mark : Control
    {
        public override void _Draw()
        {
            DrawStyleBox(Boxes.Round(new Color(0, 0, 0, 0.5f), 5), new Rect2(5, Size.Y - 23, 26, 18));
            this.DrawText("3D", 10, 20, Fonts.Medium, 12, Palette.Text, Size.Y - 14);
        }
    }
}
