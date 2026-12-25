using Godot;
using Pixapillars.Generation;
using Pixapillars.Library;
using Pixapillars.Pumas;
using Pixapillars.Scenes;
using Pixapillars.Ui;

namespace Pixapillars.App;

/// <summary>
/// Where a scene is planned: assets are painted into it in colors, each gets
/// words, and the versions a model makes of them are tried in their places.
/// </summary>
public sealed partial class GuidePanel : VBoxContainer
{
    private const float WordsHeight = 74;
    private const float StyleHeight = 40;
    private const float Swatch = 26;
    private static readonly int?[] Counts = [1, 4, 8, 16, null];
    private readonly Studio _studio;
    private readonly SceneDesk _desk;
    private readonly GuideWork _guide;
    private readonly SceneWork _work;
    private readonly Segmented _tool = new("Tool",
        ("Paint", "Drag to paint the picked asset, or a new one. Ctrl erases. (P)"), ("Erase", "Drag to take away. Ctrl paints. (E)"), ("Choose", "Turn the wheel over an asset to go through its versions. (V)"));

    private readonly ValueSlider _size = new("Brush size", "In pixels of the screen. Also with [ and ].", BrushSettings.Smallest, BrushSettings.Largest, 1, 0);
    private readonly Label _hint = Layouts.Paragraph(string.Empty, 13);
    private readonly VBoxContainer _rows = new VBoxContainer().Gap(2);
    private readonly UiButton _new = new("New asset", "plus") { TooltipText = "The next thing you paint is another asset, in the next color. (N)" };
    private readonly UiButton _shuffle = new("Shuffle", "dice") { TooltipText = "Tries any version of each asset that isn't locked. Assets with favorites use only those." };
    private readonly VBoxContainer _asset;
    private readonly VBoxContainer _shape;
    private readonly TextEdit _words = SetupPanel.PromptField("What the asset is", "A red clay teapot with a chipped spout", WordsHeight);
    private readonly Segmented _way = new("Make it", ("Cut out", "Alone on a plain background, which is cut away. The light of the scene falls on it."), ("In the scene", "Into the scene as it is behind it, with its light. It fits best from where the camera is now."));
    private readonly VersionStrip _versions;
    private readonly HBoxContainer _colors = new HBoxContainer().Gap(5);
    private readonly ValueSlider _away = new("Distance from the camera", "Farther away it gets larger, so that it looks the same from here.", 0.2, 30, 0.05, 2);
    private readonly UiButton _face = new("Face the camera", "camera") { TooltipText = "Turns it to where you look from" };
    private readonly UiButton _repaint = new("Clear paint") { TooltipText = "Takes away what was painted for it. Its versions stay." };
    private readonly TextEdit _style = SetupPanel.PromptField("Style of all assets", "Style of all, such as: watercolor, soft light", StyleHeight);
    private readonly Segmented _count = new("Versions of each", ("1", null), ("4", null), ("8", null), ("16", null), ("Until I stop", "Goes from asset to asset until you stop it"));
    private readonly UiButton _makeThis = new("Make this one");
    private readonly UiButton _makeAll = new("Make all", null, ButtonKind.Primary);
    private readonly Label _note = Layouts.Paragraph(string.Empty, 13);
    private readonly VBoxContainer _making;
    private string? _shownColors;

    public GuidePanel(Studio studio, PopoverLayer popovers, SceneCanvas canvas, GuideWork guide, SceneWork work)
    {
        (_studio, _desk, _guide, _work) = (studio, studio.Desk, guide, work);
        _versions = new VersionStrip(studio);
        _asset = new VBoxContainer().Gap(10).With(_words, _way, _versions);
        _shape = Sections.Section("Color and place", _colors, _away, Sections.Rows(2, _face, _repaint));
        _making = Sections.Section(
            "Make versions",
            _style,
            new ModelPicker(studio, popovers, ModelJob.Pictures, "Image model"),
            _count,
            _note,
            Sections.Rows(2, _makeThis, _makeAll),
            new WorkStatus(studio, work, WorkKind.Versions));
        this.Gap(16).With(
            new VBoxContainer().Gap(10).With(_tool, _size, _hint),
            new VBoxContainer().Gap(8).With(_rows, Sections.Rows(2, _new, _shuffle)),
            _asset,
            _making,
            _shape);

        _tool.Chosen += index => _desk.Use((GuideTool)index);
        _size.Changed += value => _desk.SizePaint((float)value);
        _new.Pressed += StartNew;
        _shuffle.Pressed += _desk.Shuffle;
        _words.TextChanged += () =>
        {
            if (_desk.Asset is { } asset)
            {
                _desk.DescribeAsset(asset.Id, Within(_words));
            }
        };
        _style.TextChanged += () => _desk.Change(scene => scene with { Style = Within(_style) }, "style");
        foreach (var field in new[] { _words, _style })
        {
            field.GuiInput += @event => SetupPanel.SkipTabs(field, @event);
            field.FocusExited += _desk.Settle;
        }

        _way.Chosen += index => _desk.ChangeAssets(block => block with { InScene = index == 1 });
        _away.Changed += value => Slide((float)value);
        _away.Settled += _desk.Settle;
        _face.Pressed += canvas.FaceCamera;
        _repaint.Pressed += () => _desk.PaintAsset(_desk.Asset!.Id, [], null);
        _count.Chosen += index => _studio.ChangePreferences(preferences => preferences with { AssetVersions = Counts[index] });
        _makeAll.Pressed += () => Make(null);
        _makeThis.Pressed += () => Make(_desk.Asset!.Block!.Key);
        foreach (var color in Guiding.Colors)
        {
            var dot = new ColorDot(color, Swatch);
            dot.Pressed += () => _desk.ChangeAssets(block => block with { Color = color.Color });
            _colors.AddChild(dot);
        }

        _desk.Changed += Refresh;
        work.Changed += Refresh;
        studio.Changed += Refresh;
        studio.WallChanged += Refresh;
        VisibilityChanged += Refresh;
    }

