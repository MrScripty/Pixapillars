using Godot;
using Pixapillars.Library;
using Pixapillars.Tracking;
using Pixapillars.Ui;

namespace Pixapillars.App;

/// <summary>A small photo studio: one 3D model, soft light, and a camera that turns around it.</summary>
public sealed partial class ShapeStage : SubViewport
{
    private const float FieldOfView = 30;

    /// <summary>That of Fire Moss, which the distance in a note goes by.</summary>
    private const float NoteFieldOfView = 40;
    private const float RestYaw = 0.3f;
    private const float RestPitch = 0.2f;
    private const float Breathing = 1.08f;
    private const float Friction = 2.4f;
    private const float SlowestSpin = 0.12f;
    private readonly Camera3D _camera = new() { Fov = FieldOfView };
    private readonly StandardMaterial3D _clay = new() { AlbedoColor = new Color(0.62f, 0.62f, 0.62f), Roughness = 0.75f };
    private Node3D? _model;
    private TriangleMesh? _solid;
    private Vector3 _center;
    private Vector3 _half;
    private float _radius = 1;
    private float _yaw = RestYaw;
    private float _pitch = RestPitch;
    private float _zoom = 1;
    private Vector2 _spin;
    private Vector2 _dragged;
    private bool _held;
    private bool _returning;

    public ShapeStage()
    {
        OwnWorld3D = true;
        Msaa3D = Msaa.Msaa4X;
        RenderTargetUpdateMode = UpdateMode.Disabled;
        AddChild(_camera);

        // The light comes from the camera's side, so no view of the model is dark.
        var key = new DirectionalLight3D { LightEnergy = 1.1f, RotationDegrees = new Vector3(-38, 32, 0) };
        _camera.AddChild(key);
        AddChild(new WorldEnvironment
        {
            Environment = new Godot.Environment
            {
                BackgroundMode = Godot.Environment.BGMode.Color,
                BackgroundColor = new Color("3a3a3a"),
                AmbientLightSource = Godot.Environment.AmbientSource.Sky,
                AmbientLightEnergy = 0.75f,
                ReflectedLightSource = Godot.Environment.ReflectionSource.Sky,
                Sky = new Sky
                {
                    // Neutral like the rest of the app, so it doesn't tint the textures.
                    SkyMaterial = new ProceduralSkyMaterial
                    {
                        SkyTopColor = new Color("d8d8d8"),
                        SkyHorizonColor = new Color("8c8c8c"),
                        GroundHorizonColor = new Color("8c8c8c"),
                        GroundBottomColor = new Color("404040"),
                        SunAngleMax = 0,
                    },
                },
            },
        });
    }

    /// <summary>Has the engine find out how images lie on surfaces, where a file doesn't say it.</summary>
    private const uint MakesTangents = 8;
    private static readonly StringName LooseName = "is_loose";

    /// <summary>Whether a mesh doesn't know how images lie on it.</summary>
    public static bool IsLoose(Mesh mesh) => mesh.HasMeta(LooseName);

    /// <summary>Reads a GLB off the main thread. Returns null when the file is gone or can't be read.</summary>
    public static async Task<Node3D?> ReadAsync(string path)
    {
        var document = new GltfDocument();
        var state = new GltfState();
        var shelf = SurfaceShelf.Shared;
        var (isMissing, isNeeded) = (false, false);
        if (!await ReadAsync(path, () =>
            {
                var glb = File.ReadAllBytes(path);
                (isMissing, isNeeded) = Glb.Tangents(glb, name => shelf?.IsBumpy(name) == true);
                return document.AppendFromBuffer(glb, string.Empty, state, isNeeded ? MakesTangents : 0);
            }) || Bare(document.GenerateScene(state)) is not { } model)
        {
            return null;
        }

        if (isMissing && !isNeeded)
        {
            // Finding it out for all points takes long, so shaders that want to know do it by themselves.
            foreach (var part in model.FindChildren("*", nameof(MeshInstance3D), recursive: true, owned: false).OfType<MeshInstance3D>())
            {
                part.Mesh.SetMeta(LooseName, true);
            }
        }

        if (shelf is not null)
        {
            await shelf.DressAsync(model);
        }

        return model;
    }

