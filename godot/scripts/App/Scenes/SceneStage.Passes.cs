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
    private static readonly StringName OwnLightName = "own_light";
    private static readonly StringName StillFloorName = "still_floor";
    private SubViewport? _data;
    private Camera3D? _dataCamera;
    private bool _isLinear;
    private LightPart? _only;
    private int _sample;

    /// <summary>A layer for the floor that only catches shadows. The lights of the app leave it free.</summary>
    private const uint CatcherLayer = 1u << 24;

    /// <summary>
    /// How many frames are added up on the graphics card for a pass. It counts with half floats there, which would
    /// lose the small part that each of many frames adds.
    /// </summary>
    private const int Batch = 16;

    /// <summary>Shows only the light of one part of the scene, for a pass.</summary>
    internal LightPart? Only
    {
        get => _only;
        set
        {
            if (_only != value)
            {
                _only = value;
                Again();
            }
        }
    }

    /// <summary>Keeps the stage as it is while passes are made. If it began anew in the middle, what was added up before would count twice.</summary>
    internal bool IsHeld { get; set; }

    private bool ShowsItself => _only is null or { Kind: LightKind.Itself };

    /// <summary>All the parts of the light in the scene that is shown.</summary>
    internal IReadOnlyList<LightPart> LightParts(Func<string, string> plain) => LightPart.Of(_scene!, plain);

    /// <summary>What to know about those parts for mixing them later.</summary>
    internal MixNotes MixNotes(Func<string, string> plain) => Scenes.MixNotes.Of(_given!, plain, _source!.TextOf);

    /// <summary>Turns off all light but that of the part that is asked for.</summary>
    private void ShowOnly(LightLayers layers)
    {
        var fills = _only is null or { Kind: LightKind.Surroundings };
        _environment.SdfgiReadSkyLight = fills;
        _environment.AmbientLightSource = fills ? Godot.Environment.AmbientSource.Sky : Godot.Environment.AmbientSource.Disabled;
        _environment.ReflectedLightSource = fills ? Godot.Environment.ReflectionSource.Sky : Godot.Environment.ReflectionSource.Disabled;

        // The floor that only catches shadows shows the picture behind it, so its shadows belong to the background.
        var isCatcher = _floor.MaterialOverride == _catcherMaterial;
        _floor.Layers = layers.OfFloor() | (isCatcher ? CatcherLayer : 0);
        _sun.Visible &= _only is not { Kind: LightKind.Lamp or LightKind.Surroundings };
        _sun.LightIndirectEnergy = _only?.Kind == LightKind.Itself ? 0 : 1;
        if (_only?.Kind == LightKind.Itself)
        {
            _sun.LightCullMask = CatcherLayer;
        }

        foreach (var (id, body) in _bodies.Where(pair => pair.Value.Light is not null))
        {
            body.Light!.Visible = _only is null || _only.Lamp == id;
        }

        _backdrop.Visible &= ShowsItself;
        Tell(OwnLightName, ShowsItself ? 1f : 0f);
    }

    /// <summary>The frame of a sample is added to the average one frame later. The first two frames are from before the samples.</summary>
    private static int PlaceInBatch(int sample) => sample < 2 ? 0 : (sample - 2) % Batch;

    /// <summary>Draws the scene in linear light and adds up all samples, as red, green and blue for each pixel.</summary>
    /// <param name="screen">Something on screen, to ask for frames with.</param>
    /// <param name="add">Gets four half floats for each pixel, and how much they count.</param>
    /// <param name="cancel">Ends it early.</param>
    internal async Task SumAsync(CanvasItem screen, Action<byte[], float> add, CancellationToken cancel)
    {
        _isDriven = true;
        try
        {
            await Frames.DrawnAsync(screen);
            while (!IsFinished)
            {
                cancel.ThrowIfCancellationRequested();
                for (var started = Time.GetTicksMsec(); !IsFinished && Time.GetTicksMsec() - started < Burst;)
                {
                    Step();
                    Frames.Force();
                    if (!IsFinished && _sample >= 2 && PlaceInBatch(_sample) == Batch - 1)
                    {
                        Take(Batch);
                    }
                }

                if (!IsFinished)
                {
                    await Frames.DrawnAsync(screen);
                }
            }

            // The last sample is still to be added.
            if (PlaceInBatch(_sample) == Batch - 1 && _sample >= 2)
            {
                Take(Batch);
            }

            var last = PlaceInBatch(_sample + 1);
            _averaging.SetShaderParameter("weight", 1f / (last + 1));
            _average.RenderTargetUpdateMode = UpdateMode.Once;
            Frames.Force();
            Take(last + 1);
        }
        finally
        {
            _isDriven = false;
        }

        void Take(int samples)
        {
            using var image = _average.GetTexture().GetImage();
            image.Convert(Image.Format.Rgbah);
            add(image.GetData(), (float)samples / _samples);
        }
    }

    /// <summary>Adds up the light of all frames exactly, for passes. The picture isn't made anew meanwhile.</summary>
    public bool IsLinear
    {
        get => _isLinear;
        set
        {
            if (_isLinear != value)
            {
                _isLinear = value;

                Smooth();
                Again();
            }
        }
    }

    /// <summary>
    /// While the user works the engine smooths over time. It holds back what is much brighter than its neighbours, so highlights would
    /// be missing from finished pictures, and the pictures of single lights wouldn't add up. These have enough frames to be smooth without.
    /// </summary>
    private void Smooth() => UseTaa = !_isLinear && (!_hidesHelpers || _samples <= LeastShown);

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
        foreach (var material in _bodies.Values.SelectMany(body => body.Materials).Append(_floorMaterial).Append(_catcherMaterial))
        {
            material.SetShaderParameter(name, value);
        }
    }

    /// <summary>A small turn of the camera, up to half a pixel to each side. The places fill the pixel evenly, however many there are.</summary>
    private static Vector3 Aside(int sample, float pixel) => sample == 0
        ? Vector3.Zero
        : new Vector3((Mathf.PosMod(sample * 0.5698403f, 1) - 0.5f) * pixel, (Mathf.PosMod(sample * 0.7548777f, 1) - 0.5f) * pixel, 0);
}
