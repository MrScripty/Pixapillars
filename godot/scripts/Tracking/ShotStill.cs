using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Pixapillars.Grading;
using Pixapillars.Scenes;

namespace Pixapillars.Tracking;

/// <summary>
/// Takes everything a shot shows out of its scene, as a scene with only that
/// shot, and brings it back without changing any other shot.
/// </summary>
public static class ShotStill
{
    public static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private static readonly Placement Nowhere = new(default, default, 1);

    /// <summary>
    /// The shot alone. It has nothing for itself any more, because all of the
    /// scene is its own. What it never shows is left out.
    /// </summary>
    public static Scene Of(Scene scene, Shot shot)
    {
        var alone = shot with
        {
            Light = null,
            Looks = null,
            Grade = null,
            Picture = shot.Shows == ShotContent.Picture ? shot.Picture : null,
            Clip = shot.Shows == ShotContent.Clip ? shot.Clip : null,
            ClipSkip = shot.Shows == ShotContent.Clip ? shot.ClipSkip : 0,
        };
        var whole = new Scene(scene.Id, scene.Name, scene.CreatedAt) { Frame = scene.Frame, FrameRate = scene.FrameRate };
        if (shot.Shows != ShotContent.Scene)
        {
            alone = alone with { Moves = new Dictionary<string, IReadOnlyList<PlaceKey>>() };
            return whole with { Shots = [alone], OpenShot = alone.Id, View = alone.ViewAt(0) };
        }

        var own = shot.Unmoved(scene);
        var moves = new Dictionary<string, IReadOnlyList<PlaceKey>>();
        var pieces = new List<Piece>();
        foreach (var piece in own.Pieces)
        {
            var keys = shot.Moves.GetValueOrDefault(piece.Id) ?? [];
            if (keys.Count == 0 ? piece.Hidden : keys.All(key => key.Hidden))
            {
                continue;
            }

            if (keys.Count > 0 && keys.All(key => key.Placement == keys[0].Placement && key.Hidden == keys[0].Hidden))
            {
                // It stands still, only elsewhere than in the scene.
                pieces.Add(piece with { Placement = keys[0].Placement, Hidden = false });
                continue;
            }

            if (keys.Count > 0)
            {
                moves[piece.Id] = keys;
            }

            pieces.Add(piece with { Placement = keys.Count > 0 ? keys[0].Placement : piece.Placement, Hidden = false });
        }

        var names = pieces.Select(piece => piece.Id).Concat(pieces.Select(piece => piece.Group).OfType<string>()).Append(LightLink.Floor).ToHashSet(StringComparer.Ordinal);
        alone = alone with { Moves = moves };
        return Linked(
            whole with
            {
                Pieces = pieces,
                Look = own.Look,
                GroupLooks = own.GroupLooks.Where(look => names.Contains(look.Key)).ToDictionary(look => look.Key, look => look.Value),
                Rules = own.Rules,
                Light = own.Light,
                Grade = own.Grade,
                Shots = [alone],
                OpenShot = alone.Id,
                View = alone.ViewAt(0),
            },
            name => names.Contains(name) ? name : null);
    }

    /// <summary>The same for two shots that look the same, whatever their objects are called inside. Of what is said about a shot, nothing counts.</summary>
    public static string Print(Scene scene, Shot shot) => Print(Of(scene, shot));

