using Godot;
using Pixapillars.Library;
using Pixapillars.Pumas;
using Pixapillars.Ui;

namespace Pixapillars.App;

/// <summary>Names what is open and holds the controls for looking at it: search, filters and size.</summary>
public partial class WallHeader : HBoxContainer
{
    // Below this width the controls shrink, to leave room for the title.
    private const float Roomy = 760;
    private readonly Studio _studio;
    private readonly WallView _wall;
    private readonly Label _title = Layouts.Text(string.Empty, 17, null, Fonts.Strong);
    private readonly Label _count = Layouts.Text(string.Empty, 13, Palette.Muted);
    private readonly UiButton _showAll = new("Show all", "close") { SizeFlagsVertical = SizeFlags.ShrinkCenter };
    private readonly UiButton _toRun = new("Go to the run") { SizeFlagsVertical = SizeFlags.ShrinkCenter };
    private readonly UiButton _lookDev = new("Look dev", "scene")
    {
        TooltipText = "Put images and 3D models in a scene and work on their materials, light and color",
        SizeFlagsVertical = SizeFlags.ShrinkCenter,
    };

    private readonly SearchField _search = new();
    private readonly UiButton _favorites = UiButton.OfIcon("heart", "Show favorites only");
    private readonly UiButton _shapes = UiButton.OfIcon("cube", "Show 3D models only");
    private readonly UiButton _folder = UiButton.OfIcon("folder", "Open this wall's folder");
    private readonly ValueSlider.Track _tileSize = new()
    {
        MinValue = WallView.MinimumRow,
        MaxValue = WallView.MaximumRow,
        Step = 1,
        CustomMinimumSize = new Vector2(96, 24),
        SizeFlagsVertical = SizeFlags.ShrinkCenter,
        TooltipText = "Image size (Ctrl and scroll)",
        AccessibilityName = "Image size",
    };

    public WallHeader(Studio studio, WallView wall)
    {
        _studio = studio;
        _wall = wall;
        this.Gap(6);
        _title.TextOverrunBehavior = _count.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        _title.ClipText = _count.ClipText = true;
        _title.MouseFilter = MouseFilterEnum.Stop;
        var names = new VBoxContainer { Alignment = AlignmentMode.Center }.Gap(1).With(_title, _count).Grow();
        this.With(names, _showAll, _toRun, _lookDev, _search, _favorites, _shapes, _folder, new Glyph("grid-small"), _tileSize, new Glyph("grid-large"));
        _showAll.Pressed += studio.Sorting.ShowAll;
        _toRun.Pressed += () =>
        {
            if (_studio.Run is { } run)
            {
                _studio.Show(run.Set);
            }
        };
        _lookDev.Pressed += () => LookDevAsked?.Invoke(_lookDev);
        _search.Asked += words => _ = _studio.Sorting.SearchAsync(words);
        _favorites.Pressed += () => _studio.Sorting.ShowFavorites(!_studio.Sorting.FavoritesOnly);
        _shapes.Pressed += () => _studio.Sorting.ShowShapes(!_studio.Sorting.ShapesOnly);
        _folder.Pressed += () =>
        {
            switch (_studio.Open)
            {
                case Wall open:
                    // With 3D models there are two folders inside.
                    OS.ShellOpen(open.Images.Any(image => image.Shape is not null)
                        ? _studio.Store.WallDirectory(open)
                        : _studio.Store.ImageDirectory(open));
                    break;
                case { } set:
                    _ = _studio.Book.ExportAsync(set);
                    break;
            }
        };
        _tileSize.ValueChanged += value =>
        {
            if (Math.Abs(value - _studio.Preferences.TileHeight) >= 1)
            {
                _wall.RowHeight = (float)value;
                _studio.ChangePreferences(preferences => preferences with { TileHeight = value });
            }
        };
        Resized += () =>
        {
            var isNarrow = Size.X < Roomy;
            _search.CustomMinimumSize = new Vector2(isNarrow ? 128 : 186, 36);
            _tileSize.CustomMinimumSize = new Vector2(isNarrow ? 60 : 96, 24);
        };
        studio.Changed += Refresh;
        studio.WallChanged += Refresh;
    }

    /// <summary>The user wants to work on a scene. Comes with the button, to open a list at.</summary>
    public event Action<Control>? LookDevAsked;

    public void FocusSearch() => _search.GrabFocus();

