using Godot;
using Pixapillars.Passes;
using Pixapillars.Scenes;

namespace Pixapillars.App;

/// <summary>
/// Puts the light of a rendered picture together anew from the pictures of its lights. While something changes it shows a smaller
/// one, which takes no time. Bright places are fitted to the screen by the engine, in the same way as in the scene.
/// </summary>
public sealed partial class MixStage : Node
{
    /// <summary>How many lights the shader can take.</summary>
    public const int MostLights = 700;

    /// <summary>The graphics memory for the small pictures of all lights together, and their longest side.</summary>
    private const int MostMemory = 192 << 20;
    private const int LargestSmall = 1920;
    private readonly Grader _grader;
    private readonly ShaderMaterial _print = new() { Shader = GD.Load<Shader>("res://shaders/print.gdshader") };
    private readonly SubViewport _paper = new() { RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled, Disable3D = true };

    // It is a child of the other, and so is drawn first.
    private readonly LightFitter _light = new();
    private readonly TextureRect _sheet;
    private Texture2DArray? _lights;
    private string? _path;
    private ExrPicture? _picture;
    private Vector2I _small;
    private LightMix _mix = LightMix.Usual;
    private bool _isTaken;

    public MixStage(Grader grader)
    {
        _grader = grader;
        _sheet = new TextureRect { Material = _print, ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, Texture = _light.GetTexture() };
        _paper.AddChild(_light);
        _paper.AddChild(_sheet);
        AddChild(_paper);
    }

    /// <summary>What was said about the lights in the file that is open.</summary>
    public MixNotes? Notes { get; private set; }

    /// <summary>The size of the picture in the file.</summary>
    public Vector2 WholeSize => _picture is null ? Vector2.One : new Vector2(_picture.Width, _picture.Height);

    /// <summary>The small picture. It changes by itself.</summary>
    public Texture2D Picture => _paper.GetTexture();

    /// <summary>What a file says about its lights, if their pictures are all in it.</summary>
    public static MixNotes? Find(ExrPicture picture) =>
        MixNotes.Read(picture.Notes) is { } notes && notes.Lights.Count <= MostLights && notes.Lights.All(light => LightPictures.Has(picture, light.Name)) ? notes : null;

    /// <summary>Opens a file and reads the pictures of its lights. Returns whether that worked.</summary>
    public async Task<bool> OpenAsync(string path, CancellationToken cancel)
    {
        Close();
        try
        {
            var (picture, notes, size, images) = await Task.Run(() => Read(path, cancel), cancel);
            if (cancel.IsCancellationRequested || !IsInstanceValid(this))
            {
                return false;
            }

            var lights = _lights = new Texture2DArray();
            lights.CreateFromImages(new Godot.Collections.Array<Image>(images));
            foreach (var image in images)
            {
                image.Dispose();
            }

            (_path, _picture, _small, Notes) = (path, picture, size, notes);
            _light.Take(lights, notes.Lights.Count);
            _light.Fit(notes.ExactColors, notes.Bloom);
            if (!_grader.IsReady(notes.Grade))
            {
                _grader.WantAside([notes.Grade]);
            }

            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ExrException or OperationCanceledException)
        {
            return false;
        }
    }

    /// <summary>Lets go of the memory.</summary>
    public void Close()
    {
        (_path, _picture, Notes) = (null, null, null);
        _light.Take(null);
        _light.Take(null, 0);
        _lights?.Dispose();
        _lights = null;
        _light.Size = _paper.Size = new Vector2I(2, 2);
    }

    /// <summary>Draws the small picture.</summary>
    public void Draw(LightMix mix)
    {
        _mix = mix;
        if (Notes is not { } notes || _isTaken)
        {
            return;
        }

        _light.Mix(Factors(notes, mix).Select(factor => new Vector3(factor.Red, factor.Green, factor.Blue)).ToArray());
        _light.Take(null);
        Ask(_small);
    }

    /// <summary>Draws the picture with all its pixels. Null when something else was opened meanwhile, or the file can't be read any more.</summary>
    /// <param name="mix">The strengths and colors of the lights.</param>
    /// <param name="screen">Something on screen, to ask for a frame with.</param>
    /// <param name="cancel">Ends it early.</param>
    /// <returns>The picture in linear light, and as it is on a screen.</returns>
    public async Task<(Image Light, Image Shown)?> FinishAsync(LightMix mix, CanvasItem screen, CancellationToken cancel)
    {
        if (Notes is not { } notes || _picture is not { } picture || _path is not { } path)
        {
            return null;
        }

        try
        {
            using var sum = await Task.Run(
                () =>
                {
                    using var file = File.OpenRead(path);
                    var light = LightPictures.Sum(file, picture, notes.Lights.Select(light => light.Name).ToArray(), Factors(notes, mix), cancel);
                    var image = Image.CreateFromData(picture.Width, picture.Height, false, Image.Format.Rgbf, System.Runtime.InteropServices.MemoryMarshal.AsBytes(light.AsSpan()).ToArray());
                    image.Convert(Image.Format.Rgbah);
                    return image;
                },
                cancel);
            if (cancel.IsCancellationRequested || _isTaken || !IsInstanceValid(this) || Notes != notes)
            {
                return null;
            }

            _isTaken = true;
            try
            {
                using var whole = ImageTexture.CreateFromImage(sum);
                _light.Take(whole);
                var size = new Vector2I(picture.Width, picture.Height);
                await Frames.DrawnAsync(() =>
                {
                    Ask(size);
                    screen.QueueRedraw();
                });
                return (_light.GetTexture().GetImage(), _paper.GetTexture().GetImage());
            }
            finally
            {
                _isTaken = false;
                Draw(_mix);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ExrException or OperationCanceledException)
        {
            return null;
        }
    }

    private void Ask(Vector2I size)
    {
        _light.Size = _paper.Size = size;
        _sheet.Size = size;
        FrameComposer.Use(_print, Notes is not { } notes || notes.Grade.Colors.IsNeutral ? null : _grader.Find(notes.Grade));
        _light.Ask();
        _paper.RenderTargetUpdateMode = SubViewport.UpdateMode.Once;
    }

    private static (float Red, float Green, float Blue)[] Factors(MixNotes notes, LightMix mix) =>
        notes.Lights.Select(light => mix.Counted(light.Name).Factor).ToArray();

    private static (ExrPicture Picture, MixNotes Notes, Vector2I Size, Image[] Images) Read(string path, CancellationToken cancel)
    {
        using var file = File.OpenRead(path);
        var picture = ExrFile.Read(file);
        var notes = Find(picture) ?? throw new ExrException("It has no pictures of lights.");
        var most = Math.Sqrt((double)MostMemory / 8 / notes.Lights.Count / picture.Width / picture.Height);
        var scale = Math.Min(1, Math.Min(most, (double)LargestSmall / Math.Max(picture.Width, picture.Height)));
        var size = new Vector2I(Math.Max(1, (int)(picture.Width * scale)), Math.Max(1, (int)(picture.Height * scale)));
        var pixels = LightPictures.Small(file, picture, notes.Lights.Select(light => light.Name).ToArray(), size.X, size.Y, cancel);
        return (picture, notes, size, pixels.Select(light => Image.CreateFromData(size.X, size.Y, false, Image.Format.Rgbah, light)).ToArray());
    }
}
