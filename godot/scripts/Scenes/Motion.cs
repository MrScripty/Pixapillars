using System.Text.Json.Serialization;

namespace Pixapillars.Scenes;

/// <summary>How something goes on from one key to the next.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<Pace>))]
public enum Pace
{
    /// <summary>Starts and ends gently, and passes through the keys between without stopping.</summary>
    Smooth,

    /// <summary>At the same speed all the way.</summary>
    Linear,

    /// <summary>Stays where it is until the next key.</summary>
    Hold,
}

/// <summary>Something that is set for one frame of a shot. The frames between two keys are worked out.</summary>
public interface IKey
{
    int Frame { get; init; }

    Pace Pace { get; init; }
}

/// <summary>Where the camera is at a frame.</summary>
public sealed record CameraKey(int Frame, Viewpoint View) : IKey
{
    public Pace Pace { get; init; }
}

/// <summary>Where an object is at a frame, and whether it can be seen from there on.</summary>
public sealed record PlaceKey(int Frame, Placement Placement, bool Hidden) : IKey
{
    public Pace Pace { get; init; }
}

/// <summary>
/// Works on lists of keys, which are always in the order of their frames with
/// at most one for each. Changes make new lists.
/// </summary>
public static class Keys
{
    public const int Most = 2000;

    public static bool AreValid<T>(IReadOnlyList<T>? keys, Func<T, bool> isValid)
        where T : class, IKey =>
        keys is { Count: <= Most } && keys.All(key => key is not null && key.Frame is >= 0 and < Shot.Longest && Enum.IsDefined(key.Pace) && isValid(key))
        && Enumerable.Range(1, Math.Max(0, keys.Count - 1)).All(index => keys[index - 1].Frame < keys[index].Frame);

    /// <summary>Adds a key, or replaces the one at its frame.</summary>
    public static IReadOnlyList<T> Set<T>(IReadOnlyList<T> keys, T key)
        where T : class, IKey => InOrder(keys.Where(other => other.Frame != key.Frame).Append(key));

    /// <summary>Moves the keys at some frames by the same amount. Those that come to lie on others replace them, and none leaves the front.</summary>
    public static IReadOnlyList<T> Move<T>(IReadOnlyList<T> keys, IReadOnlySet<int> frames, int by)
        where T : class, IKey
    {
        var moved = keys.Where(key => frames.Contains(key.Frame)).ToArray();
        if (moved.Length == 0 || by == 0)
        {
            return keys;
        }

        by = Math.Clamp(by, -moved[0].Frame, Shot.Longest - 1 - moved[^1].Frame);
        var places = moved.Select(key => key.Frame + by).ToHashSet();
        return InOrder(keys.Where(key => !frames.Contains(key.Frame) && !places.Contains(key.Frame)).Concat(moved.Select(key => At(key, key.Frame + by))));
    }

    public static IReadOnlyList<T> Remove<T>(IReadOnlyList<T> keys, IReadOnlySet<int> frames)
        where T : class, IKey => keys.Where(key => !frames.Contains(key.Frame)).ToArray();

    /// <summary>Gives every key another frame. Where two meet, the later one stays.</summary>
    public static IReadOnlyList<T> Retime<T>(IReadOnlyList<T> keys, Func<int, int> frame)
        where T : class, IKey => InOrder(keys.Select(key => At(key, Math.Clamp(frame(key.Frame), 0, Shot.Longest - 1))).GroupBy(key => key.Frame).Select(same => same.Last()));

    /// <summary>The camera at a frame. The list can't be empty.</summary>
    public static Viewpoint At(IReadOnlyList<CameraKey> keys, int frame)
    {
        var (index, share) = Find(keys, frame);
        if (share == 0)
        {
            return keys[index].View;
        }

        // Turns go the short way, so that a turn from 170 to -170 degrees doesn't go all around.
        var turns = new float[keys.Count];
        for (var key = 0; key < keys.Count; key++)
        {
            var turn = keys[key].View.Turn;
            turns[key] = key == 0 ? turn : turns[key - 1] + Around(turn - turns[key - 1]);
        }

        return new Viewpoint(
            new Triple(Value(key => keys[key].View.Target.X), Value(key => keys[key].View.Target.Y), Value(key => keys[key].View.Target.Z)),
            Around(Value(key => turns[key])),
            Value(key => keys[key].View.Tilt),
            Value(key => keys[key].View.Distance),
            Value(key => keys[key].View.Lens))
        {
            Blur = Value(key => keys[key].View.Blur),
        };

        float Value(Func<int, float> of) => Between(keys, index, share, of);
    }

