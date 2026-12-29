using System.Numerics;
using Pixapillars.Library;
using Pixapillars.Scenes;

namespace Pixapillars.Tracking;

/// <summary>That a shot shows an image or its 3D model.</summary>
/// <param name="Picture">The version it shows.</param>
/// <param name="Name">What the object is called there.</param>
/// <param name="IsSeen">Whether it is in the picture at some time, and not only beside it.</param>
public sealed record ShotUse(PictureName Picture, string Name, bool IsSeen);

/// <summary>Finds which assets a shot uses. It is read from the scene each time, so it is never out of date.</summary>
public static class ShotUses
{
    private const int MostMoments = 48;
    private const float Radians = MathF.PI / 180;

    /// <summary>What identifies an asset: what was painted for it, or else the image that all of its versions come from.</summary>
    public static string KeyOf(GalleryImage image) => Versions.KeyOf(image);

    /// <summary>What exactly is approved of an asset: one image with one 3D model.</summary>
    public static string PrintOf(GalleryImage image) => image.Shape is { } shape ? $"{image.Id} {shape.File}" : image.Id;

    /// <summary>Every image that a scene or one of its shots uses, some more than once.</summary>
    public static IEnumerable<PictureName> In(Scene scene) => scene.Pieces.Select(piece => piece.Picture).Concat(ByLights(scene)).OfType<PictureName>();

    /// <summary>The images behind a scene and those its lamps shine with, also where a shot has its own light.</summary>
    public static IEnumerable<PictureName> ByLights(Scene scene) => scene.Pieces.Select(piece => piece.Lamp?.Picture).Append(scene.Light.BackdropPicture)
        .Concat(scene.Shots.Select(shot => shot.Light).OfType<ShotLight>().SelectMany(light => light.Lamps.Values.Select(state => state.Lamp.Picture).Append(light.Light.BackdropPicture)))
        .OfType<PictureName>();

    /// <summary>The scene with other images behind it and in its lamps.</summary>
    public static Scene WithLights(Scene scene, Func<PictureName, PictureName> other)
    {
        return scene.With(piece => piece.Lamp?.Picture is not null, piece => piece with { Lamp = Of(piece.Lamp!) }) with
        {
            Light = Behind(scene.Light),
            Shots = scene.Shots.Select(shot => shot.Light is { } light
                ? shot with { Light = new ShotLight(Behind(light.Light), light.Lamps.ToDictionary(pair => pair.Key, pair => pair.Value with { Lamp = Of(pair.Value.Lamp) })) }
                : shot).ToArray(),
        };

        Lamp Of(Lamp lamp) => lamp.Picture is { } picture ? lamp with { Picture = other(picture) } : lamp;
        Lighting Behind(Lighting light) => light.BackdropPicture is { } picture ? light with { BackdropPicture = other(picture) } : light;
    }

    /// <summary>Each image once, those in the picture first.</summary>
    public static IReadOnlyList<ShotUse> Of(Scene scene, Shot shot)
    {
        var alone = ShotStill.Of(scene, shot);
        var pieces = alone.Pieces.Where(piece => piece.Picture is not null).ToArray();
        shot = alone.Shots[0];
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var frame in Moments(shot))
        {
            var view = shot.ViewAt(frame);
            foreach (var piece in pieces.Where(piece => !seen.Contains(piece.Id)))
            {
                var (placement, hidden) = shot.Moves.TryGetValue(piece.Id, out var keys) ? Keys.At(keys, frame) : (piece.Placement, false);
                if (!hidden && IsInPicture(placement, view, scene.FrameShape.Aspect))
                {
                    seen.Add(piece.Id);
                }
            }
        }

        return pieces.GroupBy(piece => piece.Picture!)
            .Select(same => new ShotUse(same.Key, same.First().Name, same.Any(piece => seen.Contains(piece.Id))))
            .Concat(Around(alone)).GroupBy(use => use.Picture).Select(same => same.OrderByDescending(use => use.IsSeen).First())
            .OrderByDescending(use => use.IsSeen).ToArray();
    }

    /// <summary>Images that aren't objects: the backdrop, and what lamps shine with, which can be seen wherever their light falls.</summary>
    private static IEnumerable<ShotUse> Around(Scene alone)
    {
        if (alone.Light is { Behind: Backdrop.Picture, BackdropPicture: { } backdrop })
        {
            yield return new ShotUse(backdrop, "Backdrop", true);
        }

        foreach (var piece in alone.Pieces.Where(piece => piece.Lamp is { Picture: not null, Strength: > 0 }))
        {
            yield return new ShotUse(piece.Lamp!.Picture!, piece.Name, true);
        }
    }

    /// <summary>The frames to look at: those with keys, and enough between them.</summary>
    private static IEnumerable<int> Moments(Shot shot)
    {
        if (!shot.IsMoving)
        {
            return [0];
        }

        var step = Math.Max(1, shot.Length / MostMoments);
        return Enumerable.Range(0, (shot.Length / step) + 1).Select(index => Math.Min(index * step, shot.Length - 1))
            .Concat(shot.All().Select(key => key.Frame).Where(frame => frame < shot.Length)).Distinct();
    }

    /// <summary>Whether any of the sphere around an object can be in the picture. What it is like inside its box isn't known here.</summary>
    private static bool IsInPicture(Placement placement, Viewpoint view, float aspect)
    {
        var (turn, tilt) = (view.Turn * Radians, view.Tilt * Radians);
        var back = new Vector3(MathF.Sin(turn) * MathF.Cos(tilt), MathF.Sin(tilt), MathF.Cos(turn) * MathF.Cos(tilt));
        var right = new Vector3(MathF.Cos(turn), 0, -MathF.Sin(turn));
        var up = Vector3.Cross(back, right);
        var camera = new Vector3(view.Target.X, view.Target.Y, view.Target.Z) + (back * view.Distance);
        var stretch = Math.Max(placement.Stretch.X, Math.Max(placement.Stretch.Y, placement.Stretch.Z));
        var half = placement.Size * stretch / 2;
        var way = new Vector3(placement.Position.X, placement.Position.Y + half, placement.Position.Z) - camera;
        var (x, y, depth) = (MathF.Abs(Vector3.Dot(way, right)), MathF.Abs(Vector3.Dot(way, up)), -Vector3.Dot(way, back));
        if (depth < -half)
        {
            return false;
        }

        var high = view.FieldOfView / 2 * Radians;
        var wide = MathF.Atan(MathF.Tan(high) * aspect);
        return Reaches(x, wide) && Reaches(y, high);

        // How far the middle is from the side of the picture, straight across it.
        bool Reaches(float aside, float angle) => (aside * MathF.Cos(angle)) - (depth * MathF.Sin(angle)) < half;
    }
}