    /// <summary>Lets the next stroke begin another asset.</summary>
    public void StartNew()
    {
        _desk.Select(null);
        _desk.Use(GuideTool.Paint);
    }

    private void Make(string? only)
    {
        // The paint would lie over what is made.
        _desk.Use(GuideTool.Choose);
        _ = _guide.MakeAsync(only, _studio.Preferences.AssetVersions);
    }

    private void Slide(float away)
    {
        if (_desk.Asset is { Block: { } block } asset && _desk.Scene is { View: var view })
        {
            var eye = Guiding.EyeOf(view);
            var now = (Guiding.PointAt(asset.Placement, block.ShownAspect, 0.5f, 0.5f) - eye).Length();
            _desk.Change(scene => scene.With(piece => piece.Id == asset.Id, piece => piece with { Placement = Guiding.Slide(piece.Placement, block.ShownAspect, eye, Math.Max(away, 0.05f) / now) }), $"away {asset.Id}");
        }
    }

    private void Refresh()
    {
        if (!IsVisibleInTree() || _desk.Scene is not { } scene)
        {
            return;
        }

        var assets = _desk.Assets;
        var asset = _desk.Asset;
        _tool.Selected = (int)_desk.GuideTool;
        _size.Visible = _desk.GuideTool != GuideTool.Choose;
        _size.Value = _desk.PaintSize;
        _hint.Text = _desk.GuideTool switch
        {
            GuideTool.Choose => assets.Count == 0 ? "Paint something first." : "Turn the wheel over an asset to change versions.",
            _ when asset is not null => "Shift and a click picks another asset.",
            GuideTool.Erase => "Pick the asset to erase from.",
            _ when assets.Count > 0 => "Drag in the scene to begin a new asset.",
            _ => "Drag in the scene to rough in a new asset. It stands where its lowest point touches the floor or another object.",
        };
        while (_rows.GetChildCount() > assets.Count)
        {
            var last = _rows.GetChild(_rows.GetChildCount() - 1);
            _rows.RemoveChild(last);
            last.QueueFree();
        }

        while (_rows.GetChildCount() < assets.Count)
        {
            _rows.AddChild(new AssetRow(_desk));
        }

        for (var index = 0; index < assets.Count; index++)
        {
            ((AssetRow)_rows.GetChild(index)).Show(assets[index]);
        }

        _new.Disabled = asset is null && _desk.GuideTool == GuideTool.Paint;
        _shuffle.Disabled = !assets.Any(piece => !piece.Hidden && !piece.Block!.IsKept && _desk.VersionsOf(piece).Count > 1);
        _asset.Visible = _shape.Visible = asset is not null;
        if (asset is { Block: { } block })
        {
            Set(_words, block.Prompt);
            _way.Selected = block.InScene ? 1 : 0;
            _way.Visible = block.Strokes.Count > 0;
            _versions.Show(asset);
            _away.Value = (Guiding.PointAt(asset.Placement, block.ShownAspect, 0.5f, 0.5f) - Guiding.EyeOf(scene.View)).Length();
            _repaint.Disabled = block.Strokes.Count == 0;
            if (_shownColors != block.Color)
            {
                _shownColors = block.Color;
                foreach (var dot in _colors.GetChildren().OfType<ColorDot>())
                {
                    dot.IsChosen = dot.Color == block.Color;
                }
            }
        }

        _making.Visible = assets.Count > 0;
        Set(_style, scene.Style);
        _count.Selected = Array.IndexOf(Counts, _studio.Preferences.AssetVersions);
        var model = _studio.Models.Current(ModelJob.Pictures) as ImageModel;
        _note.Visible = model is not null && (model.Reference is null || (!model.TakesMask && assets.Any(piece => piece.Block!.InScene)));
        _note.Text = model?.Reference is null
            ? $"{model?.DisplayName} can't be shown pictures. It follows the words and the view, but not the painted outline."
            : $"{model.DisplayName} takes no mask here, so it sees the painted color in the scene instead. Masks need Pumas 0.10.";
        var cannot = _work.Doing is not null ? "Wait until the current work is done, or stop it" : _studio.CannotWork ?? _studio.Models.Missing(ModelJob.Pictures);
        var ready = assets.Where(piece => !piece.Block!.IsKept && _guide.CannotMake(piece) is null).ToArray();
        var notAll = cannot ?? (ready.Length > 0 ? null : assets.Select(_guide.CannotMake).FirstOrDefault(reason => reason is not null) ?? "All assets are locked");
        var notThis = cannot ?? (asset is null ? "Pick an asset first" : _guide.CannotMake(asset));
        (_makeAll.Disabled, _makeAll.TooltipText) = (notAll is not null, notAll ?? $"Makes versions of {Words.Count(ready.Length, "asset", "assets")}, one after another");
        (_makeThis.Disabled, _makeThis.TooltipText) = (notThis is not null, notThis ?? "Makes versions of the picked asset, also when it is locked");
        _guide.Prepare();
    }

