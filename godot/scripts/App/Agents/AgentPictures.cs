using System.Text.Json;
using System.Text.Json.Nodes;
using Godot;
using Pixapillars.Agents;
using Pixapillars.Library;
using Pixapillars.Scenes;
using Pixapillars.Tracking;

namespace Pixapillars.App;

/// <summary>Makes the pictures that agents look at.</summary>
public sealed class AgentPictures(Studio studio)
{
    private const int UsualEdge = 1024;
    private const int Samples = 32;
    private const float Quality = 0.9f;
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(75);
    private static readonly Color RingColor = new("6fb7ff");

    public async Task<JsonObject> OfShotAsync(Project project, Scene scene, Shot shot, JsonElement asked, CancellationToken cancel)
    {
        var about = $"\"{shot.Name}\"";
        if (asked.Whole("version") is { } number)
        {
            var version = studio.Tracker.Of(project).VersionsOf(new ShotName(scene.Id, shot.Id)).FirstOrDefault(version => version.Number == number)
                ?? throw new AgentException($"The shot has no version {number}.");
            scene = await studio.Tracker.LoadAsync(project, version) ?? throw new AgentException("The file of this version is gone or damaged.");
            shot = scene.Shots[0];
            about += $", version {number}";
        }

        var frame = asked.Whole("frame") ?? Math.Min(shot.Poster, shot.Length - 1);
        if (frame >= shot.Length)
        {
            throw new AgentException($"The shot has {shot.Length} frames, from 0 to {shot.Length - 1}.");
        }

        using var picture = await DrawAsync(project, scene, shot, frame, Edge(asked), null, cancel);
        return AgentWire.Answer([AgentWire.TextPart($"{about}, frame {frame} of {shot.Length}."), await PartAsync(picture)]);
    }

    public async Task<JsonObject> OfAssetAsync(TrackedAsset asset, JsonElement asked, CancellationToken cancel)
    {
        NoteView? view = null;
        if (asked.Has("turn") || asked.Has("tilt"))
        {
            view = new NoteView(Mathf.DegToRad(asked.Number("turn") ?? 0), Mathf.DegToRad(Math.Clamp(asked.Number("tilt") ?? 0, -88, 88)), 1);
        }

        var (picture, _) = await OfImageAsync(asset.Shown, true, view, null, Edge(asked), cancel);
        using (picture)
        {
            return AgentWire.Answer([AgentWire.TextPart(asset.Shown.Shape is null ? "An image." : "A 3D model."), await PartAsync(picture)]);
        }
    }

    /// <summary>The shot with a ring around the spot, and for a note on an object also the object alone as it was seen when the note was written.</summary>
    public async Task<JsonObject> OfNoteAsync(Project project, Note note, JsonElement asked, CancellationToken cancel)
    {
        var (on, edge) = (note.Anchor, Edge(asked));
        var parts = new List<JsonNode>();
        if (on.OfShot is { } name && studio.Tracker.Find(project, name.Scene, name.Shot) is var (scene, shot))
        {
            var frame = Math.Min(on.Frame ?? shot.Poster, shot.Length - 1);
            var at = on.Kind == NoteAnchor.Time && on.Area is { } area ? new Vector2((float)area.X, (float)area.Y) : (Vector2?)null;
            var isHidden = false;
            using var picture = await DrawAsync(project, scene, shot, frame, edge, stage =>
            {
                if (on.Kind != NoteAnchor.Time && on.Piece is { } piece && stage.InWorld(piece, PlaceOf(on)) is { } point && stage.Place(point) is { } place && new Rect2(0, 0, 1, 1).HasPoint(place))
                {
                    at = place;
                    isHidden = stage.Pick(place) is { } front && front.Point.DistanceTo(stage.Ray(place).From) < point.DistanceTo(stage.Ray(place).From) * 0.985f;
                }
            }, cancel);
            Ring(picture, at);
            parts.Add(AgentWire.TextPart($"\"{shot.Name}\" at frame {frame} as it is now. " + (at is null ? "The note is about all of it, or its spot is out of the picture." : isHidden ? "The spot is in the ring, behind something." : "The spot is in the ring.")));
            parts.Add(await PartAsync(picture));
        }

        if (on.OfImage is { } id && studio.Tracker.FindImage(id) is { } image)
        {
            var spot = PlaceOf(on);
            var isModel = on.Kind == NoteAnchor.Spot && image.Shape is not null;
            var (picture, seen) = await OfImageAsync(image, isModel, on.View, isModel ? spot : null, edge, cancel);
            using (picture)
            {
                Ring(picture, isModel ? seen : on.Area is null ? null : new Vector2(spot.X, spot.Y));
                parts.Add(AgentWire.TextPart(isModel ? "The object alone, seen as when the note was written, without the looks of the scene." : "The image alone, with the spot in the ring."));
                parts.Add(await PartAsync(picture));
            }
        }

        return parts.Count > 0 ? AgentWire.Answer(parts) : throw new AgentException("What this note is about isn't there any more.");
    }

