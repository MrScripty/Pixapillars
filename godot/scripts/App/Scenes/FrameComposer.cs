using Godot;
using Pixapillars.Grading;
using Pixapillars.Scenes;

namespace Pixapillars.App;

/// <summary>Puts frames of shots together as finished pictures: the graded scene and everything that lies over it.</summary>
public sealed partial class FrameComposer : Node
{
    private readonly SubViewport _paper = new() { RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled, Disable3D = true };
    private readonly ShaderMaterial _print = new() { Shader = GD.Load<Shader>("res://shaders/print.gdshader") };
    private readonly TextureRect _scene;
    private readonly MomentLayer _moment;
    private readonly Grader _grader;

    public FrameComposer(ShotFiles files, Grader grader)
    {
        _grader = grader;
        _scene = new TextureRect { Material = _print, ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize };
        _moment = new MomentLayer(files);
        _paper.AddChild(_scene);
        _paper.AddChild(_moment);
        AddChild(_paper);
    }

    /// <summary>Uses the color table of a grade in the shader that shows scenes. Without the table there is no grade.</summary>
    public static void Use(ShaderMaterial print, ImageTexture3D? table)
    {
        print.SetShaderParameter("table_size", (float)(table?.GetWidth() ?? 0));
        if (table is not null)
        {
            print.SetShaderParameter("table", table);
        }
    }

    /// <summary>Makes one picture. Only one can be made at a time.</summary>
    /// <param name="scene">The scene in linear light, or null when the shot shows something else.</param>
    /// <param name="grade">Its color grading.</param>
    /// <param name="size">In pixels.</param>
    /// <param name="lay">Sets what lies over it.</param>
    /// <param name="screen">Something on screen, to ask for a frame with.</param>
    public async Task<Image> ComposeAsync(Texture2D? scene, Grade grade, Vector2I size, Action<MomentLayer> lay, CanvasItem screen)
    {
        _paper.Size = size;
        _scene.Size = _moment.Size = size;
        _scene.Texture = scene;
        _scene.Visible = scene is not null;
        Use(_print, grade.Colors.IsNeutral ? null : _grader.Find(grade));
        lay(_moment);
        _paper.RenderTargetUpdateMode = SubViewport.UpdateMode.Once;
        await DrawnAsync(screen);
        return _paper.GetTexture().GetImage();
    }

    /// <summary>Lets go of the memory for large pictures.</summary>
    public void Rest()
    {
        _scene.Texture = null;
        _moment.Show(null, 0, 24);
        _paper.Size = new Vector2I(2, 2);
    }

    /// <summary>Waits until a frame was drawn. Godot draws none while nothing changes, so this asks for one.</summary>
    public static async Task DrawnAsync(CanvasItem screen)
    {
        screen.QueueRedraw();
        await screen.ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
    }
}
