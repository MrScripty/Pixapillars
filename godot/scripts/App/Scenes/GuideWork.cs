using Godot;
using Pixapillars.Generation;
using Pixapillars.Grading;
using Pixapillars.Library;
using Pixapillars.Pumas;
using Pixapillars.Scenes;

namespace Pixapillars.App;

/// <summary>
/// Has the image model make versions of painted assets, each in its place and
/// size and as the camera sees it there. It goes from asset to asset, so that
/// all get their first versions soon, and looks at the scene anew for each
/// picture: words and shapes can be changed meanwhile.
/// </summary>
public sealed class GuideWork(Studio studio, SceneAssets assets, SceneStage stage, SceneCanvas canvas, SceneRenderer renderer, SceneWork work)
{
    /// <summary>The room around an asset in its picture, as a part of its size. In the scene the model needs to see what is around.</summary>
    private const float RoomAlone = 0.08f;
    private const float RoomInScene = 0.3f;

    /// <summary>How much more than what was painted is taken from a picture that was made in the scene, as a part of its size.</summary>
    private const float Overlap = 0.012f;
    private const float Wider = 1.35f;
    private const int MostFailures = 3;
    private const int MostRendered = 3072;
    private const float Dark = 15 / 255f;
    private Rendered? _rendered;

    /// <summary>Why nothing can be made for an asset, or null.</summary>
    public string? CannotMake(Piece piece) => piece.Block is not { } block ? "Pick an asset first"
        : piece.Hidden ? "The asset is hidden"
        : block.Prompt.Trim().Length == 0 ? "Describe the asset first"
        : block.Strokes.Count == 0 && block.Source is null ? "Paint the asset first"
        : null;

    /// <summary>Makes versions of one asset, or of all whose version isn't kept.</summary>
    /// <param name="only">The key of the asset, or null for all.</param>
    /// <param name="each">How many of each, or null to go on until stopped.</param>
    public Task MakeAsync(string? only, int? each) => work.RunAsync(WorkKind.Versions, async (scene, cancellationToken) =>
    {
        var view = studio.Desk.Scene!.View;
        var model = await studio.Models.EnsureAsync<ImageModel>(ModelJob.Pictures, cancellationToken);
        var seeds = new SeedPlan(SeedMode.Random, 0, model.Seed);
        var made = new Dictionary<string, int>(StringComparer.Ordinal);
        var failures = 0;
        try
        {
            while (studio.Desk.Whole?.Id == scene)
            {
                var next = studio.Desk.Assets.Where(piece => CannotMake(piece) is null && (only is null ? !piece.Block!.IsKept : piece.Block!.Key == only))
                    .DistinctBy(piece => piece.Block!.Key)
                    .Where(piece => each is null || made.GetValueOrDefault(piece.Block!.Key) < each)
                    .MinBy(piece => made.GetValueOrDefault(piece.Block!.Key));
                if (next is null)
                {
                    return null;
                }

                var key = next.Block!.Key;
                var count = made.GetValueOrDefault(key) + 1;
                var problem = await MakeOneAsync(next, view, model, seeds.Next(), $"Version {count}{(each is null ? string.Empty : $" of {each}")} of {next.Name}", cancellationToken);
                if (cancellationToken.IsCancellationRequested)
                {
                    return null;
                }

                failures = problem is null ? 0 : failures + 1;
                if (problem is { CanTryAgain: false } || failures >= MostFailures)
                {
                    return problem!.Words;
                }

                if (problem is null)
                {
                    made[key] = count;
                }
            }

            return null;
        }
        finally
        {
            _rendered = null;
        }
    });

