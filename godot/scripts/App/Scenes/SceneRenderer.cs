using Godot;
using Pixapillars.Grading;
using Pixapillars.Library;
using Pixapillars.Scenes;

namespace Pixapillars.App;

/// <summary>How much work goes into each picture of a video.</summary>
public enum FilmQuality
{
    /// <summary>To see the timing.</summary>
    Quick,

    /// <summary>With smooth shadows and edges.</summary>
    Fine,
}

/// <summary>What to make of the shots of a scene.</summary>
/// <param name="Name">The name for its file.</param>
/// <param name="From">The first frame of the whole.</param>
/// <param name="Length">How many frames.</param>
/// <param name="LongEdge">The larger of width and height.</param>
/// <param name="Quality">How much work goes into each picture.</param>
/// <param name="AsImages">Whether to make a folder of numbered PNG files instead of a video.</param>
public sealed record FilmPlan(string Name, int From, int Length, int LongEdge, FilmQuality Quality, bool AsImages);

/// <summary>Makes a finished picture of a scene and saves it as a PNG file.</summary>
public sealed partial class SceneRenderer(Studio studio, SceneStage stage, SceneCanvas canvas) : Node
{
    private const int QuickSamples = 3;
    private const int FineSamples = 40;
    public const string PassExtension = ".exr";
    private readonly FrameComposer _composer = new(studio.ShotFiles, studio.Grader);

    /// <summary>The stage showed something else since the last frame of a video, so the next one starts afresh.</summary>
    private bool _isDisturbed;

    public bool IsBusy { get; private set; }

    public override void _Ready() => AddChild(_composer);

    /// <summary>Where the pictures of a project's scenes go.</summary>
    public string Folder(Project project) => Path.Combine(studio.Renders, AssetExport.SafeName(project.Name));

    /// <summary>Renders scenes one after another. Returns the paths of the pictures; if something goes wrong it says so and stops there.</summary>
    /// <param name="project">The project of the scenes.</param>
    /// <param name="scenes">Each with the name for its file, and whether its shot shows something else instead of it, which has no passes.</param>
    /// <param name="longEdge">The larger of width and height.</param>
    /// <param name="starting">Called with the place in the list before each, and then with what of it is made.</param>
    /// <param name="cancellationToken">Ends it early.</param>
    public async Task<IReadOnlyList<string>> RenderAsync(
        Project project, IReadOnlyList<(string Name, Scene Scene, bool IsCovered)> scenes, int longEdge, Action<int, string?> starting, CancellationToken cancellationToken)
    {
        var made = new List<string>();
        if (IsBusy)
        {
            return made;
        }

        IsBusy = canvas.IsRendering = true;
        try
        {
            foreach (var (name, scene, isCovered) in scenes)
            {
                var index = made.Count;
                starting(index, null);
                var (width, height) = scene.FrameShape.Pixels(longEdge);
                var size = new Vector2I(width, height);
                using var picture = await DrawAsync(scene, size, cancellationToken);
                var target = NewFile(Folder(project), name, ".png");
                await PrintAsync(picture, scene.Grade, target, cancellationToken);
                made.Add(target);
                if (!isCovered && studio.Preferences.Passes is { IsOn: true } passes)
                {
                    // Beside the picture and named like it.
                    await PassesOf(project).SaveAsync(passes, Path.ChangeExtension(target, PassExtension), PassMaker.ManyLooks, cancellationToken, (light, all) => starting(index, $"light {light} of {all}"));
                }
            }
        }
        catch (OperationCanceledException)
        {
            // What was made before stays.
        }
        catch (Exception error) when (error is CrispenException or IOException or UnauthorizedAccessException)
        {
            studio.Say($"The picture couldn't be made. {error.Message.TrimEnd('.')}.");
        }
        finally
        {
            Rest();
        }

        return made;
    }

