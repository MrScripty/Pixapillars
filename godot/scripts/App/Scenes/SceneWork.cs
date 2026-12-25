using Godot;
using Pixapillars.Generation;
using Pixapillars.Library;
using Pixapillars.Pumas;
using Pixapillars.Scenes;
using Pixapillars.Ui;

namespace Pixapillars.App;

public enum WorkKind
{
    /// <summary>A 3D model of an image, in its place.</summary>
    Shape,

    /// <summary>A changed version of an image.</summary>
    Change,

    /// <summary>A video of a shot.</summary>
    Video,

    /// <summary>Versions of the assets that were painted.</summary>
    Versions,
}

/// <summary>
/// Has models work on one thing in the open scene and puts what they made in
/// its place. The user can go on working meanwhile. Nothing is replaced: what
/// was there before stays among the images, and undo brings it back.
/// </summary>
public sealed class SceneWork(Studio studio, SceneAssets assets, SceneRenderer renderer)
{
    private const string CutOut = "Cut out";
    private CancellationTokenSource? _stop;

    public event Action? Changed;

    /// <summary>What is being done, or null.</summary>
    public string? Doing { get; private set; }

    /// <summary>What the last work was for.</summary>
    public WorkKind Kind { get; private set; }

    /// <summary>What went wrong the last time, or null.</summary>
    public string? Problem { get; private set; }

    public void Stop()
    {
        _stop?.Cancel();
        if (_stop is not null)
        {
            Tell("Stopping");
        }
    }

    /// <summary>Makes a 3D model of what shows of an image and puts it where the image stands.</summary>
    public Task MakeShapeAsync(Piece piece) => RunAsync(WorkKind.Shape, async (scene, cancellationToken) =>
    {
        if (piece.Picture is not { } name || studio.Desk.Find(name) is not { } image || assets.Picture(image) is not { } picture)
        {
            return "The image can't be read";
        }

        // Taken now, since the user can go on painting.
        var mask = piece.IsCut && picture.CutOut(piece) is { } outline ? outline.Mask with { Values = [.. outline.Mask.Values] } : null;
        var covers = mask is not null ? Bounds.Of(mask)
            : picture.Opaque is { } opaque ? Bounds.Of(opaque)
            : Bounds.Of(new Mask(Cutout.Find(picture.Small, picture.SmallSize.X, picture.SmallSize.Y, UsualCutout), picture.SmallSize.X, picture.SmallSize.Y));
        var model = await studio.Models.EnsureAsync<ShapeModel>(ModelJob.Shapes, cancellationToken);
        var path = studio.Store.ImagePath(image.Wall, image);
        var cut = mask is null ? null : await Task.Run(() => Bake(path, mask), cancellationToken);
        var png = cut is null
            ? await Pictures.ReadAsync(path, model.Limits.Edge, model.Limits, cancellationToken)
            : await Task.Run(() => Pictures.Fit(cut, model.Limits.Edge, model.Limits), cancellationToken);
        if (png is null)
        {
            return "The image can't be read";
        }

        var settings = (studio.ShapeSettings ?? ShapeSettings.DefaultsFor(model)).FitTo(model);
        if (cut is not null && model.Background.Allow("auto") is { } keepsAlpha)
        {
            // With this, what was cut out by hand is what the model goes by.
            settings = settings with { Background = keepsAlpha };
        }

        var progress = ShapeProgress.None;
        var steps = new Progress<JobProgress>(step =>
        {
            progress = progress.Advance(step);
            if (_stop is { IsCancellationRequested: false })
            {
                Tell($"{progress.Stage}, {progress.Fraction:P0}");
            }
        });
        var seed = new SeedPlan(SeedMode.Random, 0, model.Seed).Next();
        var startedAt = 0L;
        var outcome = await Waiting().AskAsync(
            () =>
            {
                Tell(progress.Stage);
                startedAt = System.Diagnostics.Stopwatch.GetTimestamp();
                return studio.Pumas.GenerateAsync(
                    new ShapeRequest(PumasClient.NewRequestId(), model, png, seed, settings.Resolution, settings.Background, settings.Unwrap, settings.TextureFormat),
                    steps,
                    cancellationToken);
            },
            cancellationToken);
        if (outcome is not ShapeResult result)
        {
            return Reason(outcome);
        }

        Tell("Putting it in place");
        var duration = System.Diagnostics.Stopwatch.GetElapsedTime(startedAt);
        if (cut is not null)
        {
            // The 3D model belongs to what was cut out, and the whole image stays as it is.
            image = await studio.AddVersionAsync(image, new PictureResult(cut, image.Width, image.Height, image.Seed), image.Model, image.Settings, CutOut, TimeSpan.Zero, studio.Desk.Project);
        }

        await studio.AddShapeAsync(image, result, model, settings, duration, CancellationToken.None);
        image = image.Wall.Find(image.Id) ?? image;
        while (assets.Shape(image) is null && assets.Loading > 0)
        {
            await Task.Delay(40, cancellationToken);
            if (studio.Desk.Whole?.Id != scene)
            {
                return null;
            }
        }

        if (assets.Shape(image) is not { } shape)
        {
            return "The 3D model that Pumas made can't be read";
        }

        if (studio.Desk.Whole is { } whole && whole.Id == scene && whole.Find(piece.Id) is { Kind: PieceKind.Picture } now && now.Picture == name)
        {
            var box = shape.Box.Size;
            studio.Desk.ChangeShots(all => Standing.Replace(
                all, piece.Id, new PictureName(image.Wall.Id, image.Id), (float)image.Aspect, covers, new Triple(box.X, box.Y, box.Z)));
            studio.Desk.ShowAlone(false);
            studio.Say($"{piece.Name} is a 3D model now. Undo brings the image back.");
        }
        else
        {
            studio.Say($"The 3D model of {piece.Name} is with its image.");
        }

        return null;
    });

