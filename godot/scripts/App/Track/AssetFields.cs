using Godot;
using Pixapillars.Library;
using Pixapillars.Scenes;
using Pixapillars.Tracking;
using Pixapillars.Ui;

namespace Pixapillars.App;

/// <summary>The status of an asset in its project, its versions, and the shots that use it.</summary>
public sealed partial class AssetFields : VBoxContainer
{
    private const float VersionEdge = 56;
    private const int MostShots = 8;
    private const int CompareEdge = 4096;
    private const int ShapeEdge = 1600;
    private readonly Studio _studio;
    private readonly Tracker _tracker;
    private readonly CompareView _compare;
    private readonly Label _title = Layouts.Text(string.Empty, 15, font: Fonts.Strong);
    private readonly ProgressButton _progress;
    private readonly HFlowContainer _tiles = new();
    private readonly VBoxContainer _versions = new VBoxContainer().Gap(8);
    private readonly UiButton _compareButton = new("Compare versions", "compare");
    private readonly UiButton _use = new("Use in all scenes", "scene");
    private readonly VBoxContainer _shots = new VBoxContainer().Gap(1);
    private readonly ShapePainter _painter = new();
    private GalleryImage? _image;
    private Project? _project;
    private string _key = string.Empty;
    private string _shown = string.Empty;

    public AssetFields(Studio studio, PopoverLayer popovers, CompareView compare)
    {
        (_studio, _tracker, _compare) = (studio, studio.Tracker, compare);
        _progress = new ProgressButton(popovers);
        _title.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        _tiles.AddThemeConstantOverride("h_separation", 6);
        _tiles.AddThemeConstantOverride("v_separation", 6);
        AddChild(_painter);
        _progress.Chosen += progress => _tracker.Try(() => _tracker.SetAsset(_project!, _key, progress, _tracker.Me));
        _compareButton.Pressed += Compare;
        _use.Pressed += () =>
        {
            var count = _tracker.UseVersion(_project!, _image!);
            _studio.Say($"{Words.Count(count, "object shows", "objects show")} this version now.");
        };
        this.Gap(12).With(
            _title,
            new HBoxContainer().With(_progress),
            _versions.With(_tiles, _compareButton, _use),
            _shots);
        _tracker.Changed += Refresh;
        studio.Changed += Refresh;
        VisibilityChanged += Refresh;
    }

    /// <summary>The user wants to see another version.</summary>
    public event Action<GalleryImage>? VersionAsked;

    /// <summary>The user wants to go to a shot that uses it.</summary>
    public event Action<Project, Scene, Shot>? ShotAsked;

    public void Show(GalleryImage image)
    {
        (_image, _key) = (image, ShotUses.KeyOf(image));
        Refresh();
    }

    private void Refresh()
    {
        if (_image is null || !GetParent<Control>().IsVisibleInTree())
        {
            return;
        }

        _project = _tracker.ProjectOf(_image);
        Visible = _project is not null;
        if (_project is not { } project || _tracker.FindAsset(project, _key) is not { } asset)
        {
            return;
        }

        _title.Text = $"In {project.Name}";
        var (progress, hasChanged) = _tracker.Of(project, asset);
        _progress.Show(progress, hasChanged, !_tracker.IsLocked(project));
        _versions.Visible = asset.Versions.Count > 1;
        var uses = _tracker.UsesOf(project, _key);
        var name = new PictureName(_image.Wall.Id, _image.Id);
        _use.Visible = project.Scenes.SelectMany(ShotUses.ByLights).Any(picture => picture != name && _tracker.KeyOf(picture) == _key) || project.Scenes.SelectMany(scene => scene.Pieces)
            .Any(piece => piece.Picture is { } picture && picture != name && _tracker.KeyOf(picture) == _key && (piece.Kind != PieceKind.Shape || _image.Shape is not null));
        _use.TooltipText = "Shows this version wherever the scenes of the project show another one";
        var shown = string.Join(' ', asset.Versions.Select(version => version.Id + version.Shape?.File).Append(_image.Id).Append(asset.Shown.Id)
            .Concat(uses.Select(use => $"{use.Shot.Id}{use.Shot.Name}{use.Scene.Name}{use.Use.IsSeen}{_tracker.Of(project, use.Scene, use.Shot)}")));
        if (shown == _shown)
        {
            return;
        }

        _shown = shown;
        Clear(_tiles);
        foreach (var version in asset.Versions)
        {
            var isUsed = version.Id == asset.Shown.Id;
            var tile = new PictureTile(_studio, version, VersionEdge)
            {
                TooltipText = (version.Change?.Prompt ?? "The image it began with") + (isUsed ? ". The project uses this one." : string.Empty),
                Modulate = new Color(1, 1, 1, version.Id == _image.Id ? 1 : 0.55f),
            };
            tile.AccessibilityName = $"Version: {tile.TooltipText}";
            tile.Pressed += () => VersionAsked?.Invoke(version);
            _tiles.AddChild(tile);
        }

        Clear(_shots);
        _shots.Visible = uses.Count > 0;
        _shots.AddChild(Layouts.Pad(Layouts.Text($"Used in {Words.Count(uses.Count, "shot", "shots")}", 13, Palette.Muted), 0, 0, 0, 4));
        foreach (var use in uses.Take(MostShots))
        {
            var status = _tracker.Of(project, use.Scene, use.Shot).Progress;
            var row = new MenuRow(new Choice(use.Shot.Id, use.Shot.Name, use.Scene.Name + (use.Use.IsSeen ? string.Empty : ", beside its picture")), icon: status.Icon()) { IconColor = status.Color() };
            row.Pressed += () => ShotAsked?.Invoke(project, use.Scene, use.Shot);
            _shots.AddChild(row);
        }

        if (uses.Count > MostShots)
        {
            _shots.AddChild(Layouts.Text($"and {uses.Count - MostShots} more", 13, Palette.Muted));
        }
    }

    private void Compare()
    {
        var versions = _tracker.VersionsOf(_key);
        var items = versions.Select((version, index) => new Comparable(
            $"{index + 1}. {version.Change?.Prompt ?? "The first"}{(version.Shape is null ? string.Empty : ", in 3D")}", () => PictureAsync(version))).ToArray();
        var shown = Math.Max(0, versions.ToList().FindIndex(version => version.Id == _image!.Id));
        _compare.Open(
            "Versions",
            items,
            shown == versions.Count - 1 ? shown - 1 : shown,
            shown == versions.Count - 1 ? shown : versions.Count - 1,
            action: index => ("Show the left one", () => VersionAsked?.Invoke(versions[index])));
    }

    /// <summary>Its 3D model if it has one, or else the image.</summary>
    private async Task<Image?> PictureAsync(GalleryImage image)
    {
        if (image.Shape is not { } shape)
        {
            return await RenderView.ReadAsync(_studio.Store.ImagePath(image.Wall, image), CompareEdge);
        }

        while (_painter.IsBusy)
        {
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        }

        var scale = ShapeEdge / (float)Math.Max(image.Width, image.Height);
        return await _painter.DrawAsync(_studio.Store.ShapePath(image.Wall, shape), new Vector2I((int)MathF.Round(image.Width * scale), (int)MathF.Round(image.Height * scale)));
    }

    private static void Clear(Container box)
    {
        foreach (var old in box.GetChildren())
        {
            box.RemoveChild(old);
            old.QueueFree();
        }
    }
}
