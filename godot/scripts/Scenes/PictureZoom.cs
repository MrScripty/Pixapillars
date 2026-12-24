using System.Numerics;

namespace Pixapillars.Scenes;

/// <summary>
/// Where a picture lies in the space it is shown in. It fits the space at
/// first, and it can be enlarged and moved, but never away from its edges.
/// </summary>
public sealed class PictureZoom
{
    /// <summary>How large one pixel of the picture can get on the screen.</summary>
    public const float LargestPixel = 8;

    private Vector2 _picture = Vector2.One;
    private Vector2 _space = Vector2.One;

    /// <summary>The point of the picture that is in the middle of the space, from 0 to 1.</summary>
    private Vector2 _middle = new(0.5f);

    /// <summary>How much larger the picture is than when it fits.</summary>
    public float Zoom { get; private set; } = 1;

    public bool IsEnlarged => Zoom > 1;

    /// <summary>How large one pixel of the picture is on the screen.</summary>
    public float PixelSize => Fitting * Zoom;

    public Vector2 Size => _picture * PixelSize;

    public Vector2 Position => (_space / 2) - (_middle * Size);

    private float Fitting => Math.Min(_space.X / _picture.X, _space.Y / _picture.Y);

    /// <summary>A small picture may already be shown larger than that, and then can't be enlarged.</summary>
    private float LargestZoom => Math.Max(1, LargestPixel / Fitting);

    /// <summary>Says how large the picture and the space are. What is in the middle stays there.</summary>
    public void Set(Vector2 picture, Vector2 space)
    {
        (_picture, _space) = (Vector2.Max(picture, Vector2.One), Vector2.Max(space, Vector2.One));
        Change(Zoom, _middle);
    }

    /// <summary>Enlarges the picture, or makes it smaller again. What is at the point stays there.</summary>
    public void By(float factor, Vector2 point)
    {
        var held = (point - Position) / Size;
        var zoom = Math.Clamp(Zoom * factor, 1, LargestZoom);
        Change(zoom, held + (((_space / 2) - point) / (_picture * Fitting * zoom)));
    }

    /// <summary>Moves the picture by a distance on the screen.</summary>
    public void Move(Vector2 distance) => Change(Zoom, _middle - (distance / Size));

    public void Fit() => Change(1, new Vector2(0.5f));

    private void Change(float zoom, Vector2 middle)
    {
        Zoom = Math.Clamp(zoom, 1, LargestZoom);

        // No side comes further in than the edge of the space, and what is smaller than the space is centered.
        var margin = Vector2.Min(_space / 2 / Size, new Vector2(0.5f));
        _middle = Vector2.Clamp(middle, margin, Vector2.One - margin);
    }
}