    /// <summary>Has the image model change an image as the words say.</summary>
    /// <param name="piece">What shows the image.</param>
    /// <param name="words">How to change it.</param>
    /// <param name="strokes">The painted area it may change in, or none for all of it.</param>
    public Task ChangeAsync(Piece piece, string words, IReadOnlyList<BrushStroke> strokes) => RunAsync(WorkKind.Change, async (scene, cancellationToken) =>
    {
        if (piece.Picture is not { } name || studio.Desk.Find(name) is not { } image)
        {
            return "The image can't be read";
        }

        var area = strokes.Count == 0 ? null : Retouch.AreaOf(strokes, image.Width, image.Height);
        var model = await studio.Models.EnsureAsync<ImageModel>(ModelJob.Pictures, cancellationToken);
        if (model.Reference is not { } limits)
        {
            return $"{model.DisplayName} can only make new images. Choose a model that can change images, such as FLUX.3";
        }

        if (model.MaxPromptCharacters is { } most && words.Length > most)
        {
            return $"The description is {words.Length - most:N0} characters too long for {model.DisplayName}";
        }

        var path = studio.Store.ImagePath(image.Wall, image);
        if (await Task.Run(() => Flatten(path, limits), cancellationToken) is not { } reference)
        {
            return "The image can't be read";
        }

        var plan = new PicturePlan(model, words, studio.Settings ?? GenerationSettings.DefaultsFor(model), SeedMode.Random, 0);
        var mask = area is not null && model.TakesMask && PumasContract.TryReadPngSize(reference, out var width, out var height)
            ? await Task.Run(() => MaskOf(area, width, height), cancellationToken)
            : null;
        var made = await new PictureMaker(studio.Pumas, Waiting()).MakeAsync(
            plan, new SeedPlan(SeedMode.Random, 0, model.Seed).Next(), new PictureSource(reference, mask), _ => Tell($"{model.DisplayName} is changing the image"), cancellationToken);
        if (made?.Outcome is not PictureResult picture)
        {
            return Reason(made?.Outcome);
        }

        if (await Task.Run(() => PutBack(path, picture.Png, area), CancellationToken.None) is not { } png)
        {
            return "The changed image can't be read";
        }

        var version = await studio.AddVersionAsync(
            image, new PictureResult(png, image.Width, image.Height, picture.Seed), model.DisplayName, made.Settings, words, made.Duration, studio.Desk.Project);
        if (studio.Desk.Whole is { } whole && whole.Id == scene && whole.Find(piece.Id) is { Kind: PieceKind.Picture } now && now.Picture == name)
        {
            studio.Desk.ShowVersion(piece.Id, version);
        }
        else
        {
            studio.Say($"The changed version of {piece.Name} is with its image.");
        }

        return null;
    });