    private static string Within(TextEdit field) => field.Text.Length <= Block.LongestPrompt ? field.Text : field.Text[..Block.LongestPrompt];

    private static void Set(TextEdit field, string text)
    {
        // Setting it moves the caret, so what the user just typed is left alone.
        if (field.Text != text && !(field.HasFocus() && Within(field) == text))
        {
            field.Text = text;
        }
    }

    /// <summary>One asset: its color and name, and the version it shows with a way to the ones beside.</summary>
    private sealed partial class AssetRow : Button
    {
        private const float Buttons = 128;
        private readonly SceneDesk _desk;
        private readonly StyleBoxFlat _box = Boxes.Round(Colors.Transparent, 8);
        private readonly UiButton _before = UiButton.OfIcon("left", "Version before");
        private readonly UiButton _after = UiButton.OfIcon("right", "Next version");
        private readonly UiButton _keep = UiButton.OfIcon("unlock", "Lock this version");
        private readonly Label _count = Layouts.Text(string.Empty, 13, Palette.Muted);
        private Piece? _piece;
        private float _hover;

        public AssetRow(SceneDesk desk)
        {
            _desk = desk;
            CustomMinimumSize = new Vector2(0, 38);
            MouseDefaultCursorShape = CursorShape.PointingHand;
            _count.HorizontalAlignment = HorizontalAlignment.Center;
            _count.CustomMinimumSize = new Vector2(48, 0);
            var right = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.End }.Gap(0).With(_before, _count, _after, _keep);
            foreach (var button in new[] { _before, _after, _keep })
            {
                button.CustomMinimumSize = new Vector2(26, 30);
                button.SizeFlagsVertical = SizeFlags.ShrinkCenter;
            }

            (right.AnchorLeft, right.AnchorRight, right.AnchorBottom) = (1, 1, 1);
            (right.OffsetLeft, right.OffsetRight) = (-Buttons - 4, -4);
            AddChild(right);
            Pressed += () => desk.Select(_piece!.Id);
            _before.Pressed += () => desk.StepVersion(_piece!.Id, -1);
            _after.Pressed += () => desk.StepVersion(_piece!.Id, 1);
            _keep.Pressed += () => desk.Change(scene => scene.With(piece => piece.Id == _piece!.Id, piece => piece with { Block = piece.Block! with { IsKept = !piece.Block.IsKept } }));
        }

