using Godot;
using Pixapillars.Scenes;

namespace Pixapillars.App;

/// <summary>What a surface can show instead of how it looks.</summary>
public enum SurfaceData
{
    Color = 1,
    Normal = 2,
    Distance = 3,
    Mark = 4,
}

/// <summary>Something that is seen, for a mask.</summary>
/// <param name="Name">What it is called in the scene.</param>
/// <param name="Group">The name of its group, if it is in one.</param>
public sealed record MarkedThing(string Name, string? Group);

/// <summary>The other side of a stage: what is where, for render passes, seen by a second camera in the same place.</summary>
public sealed partial class SceneStage
{
    private static readonly StringName ShowsName = "shows";
    private static readonly StringName MarkName = "mark";
    private static readonly StringName FurthestName = "furthest";
    private static readonly StringName StillFloorName = "still_floor";
    private SubViewport? _data;
    private Camera3D? _dataCamera;
    private bool _isLinear;

    /// <summary>Leaves the light as it is, for passes: nothing is made darker to fit a screen, and bright places don't glow.</summary>
    public bool IsLinear
    {
        get => _isLinear;
        set
        {
            if (_isLinear != value)
            {
                _isLinear = value;
                Again();
            }
        }
    }

    /// <summary>Gets ready to draw data of the scene that is shown. Returns what has which number, counted from 1.</summary>
    internal IReadOnlyList<MarkedThing> BeginData()
    {
        if (_data is null)
        {
            _data = new SubViewport { UseHdr2D = true, RenderTargetUpdateMode = UpdateMode.Disabled };
            _dataCamera = new Camera3D
            {
                Environment = new Godot.Environment
                {
                    BackgroundMode = Godot.Environment.BGMode.Color,
                    BackgroundColor = Colors.Black,
                    AmbientLightSource = Godot.Environment.AmbientSource.Disabled,
                    ReflectedLightSource = Godot.Environment.ReflectionSource.Disabled,
                },
            };
            _data.AddChild(_dataCamera);
            AddChild(_data);
        }

        _data.Size = FrameSize;
        (_dataCamera!.Fov, _dataCamera.Near, _dataCamera.Far) = (Mathf.RadToDeg(2 * MathF.Atan(MathF.Tan(Mathf.DegToRad(_camera.Fov / 2)) * FrameSize.Y / Size.Y)), _camera.Near, _camera.Far);
        var things = new List<MarkedThing>();
        foreach (var piece in _scene!.Pieces.Where(piece => piece.Kind != PieceKind.Lamp && _bodies[piece.Id].Root.Visible))
        {
            things.Add(new MarkedThing(piece.Name, piece.Group));
            foreach (var material in _bodies[piece.Id].Materials)
            {
                material.SetShaderParameter(MarkName, (float)things.Count);
            }
        }

        if (_floor.Visible)
        {
            things.Add(new MarkedThing("Floor", null));
            FloorSurface.SetShaderParameter(MarkName, (float)things.Count);
        }

        _backdrop.Visible = false;
        return things;
    }

    /// <summary>Asks for data in the next frame, seen from a part of a pixel aside. The first of the looks is from the middle.</summary>
    internal void DrawData(SurfaceData data, int look, int looks)
    {
        Tell(ShowsName, (int)data);
        Tell(FurthestName, _camera.Far);
        FloorSurface.SetShaderParameter(StillFloorName, (look + 0.5f) / looks);
        var pixel = 2 * MathF.Tan(Mathf.DegToRad(_dataCamera!.Fov / 2)) / FrameSize.Y;
        _dataCamera.GlobalTransform = _seenFrom * new Transform3D(Basis.FromEuler(Aside(look, pixel)), Vector3.Zero);
        _dataCamera.ForceUpdateTransform();
        _data!.RenderTargetUpdateMode = UpdateMode.Once;
    }

    /// <summary>What was drawn, as four half floats for each pixel.</summary>
    internal byte[] ReadData()
    {
        using var image = _data!.GetTexture().GetImage();
        image.Convert(Image.Format.Rgbah);
        return image.GetData();
    }

    /// <summary>How far away the largest number means.</summary>
    internal float Furthest => _camera.Far;

    /// <summary>Shows the scene again as it looks.</summary>
    internal void EndData()
    {
        Tell(ShowsName, 0);
        _data!.Size = new Vector2I(2, 2);
        Again();
    }

    private ShaderMaterial FloorSurface => (ShaderMaterial)_floor.MaterialOverride;

    private void Tell(StringName name, Variant value)
    {
        foreach (var material in _bodies.Values.SelectMany(body => body.Materials).Append(FloorSurface))
        {
            material.SetShaderParameter(name, value);
        }
    }

    /// <summary>A small turn of the camera, up to half a pixel to each side. The places fill the pixel evenly, however many there are.</summary>
    private static Vector3 Aside(int sample, float pixel) => sample == 0
        ? Vector3.Zero
        : new Vector3((Mathf.PosMod(sample * 0.5698403f, 1) - 0.5f) * pixel, (Mathf.PosMod(sample * 0.7548777f, 1) - 0.5f) * pixel, 0);
}