    /// <summary>
    /// Puts an asset in the place of an object that shows it as the camera
    /// sees it now. Versions of it are made from that, so they have the right
    /// perspective here.
    /// </summary>
    public Task RedrawAsync(Piece piece) => work.RunAsync(WorkKind.Versions, async (scene, cancellationToken) =>
    {
        work.Tell("Looking at it from here");
        var seen = studio.Desk.Scene!;
        if (stage.CenterOf(piece.Id) is not { } center)
        {
            return "The object isn't loaded yet";
        }

        var aspect = seen.FrameShape.Aspect;
        var alone = seen with
        {
            Pieces = [piece with { Hidden = false }],
            Light = new Lighting { Floor = false, Sun = 1.2f, Fill = 0.9f, Softness = 1, ExactColors = true },
        };

        // First small to find it, then as large as it needs.
        if (await CutAsync(alone, 1024, cancellationToken) is not { } small)
        {
            return cancellationToken.IsCancellationRequested ? null : "The picture couldn't be made";
        }

        if (Bounds.Find(small.Opaque, 64) is not { } found)
        {
            return $"{piece.Name} can't be seen from here";
        }

        var part = Math.Max(found.Width, found.Height);
        if (await CutAsync(alone, (int)Math.Clamp(1100 / part, 1024, MostRendered), cancellationToken) is not { } large)
        {
            return cancellationToken.IsCancellationRequested ? null : "The picture couldn't be made";
        }

        var room = RoomAlone * Math.Max(found.Width * aspect, found.Height);
        var (width, height) = (large.Opaque.Width, large.Opaque.Height);
        var (left, top) = (Math.Max(0, (int)((found.Left - (room / aspect)) * width)), Math.Max(0, (int)((found.Top - room) * height)));
        var (right, bottom) = (Math.Min(width, (int)MathF.Ceiling((found.Right + (room / aspect)) * width)), Math.Min(height, (int)MathF.Ceiling((found.Bottom + room) * height)));
        var size = new Vector2I(right - left, bottom - top);
        var png = await Task.Run(() =>
        {
            using var all = Image.CreateFromData(width, height, false, Image.Format.Rgba8, large.Pixels);
            using var cut = all.GetRegion(new Rect2I(left, top, size));
            return cut.SavePngToBuffer();
        }, cancellationToken);

        var frame = new Bounds(left / (float)width, top / (float)height, right / (float)width, bottom / (float)height);
        var key = Guid.NewGuid().ToString("N");
        var words = piece.Block?.Prompt is { Length: > 0 } said ? said : piece.Picture is { } name && studio.Desk.Find(name) is { } original ? original.Prompt : piece.Name;
        words = words.Length > Block.LongestPrompt ? words[..Block.LongestPrompt] : words;
        var image = await studio.AddAssetAsync(
            words, new PictureResult(png, size.X, size.Y, 0), "Seen in the scene", new GenerationSettings(size.X, size.Y, null, null, null, null), new PictureGuide(key, frame, HasBackground: false), TimeSpan.Zero);
        if (studio.Desk.Whole?.Id != scene || studio.Desk.Scene?.Find(piece.Id) is null)
        {
            return null;
        }

        var ahead = -SceneStage.CameraPlace(seen.View).Basis.Z;
        var eye = SceneStage.CameraPlace(seen.View).Origin;
        studio.Desk.Redraw(
            piece,
            new Block(key, Guiding.NextColor(seen), aspect, frame) { Prompt = words, Source = new PictureName(image.Wall.Id, image.Id) },
            Guiding.OnSheet(seen.View, aspect, (center - eye).Dot(ahead), frame),
            image);
        studio.Desk.Use(GuideTool.Choose);
        studio.Say($"{piece.Name} is an asset now, as seen from here. The object it was is hidden.");
        return null;
    });

