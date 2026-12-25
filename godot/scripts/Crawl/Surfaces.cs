using System.Numerics;
using Pixapillars.Library;

namespace Pixapillars.Crawl;

/// <summary>A point to stand on: where the body is, which way is forward and which way is off the surface.</summary>
public readonly record struct Place(Vector2 Position, Vector2 Forward, Vector2 Up);

/// <summary>What the caterpillar can walk on now, in window coordinates.</summary>
/// <param name="Home">Where its tail rests in the logo.</param>
/// <param name="PanelEdge">The right edge of the side panel.</param>
/// <param name="Area">The visible part of the wall.</param>
/// <param name="Tiles">The images near the visible part, by identifier.</param>
/// <param name="Bottom">The bottom of the window.</param>
public sealed record Scene(
    Vector2 Home,
    float PanelEdge,
    TileRect Area,
    IReadOnlyDictionary<string, TileRect> Tiles,
    float Bottom);

/// <summary>A closed path along a rectangle with round corners, measured clockwise from the top left.</summary>
public readonly struct Loop
{
    private readonly TileRect _box;
    private readonly float _radius;
    private readonly bool _inside;

    private Loop(TileRect box, float radius, bool inside)
    {
        _box = box;
        _radius = Math.Min(radius, Math.Min(box.Width, box.Height) / 2);
        _inside = inside;
    }

    public float Length => (2 * (_box.Width + _box.Height)) - (8 * _radius) + (MathF.Tau * _radius);

    /// <summary>Around the outside of an image, half a body away from it.</summary>
    public static Loop Around(TileRect box, float half) =>
        new(new TileRect(box.X - half, box.Y - half, box.Width + (2 * half), box.Height + (2 * half)), half + 4, inside: false);

    /// <summary>Along the inside of a frame.</summary>
    public static Loop Inside(TileRect box, float half) =>
        new(new TileRect(box.X + half, box.Y + half, Math.Max(1, box.Width - (2 * half)), Math.Max(1, box.Height - (2 * half))), half + 10, inside: true);

    public Place At(float distance, int direction)
    {
        var rest = distance % Length;
        rest = rest < 0 ? rest + Length : rest;
        var across = _box.Width - (2 * _radius);
        var down = _box.Height - (2 * _radius);
        var arc = MathF.PI / 2 * _radius;
        var corner = new Vector2(_box.X + _radius, _box.Y);
        var forward = Vector2.UnitX;
        for (var side = 0; side < 4; side++)
        {
            var straight = side % 2 == 0 ? across : down;
            var outward = new Vector2(forward.Y, -forward.X);
            if (rest <= straight)
            {
                return Make(corner + (forward * rest), forward, direction);
            }

            rest -= straight;
            corner += forward * straight;
            if (rest <= arc || side == 3)
            {
                var angle = _radius > 0 ? rest / _radius : 0;
                var (sin, cos) = MathF.SinCos(angle);
                var center = corner - (outward * _radius);
                return Make(center + (((outward * cos) + (forward * sin)) * _radius), (forward * cos) - (outward * sin), direction);
            }

            rest -= arc;
            corner += (forward - outward) * _radius;
            forward = -outward;
        }

        return Make(corner, forward, direction);
    }

    private Place Make(Vector2 position, Vector2 forward, int direction)
    {
        var outward = new Vector2(forward.Y, -forward.X);
        return new Place(position, forward * direction, _inside ? -outward : outward);
    }
}

/// <summary>One part of the path the body follows. Its shape follows the images as they move.</summary>
public abstract class Leg
{
    /// <summary>How long the leg is; endless until the next one is chosen.</summary>
    public float Length { get; set; } = float.PositiveInfinity;

    /// <summary>The place at a distance along the leg, or null when what it stands on is gone.</summary>
    public abstract Place? At(float distance, Scene scene);

    /// <summary>The image the leg needs, if any.</summary>
    public virtual string? Tile => null;
}

public sealed class LineLeg : Leg
{
    private readonly Vector2 _from;
    private readonly Vector2 _forward;

    public LineLeg(Vector2 from, Vector2 to)
    {
        _from = from;
        _forward = Vector2.Normalize(to - from);
        Length = Vector2.Distance(from, to);
    }

    public override Place? At(float distance, Scene scene) =>
        new Place(_from + (_forward * distance), _forward, new Vector2(_forward.Y, -_forward.X));
}

/// <summary>Along the frame of the wall, or around an image when one is named.</summary>
public sealed class LoopLeg(string? tile, float start, int direction, float half) : Leg
{
    public override string? Tile => tile;

    public override Place? At(float distance, Scene scene) =>
        Of(tile, scene, half)?.At(start + (direction * distance), direction);

    public static Loop? Of(string? tile, Scene scene, float half)
    {
        if (tile is null)
        {
            return Loop.Inside(scene.Area, half);
        }

        return scene.Tiles.TryGetValue(tile, out var box) ? Loop.Around(box, half) : null;
    }
}

/// <summary>A step across from one leg to the next.</summary>
public sealed class BridgeLeg : Leg
{
    private readonly Leg _from;
    private readonly float _fromDistance;
    private readonly Leg _to;
    private readonly float _reach;

    public BridgeLeg(Leg from, float fromDistance, Leg to, Scene scene)
    {
        (_from, _fromDistance, _to) = (from, fromDistance, to);
        if (from.At(fromDistance, scene) is not { } a || to.At(0, scene) is not { } b)
        {
            Length = 1;
            return;
        }

        _reach = Vector2.Distance(a.Position, b.Position);
        var length = 0f;
        var last = a.Position;
        for (var part = 1; part <= 12; part++)
        {
            var next = Curve(a, b, part / 12f).Position;
            length += Vector2.Distance(last, next);
            last = next;
        }

        Length = Math.Max(1, length);
    }

    public override string? Tile => _to.Tile ?? _from.Tile;

    public override Place? At(float distance, Scene scene)
    {
        if (_from.At(_fromDistance, scene) is not { } a || _to.At(0, scene) is not { } b)
        {
            return null;
        }

        // Scrolling can pull the two sides apart further than a body can stretch.
        return Vector2.Distance(a.Position, b.Position) > _reach + 40
            ? null
            : Curve(a, b, Math.Clamp(distance / Length, 0, 1));
    }

    private static Place Curve(Place a, Place b, float t)
    {
        var pull = Vector2.Distance(a.Position, b.Position);
        var (t2, t3) = (t * t, t * t * t);
        var position = (a.Position * ((2 * t3) - (3 * t2) + 1))
            + (a.Forward * pull * (t3 - (2 * t2) + t))
            + (b.Position * ((-2 * t3) + (3 * t2)))
            + (b.Forward * pull * (t3 - t2));
        var heading = (a.Position * ((6 * t2) - (6 * t)))
            + (a.Forward * pull * ((3 * t2) - (4 * t) + 1))
            + (b.Position * ((-6 * t2) + (6 * t)))
            + (b.Forward * pull * ((3 * t2) - (2 * t)));
        var forward = heading.LengthSquared() > 0.001f ? Vector2.Normalize(heading) : b.Forward;
        return new Place(position, forward, Vector2.Lerp(a.Up, b.Up, t));
    }
}