    /// <summary>Makes a video of the shots, or a picture of each frame. Returns its path, or null when it was stopped or something went wrong, which it says.</summary>
    /// <param name="project">The project of the scene.</param>
    /// <param name="scene">The scene with all its shots.</param>
    /// <param name="plan">What to make.</param>
    /// <param name="advanced">Called with the number of finished frames.</param>
    /// <param name="cancellationToken">Ends it early.</param>
    public async Task<string?> FilmAsync(Project project, Scene scene, FilmPlan plan, Action<int> advanced, CancellationToken cancellationToken)
    {
        if (IsBusy)
        {
            return null;
        }

        IsBusy = canvas.IsRendering = true;
        var sync = DisplayServer.WindowGetVsyncMode();
        DisplayServer.WindowSetVsyncMode(DisplayServer.VSyncMode.Disabled);
        string? part = null;
        try
        {
            var timeline = new Timeline(scene);
            var (width, height) = scene.FrameShape.Pixels(plan.LongEdge);
            var size = new Vector2I(width, height);
            if (plan.AsImages)
            {
                var folder = NewFile(Folder(project), plan.Name, string.Empty);
                part = folder + ".part";
                Directory.CreateDirectory(part);
                var passes = studio.Preferences.Passes;
                var maker = PassesOf(project);
                string? before = null;
                await foreach (var (index, picture, isScene, isNew) in FramesAsync(scene, timeline, plan, size, cancellationToken))
                {
                    var path = Path.Combine(part, $"{index + 1:00000}.png");
                    if (passes.IsOn && isScene)
                    {
                        // Frames in which nothing moves share their passes.
                        var beside = Path.ChangeExtension(path, PassExtension);
                        if (isNew || before is null)
                        {
                            await maker.SaveAsync(passes, beside, PassMaker.FewLooks, cancellationToken);
                            _isDisturbed = true;
                        }
                        else
                        {
                            await Task.Run(() => File.Copy(before, beside), cancellationToken);
                        }

                        before = beside;
                    }

                    await Task.Run(() => File.WriteAllBytes(path, Image.CreateFromData(width, height, false, Image.Format.Rgb8, picture).SavePngToBuffer()), cancellationToken);
                    advanced(index + 1);
                }

                Directory.Move(part, folder);
                return folder;
            }

            var target = NewFile(Folder(project), plan.Name, ".mp4");
            part = target + ".part";
            var film = new Film(width, height, plan.From, plan.Length);
            await Ffmpeg.RunAsync(
                film.Arguments(timeline, studio.ShotFiles.PathOf, part),
                async input =>
                {
                    await foreach (var (index, picture, _, _) in FramesAsync(scene, timeline, plan, size, cancellationToken))
                    {
                        await input.WriteAsync(picture, cancellationToken);
                        advanced(index + 1);
                    }
                },
                cancellationToken);
            File.Move(part, target);
            return target;
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch (Exception error) when (error is CrispenException or FfmpegException or IOException or UnauthorizedAccessException)
        {
            studio.Say($"The video couldn't be made. {error.Message.TrimEnd('.')}.");
            return null;
        }
        finally
        {
            DisplayServer.WindowSetVsyncMode(sync);
            Rest();
            Discard(part);
        }
    }

    /// <summary>Removes what a stopped or failed video left behind. After a finished one there is nothing.</summary>
    private void Discard(string? part)
    {
        try
        {
            if (Directory.Exists(part))
            {
                Directory.Delete(part, recursive: true);
            }
            else if (part is not null)
            {
                File.Delete(part);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            studio.Say($"{Path.GetFileName(part)} is unfinished and couldn't be deleted. {error.Message}");
        }
    }

    /// <summary>Makes a picture of what is seen now, for example for a model to start from. It isn't saved.</summary>
    public async Task<Image?> StillAsync(Scene scene, Shot? shot, int frame, int longEdge, CancellationToken cancellationToken)
    {
        if (IsBusy)
        {
            return null;
        }

        IsBusy = canvas.IsRendering = true;
        try
        {
            var (width, height) = scene.FrameShape.Pixels(longEdge);
            var size = new Vector2I(width, height);
            var isCovered = MomentLayer.Covers(shot);
            var seen = shot is null ? scene.Seen : scene.In(shot, frame);
            if (!isCovered)
            {
                await ShowAsync(seen, size, FineSamples, cancellationToken);
            }

            return await _composer.ComposeAsync(isCovered ? null : stage.Picture, seen.Grade, size, layer => layer.Show(shot, frame, scene.FrameRate), canvas);
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch (CrispenException error)
        {
            studio.Say($"The picture couldn't be made. {error.Message.TrimEnd('.')}.");
            return null;
        }
        finally
        {
            Rest();
        }
    }

    private void Rest()
    {
        IsBusy = canvas.IsRendering = _isDisturbed = false;
        stage.HidesHelpers = stage.IsNext = false;
        stage.Samples = SceneStage.FewSamples;
        _composer.Rest();
        canvas.Refresh();
        stage.Again();
    }

    /// <summary>
    /// The frames of a video as pixels of three bytes. What didn't change since the frame before isn't drawn again. With each
    /// comes whether it shows the scene, which is on the stage then, and whether the scene was drawn for it.
    /// </summary>
    private async IAsyncEnumerable<(int Index, byte[] Picture, bool IsScene, bool IsNew)> FramesAsync(
        Scene scene, Timeline timeline, FilmPlan plan, Vector2I size, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        Scene? drawn = null;
        PlacedShot? last = null;
        Texture2D? before = null;
        byte[]? pixels = null;

        // Making passes takes the picture off the stage, but a fade over a scene that stands still needs it again.
        var keeps = plan.AsImages && studio.Preferences.Passes.IsOn;
        ImageTexture? kept = null;
        for (var index = 0; index < plan.Length; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var moment = plan.From + index;
            var placed = timeline.At(moment)!;
            var (shot, frame) = (placed.Shot, moment - placed.Start);
            var isNew = last != placed;
            if (isNew)
            {
                before = shot.Start == ShotStart.Dissolve && pixels is not null
                    ? ImageTexture.CreateFromImage(Image.CreateFromData(size.X, size.Y, false, Image.Format.Rgb8, pixels))
                    : null;
                (last, drawn) = (placed, null);
            }

            var isCovered = MomentLayer.Covers(shot);
            var isStill = !isNew;
            var isDrawn = false;
            if (!isCovered)
            {
                var seen = scene.In(shot, frame);
                if (drawn is null || !IsSame(drawn, seen, shot))
                {
                    // In a video that is made with care, bounced light settles anew whenever something moved. The camera doesn't change it.
                    stage.IsNext = drawn is not null && !_isDisturbed && (plan.Quality == FilmQuality.Quick || !HasMoved(drawn, seen, shot));
                    await ShowAsync(seen, size, plan.Quality == FilmQuality.Quick ? QuickSamples : FineSamples, cancellationToken);
                    (drawn, isStill, isDrawn, _isDisturbed) = (seen, false, true, false);
                    if (keeps)
                    {
                        using var finished = stage.Picture.GetImage();
                        kept?.Dispose();
                        kept = ImageTexture.CreateFromImage(finished);
                    }
                }
            }

            isStill &= shot.Shows != ShotContent.Clip && shot.BrightnessAt(frame) == shot.BrightnessAt(frame - 1) && shot.RemainderAt(frame) == shot.RemainderAt(frame - 1);
            if (!isStill || pixels is null)
            {
                using var picture = await _composer.ComposeAsync(
                    isCovered ? null : kept ?? stage.Picture, scene.In(shot, frame).Grade, size, layer => layer.Show(shot, frame, scene.FrameRate, fades: true, before), canvas);
                picture.Convert(Image.Format.Rgb8);
                pixels = picture.GetData();
            }

            yield return (index, pixels, !isCovered, isDrawn);
        }
    }

    private PassMaker PassesOf(Project project) => new(stage, canvas, id => project.Groups.FirstOrDefault(group => group.Id == id)?.Name);

    private static bool IsSame(Scene drawn, Scene seen, Shot shot) =>
        drawn.View == seen.View && !HasMoved(drawn, seen, shot);

    private static bool HasMoved(Scene drawn, Scene seen, Shot shot) => shot.Moves.Keys.Any(id => drawn.Find(id) != seen.Find(id));

    /// <summary>The scene in linear light. Everything in it is loaded first.</summary>
    private async Task<Image> DrawAsync(Scene scene, Vector2I size, CancellationToken cancellationToken)
    {
        await ShowAsync(scene, size, SceneStage.ManySamples, cancellationToken);
        return stage.Picture.GetImage();
    }

    private async Task ShowAsync(Scene scene, Vector2I size, int samples, CancellationToken cancellationToken)
    {
        stage.HidesHelpers = true;
        if (stage.FrameSize != size)
        {
            stage.FrameSize = size;
        }

        stage.Samples = samples;
        stage.Show(scene, studio.Desk);
        stage.Again();
        while (stage.IsLoading)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        }

        while (!scene.SurfaceGrades(studio.Desk.TextOf).All(studio.Grader.IsReady))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (studio.Grader.Problem is { } problem)
            {
                throw new CrispenException(problem);
            }

            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        }

        // Loading the last file changed the scene, so all frames of the finished one are still to come.
        await stage.FinishAsync(canvas, cancellationToken);
    }

    /// <summary>Saves a picture that is already there, such as one with other lights. Returns its path, or null when something went wrong, which it says.</summary>
    /// <param name="folder">Where to.</param>
    /// <param name="name">For its file.</param>
    /// <param name="picture">In linear light.</param>
    /// <param name="grade">Its color grading.</param>
    /// <param name="cancellationToken">Ends it early.</param>
    public async Task<string?> KeepAsync(string folder, string name, Image picture, Grade grade, CancellationToken cancellationToken)
    {
        if (IsBusy)
        {
            return null;
        }

        IsBusy = true;
        try
        {
            var target = NewFile(folder, name, ".png");
            await PrintAsync(picture, grade, target, cancellationToken);
            return target;
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch (Exception error) when (error is CrispenException or IOException or UnauthorizedAccessException)
        {
            studio.Say($"The picture couldn't be saved. {error.Message.TrimEnd('.')}.");
            return null;
        }
        finally
        {
            IsBusy = false;
            _composer.Rest();
        }
    }

    /// <summary>Saves a picture as sRGB with 8 bits. Without a grade the shader makes it that shows it on screen, otherwise Crispen.</summary>
    private async Task PrintAsync(Image picture, Grade grade, string target, CancellationToken cancellationToken)
    {
        if (!grade.IsNeutral)
        {
            var exr = await Task.Run(() => ToExr(picture), cancellationToken);
            await studio.Grader.FinishAsync(exr, grade, target, cancellationToken);
            return;
        }

        using var texture = ImageTexture.CreateFromImage(picture);
        using var print = await _composer.ComposeAsync(texture, grade, picture.GetSize(), layer => layer.Show(null, 0, 24), canvas);
        await SaveAsync(print, target);
    }

    /// <summary>
    /// The picture as sRGB in half floats. A grade works on the numbers of the
    /// file, so they must be of the same kind as those its color table takes.
    /// </summary>
    private static byte[] ToExr(Image picture)
    {
        var values = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, Half>(Rgbah(picture)).ToArray();
        for (var index = 0; index < values.Length; index++)
        {
            values[index] = index % 4 == 3 ? Half.One : (Half)ToSrgb((float)values[index]);
        }

        using var encoded = Image.CreateFromData(
            picture.GetWidth(), picture.GetHeight(), false, Image.Format.Rgbah, System.Runtime.InteropServices.MemoryMarshal.AsBytes<Half>(values).ToArray());
        return encoded.SaveExrToBuffer();
    }

    /// <summary>Brighter than white can't be shown, and the screen cuts it off as well.</summary>
    private static float ToSrgb(float light) =>
        light <= 0.0031308f ? Math.Max(0, light) * 12.92f : (1.055f * MathF.Pow(Math.Min(light, 1), 1 / 2.4f)) - 0.055f;

    private static byte[] Rgbah(Image picture)
    {
        picture.Convert(Image.Format.Rgbah);
        return picture.GetData();
    }

    private static Task SaveAsync(Image print, string target) => Task.Run(() =>
    {
        print.Convert(Image.Format.Rgb8);
        File.WriteAllBytes(target, print.SavePngToBuffer());
    });

    /// <summary>The next free number, so no earlier picture is replaced.</summary>
    private static string NewFile(string folder, string name, string extension)
    {
        Directory.CreateDirectory(folder);
        name = AssetExport.SafeName(name);
        for (var number = 1; ; number++)
        {
            var path = Path.Combine(folder, $"{name}-{number:000}{extension}");
            if (!Path.Exists(path) && !Path.Exists(Path.ChangeExtension(path, PassExtension)))
            {
                return path;
            }
        }
    }
}
