using System.Numerics;

namespace Pixapillars.Crawl;

public enum WandererState
{
    /// <summary>Resting in the logo.</summary>
    Home,

    /// <summary>Walking along the frame or an image, or resting on it.</summary>
    Walking,

    /// <summary>Lost its footing and drops to the bottom of the wall.</summary>
    Falling,

    /// <summary>The run is over: it drops out of the window.</summary>
    Leaving,

    /// <summary>It drops back into the logo.</summary>
    Returning,
}

/// <summary>
/// The life of the caterpillar while images are being made. It walks out of
/// the logo, explores the wall, rides images and falls when they scroll away.
/// </summary>
public sealed class Wanderer(Random random)
{
    public const int Count = 6;
    public const float Block = 8;
    public const float Spacing = 9.5f;

    /// <summary>The size on the wall, against the size in the logo.</summary>
    public const float WallScale = 1.5f;

    /// <summary>The point in its stride where the logo shows it.</summary>
    public const float RestClock = 0.35f;

    private const float Pace = 52;
    private const float Stride = 1.5f;
    private const float Gravity = 1500;
    private const float Tick = 1 / 120f;
    private const float Half = Block * WallScale / 2;
    private readonly List<(Leg Leg, float Start)> _path = [];
    private readonly Place[] _segments = new Place[Count];
    private readonly Vector2[] _offsets = new Vector2[Count];
    private readonly Vector2[] _before = new Vector2[Count];
    private float _head;
    private float _stay;
    private float _rest;
    private float _air;
    private float _tickRest;
    private bool _rode;

    public WandererState State { get; private set; } = WandererState.Home;

    /// <summary>The body from tail to head.</summary>
    public IReadOnlyList<Place> Segments => _segments;

    public float Scale { get; private set; } = 1;

    public float Clock { get; private set; } = RestClock;

    /// <summary>How much it ripples: 0 lies flat, 1 is walking.</summary>
    public float Ripple { get; private set; } = 1;

    /// <summary>The image its head is on, if any.</summary>
    public string? Riding => State == WandererState.Walking && _path.Count > 0 ? LegAt(_head).Leg.Tile : null;

    private float Step => Spacing * Scale;

    /// <param name="active">Whether images are being made.</param>
    /// <param name="waiting">Whether the run is waiting, which makes it wait too.</param>
    public void Advance(float delta, bool active, bool waiting, Scene scene)
    {
        delta = Math.Min(delta, 0.05f);
        switch (State)
        {
            case WandererState.Home when active && !waiting:
                SetOff(scene);
                break;
            case WandererState.Walking when !active:
                Drop(WandererState.Leaving, 0);
                break;
            case WandererState.Falling when !active:
                State = WandererState.Leaving;
                break;
        }

        switch (State)
        {
            case WandererState.Walking:
                Walk(delta, waiting, scene);
                break;
            case WandererState.Falling:
                Tumble(delta, scene.Area.Bottom - Half, (scene.Area.X + Half, scene.Area.X + scene.Area.Width - Half));
                if (HasLanded(scene.Area.Bottom - Half))
                {
                    GetUp(scene);
                }

                break;
            case WandererState.Leaving:
                Tumble(delta, float.PositiveInfinity, null);
                if (_segments.All(segment => segment.Position.Y > scene.Bottom + 30))
                {
                    AppearAboveHome(scene);
                }

                break;
            case WandererState.Returning:
                Settle(delta, scene);
                break;
        }
    }

    private static Vector2 AtHome(Scene scene, int index) => scene.Home + new Vector2(index * Spacing, 0);

    private static float Ease(float value, float target, float delta, float speed) =>
        value + ((target - value) * (1 - MathF.Exp(-speed * delta)));

    private float Between(float low, float high) => low + ((high - low) * random.NextSingle());

