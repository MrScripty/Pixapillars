namespace Pixapillars.Scenes;

/// <summary>One key of a shot. The track is the identifier of an object, or null for the camera.</summary>
public readonly record struct KeyName(string? Track, int Frame);

/// <summary>Works on keys of a shot across the camera and its objects.</summary>
public static class ShotKeys
{
    public static IEnumerable<KeyName> All(this Shot shot) =>
        shot.Camera.Select(key => new KeyName(null, key.Frame)).Concat(shot.Moves.SelectMany(move => move.Value.Select(key => new KeyName(move.Key, key.Frame))));

    public static IKey? Find(this Shot shot, KeyName name) => name.Track is null
        ? shot.Camera.FirstOrDefault(key => key.Frame == name.Frame)
        : shot.Moves.GetValueOrDefault(name.Track)?.FirstOrDefault(key => key.Frame == name.Frame);

    /// <summary>Has the camera be somewhere at a frame. If it stood still until now, it also gets a key where it came from.</summary>
    public static Shot WithView(this Shot shot, int frame, Viewpoint view)
    {
        var keys = shot.Camera.Count == 0 && frame > 0 ? [new CameraKey(0, shot.View)] : shot.Camera;
        var pace = keys.LastOrDefault(key => key.Frame <= frame)?.Pace ?? Pace.Smooth;
        return shot with { Camera = Keys.Set(keys, new CameraKey(frame, view) { Pace = pace }) };
    }

    /// <summary>Gives an object a key at a frame for where it is.</summary>
    public static Shot WithPlace(this Shot shot, string track, int frame, Placement placement, bool hidden)
    {
        var keys = shot.Moves.GetValueOrDefault(track) ?? [];
        var pace = keys.LastOrDefault(key => key.Frame <= frame)?.Pace ?? Pace.Smooth;
        return shot.WithMoves(track, Keys.Set(keys, new PlaceKey(frame, placement, hidden) { Pace = pace }));
    }

    /// <summary>Moves keys by the same number of frames, but none before the start.</summary>
    public static Shot Move(this Shot shot, IReadOnlySet<KeyName> names, int by)
    {
        var there = names.Where(name => shot.Find(name) is not null).ToArray();
        if (there.Length == 0)
        {
            return shot;
        }

        by = Math.Clamp(by, -there.Min(name => name.Frame), Shot.Longest - 1 - there.Max(name => name.Frame));
        return Change(shot, there, keys => new KeyChange(by, keys));
    }

    public static Shot Remove(this Shot shot, IReadOnlySet<KeyName> names)
    {
        var next = Change(shot, names, keys => new KeyChange(null, keys));

        // Without its last key the camera stays where it is seen now.
        return next.Camera.Count == 0 && shot.Camera.Count > 0 ? next with { View = shot.ViewAt(0) } : next;
    }

    public static Shot WithPace(this Shot shot, IReadOnlySet<KeyName> names, Pace pace)
    {
        var camera = shot.Camera.Select(key => names.Contains(new KeyName(null, key.Frame)) ? key with { Pace = pace } : key).ToArray();
        var moves = shot.Moves.ToDictionary(move => move.Key, IReadOnlyList<PlaceKey> (move) => move.Value.Select(key => names.Contains(new KeyName(move.Key, key.Frame)) ? key with { Pace = pace } : key).ToArray());
        return shot with { Camera = camera, Moves = moves };
    }

    /// <summary>The next frame with a key in a direction, or null when there is none.</summary>
    public static int? NextKey(this Shot shot, int frame, bool forward)
    {
        var frames = shot.All().Select(key => key.Frame).Where(at => at < shot.Length && (forward ? at > frame : at < frame)).ToArray();
        return frames.Length == 0 ? null : forward ? frames.Min() : frames.Max();
    }

    private static Shot WithMoves(this Shot shot, string track, IReadOnlyList<PlaceKey> keys)
    {
        var moves = new Dictionary<string, IReadOnlyList<PlaceKey>>(shot.Moves);
        if (keys.Count == 0)
        {
            moves.Remove(track);
        }
        else
        {
            moves[track] = keys;
        }

        return shot with { Moves = moves };
    }

    private static Shot Change(Shot shot, IEnumerable<KeyName> names, Func<IReadOnlySet<int>, KeyChange> change)
    {
        foreach (var track in names.GroupBy(name => name.Track))
        {
            var one = change(track.Select(name => name.Frame).ToHashSet());
            if (track.Key is null)
            {
                shot = shot with { Camera = one.On(shot.Camera) };
            }
            else if (shot.Moves.TryGetValue(track.Key, out var keys))
            {
                shot = shot.WithMoves(track.Key, one.On(keys));
            }
        }

        return shot;
    }

    /// <summary>Moves keys, or removes them without a distance.</summary>
    private sealed record KeyChange(int? By, IReadOnlySet<int> Frames)
    {
        public IReadOnlyList<T> On<T>(IReadOnlyList<T> keys)
            where T : class, IKey => By is { } by ? Keys.Move(keys, Frames, by) : Keys.Remove(keys, Frames);
    }
}