    /// <summary>Where an object is at a frame, and whether it is hidden. The list can't be empty.</summary>
    public static (Placement Placement, bool Hidden) At(IReadOnlyList<PlaceKey> keys, int frame)
    {
        var (index, share) = Find(keys, frame);
        var from = keys[index];
        if (share == 0)
        {
            return (from.Placement, from.Hidden);
        }

        // Angles aren't shortened here, so an object can turn around several times between two keys.
        return (new Placement(
            Triple(place => place.Position),
            Triple(place => place.Turn),
            Value(place => place.Size))
        {
            Stretch = Triple(place => place.Stretch),
        }, from.Hidden);

        float Value(Func<Placement, float> of) => Between(keys, index, share, key => of(keys[key].Placement));

        Triple Triple(Func<Placement, Triple> of) => new(Value(place => of(place).X), Value(place => of(place).Y), Value(place => of(place).Z));
    }

    /// <summary>An angle as the same one between -180 and 180 degrees.</summary>
    public static float Around(float degrees) => degrees - (360 * MathF.Round(degrees / 360));

    /// <summary>The angle closest to another one that means the same direction.</summary>
    public static float Near(float degrees, float other) => other + Around(degrees - other);

    private static IReadOnlyList<T> InOrder<T>(IEnumerable<T> keys)
        where T : class, IKey => keys.OrderBy(key => key.Frame).ToArray();

    private static T At<T>(T key, int frame)
        where T : class, IKey => key switch
        {
            CameraKey camera => (T)(object)(camera with { Frame = frame }),
            PlaceKey place => (T)(object)(place with { Frame = frame }),
            _ => throw new ArgumentException("There are no other keys.", nameof(key)),
        };

    /// <summary>The key that counts at a frame, and how far it is to the next one. That is 0 where nothing is to be worked out.</summary>
    private static (int Index, float Share) Find<T>(IReadOnlyList<T> keys, int frame)
        where T : class, IKey
    {
        var index = 0;
        while (index + 1 < keys.Count && keys[index + 1].Frame <= frame)
        {
            index++;
        }

        return index + 1 == keys.Count || frame <= keys[index].Frame || keys[index].Pace == Pace.Hold
            ? (index, 0)
            : (index, (frame - keys[index].Frame) / (float)(keys[index + 1].Frame - keys[index].Frame));
    }

    /// <summary>
    /// A value between two keys. The curve of a smooth one never goes beyond
    /// the values of the keys on both sides, so what is valid at them is valid
    /// everywhere between.
    /// </summary>
    private static float Between<T>(IReadOnlyList<T> keys, int index, float share, Func<int, float> of)
        where T : class, IKey
    {
        var (from, to) = (of(index), of(index + 1));
        if (keys[index].Pace == Pace.Linear || from == to)
        {
            return from + ((to - from) * share);
        }

        float length = keys[index + 1].Frame - keys[index].Frame;
        var (leave, arrive) = (Slope(index) * length, Slope(index + 1) * length);
        var (square, cube) = (share * share, share * share * share);
        var value = (((2 * cube) - (3 * square) + 1) * from) + ((cube - (2 * square) + share) * leave) + (((3 * square) - (2 * cube)) * to) + ((cube - square) * arrive);
        return Math.Clamp(value, Math.Min(from, to), Math.Max(from, to));

        // How fast it passes a key: not at all at the ends, where it holds, and where it turns back.
        float Slope(int key)
        {
            if (key == 0 || key + 1 == keys.Count || keys[key - 1].Pace == Pace.Hold || keys[key].Pace == Pace.Hold)
            {
                return 0;
            }

            float before = keys[key].Frame - keys[key - 1].Frame;
            float after = keys[key + 1].Frame - keys[key].Frame;
            var (rising, going) = ((of(key) - of(key - 1)) / before, (of(key + 1) - of(key)) / after);
            return rising * going <= 0 ? 0 : 3 * (before + after) / ((((2 * after) + before) / rising) + ((after + (2 * before)) / going));
        }
    }
}