    private void SetOff(Scene scene)
    {
        _path.Clear();
        (Scale, Clock, Ripple, _rest, _rode) = (1, RestClock, 1, 0, false);
        Array.Clear(_offsets);
        for (var index = 0; index < Count; index++)
        {
            _segments[index] = new Place(AtHome(scene, index), Vector2.UnitX, -Vector2.UnitY);
        }

        // Out of the logo, over the name and down the edge of the panel into the wall.
        var above = scene.Home.Y - 16;
        var edge = scene.PanelEdge + Half;
        _head = (Count - 1) * Spacing;
        Add(new LineLeg(scene.Home, AtHome(scene, Count - 1) + new Vector2(2, 0)));
        Cross(new LineLeg(new Vector2(scene.Home.X + 76, above), new Vector2(scene.PanelEdge - 14, above)), scene);
        Cross(new LineLeg(new Vector2(edge, above + 22), new Vector2(edge, Math.Max(above + 23, scene.Area.Y))), scene);
        var frame = Loop.Inside(scene.Area, Half);
        Cross(new LoopLeg(null, Nearest(frame, new Vector2(edge, scene.Area.Y + 30)), -1, Half), scene);
        _stay = 0;
        State = WandererState.Walking;
    }

    private void Walk(float delta, bool waiting, Scene scene)
    {
        Scale = Ease(Scale, WallScale, delta, 1.5f);
        _rest = waiting ? _rest : Math.Max(0, _rest - delta);
        var moving = !waiting && _rest <= 0;
        Ripple = Ease(Ripple, moving ? 1 : 0, delta, 7);
        if (moving)
        {
            _head += Pace * delta;
            Clock += delta * Stride;
            Choose(scene);
        }

        var lost = 0;
        for (var index = 0; index < Count; index++)
        {
            var (leg, start) = LegAt(_head - ((Count - 1 - index) * Step));
            var distance = _head - ((Count - 1 - index) * Step) - start;
            if (leg.At(distance, scene) is not { } target)
            {
                Fall(scene);
                return;
            }

            _offsets[index] *= MathF.Exp(-7 * delta);
            Turn(index, target with { Position = target.Position + _offsets[index] }, delta);
            if (leg.Tile is not null && !Holds(scene, target.Position))
            {
                lost++;
            }
        }

        if (lost >= Count / 2)
        {
            Fall(scene);
            return;
        }

        var tail = _head - (Count * Step);
        _path.RemoveAll(part => part.Start + part.Leg.Length < tail);
    }

    /// <summary>Decides at the end of a leg where to go next.</summary>
    private void Choose(Scene scene)
    {
        var (leg, start) = _path[^1];
        var walked = _head - start;
        if (walked < 0 || leg.At(walked, scene) is not { } here)
        {
            return;
        }

        if (leg.Tile is null)
        {
            if (walked >= _stay && !Hop(here, scene, scene.Tiles.Keys))
            {
                _stay = walked + 24;
            }

            return;
        }

        // Lie down for a while once the whole body is on top of an image.
        if (!_rode && here.Up.Y < -0.99f && walked > (Count * Step) + 10
            && leg.At(walked - (Count * Step), scene) is { } back && back.Up.Y < -0.99f)
        {
            _rode = true;
            _rest = Between(4, 9);
            return;
        }

        if (leg.At(walked + 34, scene) is { } ahead && !Holds(scene, ahead.Position))
        {
            // The rest of this image is out of sight, so step off onto the frame.
            Hop(here, scene, [null]);
        }
        else if (walked >= _stay)
        {
            var others = scene.Tiles.Keys.Where(tile => tile != leg.Tile).Cast<string?>();
            if (!Hop(here, scene, random.Next(3) == 0 ? others.Append(null) : others))
            {
                _stay = walked + 24;
            }
        }
    }

