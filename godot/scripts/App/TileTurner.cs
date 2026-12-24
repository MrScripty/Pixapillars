using Godot;
using Pixapillars.Library;
using Pixapillars.Ui;

namespace Pixapillars.App;

/// <summary>
/// Makes the 3D model under the pointer real, so it can be spun and tilted
/// right on the wall. All other tiles show drawings of theirs. When the
/// pointer leaves, the model eases back to the pose of its drawing.
/// </summary>
public sealed partial class TileTurner : Node
{
    public const float RadiansPerPixel = 0.011f;

    /// <summary>How long the pointer rests on a tile before its model is loaded, so passing over many loads none.</summary>
    private const double Patience = 0.25;
    private readonly GalleryStore _store;
    private readonly ShapeStage _stage = new();
    private GalleryImage? _wanted;
    private string? _placed;
    private string? _loading;
    private string? _unreadable;
    private double _waited;

    public TileTurner(GalleryStore store)
    {
        _store = store;
        AddChild(_stage);
    }

    /// <summary>The image whose model is on stage, or null.</summary>
    public string? ImageId { get; private set; }

    public Texture2D Picture => _stage.GetTexture();

    public bool IsReady(GalleryImage image) => _placed is not null && _placed == image.Shape?.File;

    /// <summary>Says which image is under the pointer, or null. With haste it is loaded at once.</summary>
    public void Want(GalleryImage? image, bool haste = false)
    {
        if (image?.Shape is null)
        {
            _wanted = null;
            return;
        }

        if (_wanted != image)
        {
            (_wanted, _waited) = (image, 0);
        }

        if (haste)
        {
            _waited = Patience;
        }
    }

    /// <summary>Holds the model still, as a finger on a spinning globe does.</summary>
    public void Hold() => _stage.Hold();

    public void Turn(Vector2 pixels) => _stage.Turn(pixels * RadiansPerPixel);

    /// <summary>Lets the model go; it keeps the speed it was dragged with for a while.</summary>
    public void Release() => _stage.Release();

    /// <summary>Draws in the size of the tile on screen.</summary>
    public void Fit(Vector2 size)
    {
        var pixels = (Vector2I)(size * GetWindow().ContentScaleFactor).Round();
        if (_stage.Size != pixels)
        {
            _stage.Size = pixels;
            _stage.Redraw();
        }
    }

    public override void _Process(double delta)
    {
        _waited += delta;
        if (_wanted?.Shape is { } shape)
        {
            if (shape.File == _placed)
            {
                _stage.StayAwake();
            }
            else if (_waited >= Patience && _loading is null && shape.File != _unreadable)
            {
                _ = LoadAsync(_wanted, shape);
            }
        }

        if (_placed is not null && _placed != _wanted?.Shape?.File && _stage.ReturnToRest())
        {
            Clear();
        }
    }

    private async Task LoadAsync(GalleryImage image, GalleryShape shape)
    {
        _loading = shape.File;
        var model = await ShapeStage.ReadAsync(_store.ShapePath(image.Wall, shape));
        _loading = null;
        if (model is null)
        {
            _unreadable = shape.File;
        }
        else if (_wanted?.Shape?.File == shape.File)
        {
            _stage.Place(model);
            (_placed, ImageId) = (shape.File, image.Id);
        }
        else
        {
            model.QueueFree();
        }
    }

    private void Clear()
    {
        _stage.Clear();
        (_placed, ImageId) = (null, null);
    }
}
