using System.Globalization;
using Pixapillars.Scenes;

namespace Pixapillars.Tracking;

/// <summary>Says in words how two states of a shot differ.</summary>
public static class ShotChanges
{
    private const int MostNamed = 6;

    /// <summary>Each difference in a few words, or nothing when both look the same.</summary>
    /// <param name="before">The earlier state, from <see cref="ShotStill.Of"/>.</param>
    /// <param name="after">The later one.</param>
    public static IReadOnlyList<string> Between(Scene before, Scene after)
    {
        var words = new List<string>();
        var (old, now) = (before.Shots[0], after.Shots[0]);
        if (old.Shows != now.Shows || old.Picture != now.Picture || old.Clip != now.Clip || old.ClipSkip != now.ClipSkip)
        {
            words.Add("it shows something else");
        }

        if (old.Length != now.Length || before.FrameRate != after.FrameRate)
        {
            words.Add($"{Seconds(old.Length, before)} long before, now {Seconds(now.Length, after)}");
        }

        if (old.Camera.Count != now.Camera.Count || !old.Camera.SequenceEqual(now.Camera))
        {
            words.Add("the camera moves differently");
        }
        else if (old.Camera.Count == 0 && old.View != now.View)
        {
            words.Add(old.View with { Lens = now.View.Lens, Distance = now.View.Distance } == now.View && old.View.Lens != now.View.Lens ? "another lens" : "another camera view");
        }

        if (before.Frame != after.Frame)
        {
            words.Add($"{after.Frame} instead of {before.Frame}");
        }

        if (before.Light != after.Light)
        {
            words.Add(WithoutSun(before.Light) == WithoutSun(after.Light) ? "another main light" : "other surroundings or light");
        }

        if (before.Grade != after.Grade)
        {
            words.Add("another color grading");
        }

        if (before.Look != after.Look || !Same(before.GroupLooks, after.GroupLooks) || !Rules(before, forLight: false).SequenceEqual(Rules(after, forLight: false)))
        {
            words.Add("other looks for everything, groups or rules");
        }

        if (!Rules(before, forLight: true).SequenceEqual(Rules(after, forLight: true)))
        {
            words.Add("other rules for lights");
        }

        words.AddRange(Objects(before, after));
        if (old.Start != now.Start || old.StartFrames != now.StartFrames || old.FadeOut != now.FadeOut)
        {
            words.Add("it begins or ends differently");
        }

        if (!old.Sketch.SequenceEqual(now.Sketch))
        {
            words.Add("another drawing on it");
        }

        // A stroke or a list that was read from a file is another one, though it says the same.
        return words.Count == 0 || ShotStill.Print(before) == ShotStill.Print(after) ? [] : words;
    }

    private static IEnumerable<string> Objects(Scene before, Scene after)
    {
        var left = after.Pieces.ToList();
        var gone = new List<string>();
        var changed = new List<string>();
        foreach (var old in before.Pieces)
        {
            // What was brought back as a copy has another identifier, but the same name and image.
            var now = left.Find(piece => piece.Id == old.Id) ?? left.Find(piece => piece.Name == old.Name && piece.Kind == old.Kind && piece.Picture == old.Picture);
            if (now is null)
            {
                gone.Add(old.Name);
                continue;
            }

            left.Remove(now);
            var what = new List<string>();
            if (now.Picture != old.Picture || now.Kind != old.Kind)
            {
                what.Add("another version");
            }

            if (now.Placement != old.Placement || !Keyed(before, old).SequenceEqual(Keyed(after, now)))
            {
                what.Add("moved");
            }

            if (now.Look != old.Look)
            {
                what.Add("another look");
            }

            if (now.Lamp is { } lamp && old.Lamp is { } other && lamp with { Link = LightLink.Everything } != other with { Link = LightLink.Everything })
            {
                what.Add("shines differently");
            }

            if (now.Cutout != old.Cutout || !now.Strokes.SequenceEqual(old.Strokes))
            {
                what.Add("cut out differently");
            }

            if (what.Count > 0)
            {
                changed.Add($"{now.Name}: {string.Join(", ", what)}");
            }
        }

        if (left.Count > 0)
        {
            yield return $"new: {Named(left.Select(piece => piece.Name))}";
        }

        if (gone.Count > 0)
        {
            yield return $"gone: {Named(gone)}";
        }

        foreach (var words in changed.Take(MostNamed))
        {
            yield return words;
        }

        if (changed.Count > MostNamed)
        {
            yield return $"and {changed.Count - MostNamed} more objects";
        }
    }

    private static IReadOnlyList<PlaceKey> Keyed(Scene scene, Piece piece) => scene.Shots[0].Moves.GetValueOrDefault(piece.Id) ?? [];

    private static string Named(IEnumerable<string> names)
    {
        var all = names.ToArray();
        return string.Join(", ", all.Take(MostNamed)) + (all.Length > MostNamed ? $" and {all.Length - MostNamed} more" : string.Empty);
    }

    private static bool Same(IReadOnlyDictionary<string, Look> left, IReadOnlyDictionary<string, Look> right) =>
        left.Count == right.Count && left.All(pair => right.TryGetValue(pair.Key, out var other) && other == pair.Value);

    private static string Seconds(int frames, Scene scene) => $"{(frames / (double)scene.FrameRate).ToString("0.0", CultureInfo.InvariantCulture)} s";

    private static IEnumerable<LookRule> Rules(Scene scene, bool forLight) => scene.Rules.Where(rule => (rule.Light is not null) == forLight);

    private static Lighting WithoutSun(Lighting light) => light with
    {
        Sun = 0,
        SunHeight = 0,
        SunTurn = 0,
        Warmth = 0,
        Softness = 0,
        Link = LightLink.Everything,
        SunColor = null,
        SunDiffuse = null,
        SunShine = null,
        SunShadow = null,
    };
}