    /// <summary>Steps across to the best reachable point ahead, if there is one.</summary>
    private bool Hop(Place here, Scene scene, IEnumerable<string?> surfaces)
    {
        var best = 70f;
        LoopLeg? next = null;
        var length = 0f;
        foreach (var tile in surfaces)
        {
            if (LoopLeg.Of(tile, scene, Half) is not { } loop)
            {
                continue;
            }

            for (var at = 0f; at < loop.Length; at += 10)
            {
                var place = loop.At(at, 1);
                var way = place.Position - here.Position;
                var distance = way.Length();
                if (distance is < 10 or > 80 || !Holds(scene, place.Position))
                {
                    continue;
                }

                var direction = Vector2.Dot(place.Forward, here.Forward) >= 0 ? 1 : -1;
                if (tile is not null && place.Up.Y < -0.99f)
                {
                    // On top of an image, go the way that has the most room.
                    direction = at < scene.Tiles[tile].Width / 2 ? 1 : -1;
                }

                var cost = Math.Abs(distance - 34)
                    + (40 * (1 - Vector2.Dot(place.Forward * direction, here.Forward)))
                    + (30 * (1 - Vector2.Dot(way / distance, here.Forward)))
                    - (tile is not null && place.Up.Y < -0.99f ? 45 : 0)
                    + Between(0, 12);
                if (cost < best)
                {
                    best = cost;
                    next = new LoopLeg(tile, at, direction, Half);
                    length = loop.Length;
                }
            }
        }

        if (next is null)
        {
            return false;
        }

        var (leg, start) = _path[^1];
        leg.Length = _head - start;
        Cross(next, scene);
        _rode = false;
        _stay = next.Tile is null ? Between(160, 700) : length * Between(0.35f, 1.1f);
        return true;
    }

    private void Add(Leg leg) => _path.Add((leg, _path.Count == 0 ? 0 : _path[^1].Start + _path[^1].Leg.Length));

    private void Cross(Leg next, Scene scene)
    {
        var last = _path[^1].Leg;
        Add(new BridgeLeg(last, last.Length, next, scene));
        Add(next);
    }

    private (Leg Leg, float Start) LegAt(float distance)
    {
        for (var index = _path.Count - 1; index > 0; index--)
        {
            if (distance >= _path[index].Start)
            {
                return _path[index];
            }
        }

        return _path[0];
    }

    private void Turn(int index, Place target, float delta)
    {
        var last = _segments[index];
        var share = 1 - MathF.Exp(-14 * delta);
        var angle = MathF.Atan2(last.Forward.Y, last.Forward.X);
        var turn = MathF.Atan2(target.Forward.Y, target.Forward.X) - angle;
        turn = MathF.IEEERemainder(turn, MathF.Tau);
        var (sin, cos) = MathF.SinCos(angle + (turn * share));
        _segments[index] = new Place(target.Position, new Vector2(cos, sin), Vector2.Lerp(last.Up, target.Up, share));
    }

    private static bool Holds(Scene scene, Vector2 point) =>
        point.X >= scene.Area.X && point.X <= scene.Area.X + scene.Area.Width
        && point.Y >= scene.Area.Y && point.Y <= scene.Area.Bottom;

    private static float Nearest(Loop loop, Vector2 point)
    {
        var (best, nearest) = (0f, float.MaxValue);
        for (var at = 0f; at < loop.Length; at += 4)
        {
            var distance = Vector2.DistanceSquared(loop.At(at, 1).Position, point);
            if (distance < nearest)
            {
                (best, nearest) = (at, distance);
            }
        }

        return best;
    }

    private void Fall(Scene scene)
    {
        // A quick scroll can carry it far out of sight, so it falls from the edge it left by.
        for (var index = 0; index < Count; index++)
        {
            var place = _segments[index];
            _segments[index] = place with
            {
                Position = new Vector2(
                    place.Position.X,
                    Math.Clamp(place.Position.Y, scene.Area.Y, Math.Max(scene.Area.Y, scene.Area.Bottom - Half))),
            };
        }

        Drop(WandererState.Falling, 30);
    }

    private void Drop(WandererState state, float push)
    {
        State = state;
        (_air, _tickRest, _rest) = (0, 0, 0);
        for (var index = 0; index < Count; index++)
        {
            // Uneven little pushes make the body tumble.
            var speed = new Vector2(Between(-push, push), Between(-60, 0));
            _before[index] = _segments[index].Position - (speed * Tick);
        }
    }