    private async Task<MakeProblem?> MakeOneAsync(Piece piece, Viewpoint view, ImageModel model, uint seed, string doing, CancellationToken cancellationToken)
    {
        work.Tell(doing);
        var scene = studio.Desk.Scene!;
        var block = piece.Block!;
        var settings = studio.Settings ?? GenerationSettings.DefaultsFor(model);
        var pixels = (double)settings.Width * settings.Height;
        var source = block.Strokes.Count == 0 && block.Source is { } name ? studio.Desk.Find(name) : null;
        if (block.Strokes.Count == 0 && source is null)
        {
            return new MakeProblem($"The picture {piece.Name} began with was deleted", CanTryAgain: false);
        }

        var isInScene = block.InScene && source is null && model.Reference is not null;
        // Seen a little wider than the scene is, since an asset at its edge has something around it too.
        var around = view with { Lens = Math.Max(Viewpoint.ShortestLens, view.Lens / Wider), Blur = 0 };
        if (isInScene && !Guiding.Faces(piece.Placement, view))
        {
            return new MakeProblem($"{piece.Name} is seen from the side, so it can't be made into the scene. Face the camera turns it", CanTryAgain: false);
        }

        var shape = source?.Guide?.Frame ?? Guiding.Fit(block.Strokes, block.Aspect);
        if (shape is not { } bounds)
        {
            return new MakeProblem($"All that was painted for {piece.Name} was erased", CanTryAgain: false);
        }

        var plan = GuidePlan.For(model, pixels, bounds, block.Aspect, source is not null ? 0 : isInScene ? RoomInScene : RoomAlone);
        var grown = isInScene ? Guiding.Grown(block.Strokes, block.Aspect, Overlap) : block.Strokes;
        var way = model.Reference is null ? GuideWay.Words : source is not null ? GuideWay.Object : !isInScene ? GuideWay.Shape : model.TakesMask ? GuideWay.Mask : GuideWay.Scene;
        PictureSource? shown = null;
        if (model.Reference is { } limits)
        {
            Rendered? behind = null;
            if (isInScene && (behind = await BehindAsync(scene, piece, around, plan, cancellationToken)) is null)
            {
                return cancellationToken.IsCancellationRequested ? null : new MakeProblem("The scene couldn't be rendered", CanTryAgain: true);
            }

            var path = source is null ? null : studio.Store.ImagePath(source.Wall, source);
            shown = await Task.Run(() => way switch
            {
                GuideWay.Object => SceneWork.Flatten(path!, limits) is { } png ? new PictureSource(png) : null,
                GuideWay.Shape => new PictureSource(Encode(Painted(Plain(plan), Guiding.Matte(grown, plan.Frame, plan.Width, plan.Height), GuideWords.ShapeColor), plan)),
                _ => InScene(behind!, scene, piece, around, plan, grown, model.TakesMask),
            }, cancellationToken);
            if (shown is null)
            {
                return new MakeProblem($"The picture {piece.Name} began with can't be read", CanTryAgain: false);
            }

            if (!limits.Accept(shown.Png.Length, plan.Width, plan.Height) && way != GuideWay.Object)
            {
                return new MakeProblem($"The picture is too large for {model.DisplayName}. Choose a smaller image size", CanTryAgain: false);
            }
        }

        var words = GuideWords.For(way, block.Prompt, scene.Style, Guiding.NameOf(block.Color), Guiding.SightOf(piece.Placement, block, view));
        if (model.MaxPromptCharacters is { } most && words.Length > most)
        {
            return new MakeProblem($"The description of {piece.Name} is {words.Length - most:N0} characters too long for {model.DisplayName}", CanTryAgain: false);
        }

        var made = await new PictureMaker(studio.Pumas, work.Waiting()).MakeAsync(
            new PicturePlan(model, words, settings with { Width = plan.Width, Height = plan.Height }, SeedMode.Random, 0), seed, shown, _ => work.Tell(doing), cancellationToken);
        if (made?.Outcome is not PictureResult result)
        {
            return new MakeProblem(SceneWork.Reason(made?.Outcome), CanTryAgain: true);
        }

        if (isInScene)
        {
            if (await Task.Run(() => CutShape(result.Png, plan, grown, block.Aspect), CancellationToken.None) is not var (png, size, part))
            {
                return new MakeProblem("The picture that Pumas made can't be read", CanTryAgain: true);
            }

            (result, plan) = (result with { Png = png, Width = size.X, Height = size.Y }, plan with { Frame = part });
        }

        // A model can have its own idea of the proportions.
        var frame = isInScene ? plan.Frame : GuidePlan.Fitted(way == GuideWay.Object ? bounds : plan.Frame, block.Aspect, result.Width, result.Height);
        var said = scene.Style.Trim() is { Length: > 0 } style ? $"{block.Prompt.Trim()}, {style}" : block.Prompt.Trim();
        studio.Desk.Arrive(await studio.AddAssetAsync(said, result, model.DisplayName, made.Settings, new PictureGuide(block.Key, frame, isInScene, HasBackground: !isInScene), made.Duration));
        return null;
    }