    /// <summary>Has a video model bring a shot to life, from its first picture where the model can start from one.</summary>
    public Task MakeVideoAsync(Shot shot) => RunAsync(WorkKind.Video, async (scene, cancellationToken) =>
    {
        if (!Ffmpeg.IsAvailable)
        {
            return Ffmpeg.Missing;
        }

        var whole = studio.Desk.Whole!;
        var words = shot.Action.Trim();
        var model = await studio.Models.EnsureAsync<VideoModel>(ModelJob.Videos, cancellationToken);
        if (model.MaxPromptCharacters is { } most && words.Length > most)
        {
            return $"What happens is {words.Length - most:N0} characters too long for {model.DisplayName}";
        }

        var plan = VideoPlan.For(model, whole.FrameShape.Aspect, shot.Length / (double)whole.FrameRate);
        byte[]? start = null;
        var isFromSketch = false;
        if (model.Start is { } limits)
        {
            Tell("Making the first picture");

            // Drawings on a picture are notes, which shouldn't be in the video. On paper they are the picture.
            var first = shot.Shows == ShotContent.Clip ? shot with { Shows = shot.HidesSketch ? ShotContent.Paper : shot.Picture is null ? ShotContent.Scene : ShotContent.Picture } : shot;
            isFromSketch = first.Shows == ShotContent.Paper;
            first = first with { Start = ShotStart.Cut, FadeOut = 0, Sketch = first.Shows == ShotContent.Paper ? first.Sketch : [] };
            using var still = await renderer.StillAsync(whole, first, 0, Math.Max(plan.Width, plan.Height), cancellationToken);
            if (still is null)
            {
                return cancellationToken.IsCancellationRequested ? null : "Wait until the images are rendered, then try again";
            }

            still.Resize(plan.Width, plan.Height, Image.Interpolation.Lanczos);
            start = Pictures.Fit(still.SavePngToBuffer(), limits.Edge, limits);
        }

        var steps = new Progress<JobProgress>(step =>
        {
            if (_stop is { IsCancellationRequested: false })
            {
                Tell($"{Stage(step.Phase)}, step {step.Step} of {step.TotalSteps}");
            }
        });
        var seed = new SeedPlan(SeedMode.Random, 0, model.Seed).Next();
        var outcome = await Waiting().AskAsync(
            () =>
            {
                Tell($"{model.DisplayName} is making the video");
                return studio.Pumas.GenerateAsync(
                    new VideoRequest(PumasClient.NewRequestId(), model, words, plan.Width, plan.Height, plan.Frames, plan.Fps, seed) { Start = start is null ? default(ReadOnlyMemory<byte>?) : start },
                    steps,
                    cancellationToken);
            },
            cancellationToken);
        if (outcome is not VideoResult video)
        {
            return Reason(outcome);
        }

        Tell("Putting it in the shot");
        var file = Path.Combine(Path.GetTempPath(), $"pixapillars-{Guid.NewGuid():N}{video.Extension}");
        try
        {
            await File.WriteAllBytesAsync(file, video.File, cancellationToken);
            var added = await studio.ShotFiles.AddClipAsync(file, cancellationToken);
            if (studio.Desk.Whole?.Id == scene)
            {
                ShotPanel.ShowClip(studio.Desk, shot.Id, (added.Clip with { IsFromSketch = isFromSketch }, added.Sound, added.SoundName), shot.Name);
                studio.Say($"{shot.Name} shows its video now.");
            }
        }
        catch (FfmpegException error)
        {
            return $"The video that Pumas made can't be read. {error.Message.TrimEnd('.')}";
        }
        finally
        {
            File.Delete(file);
        }

        return null;
    });

    /// <summary>What a plain background needs to be told from the object, as the user mostly sets it.</summary>
    private const float UsualCutout = 0.25f;

    private static string Stage(string phase) => phase switch
    {
        "conditioning" => "Reading the words",
        "vae_decode" => "Finishing the pictures",
        _ => "Making the video",
    };

    internal static string Reason(PumasOutcome? outcome) => (outcome as PumasFailure)?.Message.TrimEnd('.') ?? "Pumas finished without a result";

    /// <summary>The image with a mask as its transparency, in full size.</summary>
    private static byte[]? Bake(string path, Mask mask) => Bake(File.ReadAllBytes(path), mask);

    internal static byte[]? Bake(byte[] png, Mask mask)
    {
        using var image = Read(png);
        if (image is null)
        {
            return null;
        }

        var (width, height, pixels) = (image.GetWidth(), image.GetHeight(), image.GetData());
        Parallel.For(0, height, y =>
        {
            for (var x = 0; x < width; x++)
            {
                var at = (((y * width) + x) * 4) + 3;
                pixels[at] = (byte)(pixels[at] * mask.At((x + 0.5f) / width, (y + 0.5f) / height) / 255);
            }
        });
        using var cut = Image.CreateFromData(width, height, false, Image.Format.Rgba8, pixels);
        return cut.SavePngToBuffer();
    }

