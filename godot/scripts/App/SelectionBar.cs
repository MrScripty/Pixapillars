using Godot;
using Pixapillars.Library;
using Pixapillars.Ui;

namespace Pixapillars.App;

/// <summary>What can be done with the selected images. Floats above the wall while some are selected.</summary>
public partial class SelectionBar : PanelContainer
{
    private const float Margin = 20;

    // Below this width of the wall some buttons show only their icon.
    private const float Roomy = 780;
    private readonly Studio _studio;
    private readonly PopoverLayer _popovers;
    private readonly WallView _wall;
    private readonly Label _count = Layouts.Text(string.Empty, 14, null, Fonts.Medium);
    private readonly UiButton _group = new("Add to group", "plus") { TooltipText = "G" };
    private readonly UiButton _shapes = new("Make 3D", "cube");
    private readonly UiButton _lookDev = new("Look dev", "scene") { TooltipText = "Put them in a scene and work on their materials, light and color" };
    private readonly UiButton _change = new("Change", "edit") { TooltipText = "Describe a change and make a new version of each" };
    private readonly UiButton _favorite = UiButton.OfIcon("heart", "Favorite");
    private readonly UiButton _takeOut = UiButton.OfIcon("minus", "Take out of the group");
    private readonly UiButton _trash = UiButton.OfIcon("trash", "Move to trash");
    private readonly UiButton _clear = UiButton.OfIcon("close", "Clear the selection (Esc)");
    private IReadOnlyList<GalleryImage> _images = [];
    private float _shown;
    private bool _isNarrow;

    public SelectionBar(Studio studio, PopoverLayer popovers, WallView wall)
    {
        _studio = studio;
        _popovers = popovers;
        _wall = wall;
        Visible = false;
        var box = Boxes.Round(new Color("111111"), 13, 8, 8);
        box.ShadowColor = new Color(0, 0, 0, 0.4f);
        box.ShadowSize = 16;
        box.ShadowOffset = new Vector2(0, 5);
        AddThemeStyleboxOverride("panel", box);
        AddChild(new HBoxContainer().Gap(4).With(
            Layouts.Pad(_count, 10, 0, 10, 0), _group, _shapes, _lookDev, _change, _favorite, _takeOut, _trash, _clear));
        _group.Pressed += AskForGroup;
        _shapes.Pressed += () => _ = _studio.MakeShapesAsync(WithoutShape().ToArray());
        _lookDev.Pressed += () => LookDevAsked?.Invoke(_lookDev, _images);
        _change.Pressed += () => ChangeAsked?.Invoke();
        _favorite.Pressed += () => _ = _studio.SetFavoriteAsync(_images, !_images.All(image => image.Favorite));
        _takeOut.Pressed += () => _ = _studio.RemoveAsync(_images);
        _trash.Pressed += () => _ = _studio.TrashAsync(_images);
        _clear.Pressed += _studio.Selection.Clear;
        studio.Changed += Refresh;
        studio.WallChanged += Refresh;
    }

    /// <summary>The user wants to describe a change to the selected images.</summary>
    public event Action? ChangeAsked;

    /// <summary>The user wants the selected images in a scene. Comes with the button, to open a list at.</summary>
    public event Action<Control, IReadOnlyList<GalleryImage>>? LookDevAsked;

    /// <summary>How much of the wall's lower edge it covers, for what else floats there.</summary>
    public float Covered => _images.Count > 0 ? Size.Y + Margin : 0;

    public void AskForGroup() => GroupMenu.Open(_studio, _popovers, _group, _images, _studio.Selection.Clear);

    public override void _Process(double delta)
    {
        if (!Visible)
        {
            return;
        }

        _shown = Motion.Approach(_shown, _images.Count > 0 ? 1 : 0, delta, Motion.Smooth);
        Visible = _shown > 0;
        Modulate = new Color(1, 1, 1, _shown);
        var area = GetParentControl().Size;
        var isNarrow = area.X < Roomy;
        if (isNarrow != _isNarrow)
        {
            _isNarrow = isNarrow;
            _shapes.Show(isNarrow ? string.Empty : "Make 3D", "cube", ButtonKind.Filled);
            _change.Show(isNarrow ? string.Empty : "Change", "edit", ButtonKind.Filled);
            ResetSize();
        }

        Position = new Vector2((area.X - Size.X) / 2, area.Y - Size.Y - Margin + ((1 - _shown) * 14)).Round();
    }

    private IEnumerable<GalleryImage> WithoutShape() => _images.Where(image => image.Shape is null);

    private void Refresh()
    {
        _images = _studio.Selection.Images;
        FocusBehaviorRecursive = _images.Count > 0 ? FocusBehaviorRecursiveEnum.Inherited : FocusBehaviorRecursiveEnum.Disabled;
        if (_images.Count == 0)
        {
            // It fades out with what it said last.
            if (GetViewport()?.GuiGetFocusOwner() is { } owner && IsAncestorOf(owner))
            {
                _wall.GrabFocus(true);
            }

            return;
        }

        Visible = true;
        _count.Text = $"{_images.Count:N0} selected";
        var missing = WithoutShape().Count();
        var reason = _studio.CannotMakeShape ?? (missing == 0 ? "All of them have a 3D model already" : null);
        _shapes.Disabled = reason is not null;
        _shapes.TooltipText = reason ?? $"Makes {Words.Count(missing, "3D model", "3D models")} with the 3D settings of the Create panel";
        var favorite = _images.All(image => image.Favorite);
        _favorite.Show(string.Empty, favorite ? "heart-full" : "heart", ButtonKind.Quiet);
        _favorite.IconColor = favorite ? Palette.Safelight : null;
        _favorite.TooltipText = favorite ? "Remove from favorites" : "Favorite";
        _takeOut.Visible = _studio.Open is PictureGroup or Project;
        _takeOut.TooltipText = _studio.Open is Project ? "Take out of the project (Delete)" : "Take out of the group (Delete)";
        ResetSize();
    }
}