    /// <summary>The same for a file from elsewhere: a GLB, or a glTF or FBX with files beside it.</summary>
    public static async Task<Node3D?> LoadAsync(string path)
    {
        var isFbx = Path.GetExtension(path).Equals(".fbx", StringComparison.OrdinalIgnoreCase);
        var document = isFbx ? new FbxDocument() : new GltfDocument();
        var state = isFbx ? new FbxState() : new GltfState();
        return await ReadAsync(path, () => document.AppendFromFile(path, state, MakesTangents, Path.GetDirectoryName(path)!)) ? Bare(document.GenerateScene(state)) : null;
    }

    private static Task<bool> ReadAsync(string path, Func<Error> read) => Task.Run(() =>
    {
        try
        {
            return File.Exists(path) && read() == Error.Ok;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            GD.PushWarning($"Couldn't read a 3D model: {error.Message}");
            return false;
        }
    });

    /// <summary>The model without the lights, cameras and movements that files can also hold.</summary>
    private static Node3D? Bare(Node? scene)
    {
        if (scene is not Node3D model)
        {
            scene?.QueueFree();
            return null;
        }

        foreach (var extra in model.FindChildren("*", recursive: true, owned: false).Where(node => node is Light3D or Camera3D or AnimationPlayer))
        {
            // What hangs on it stays in its place.
            foreach (var child in extra.GetChildren().OfType<Node3D>())
            {
                child.Reparent(model);
            }

            extra.GetParent().RemoveChild(extra);
            extra.QueueFree();
        }

        return model;
    }

    /// <summary>Puts a model on the stage in the pose every preview is drawn in.</summary>
    public void Place(Node3D model)
    {
        Clear();
        _model = model;
        AddChild(model);
        Aabb? bounds = null;
        foreach (var mesh in Meshes())
        {
            var box = mesh.GlobalTransform * mesh.GetAabb();
            bounds = bounds?.Merge(box) ?? box;
        }

        _center = bounds?.GetCenter() ?? Vector3.Zero;
        _half = (bounds?.Size ?? Vector3.One) / 2;
        _radius = Math.Max(0.001f, _half.Length());
        Rest();
    }

    public void Clear()
    {
        _model?.QueueFree();
        (_model, _solid) = (null, null);
    }

    public void ShowTextures(bool shown)
    {
        foreach (var mesh in Meshes())
        {
            mesh.MaterialOverride = shown ? null : _clay;
        }

        Redraw();
    }

    public void Rest()
    {
        (_yaw, _pitch, _zoom, _spin, _returning) = (RestYaw, RestPitch, 1, Vector2.Zero, false);
        Redraw();
    }

    public void Turn(Vector2 radians)
    {
        _yaw -= radians.X;
        _pitch = Math.Clamp(_pitch + radians.Y, -1.5f, 1.5f);
        _dragged += radians;
        Redraw();
    }

    /// <summary>Takes hold of the model, which stops it if it was still turning.</summary>
    public void Hold() => (_held, _returning, _spin, _dragged) = (true, false, Vector2.Zero, Vector2.Zero);

    /// <summary>Lets go. A flick keeps it turning for a while.</summary>
    public void Release()
    {
        _held = false;
        if (Motion.Reduced || _spin.Length() < SlowestSpin)
        {
            _spin = Vector2.Zero;
        }
    }

    /// <summary>Stops a return to the resting pose.</summary>
    public void StayAwake() => _returning = false;

    /// <summary>Eases back to the resting pose. Returns whether it is there.</summary>
    public bool ReturnToRest()
    {
        (_returning, _held, _spin) = (true, false, Vector2.Zero);
        return MathF.Abs(_yaw - RestYaw) < 0.003f && MathF.Abs(_pitch - RestPitch) < 0.003f;
    }