    /// <summary>Moves the body as a chain of weights.</summary>
    private void Tumble(float delta, float floor, (float Left, float Right)? walls)
    {
        _air += delta;
        _tickRest += delta;
        Ripple = Ease(Ripple, 0.4f, delta, 6);
        Clock += delta * Stride * 1.6f;
        var points = _segments.Select(segment => segment.Position).ToArray();
        while (_tickRest >= Tick)
        {
            _tickRest -= Tick;
            for (var index = 0; index < Count; index++)
            {
                var speed = points[index] - _before[index];
                _before[index] = points[index];
                points[index] += speed + new Vector2(0, Gravity * Tick * Tick);
            }

            for (var pass = 0; pass < 6; pass++)
            {
                for (var index = 1; index < Count; index++)
                {
                    var apart = points[index] - points[index - 1];
                    var length = Math.Max(0.01f, apart.Length());
                    var fix = apart * ((length - Step) / length / 2);
                    points[index - 1] += fix;
                    points[index] -= fix;
                }
            }

            for (var index = 0; index < Count; index++)
            {
                if (walls is { } sides)
                {
                    points[index].X = Math.Clamp(points[index].X, sides.Left, sides.Right);
                }

                if (points[index].Y > floor)
                {
                    var speed = points[index] - _before[index];
                    points[index].Y = floor;
                    _before[index] = points[index] - new Vector2(speed.X * 0.8f, -Math.Abs(speed.Y) * 0.3f);
                }
            }
        }

        for (var index = 0; index < Count; index++)
        {
            var along = points[Math.Min(Count - 1, index + 1)] - points[Math.Max(0, index - 1)];
            var forward = along.LengthSquared() > 0.01f ? Vector2.Normalize(along) : _segments[index].Forward;
            _segments[index] = new Place(points[index], forward, _segments[index].Up);
        }
    }

    private bool HasLanded(float floor)
    {
        if (_air > 4)
        {
            return true;
        }

        for (var index = 0; index < Count; index++)
        {
            var moved = Vector2.Distance(_segments[index].Position, _before[index]) / Tick;
            if (_segments[index].Position.Y < floor - (3 * Step) || moved > 60)
            {
                return false;
            }
        }

        return _air > 0.2f;
    }

    /// <summary>Finds its feet on the bottom of the frame after a fall.</summary>
    private void GetUp(Scene scene)
    {
        var loop = Loop.Inside(scene.Area, Half);
        var (tail, head) = (_segments[0].Position, _segments[Count - 1].Position);
        var right = head.X >= tail.X;
        var middle = scene.Area.X + (scene.Area.Width / 2);
        if (Math.Abs(head.X - tail.X) < Step)
        {
            right = head.X < middle;
        }

        // The loop is measured clockwise, which is to the left along the bottom.
        var direction = right ? -1 : 1;
        var body = (Count - 1) * Step;
        var room = scene.Area.Width > (body + 60) ? body + 20 : 0;
        var from = right
            ? Math.Clamp(head.X, scene.Area.X + room, scene.Area.X + scene.Area.Width - 20)
            : Math.Clamp(head.X, scene.Area.X + 20, scene.Area.X + scene.Area.Width - room);
        var start = Nearest(loop, new Vector2(from, scene.Area.Bottom)) - (direction * body);
        _path.Clear();
        _head = body;
        var leg = new LoopLeg(null, start, direction, Half);
        Add(leg);
        for (var index = 0; index < Count; index++)
        {
            _offsets[index] = _segments[index].Position - leg.At(index * Step, scene)!.Value.Position;
        }

        (_rest, _rode, _stay) = (Between(0.8f, 1.6f), false, body + Between(60, 400));
        State = WandererState.Walking;
    }

    private void AppearAboveHome(Scene scene)
    {
        (Scale, Clock) = (1, RestClock);
        for (var index = 0; index < Count; index++)
        {
            var position = AtHome(scene, index) with { Y = -14 - (index * 5) };
            _segments[index] = new Place(position, Vector2.UnitX, -Vector2.UnitY);
        }

        Drop(WandererState.Returning, 0);
    }

    private void Settle(float delta, Scene scene)
    {
        if (_air < 0.9f)
        {
            Tumble(delta, scene.Home.Y, null);
            Clock = RestClock;
            return;
        }

        _air += delta;
        Ripple = Ease(Ripple, 1, delta, 10);
        for (var index = 0; index < Count; index++)
        {
            var goal = AtHome(scene, index);
            var position = Vector2.Lerp(_segments[index].Position, goal, 1 - MathF.Exp(-10 * delta));
            Turn(index, new Place(position, Vector2.UnitX, -Vector2.UnitY), delta);
        }

        if (_air > 1.6f)
        {
            State = WandererState.Home;
        }
    }
}
