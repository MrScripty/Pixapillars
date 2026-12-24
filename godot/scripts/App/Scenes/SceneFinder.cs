using Godot;
using Pixapillars.Scenes;

namespace Pixapillars.App;

/// <summary>Finds places of the scene on the canvas and the other way around. Points on the canvas are in its own pixels.</summary>
/// <param name="stage">Has the camera.</param>
/// <param name="frame">Where on the canvas the picture is.</param>
public sealed class SceneFinder(SceneStage stage, Func<Rect2> frame)
{
    private const float Farthest = 400;

    /// <summary>Points at the viewer.</summary>
    public Vector3 Facing => stage.CameraBasis.Z.Normalized();

    public Basis Camera => stage.CameraBasis.Orthonormalized();

    public static Vector3 From(Triple triple) => new(triple.X, triple.Y, triple.Z);

    public static Triple To(Vector3 vector) => new(vector.X, vector.Y, vector.Z);

    public static Vector3 Direction(Axis axis) => From(Axes.Direction(axis));

    /// <summary>The place in fractions of the picture, as the stage has it.</summary>
    public Vector2 InPicture(Vector2 point) => (point - frame().Position) / frame().Size;

    /// <summary>Where a place of the scene is on the canvas, or null behind the camera.</summary>
    public Vector2? OnCanvas(Vector3 place) => stage.Place(place) is { } at ? (at * frame().Size) + frame().Position : null;

    /// <summary>How long one pixel is at a place of the scene.</summary>
    public float PerPixel(Vector3 place, Viewpoint view)
    {
        var target = From(view.Target);
        var depth = view.Distance - (place - target).Dot(Facing);
        return 2 * Math.Max(0.001f, depth) * MathF.Tan(Mathf.DegToRad(view.FieldOfView / 2)) / frame().Size.Y;
    }

    /// <summary>The point of a plane under the pointer, or null when the plane isn't there or too far away.</summary>
    public Vector3? OnPlane(Vector2 point, Vector3 normal, Vector3 through)
    {
        var (from, direction) = stage.Ray(InPicture(point));
        return new Plane(normal, through).IntersectsRay(from, direction) is { } hit && hit.DistanceTo(from) < Farthest ? hit : null;
    }

    /// <summary>How far along a line the pointer is, or null when the line points at the viewer.</summary>
    public float? AlongLine(Vector2 point, Vector3 through, Vector3 direction)
    {
        var (from, ray) = stage.Ray(InPicture(point));
        var slant = direction.Dot(ray);
        var spread = 1 - (slant * slant);
        if (spread < 0.0005f)
        {
            return null;
        }

        var between = through - from;
        var along = ((slant * ray.Dot(between)) - direction.Dot(between)) / spread;
        return float.IsFinite(along) && MathF.Abs(along) < Farthest ? along : null;
    }
}