    /// <summary>
    /// The scene without an asset, as models read it. It is only rendered
    /// again once something in it changed. Its light isn't fitted to the
    /// screen yet, since that happens to the finished asset as well.
    /// </summary>
    private async Task<Rendered?> BehindAsync(Scene scene, Piece piece, Viewpoint view, GuidePlan plan, CancellationToken cancellationToken)
    {
        // What is only painted yet would be taken for a part of the scene.
        var others = scene.Pieces.Where(other => other.Id != piece.Id && !other.Hidden && (other.Kind != PieceKind.Picture || other.Picture is not null)).ToArray();
        var part = Guiding.SightOf(piece.Placement, piece.Block!, view).Angle / view.FieldOfView;
        var edge = (int)Math.Clamp(Math.Max(plan.Width, plan.Height) / Math.Max(part, 0.01f) * Math.Max(1, scene.FrameShape.Aspect) / 256, 4, MostRendered / 256) * 256;
        if (_rendered is { } known && known.Pieces.SequenceEqual(others) && known.Light == scene.Light && known.Edge >= edge)
        {
            return known;
        }

        var behind = scene with
        {
            Pieces = others,
            View = view,
            Light = scene.Light with { ExactColors = true, Exposure = 0, Bloom = 0 },
        };
        if (await StillAsync(behind, edge, cancellationToken) is not { } still)
        {
            return null;
        }

        using (still)
        {
            still.Convert(Image.Format.Rgb8);
            return _rendered = new Rendered(others, scene.Light, edge, still.GetData(), still.GetWidth(), still.GetHeight());
        }
    }

    /// <summary>Renders once the user isn't in the middle of a drag, which it would interrupt.</summary>
    private async Task<Image?> StillAsync(Scene scene, int edge, CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            if (!canvas.IsBusy && !studio.Desk.IsPlaying
                && await renderer.StillAsync(scene with { Shots = [], OpenShot = null, Sounds = [], Grade = Grade.Neutral }, null, 0, edge, cancellationToken) is { } still)
            {
                return still;
            }

            await Task.Delay(120, cancellationToken);
        }

