using Godot;
using Pixapillars.Grading;
using Pixapillars.Library;
using Pixapillars.Scenes;

namespace Pixapillars.App;

/// <summary>Makes a finished picture of a scene and saves it as a PNG file.</summary>
public sealed partial class SceneRenderer(Studio studio, SceneStage stage, SceneCanvas canvas) : Node
{
    private readonly SubViewport _print = new() { RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled, Disable3D = true };

    public bool IsBusy { get; private set; }

    public override void _Ready() => AddChild(_print);

    /// <summary>Where the pictures of a project's scenes go.</summary>
    public string Folder(Project project) => Path.Combine(studio.Renders, AssetExport.SafeName(project.Name));

    /// <summary>Renders scenes one after another. Returns the paths of the pictures; if something goes wrong it says so and stops there.</summary>
    /// <param name="project">The project of the scenes.</param>
    /// <param name="scenes">Each with the name for its file.</param>
    /// <param name="longEdge">The larger of width and height.</param>
    /// <param name="starting">Called with the place in the list before each.</param>
    /// <param name="cancellationToken">Ends it early.</param>
    public async Task<IReadOnlyList<string>> RenderAsync(
        Project project, IReadOnlyList<(string Name, Scene Scene)> scenes, int longEdge, Action<int> starting, CancellationToken cancellationToken)
    {
        var made = new List<string>();
        if (IsBusy)
        {
            return made;
        }

        IsBusy = canvas.IsRendering = true;
        try
        {
            foreach (var (name, scene) in scenes)
            {
                starting(made.Count);
                var (width, height) = scene.FrameShape.Pixels(longEdge);
                var size = new Vector2I(width, height);
                using var picture = await DrawAsync(scene, size, cancellationToken);
                var target = NewFile(project, name);
                if (scene.Grade.IsNeutral)
                {
                    using var print = await PrintAsync(picture, size);
                    await SaveAsync(print, target);
                }
                else
                {
                    var exr = await Task.Run(() => ToExr(picture), cancellationToken);
                    await studio.Grader.FinishAsync(exr, scene.Grade, target, cancellationToken);
                }

                made.Add(target);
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
            IsBusy = canvas.IsRendering = false;
            stage.HidesHelpers = false;
            stage.Samples = SceneStage.FewSamples;
            canvas.Refresh();
            stage.Again();
        }

        return made;
    }

    /// <summary>The scene in linear light. Everything in it is loaded first.</summary>
    private async Task<Image> DrawAsync(Scene scene, Vector2I size, CancellationToken cancellationToken)
    {
        stage.HidesHelpers = true;
        stage.FrameSize = size;
        stage.Samples = SceneStage.ManySamples;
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
        while (!stage.IsFinished)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await DrawnAsync();
        }

        await DrawnAsync();
        return stage.Picture.GetImage();
    }

    /// <summary>Waits until a frame was drawn. Godot draws none while nothing changes, so this asks for one.</summary>
    private async Task DrawnAsync()
    {
        canvas.QueueRedraw();
        await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
    }

    /// <summary>The picture as sRGB with 8 bits, by the same shader that shows it on screen.</summary>
    private async Task<Image> PrintAsync(Image picture, Vector2I size)
    {
        var material = new ShaderMaterial { Shader = GD.Load<Shader>("res://shaders/print.gdshader") };
        using var texture = ImageTexture.CreateFromImage(picture);
        var paper = new TextureRect { Texture = texture, Size = size, Material = material, ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize };
        _print.Size = size;
        _print.AddChild(paper);
        _print.RenderTargetUpdateMode = SubViewport.UpdateMode.Once;
        for (var frame = 0; frame < 2; frame++)
        {
            await DrawnAsync();
        }

        var print = _print.GetTexture().GetImage();
        paper.QueueFree();
        _print.Size = new Vector2I(2, 2);
        return print;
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
    private string NewFile(Project project, string name)
    {
        var folder = Folder(project);
        Directory.CreateDirectory(folder);
        name = AssetExport.SafeName(name);
        for (var number = 1; ; number++)
        {
            var path = Path.Combine(folder, $"{name}-{number:000}.png");
            if (!File.Exists(path))
            {
                return path;
            }
        }
    }
}
