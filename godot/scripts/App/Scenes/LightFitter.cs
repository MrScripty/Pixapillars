using Godot;

namespace Pixapillars.App;

/// <summary>
/// Turns light into a picture for a screen: too bright places are fitted into it, and spill over their surroundings. It is the last
/// step, after all frames or all lights were added up. Done for each of them, small bright highlights would be cut off
/// before they count.
/// </summary>
public sealed partial class LightFitter : SubViewport
{
    private readonly ShaderMaterial _light = new() { Shader = GD.Load<Shader>("res://shaders/mix.gdshader") };
    private readonly Godot.Environment _environment = new()
    {
        BackgroundMode = Godot.Environment.BGMode.Color,
        BackgroundColor = Colors.Black,
        TonemapAgxContrast = 1.4f,
        GlowBlendMode = Godot.Environment.GlowBlendModeEnum.Softlight,
    };

    public LightFitter()
    {
        RenderTargetUpdateMode = UpdateMode.Disabled;
        OwnWorld3D = true;
        UseHdr2D = true;
        AddChild(new WorldEnvironment { Environment = _environment });
        var camera = new Camera3D { Current = true };
        camera.AddChild(new MeshInstance3D { Mesh = new QuadMesh { Size = Vector2.One * 2 }, MaterialOverride = _light, ExtraCullMargin = 16384, Position = new Vector3(0, 0, -1) });
        AddChild(camera);
    }

    /// <summary>How the light is fitted.</summary>
    /// <param name="exact">Whether colors stay exactly as they are, and what is too bright is cut off.</param>
    /// <param name="bloom">How far bright places spill, from 0 to 1.</param>
    public void Fit(bool exact, float bloom)
    {
        _environment.TonemapMode = exact ? Godot.Environment.ToneMapper.Linear : Godot.Environment.ToneMapper.Agx;
        _environment.GlowEnabled = bloom > 0;
        _environment.GlowIntensity = 0.4f + bloom;
        _environment.GlowBloom = bloom * 0.25f;
        _environment.GlowHdrThreshold = 1.1f - (bloom * 0.5f);
    }

    /// <summary>Takes its light from one texture with as many pixels as it has itself, or null to go back to the lights.</summary>
    public void Take(Texture2D? whole)
    {
        _light.SetShaderParameter("whole", whole ?? default(Variant));
        _light.SetShaderParameter("is_whole", whole is not null);
    }

    /// <summary>Takes its light from several layers together.</summary>
    public void Take(Texture2DArray? lights, int count)
    {
        _light.SetShaderParameter("lights", lights ?? default(Variant));
        _light.SetShaderParameter("count", count);
    }

    /// <summary>Sets how much of each layer there is, in red, green and blue.</summary>
    public void Mix(Vector3[] factors) => _light.SetShaderParameter("factors", factors);

    /// <summary>Draws one picture with the next frame.</summary>
    public void Ask() => RenderTargetUpdateMode = UpdateMode.Once;
}