    /// <summary>The image as models read it, which is without transparency: that becomes a light grey.</summary>
    internal static byte[]? Flatten(string path, PictureLimits limits)
    {
        var png = File.ReadAllBytes(path);
        using var image = Read(png);
        if (image is null)
        {
            return null;
        }

        if (image.DetectAlpha() != Image.AlphaMode.None)
        {
            using var flat = Image.CreateEmpty(image.GetWidth(), image.GetHeight(), false, Image.Format.Rgba8);
            flat.Fill(new Color(0.85f, 0.85f, 0.85f));
            flat.BlendRect(image, new Rect2I(Vector2I.Zero, image.GetSize()), Vector2I.Zero);
            flat.Convert(Image.Format.Rgb8);
            png = flat.SavePngToBuffer();
        }

        return Pictures.Fit(png, limits.Edge, limits);
    }

    /// <summary>A mask as models read it: white where the image may change.</summary>
    internal static byte[] MaskOf(Mask mask, int width, int height)
    {
        using var image = Image.CreateFromData(width, height, false, Image.Format.L8, MaskBrush.Enlarge(mask, width, height).Values);
        image.Convert(Image.Format.Rgb8);
        return image.SavePngToBuffer();
    }

    private static byte[]? PutBack(string path, byte[] made, Mask? area)
    {
        using var before = Read(File.ReadAllBytes(path));
        using var changed = Read(made);
        if (before is null || changed is null)
        {
            return null;
        }

        if (changed.GetSize() != before.GetSize())
        {
            changed.Resize(before.GetWidth(), before.GetHeight(), Image.Interpolation.Lanczos);
        }

        var pixels = Retouch.Blend(before.GetData(), changed.GetData(), before.GetWidth(), before.GetHeight(), area);
        using var result = Image.CreateFromData(before.GetWidth(), before.GetHeight(), false, Image.Format.Rgba8, pixels);
        if (result.DetectAlpha() == Image.AlphaMode.None)
        {
            result.Convert(Image.Format.Rgb8);
        }

        return result.SavePngToBuffer();
    }

    private static Image? Read(byte[] png)
    {
        var image = new Image();
        if (image.LoadPngFromBuffer(png) != Error.Ok)
        {
            image.Dispose();
            return null;
        }

        image.Convert(Image.Format.Rgba8);
        return image;
    }

    internal Patience Waiting() => new((_, _) => Tell("Waiting for Pumas"));

    /// <summary>Does one work, and shows what is done and what went wrong.</summary>
    /// <param name="kind">What it is for.</param>
    /// <param name="work">Gets the name of the scene, and returns what went wrong or null.</param>
    internal async Task RunAsync(WorkKind kind, Func<string, CancellationToken, Task<string?>> work)
    {
        if (Doing is not null || studio.Desk.Whole is not { Id: var scene })
        {
            return;
        }

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(studio.Closing);
        (_stop, Kind, Problem) = (stop, kind, null);
        try
        {
            Tell("Getting the model ready");
            Problem = await studio.WorkAsync(() => work(scene, stop.Token));
            if (Problem is not null)
            {
                studio.Say($"{Problem}.");
            }
        }
        finally
        {
            _stop = null;
            Tell(null);
        }
    }

    internal void Tell(string? doing)
    {
        Doing = doing;
        Changed?.Invoke();
    }
}

/// <summary>Says what a work is doing, with a way to stop it, and what went wrong.</summary>
public sealed partial class WorkStatus : VBoxContainer
{
    private readonly Label _doing = Layouts.Paragraph(string.Empty, 13, Palette.Text);
    private readonly Label _problem = Layouts.Paragraph(string.Empty, 13, Palette.Danger);
    private readonly UiButton _stop = new("Stop", "stop");

    public WorkStatus(Studio studio, SceneWork work, WorkKind kind)
    {
        _stop.Pressed += work.Stop;
        this.Gap(8).With(_doing, _stop, _problem);
        work.Changed += Refresh;
        studio.Changed += Refresh;
        Refresh();

        void Refresh()
        {
            var isMine = work.Kind == kind;
            _doing.Visible = _stop.Visible = isMine && work.Doing is not null;
            _doing.Text = $"{(work.Doing == "Getting the model ready" ? studio.Models.Loading ?? work.Doing : work.Doing)}…";
            _problem.Text = $"{work.Problem}.";
            _problem.Visible = isMine && work.Doing is null && work.Problem is not null;
            Visible = _doing.Visible || _problem.Visible;
        }
    }
}
