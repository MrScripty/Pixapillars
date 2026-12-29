using Godot;
using Pixapillars.Shading;
using Pixapillars.Ui;

namespace Pixapillars.App;

/// <summary>A ball that shows a material, or what one of its nodes makes. It is only drawn when something changed.</summary>
public sealed partial class MaterialPreview : VBoxContainer
{
    private const int FramesToSettle = 3;

    /// <summary>The ball is as large as an object: its longest edge is 1 and it stands on its foot.</summary>
    private static readonly Projection Home = new(new Transform3D(Basis.Identity, new Vector3(0, 0.5f, 0)));
    private readonly SceneAssets _assets;
    private readonly SubViewport _stage = new() { OwnWorld3D = true, Msaa3D = Viewport.Msaa.Msaa4X, RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled, TransparentBg = true };
    private readonly ShaderMaterial _material = new();
    private readonly TextureRect _picture = new() { ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered, CustomMinimumSize = new Vector2(180, 180) };
    private readonly Label _label = Layouts.Text(string.Empty, 13, Palette.Muted);
    private WrittenShader? _written;
    private int _frames;

    public MaterialPreview(SceneAssets assets)
    {
        _assets = assets;
        // The middle of an image is turned to the camera, not its seam.
        _stage.AddChild(new MeshInstance3D { Mesh = new SphereMesh { Radius = 0.5f, Height = 1, RadialSegments = 96, Rings = 48 }, MaterialOverride = _material, RotationDegrees = new Vector3(0, 180, 0) });
        var camera = new Camera3D { Fov = 24, Position = new Vector3(0, 0.62f, 2.6f) };
        _stage.AddChild(camera);
        camera.LookAtFromPosition(camera.Position, Vector3.Zero);
        _stage.AddChild(new DirectionalLight3D { LightEnergy = 0.9f, RotationDegrees = new Vector3(-42, -38, 0) });
        _stage.AddChild(new WorldEnvironment
        {
            Environment = new Godot.Environment
            {
                BackgroundMode = Godot.Environment.BGMode.Color,
                BackgroundColor = Palette.Wall,
                AmbientLightSource = Godot.Environment.AmbientSource.Sky,
                BackgroundEnergyMultiplier = 0.6f,
                TonemapMode = Godot.Environment.ToneMapper.Agx,
                ReflectedLightSource = Godot.Environment.ReflectionSource.Sky,
                Sky = new Sky { SkyMaterial = new ShaderMaterial { Shader = GD.Load<Shader>("res://shaders/studio_sky.gdshader") } },
            },
        });
        AddChild(_stage);
        _picture.Texture = _stage.GetTexture();
        _picture.AccessibilityName = "Preview";
        _label.HorizontalAlignment = HorizontalAlignment.Center;
        _label.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        this.Gap(6).With(_picture, _label);
        assets.Arrived += () => _frames = _written is null ? 0 : FramesToSettle;
        VisibilityChanged += () => _frames = FramesToSettle;
    }

    /// <param name="node">The node to show by itself, or null for the whole.</param>
    public void Show(ShaderNetwork network, ShaderNode? node)
    {
        var shown = node is null || node.Kind == NodeKinds.Material ? network : ShaderWriter.Showing(network, node.Id);
        _written = NetworkShaders.Write(null, shown, false, false, false);
        _material.Shader = NetworkShaders.Of(_written);
        _material.SetShaderParameter("net_home", Home);
        foreach (var value in _written.Values)
        {
            _material.SetShaderParameter(value.Name, NetworkShaders.Of(value));
        }

        _label.Text = node is null ? "The whole material" : node.Label ?? NodeKinds.Find(node.Kind)?.Label ?? node.Kind;
        _frames = FramesToSettle;
    }

    public override void _Process(double delta)
    {
        if (!IsVisibleInTree() || _written is null || _frames == 0)
        {
            return;
        }

        var edge = Math.Max(16, (int)(_picture.Size.Y * GetTree().Root.ContentScaleFactor));
        _stage.Size = new Vector2I(edge, edge);
        foreach (var image in _written.Images)
        {
            _material.SetShaderParameter(image.Name, _assets.Texture(image.File) ?? default(Variant));
        }

        _stage.RenderTargetUpdateMode = SubViewport.UpdateMode.Once;
        _frames--;
    }
}
