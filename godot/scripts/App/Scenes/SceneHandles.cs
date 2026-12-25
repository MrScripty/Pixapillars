using Godot;
using Pixapillars.Scenes;
using Pixapillars.Ui;

namespace Pixapillars.App;

/// <summary>
/// The handles on what is selected: arrows to move it along an axis, rings to
/// turn it around one and bars to stretch it. They keep their size on the
/// screen however far away the object is.
/// </summary>
public static class SceneHandles
{
    private const float Length = 92;
    private const float Gap = 0.2f;
    private const float Reach = 9;
    private const int RingParts = 64;

    // End on, a handle can't be seen or dragged sensibly.
    private const float ShortestOnScreen = 14;

    public static Color ColorOf(Axis axis) => axis switch
    {
        Axis.X => new Color("ff4d63"),
        Axis.Y => new Color("8fd43a"),
        _ => new Color("4a9dff"),
    };

    /// <summary>The handle under a point of the canvas, or null.</summary>
    public static Axis? At(IReadOnlyList<Handle> handles, Vector2 point)
    {
        var nearest = handles
            .Select(handle => (handle.Axis, Distance: handle.Lines.Select(line => Geometry2D.GetClosestPointToSegment(point, line.From, line.To).DistanceTo(point)).DefaultIfEmpty(float.MaxValue).Min()))
            .OrderBy(handle => handle.Distance)
            .FirstOrDefault((default, float.MaxValue));
        return nearest.Distance <= Reach ? nearest.Axis : null;
    }

    /// <summary>The handles of a tool around a place of the scene. The bars follow the object's own axes, given by its turn.</summary>
    public static IReadOnlyList<Handle> Around(SceneFinder finder, Viewpoint view, SceneTool tool, Vector3 center, Basis own)
    {
        if (finder.OnCanvas(center) is not { } middle)
        {
            return [];
        }

        var length = finder.PerPixel(center, view) * Length;
        var handles = new List<Handle>();
        foreach (var axis in Enum.GetValues<Axis>())
        {
            var direction = SceneFinder.Direction(axis);
            direction = tool == SceneTool.Size ? (own * direction).Normalized() : direction;
            if (tool == SceneTool.Turn)
            {
                handles.Add(new Handle(axis, Ring(finder, center, direction, length)));
            }
            else if (finder.OnCanvas(center + (direction * length)) is { } tip && tip.DistanceTo(middle) >= ShortestOnScreen)
            {
                handles.Add(new Handle(axis, [(middle.Lerp(tip, Gap), tip)]));
            }
        }

        return handles;
    }

    public static void Draw(Control control, SceneTool tool, IReadOnlyList<Handle> handles, Axis? hovered)
    {
        foreach (var (axis, lines) in handles)
        {
            var color = axis == hovered ? ColorOf(axis).Lightened(0.45f) : ColorOf(axis);
            foreach (var (from, to) in lines)
            {
                control.DrawLine(from, to, new Color(0, 0, 0, 0.3f), 5, antialiased: true);
            }

            foreach (var (from, to) in lines)
            {
                control.DrawLine(from, to, color, axis == hovered ? 3.5f : 2.5f, antialiased: true);
            }

            if (tool == SceneTool.Turn)
            {
                continue;
            }

            var (start, tip) = lines[0];
            var way = (tip - start).Normalized();
            if (tool == SceneTool.Move)
            {
                control.DrawColoredPolygon([tip + (way * 13), tip + (way.Orthogonal() * 6), tip - (way.Orthogonal() * 6)], color);
            }
            else
            {
                control.DrawSetTransform(tip, way.Angle());
                control.DrawRect(new Rect2(-6, -6, 12, 12), color);
                control.DrawSetTransform(Vector2.Zero);
            }
        }
    }

    /// <summary>The half of a ring that faces the viewer.</summary>
    private static (Vector2, Vector2)[] Ring(SceneFinder finder, Vector3 center, Vector3 axis, float radius)
    {
        var right = axis.Cross(MathF.Abs(axis.Y) < 0.9f ? Vector3.Up : Vector3.Right).Normalized();
        var up = axis.Cross(right);
        var lines = new List<(Vector2, Vector2)>();
        for (var part = 0; part < RingParts; part++)
        {
            var (from, to) = (Point(part), Point(part + 1));
            if ((from + to).Dot(finder.Facing) >= -0.02f && finder.OnCanvas(center + (from * radius)) is { } start && finder.OnCanvas(center + (to * radius)) is { } end)
            {
                lines.Add((start, end));
            }
        }

        return lines.ToArray();

        Vector3 Point(int part)
        {
            var angle = part * MathF.Tau / RingParts;
            return (right * MathF.Cos(angle)) + (up * MathF.Sin(angle));
        }
    }

    public sealed record Handle(Axis Axis, (Vector2 From, Vector2 To)[] Lines);
}