    private static Vector3 PlaceOf(NoteAnchor on) => on.Area is { } area ? new Vector3((float)area.X, (float)area.Y, 0) : new Vector3((float)(on.X ?? 0), (float)(on.Y ?? 0), (float)(on.Z ?? 0));

    private static int Edge(JsonElement asked) => asked.Whole("size") ?? UsualEdge;

    private async Task<Image> DrawAsync(Project project, Scene scene, Shot shot, int frame, int edge, Action<SceneStage>? seen, CancellationToken cancel)
    {
        var stills = studio.Tracker.Stills ?? throw new AgentException("Pixapillars has no window yet. Try again in a moment.");
        var isWanted = true;
        try
        {
            return await InTimeAsync(stills.MakeAsync(scene, new SceneSource(studio, () => project), shot, frame, edge, Samples, () => isWanted, seen), cancel)
                ?? throw new AgentException("The picture couldn't be made.");
        }
        finally
        {
            isWanted = false;
        }
    }

    /// <summary>A picture of an image or, if asked and there is one, its 3D model, and where a point of the model is in it.</summary>
    private async Task<(Image Picture, Vector2? At)> OfImageAsync(GalleryImage image, bool isModel, NoteView? view, Vector3? spot, int edge, CancellationToken cancel)
    {
        if (isModel && image.Shape is { } shape && studio.Thumbnails.Painter is { } painter)
        {
            return await InTimeAsync(PaintAsync(painter, studio.Store.ShapePath(image.Wall, shape), edge, view, spot, cancel), cancel) ?? throw new AgentException("The 3D model can't be read.");
        }

        var path = studio.Store.ImagePath(image.Wall, image);
        return await Task.Run(() =>
        {
            var picture = new Image();
            if (!File.Exists(path) || picture.LoadPngFromBuffer(File.ReadAllBytes(path)) != Error.Ok)
            {
                throw new AgentException("The image can't be read.");
            }

            var scale = Math.Min(1, edge / (float)Math.Max(picture.GetWidth(), picture.GetHeight()));
            if (scale < 1)
            {
                picture.Resize(Math.Max(1, (int)(picture.GetWidth() * scale)), Math.Max(1, (int)(picture.GetHeight() * scale)), Image.Interpolation.Lanczos);
            }

            return (picture, (Vector2?)null);
        }, cancel);
    }

    /// <summary>The painter also makes the pictures on the wall, one at a time.</summary>
    private static async Task<(Image, Vector2?)?> PaintAsync(ShapePainter painter, string path, int edge, NoteView? view, Vector3? spot, CancellationToken cancel)
    {
        while (painter.IsBusy)
        {
            await Task.Delay(20, cancel);
        }

        return await painter.DrawAsync(path, new Vector2I(edge, edge), view, spot);
    }

    /// <summary>No frame is drawn while the window is minimised, and then a picture is never finished.</summary>
    private static async Task<T> InTimeAsync<T>(Task<T> work, CancellationToken cancel)
    {
        try
        {
            return await work.WaitAsync(Patience, cancel);
        }
        catch (TimeoutException)
        {
            throw new AgentException("The picture took too long. If the window of Pixapillars is minimised or covered, ask the user to bring it to the front.");
        }
    }

    private static async Task<JsonNode> PartAsync(Image picture)
    {
        // Agents see no transparency, so what is cut out shows on grey.
        if (picture.DetectAlpha() != Image.AlphaMode.None)
        {
            picture.Convert(Image.Format.Rgba8);
            var size = new Vector2I(picture.GetWidth(), picture.GetHeight());
            using var paper = Image.CreateEmpty(size.X, size.Y, false, Image.Format.Rgba8);
            paper.Fill(new Color("808080"));
            paper.BlendRect(picture, new Rect2I(Vector2I.Zero, size), Vector2I.Zero);
            picture.CopyFrom(paper);
        }

        picture.Convert(Image.Format.Rgb8);
        return AgentWire.PicturePart(await Task.Run(() => picture.SaveJpgToBuffer(Quality)), "image/jpeg");
    }

    /// <summary>Draws a ring around a spot. It is light inside and dark outside, so it shows on everything.</summary>
    private static void Ring(Image picture, Vector2? at)
    {
        if (at is not { } place)
        {
            return;
        }

        picture.Convert(Image.Format.Rgba8);
        var (width, height) = (picture.GetWidth(), picture.GetHeight());
        var (middle, radius, line) = (new Vector2(place.X * width, place.Y * height), Math.Max(width, height) * 0.03f, Math.Max(2, Math.Max(width, height) * 0.004f));
        for (var y = Math.Max(0, (int)(middle.Y - radius - (line * 2))); y < Math.Min(height, middle.Y + radius + (line * 2)); y++)
        {
            for (var x = Math.Max(0, (int)(middle.X - radius - (line * 2))); x < Math.Min(width, middle.X + radius + (line * 2)); x++)
            {
                var away = MathF.Abs(new Vector2(x + 0.5f, y + 0.5f).DistanceTo(middle) - radius);
                if (away < line * 1.6f)
                {
                    picture.SetPixel(x, y, away < line * 0.8f ? RingColor : Colors.Black);
                }
            }
        }
    }
}