    public override void _Process(double delta)
    {
        if (_held)
        {
            // The speed of the last moments, so that stopping before letting go also stops the model.
            var speed = _dragged / (float)Math.Max(delta, 0.001);
            _spin = _spin.Lerp(speed, 1 - MathF.Exp(-20 * (float)delta));
            _dragged = Vector2.Zero;
        }
        else if (_returning)
        {
            // The short way round, however often it was spun.
            _yaw = RestYaw + Mathf.Wrap(_yaw - RestYaw, -Mathf.Pi, Mathf.Pi);
            _yaw = Motion.Approach(_yaw, RestYaw, delta, Motion.Smooth);
            _pitch = Motion.Approach(_pitch, RestPitch, delta, Motion.Smooth);
            Redraw();
        }
        else if (_spin != Vector2.Zero)
        {
            Turn(_spin * (float)delta);
            _spin *= MathF.Exp(-Friction * (float)delta);
            if (_spin.Length() < SlowestSpin)
            {
                _spin = Vector2.Zero;
            }
        }
    }

    /// <summary>
    /// A way of looking at a model in the terms of a note: its angles, and the distance compared to where a sphere around
    /// the model just fits a camera with Fire Moss's field of view.
    /// </summary>
    /// <param name="toCamera">From the middle of the model to the camera.</param>
    /// <param name="radius">Of the sphere around it.</param>
    /// <param name="fieldOfView">Of the camera, in degrees.</param>
    public static NoteView ViewFrom(Vector3 toCamera, float radius, float fieldOfView)
    {
        var length = Math.Max(1e-6f, toCamera.Length());
        return new NoteView(
            MathF.Atan2(toCamera.X, toCamera.Z),
            Math.Clamp(MathF.Asin(Math.Clamp(toCamera.Y / length, -1, 1)), -NoteView.Steepest, NoteView.Steepest),
            Math.Clamp(length * FitOf(radius, fieldOfView), NoteView.Nearest, NoteView.Farthest));
    }

    /// <summary>How the model is seen now.</summary>
    public NoteView View => ViewFrom(_camera.GlobalPosition - _center, _radius, FieldOfView);

    /// <summary>Looks at the model as someone did who wrote a note.</summary>
    public void Look(NoteView view)
    {
        (_yaw, _pitch, _spin, _returning) = ((float)view.Yaw, Math.Clamp((float)view.Pitch, -1.5f, 1.5f), Vector2.Zero, false);
        _zoom = Math.Clamp(DistanceToFit(Away(RestYaw, RestPitch)) * FitOf(_radius, FieldOfView) / (float)view.Distance, 0.5f, 8);
        Redraw();
    }

    /// <summary>Where a point of the model is in the picture, in fractions, and whether something is in front of it. Null behind the camera.</summary>
    public (Vector2 At, bool IsHidden)? Place(Vector3 point)
    {
        if (_model is null || Size.X < 1 || _camera.IsPositionBehind(point))
        {
            return null;
        }

        var from = _camera.GlobalPosition;
        return (_camera.UnprojectPosition(point) / Size, Meet(from, (point - from).Normalized()) is { } front && front.DistanceTo(from) < point.DistanceTo(from) * 0.985f);
    }

    /// <summary>The point of the model at a place in the picture, as its file has it, or null beside it.</summary>
    public Vector3? Pick(Vector2 place) => _model is null ? null : Meet(_camera.ProjectRayOrigin(place * Size), _camera.ProjectRayNormal(place * Size));

    private static float FitOf(float radius, float fieldOfView) =>
        MathF.Tan(Mathf.DegToRad(fieldOfView / 2)) * MathF.Cos(Mathf.DegToRad(NoteFieldOfView / 2)) / Math.Max(1e-6f, radius);

    private Vector3? Meet(Vector3 from, Vector3 direction)
    {
        if (_solid is null)
        {
            _solid = new TriangleMesh();
            _solid.CreateFromFaces(Meshes().SelectMany(mesh => mesh.Mesh.GetFaces().Select(point => mesh.GlobalTransform * point)).ToArray());
        }

        return _solid.IntersectRay(from, direction).TryGetValue("position", out var at) ? at.AsVector3() : null;
    }