        return null;
    }

    /// <summary>
    /// A picture of a scene with what is empty in it transparent. It is
    /// rendered before a dark and a bright backdrop: where both are the same
    /// something is in front.
    /// </summary>
    private async Task<(byte[] Pixels, Mask Opaque)?> CutAsync(Scene scene, int edge, CancellationToken cancellationToken)
    {
        // The studio takes its tone from the backdrop, and these two have the same.
        using var dark = await StillAsync(Before("0f0f0f"), edge, cancellationToken);
        using var bright = await StillAsync(Before("ffffff"), edge, cancellationToken);
        if (dark is null || bright is null)
        {
            return null;
        }

        dark.Convert(Image.Format.Rgba8);
        bright.Convert(Image.Format.Rgba8);
        var (width, height, onDark, onBright) = (dark.GetWidth(), dark.GetHeight(), dark.GetData(), bright.GetData());
        return await Task.Run(() =>
        {
            var pixels = new byte[onDark.Length];
            var opaque = new byte[width * height];
            Parallel.For(0, height, y =>
            {
                for (var at = y * width; at < (y + 1) * width; at++)
                {
                    var away = 0;
                    for (var channel = 0; channel < 3; channel++)
                    {
                        away = Math.Max(away, onBright[(at * 4) + channel] - onDark[(at * 4) + channel]);
                    }

                    var share = Math.Clamp(1 - (away / 255f / (1 - Dark)), 0, 1);
                    for (var channel = 0; channel < 3 && share > 0.004f; channel++)
                    {
                        pixels[(at * 4) + channel] = (byte)Math.Clamp((onDark[(at * 4) + channel] - (Dark * 255 * (1 - share))) / share, 0, 255);
                    }

                    pixels[(at * 4) + 3] = opaque[at] = (byte)MathF.Round(share * 255);
                }
            });
            return (pixels, new Mask(opaque, width, height));
        }, cancellationToken);

        Scene Before(string color) => scene with { Light = scene.Light with { Behind = Backdrop.Color, BackdropColor = color } };
    }

    /// <summary>Takes the painted shape out of a picture that was made in the scene, with the part of the sheet it fills.</summary>
    private static (byte[] Png, Vector2I Size, Bounds Frame)? CutShape(byte[] png, GuidePlan plan, IReadOnlyList<BrushStroke> strokes, float aspect)
    {
        using var image = new Image();
        if (Guiding.Fit(strokes, aspect) is not { } shape || SceneWork.Bake(png, Guiding.Matte(strokes, plan.Frame, plan.Width, plan.Height)) is not { } cut || image.LoadPngFromBuffer(cut) != Error.Ok)
        {
            return null;
        }

        var size = image.GetSize();
        var from = new Vector2I(
            Math.Clamp((int)((shape.Left - plan.Frame.Left) / plan.Frame.Width * size.X), 0, size.X - 1),
            Math.Clamp((int)((shape.Top - plan.Frame.Top) / plan.Frame.Height * size.Y), 0, size.Y - 1));
        var to = new Vector2I(
            Math.Clamp((int)MathF.Ceiling((shape.Right - plan.Frame.Left) / plan.Frame.Width * size.X), from.X + 1, size.X),
            Math.Clamp((int)MathF.Ceiling((shape.Bottom - plan.Frame.Top) / plan.Frame.Height * size.Y), from.Y + 1, size.Y));
        using var part = image.GetRegion(new Rect2I(from, to - from));
        return (part.SavePngToBuffer(), to - from, plan.Frame.Part(new Bounds(from.X / (float)size.X, from.Y / (float)size.Y, to.X / (float)size.X, to.Y / (float)size.Y)));
    }

    private static PictureSource InScene(Rendered behind, Scene scene, Piece piece, Viewpoint view, GuidePlan plan, IReadOnlyList<BrushStroke> strokes, bool takesMask)
    {
        var rgb = Guiding.Behind(behind.Rgb, (behind.Width, behind.Height), view, scene.FrameShape.Aspect, piece.Placement, piece.Block!, plan.Frame, (plan.Width, plan.Height));
        var mask = Guiding.Matte(strokes, plan.Frame, plan.Width, plan.Height);
        return takesMask
            ? new PictureSource(Encode(rgb, plan), SceneWork.MaskOf(mask, plan.Width, plan.Height), Redraws: true)
            : new PictureSource(Encode(Painted(rgb, mask, piece.Block!.Color), plan));
    }

    private static byte[] Plain(GuidePlan plan)
    {
        var color = new Color(GuideWords.Background);
        var rgb = new byte[plan.Width * plan.Height * 3];
        for (var at = 0; at < rgb.Length; at += 3)
        {
            (rgb[at], rgb[at + 1], rgb[at + 2]) = ((byte)color.R8, (byte)color.G8, (byte)color.B8);
        }

        return rgb;
    }

    private static byte[] Painted(byte[] rgb, Mask mask, string paint)
    {
        var color = new Color(paint);
        byte[] over = [(byte)color.R8, (byte)color.G8, (byte)color.B8];
        for (var at = 0; at < mask.Values.Length; at++)
        {
            for (var channel = 0; channel < 3; channel++)
            {
                rgb[(at * 3) + channel] = (byte)MathF.Round(float.Lerp(rgb[(at * 3) + channel], over[channel], mask.Values[at] / 255f));
            }
        }

        return rgb;
    }

    private static byte[] Encode(byte[] rgb, GuidePlan plan)
    {
        using var image = Image.CreateFromData(plan.Width, plan.Height, false, Image.Format.Rgb8, rgb);
        return image.SavePngToBuffer();
    }

    /// <summary>Loads the versions beside the shown ones, so that the wheel finds them ready.</summary>
    public void Prepare()
    {
        const int Beside = 2;
        const int Most = 36;
        var asked = 0;
        foreach (var piece in studio.Desk.Assets.Where(piece => !piece.Hidden && !piece.Block!.IsKept).OrderByDescending(piece => studio.Desk.IsSelected(piece.Id)))
        {
            var versions = studio.Desk.VersionsOf(piece);
            var at = studio.Desk.VersionAt(piece);
            var far = studio.Desk.IsSelected(piece.Id) ? Beside * 2 : Beside;
            for (var away = 1; away <= far && versions.Count > 1 && asked < Most; away++, asked += 2)
            {
                assets.Picture(versions[Mathf.PosMod(at + away, versions.Count)]);
                assets.Picture(versions[Mathf.PosMod(at - away, versions.Count)]);
            }
        }
    }

    /// <summary>What went wrong with one picture.</summary>
    private sealed record MakeProblem(string Words, bool CanTryAgain);

    /// <summary>The scene behind an asset, and what it was rendered from.</summary>
    private sealed record Rendered(IReadOnlyList<Piece> Pieces, Lighting Light, int Edge, byte[] Rgb, int Width, int Height);
}