        public void Show(Piece piece)
        {
            _piece = piece;
            var count = _desk.VersionsOf(piece).Count;
            _count.Text = count == 0 ? "–" : $"{_desk.VersionAt(piece) + 1}/{count}";
            _before.Disabled = _after.Disabled = count < 2;
            var isKept = piece.Block!.IsKept;
            _keep.Show(string.Empty, isKept ? "lock" : "unlock", ButtonKind.Quiet);
            _keep.IconColor = isKept ? Palette.Safelight : null;
            _keep.TooltipText = _keep.AccessibilityName = isKept ? "Unlock, to make and try others" : "Lock this version. Make all and Shuffle leave it alone.";
            _keep.QueueRedraw();
            Modulate = new Color(1, 1, 1, piece.Hidden ? 0.55f : 1);
            AccessibilityName = $"{piece.Name}, {Guiding.NameOf(piece.Block.Color)}, {(count == 0 ? "no versions yet" : $"version {_desk.VersionAt(piece) + 1} of {count}")}";
            TooltipText = piece.Block.Prompt.Length > 0 ? piece.Block.Prompt : "Not described yet";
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
            if (_piece is not { Block: { } block } piece)
            {
                return;
            }

            _box.BgColor = _desk.IsSelected(piece.Id) ? Palette.Lifted : Palette.Raised with { A = _hover };
            DrawStyleBox(_box, new Rect2(Vector2.Zero, Size));
            DrawCircle(new Vector2(17, Size.Y / 2), 7, new Color(block.Color), antialiased: true);
            this.DrawText(piece.Name, 34, Size.X - 34 - Buttons - 8, Fonts.Medium, 14, block.Prompt.Trim().Length > 0 ? Palette.Text : Palette.Muted);
            this.DrawFocusRing(HasFocus(true) ? 1 : 0, 8);
        }
    }

    /// <summary>A color to choose.</summary>
    private sealed partial class ColorDot : Button
    {
        private bool _isChosen;

        public ColorDot(AssetColor color, float edge)
        {
            Color = color.Color;
            CustomMinimumSize = new Vector2(edge, edge);
            MouseDefaultCursorShape = CursorShape.PointingHand;
            TooltipText = AccessibilityName = $"Color: {color.Name}";
        }

        public string Color { get; }

        public bool IsChosen
        {
            get => _isChosen;
            set
            {
                _isChosen = value;
                QueueRedraw();
            }
        }

        public override void _Draw()
        {
            DrawCircle(Size / 2, (Size.X / 2) - 4, new Color(Color), antialiased: true);
            if (_isChosen)
            {
                DrawArc(Size / 2, (Size.X / 2) - 1, 0, Mathf.Tau, 40, Palette.Text, 1.8f, antialiased: true);
            }

            this.DrawFocusRing(HasFocus(true) ? 1 : 0, (int)(Size.X / 2));
        }
    }

    /// <summary>The versions around the shown one, with what can be done with it.</summary>
    private sealed partial class VersionStrip : VBoxContainer
    {
        private const float Edge = 57;
        private const int Shown = 10;
        private readonly Studio _studio;
        private readonly Label _title = Layouts.Text(string.Empty, 14, Palette.Muted);
        private readonly UiButton _favorite = UiButton.OfIcon("heart", "Favorite");
        private readonly UiButton _delete = UiButton.OfIcon("trash", "Delete this version. It goes to the trash.");
        private readonly HFlowContainer _tiles = new();
        private GalleryImage? _image;
        private string _key = string.Empty;

        public VersionStrip(Studio studio)
        {
            _studio = studio;
            _tiles.AddThemeConstantOverride("h_separation", 6);
            _tiles.AddThemeConstantOverride("v_separation", 6);
            this.Gap(6).With(new HBoxContainer().Gap(2).With(_title.Grow(), _favorite, _delete), _tiles);
            _favorite.Pressed += () => _ = studio.SetFavoriteAsync([_image!], !_image!.Favorite);
            _delete.Pressed += () => _ = studio.Desk.DropVersionAsync(_image!);
        }

        public void Show(Piece piece)
        {
            var versions = _studio.Desk.VersionsOf(piece);
            var at = _studio.Desk.VersionAt(piece);
            Visible = versions.Count > 0;
            _image = at < 0 ? null : versions[at];
            _title.Text = at < 0 ? Words.Count(versions.Count, "version", "versions") : $"Version {at + 1} of {versions.Count}";
            _favorite.Disabled = _image is null;
            _delete.Disabled = _image is null || _image.Id == piece.Block!.Source?.Image;
            _favorite.Show(string.Empty, _image?.Favorite == true ? "heart-full" : "heart", ButtonKind.Quiet);
            _favorite.IconColor = _image?.Favorite == true ? Palette.Safelight : null;
            var first = Math.Max(0, at) / Shown * Shown;
            var page = versions.Skip(first).Take(Shown).ToArray();
            var key = string.Join(' ', page.Select(image => $"{image.Id}{image.Favorite}").Append(_image?.Id).Append(piece.Id));
            if (key == _key)
            {
                return;
            }

            _key = key;
            foreach (var old in _tiles.GetChildren())
            {
                _tiles.RemoveChild(old);
                old.QueueFree();
            }

            foreach (var version in page)
            {
                var number = ++first;
                var isShown = version.Id == _image?.Id;
                var tile = new PictureTile(_studio, version, Edge, asImage: true)
                {
                    TooltipText = $"Version {number}{(version.Favorite ? ", a favorite" : string.Empty)}",
                    AccessibilityName = $"Version {number}{(isShown ? ", shown" : string.Empty)}",
                    Modulate = new Color(1, 1, 1, isShown ? 1 : 0.55f),
                };
                tile.Pressed += () => _studio.Desk.ShowVersion(piece.Id, version);
                _tiles.AddChild(tile);
            }
        }
    }
}