    /// <summary>The fingerprint of a shot that was taken out before.</summary>
    public static string Print(Scene alone)
    {
        // Of a material only what can be seen counts, not what it is called or where its nodes are drawn.
        alone = alone.WithLooks(look => look.Material is { } material ? look with { Material = material.Essence() } : look);
        var shot = alone.Shots[0];

        // Two objects can be the same in all but the lights that fall on them.
        var links = alone.Pieces.Where(piece => piece.Lamp is not null).OrderBy(piece => Text(piece.Lamp! with { Link = LightLink.Everything }) + Text(piece.Placement), StringComparer.Ordinal)
            .Select(piece => piece.Lamp!.Link).Prepend(alone.Light.Link).ToArray();
        var order = alone.Pieces.OrderBy(piece => Text(Bare(piece, alone.Rules.Count > 0) with
        {
            Placement = piece.Placement,
            Look = piece.Look,
            Lamp = piece.Lamp is { } lamp ? lamp with { Link = lamp.Link with { Names = [] } } : null,
        }), StringComparer.Ordinal)
            .ThenBy(piece => shot.Moves.TryGetValue(piece.Id, out var keys) ? Text(keys) : string.Empty, StringComparer.Ordinal)
            .ThenBy(piece => string.Concat(links.Select(link => link.Lights(piece) ? '1' : '0')), StringComparer.Ordinal)
            .Select((piece, index) => (piece.Id, Name: $"{index}")).ToDictionary(pair => pair.Id, pair => pair.Name, StringComparer.Ordinal);
        var named = Linked(alone, name => order.GetValueOrDefault(name, name));
        var bare = named with
        {
            Id = "-",
            Name = "-",
            CreatedAt = default,
            OpenShot = null,
            View = Viewpoint.Default,
            Usd = null,
            Pieces = named.Pieces.Select(piece => piece with { Id = order[piece.Id], Prim = null, Name = alone.Rules.Count > 0 ? piece.Name : string.Empty })
                .OrderBy(piece => int.Parse(piece.Id, System.Globalization.CultureInfo.InvariantCulture)).ToArray(),
            GroupLooks = new SortedDictionary<string, Look>(named.GroupLooks.ToDictionary(look => look.Key, look => look.Value), StringComparer.Ordinal),
            Shots =
            [
                shot with
                {
                    Id = "-",
                    Name = "-",
                    Action = string.Empty,
                    Dialogue = string.Empty,
                    Poster = 0,
                    View = shot.Camera.Count > 0 ? Viewpoint.Default : shot.View,
                    Sketch = shot.HidesSketch ? [] : shot.Sketch,
                    Moves = new SortedDictionary<string, IReadOnlyList<PlaceKey>>(shot.Moves.ToDictionary(move => order[move.Key], move => move.Value), StringComparer.Ordinal),
                },
            ],
        };
        return Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(bare, Json)), 0, 16).ToLowerInvariant();
    }

    /// <summary>
    /// Has a shot show again what it once showed. All other shots, and the
    /// scene without one, stay as they are: what differs is set for this shot
    /// alone, and an object that is another one now comes back as a copy that
    /// only this shot shows. What is said about the shot stays, and so do the
    /// proportions, the frames per second and the sounds, which are the scene's.
    /// </summary>
    /// <param name="scene">The scene now.</param>
    /// <param name="id">The shot in it.</param>
    /// <param name="alone">What it is to show, from <see cref="Of"/>.</param>
    /// <param name="newId">Makes identifiers for copies.</param>
    /// <returns>The scene, or null when there is no room for the copies.</returns>
    public static Scene? BringBack(Scene scene, string id, Scene alone, Func<string> newId)
    {
        var now = scene.FindShot(id) ?? throw new ArgumentException("The scene doesn't have this shot.", nameof(id));
        var then = alone.Shots[0];
        alone = alone with { Frame = scene.Frame, FrameRate = scene.FrameRate };

        // Each object is found again, or else added where only this shot shows it.
        var readsNames = alone.Rules.Count > 0;
        var bodies = scene.Pieces.ToLookup(piece => Text(Bare(piece, readsNames)));
        var found = new Dictionary<string, string>(StringComparer.Ordinal);
        var added = new List<Piece>();
        foreach (var piece in alone.Pieces.Where(piece => bodies[Text(Bare(piece, readsNames))].Any(other => other.Id == piece.Id)))
        {
            found[piece.Id] = piece.Id;
        }

        foreach (var piece in alone.Pieces.Where(piece => !found.ContainsKey(piece.Id)))
        {
            var same = bodies[Text(Bare(piece, readsNames))].FirstOrDefault(other => !found.ContainsValue(other.Id));
            found[piece.Id] = same?.Id ?? newId();
            if (same is null)
            {
                added.Add(piece with { Id = found[piece.Id], Hidden = true, Prim = null });
            }
        }

        if (scene.Pieces.Count + added.Count > Scene.MostPieces)
        {
            return null;
        }

        var wanted = Linked(alone, name => found.GetValueOrDefault(name, name));
        var pieces = wanted.Pieces.ToDictionary(piece => found[piece.Id], StringComparer.Ordinal);
        added = added.Select(piece => piece.Lamp is null ? piece : piece with { Lamp = pieces[piece.Id].Lamp }).ToList();
        IReadOnlyList<Piece> all = [.. scene.Pieces, .. added];
        var moves = then.Moves.ToDictionary(move => found[move.Key], move => move.Value, StringComparer.Ordinal);
        foreach (var piece in all.Where(piece => !moves.ContainsKey(piece.Id)))
        {
            var place = pieces.GetValueOrDefault(piece.Id);
            if (piece.Lamp is null && (place is null ? !piece.Hidden : piece.Hidden || piece.Placement != place.Placement))
            {
                moves[piece.Id] = [new PlaceKey(0, place?.Placement ?? piece.Placement, place is null)];
            }
        }

        var shot = then with
        {
            Id = now.Id,
            Name = now.Name,
            Action = now.Action,
            Dialogue = now.Dialogue,
            Picture = then.Picture ?? now.Picture,
            Clip = then.Clip ?? now.Clip,
            ClipSkip = then.Clip is null ? now.ClipSkip : then.ClipSkip,
            Moves = moves,
            Light = new ShotLight(wanted.Light, all.Where(piece => piece.Lamp is not null).ToDictionary(
                piece => piece.Id,
                piece => pieces.TryGetValue(piece.Id, out var lamp) ? new LampState(lamp.Lamp!, lamp.Placement, false) : new LampState(piece.Lamp!, piece.Placement, true))),
            Looks = new ShotLooks(wanted.Look, wanted.GroupLooks, wanted.Rules, all.ToDictionary(piece => piece.Id, piece => pieces.GetValueOrDefault(piece.Id)?.Look ?? piece.Look)),
            Grade = wanted.Grade,
        };
        if (then.Shows != ShotContent.Scene)
        {
            // What the scene behind it is like can't be seen, so it stays.
            return Put(shot with { Moves = now.Moves, Light = now.Light, Looks = now.Looks, Grade = now.Grade });
        }

        // What is the same as in the scene follows the scene again.
        var print = Print(alone);
        foreach (var less in new Func<Shot, Shot>[] { next => next with { Light = null }, next => next with { Looks = null }, next => next with { Grade = null } })
        {
            if (Print(Put(less(shot)), less(shot)) == print)
            {
                shot = less(shot);
            }
        }

        return Put(shot);

        Scene Put(Shot next) => scene with { Pieces = all, Shots = scene.Shots.Select(other => other.Id == id ? next : other).ToArray() };
    }

    /// <summary>What a shot can't have otherwise than its scene. Two objects are the same one when this is the same.</summary>
    private static Piece Bare(Piece piece, bool withName) => piece with
    {
        Id = string.Empty,
        Prim = null,
        Name = withName ? piece.Name : string.Empty,
        Placement = Nowhere,
        Hidden = false,
        Look = Look.Unset,
        Lamp = piece.Lamp is null ? null : Lamp.Default,
    };

    /// <summary>The scene with other names in the links of its lights. Null takes a name out.</summary>
    private static Scene Linked(Scene scene, Func<string, string?> rename)
    {
        return scene with
        {
            Light = scene.Light with { Link = Of(scene.Light.Link) },
            Pieces = scene.Pieces.Select(piece => piece.Lamp is { } lamp ? piece with { Lamp = lamp with { Link = Of(lamp.Link) } } : piece).ToArray(),
        };

        LightLink Of(LightLink link) => link.Mode == LinkMode.Everything
            ? link with { Names = [] }
            : link with { Names = link.Names.Where(name => !IsNamedTwice(link, name)).Select(rename).OfType<string>().Order(StringComparer.Ordinal).ToArray() };

        // With its group.
        bool IsNamedTwice(LightLink link, string name) => scene.Find(name)?.Group is { } group && link.Names.Contains(group);
    }

    private static string Text<T>(T value) => JsonSerializer.Serialize(value, Json);
}