    private void Refresh()
    {
        var set = _studio.Open;
        var sorting = _studio.Sorting;
        var images = set?.Images ?? [];
        _title.Text = set?.Title.ReplaceLineEndings(" ") ?? string.Empty;
        _title.TooltipText = set?.Title ?? string.Empty;
        _count.Text = set is null ? string.Empty : Describe(images.Count);
        _count.TooltipText = _count.Text;
        _showAll.Visible = sorting.IsFiltered;
        _toRun.Visible = _studio.Run is { } run && run.Set != set;
        _favorites.Disabled = set is null;
        _folder.Disabled = images.Count == 0;
        _folder.TooltipText = set is null or Wall ? "Open this wall's folder" : "Copy the files to a folder and open it";
        _shapes.Visible = sorting.ShapesOnly || images.Any(image => image.Shape is not null);
        _shapes.Show(string.Empty, sorting.ShapesOnly ? "cube-full" : "cube", ButtonKind.Quiet);
        _shapes.IconColor = sorting.ShapesOnly ? Palette.Safelight : null;
        _favorites.Show(string.Empty, sorting.FavoritesOnly ? "heart-full" : "heart", ButtonKind.Quiet);
        _favorites.IconColor = sorting.FavoritesOnly ? Palette.Safelight : null;
        _search.Show(sorting.Search?.Words, _studio.Models.Missing(ModelJob.Search), images.Count > 0);
        _tileSize.SetValueNoSignal(_studio.Preferences.TileHeight);
        _tileSize.QueueRedraw();
    }

    /// <summary>How many images are shown, and what a model is doing with them.</summary>
    private string Describe(int count)
    {
        var sorting = _studio.Sorting;
        var images = Words.Count(count, "image", "images");
        if (sorting.Search is { Vector: null })
        {
            return _studio.Models.LoadingFor == ModelJob.Search ? _studio.Models.Loading! : "Searching";
        }

        var shown = sorting switch
        {
            { Search: not null, Reading.Job: ModelJob.Search } => $"Best matches first, reading image {Position(sorting.Reading)}",
            { Search: not null } => $"{sorting.Shown.Count:N0} of {images}, best matches first",
            { IsFiltered: true } => $"{sorting.Shown.Count:N0} of {images}",
            _ => images,
        };
        return sorting.Reading switch
        {
            { Job: ModelJob.Labels } reading => $"{shown}, labelling {Position(reading)}",
            { } reading when sorting.Search is null => $"{shown}, preparing search {Position(reading)}",
            _ => shown,
        };

        static string Position(ReadingState reading) => $"{Math.Min(reading.Done + 1, reading.Total):N0} of {reading.Total:N0}";
    }

    /// <summary>Finds images by what they show. Enter searches, clearing it shows everything again.</summary>
    private sealed partial class SearchField : LineEdit
    {
        private string? _asked;

        public SearchField()
        {
            PlaceholderText = "Search images";
            AccessibilityName = "Search images by what they show";
            SizeFlagsVertical = SizeFlags.ShrinkCenter;
            ClearButtonEnabled = true;
            AddThemeStyleboxOverride("normal", Inset(Boxes.Round(Palette.Raised, 9, 12, 7)));
            AddThemeStyleboxOverride("read_only", Inset(Boxes.Round(Palette.Raised with { A = 0.5f }, 9, 12, 7)));
            AddThemeStyleboxOverride("focus", Inset(Boxes.Outline(Palette.Safelight, 9, 2, 12, 7)));
            TextSubmitted += Ask;
            TextChanged += text =>
            {
                if (text.Length == 0)
                {
                    Ask(text);
                }
            };

            static StyleBoxFlat Inset(StyleBoxFlat box)
            {
                box.ContentMarginLeft = 34;
                return box;
            }
        }

        public event Action<string>? Asked;

        public void Show(string? search, string? missing, bool hasImages)
        {
            Editable = missing is null && hasImages;
            TooltipText = missing ?? "Describe what you are looking for and press Enter (Ctrl+F)";
            if (search != _asked)
            {
                _asked = search;
                Text = search ?? string.Empty;
            }
        }

        public override void _GuiInput(InputEvent @event)
        {
            if (@event.IsActionPressed("ui_cancel"))
            {
                Text = string.Empty;
                Ask(string.Empty);
                ReleaseFocus();
                AcceptEvent();
            }
        }

        public override void _Draw() => this.DrawIcon("search", new Vector2(18, Size.Y / 2), 18, Palette.Muted);

        private void Ask(string text)
        {
            _asked = text.Trim().Length == 0 ? null : text.Trim();
            Asked?.Invoke(text);
        }
    }

    private sealed partial class Glyph : Control
    {
        private readonly string _icon;

        public Glyph(string icon)
        {
            _icon = icon;
            CustomMinimumSize = new Vector2(20, 36);
            MouseFilter = MouseFilterEnum.Ignore;
        }

        public override void _Draw() => this.DrawIcon(_icon, Size / 2, 16, Palette.Faint);
    }
}