    public void Zoom(float factor)
    {
        _zoom = Math.Clamp(_zoom * factor, 0.5f, 8);
        Redraw();
    }

    /// <summary>Draws the next frame. Nothing moves by itself, so there is no need for more.</summary>
    public void Redraw()
    {
        if (Size.X < 1 || Size.Y < 1)
        {
            return;
        }

        // The distance is right for the resting pose and stays while it turns, so turning doesn't look like zooming.
        var distance = DistanceToFit(Away(RestYaw, RestPitch)) / _zoom;
        var away = Away(_yaw, _pitch);
        _camera.Near = Math.Max(0.001f, (distance - (_radius * 1.5f)) / 2);
        _camera.Near = Math.Min(_camera.Near, distance / 4);
        _camera.Far = distance + (_radius * 4);
        _camera.LookAtFromPosition(_center + (away * distance), _center);
        RenderTargetUpdateMode = UpdateMode.Once;
    }

    private static Vector3 Away(float yaw, float pitch) =>
        new(MathF.Sin(yaw) * MathF.Cos(pitch), MathF.Sin(pitch), MathF.Cos(yaw) * MathF.Cos(pitch));

    /// <summary>How far the camera must be in this direction to have every corner of the model's box in view.</summary>
    private float DistanceToFit(Vector3 away)
    {
        var right = Vector3.Up.Cross(away).Normalized();
        var up = away.Cross(right);
        var tall = MathF.Tan(Mathf.DegToRad(FieldOfView / 2));
        var wide = tall * Size.X / Size.Y;
        var distance = _radius;
        for (var corner = 0; corner < 8; corner++)
        {
            var point = _half * new Vector3((corner & 1) == 0 ? -1 : 1, (corner & 2) == 0 ? -1 : 1, (corner & 4) == 0 ? -1 : 1);
            var reach = Math.Max(Math.Abs(point.Dot(right)) / wide, Math.Abs(point.Dot(up)) / tall);
            distance = Math.Max(distance, point.Dot(away) + (reach * Breathing));
        }

        return distance;
    }

    private IEnumerable<MeshInstance3D> Meshes() =>
        _model?.FindChildren("*", nameof(MeshInstance3D), recursive: true, owned: false).OfType<MeshInstance3D>() ?? [];
}

/// <summary>Draws what a 3D model looks like, one at a time, for its tile on the wall.</summary>
public sealed partial class ShapePainter : Node
{
    private readonly ShapeStage _stage = new();

    public ShapePainter() => AddChild(_stage);

    public bool IsBusy { get; private set; }

    /// <summary>Returns null when the model can't be read.</summary>
    public async Task<Image?> DrawAsync(string path, Vector2I size) => (await DrawAsync(path, size, null, null))?.Picture;

    /// <summary>The same from anywhere, and where a point of the model is in the picture.</summary>
    /// <param name="path">The GLB.</param>
    /// <param name="size">Of the picture.</param>
    /// <param name="view">From where to see it, or null for the pose of every preview.</param>
    /// <param name="spot">The point, as the file has it.</param>
    public async Task<(Image Picture, Vector2? At)?> DrawAsync(string path, Vector2I size, NoteView? view, Vector3? spot)
    {
        IsBusy = true;
        try
        {
            if (await ShapeStage.ReadAsync(path) is not { } model)
            {
                return null;
            }

            _stage.Size = size;
            _stage.Place(model);
            if (view is not null)
            {
                _stage.Look(view);
            }

            for (var frame = 0; frame < 2; frame++)
            {
                // Nothing is drawn while nothing changes, so each frame has to be asked for.
                await Frames.DrawnAsync(_stage.Redraw);
            }

            var image = _stage.GetTexture().GetImage();
            var at = spot is { } point ? _stage.Place(point)?.At : null;
            _stage.Clear();
            return (image, at);
        }
        finally
        {
            IsBusy = false;
        }
    }
}
