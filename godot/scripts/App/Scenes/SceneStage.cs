using Godot;
using Pixapillars.Library;
using Pixapillars.Scenes;
using Pixapillars.Shading;
using Pixapillars.Tracking;
using Pixapillars.Usd;

namespace Pixapillars.App;

/// <summary>What a stage has to know about the things a scene only names.</summary>
public interface ISceneSource
{
    GalleryImage? Find(PictureName name);

    /// <summary>What is written about an object, for rules to look in.</summary>
    PieceText TextOf(Piece piece);
}

/// <summary>
/// Draws a scene. It follows the scene it is given and holds nothing that
/// isn't in it. It draws only for a moment after something changed, since the
/// graphics card is shared with the models that make images.
/// </summary>
public sealed partial class SceneStage : SubViewport
{
    /// <summary>How many frames are added up while working, and for a finished picture. More make smoother shadows of large lights.</summary>
    public const int FewSamples = 60;
    public const int ManySamples = 180;

    /// <summary>
    /// Each frame is drawn a little differently and added to the ones before,
    /// which makes edges and soft shadows smooth. The first ones still show
    /// something of what was there before the change.
    /// </summary>
    private const int FramesToSettle = 12;

    /// <summary>Light that bounces follows a change more slowly.</summary>
    private const int FramesToSettleBounces = 30;

    /// <summary>For the next picture of a video, which differs only a little from the last.</summary>
    private const int FramesToSettleNext = 2;

    /// <summary>
    /// What stands where is measured once for bounced light. After something
    /// moved it is measured again, and the picture waits this many frames.
    /// </summary>
    private const int FramesToMeasure = 45;

    /// <summary>Has no factor in common with the frames to average, so each place on a light is used once and in a mixed order.</summary>
    private const int Stride = 37;
    private const float GoldenAngle = 2.3999632f;

    /// <summary>
    /// The last frame before averaging only guesses at the light of large lamps. It stays on screen until this many
    /// others were added up, and isn't one of them. When there are fewer in all, it counts like some of them instead.
    /// </summary>
    private const int LeastShown = 8;
    private const int FirstGuess = 3;

    /// <summary>How wide the softest main light looks, in degrees.</summary>
    internal const float SunSize = 14;

    /// <summary>
    /// Pixels drawn beyond the frame on every side. Effects that look at
    /// neighbours or earlier frames go wrong at the edge, which isn't shown.
    /// </summary>
    private const int Bleed = 8;
    /// <summary>How long to draw before the app may go on, in milliseconds.</summary>
    internal const ulong Burst = 60;
    internal const float LampSize = 0.16f;

    /// <summary>How wide a tube is, when it is one long.</summary>
    internal const float TubeWidth = 0.05f;

    /// <summary>How strong lamps show in what shines, which is what the engine has them start with.</summary>
    private const float LampShine = 0.5f;

    /// <summary>Stands for the image of an asset that has none yet.</summary>
    private const string Painted = "painted";

    /// <summary>How far to each side a panel shines. The engine's shadows get coarse beyond.</summary>
    private const float PanelAngle = 75;
    private static readonly Lazy<Shader> ShapeShader = new(() => GD.Load<Shader>("res://shaders/shape.gdshader"));
    private static readonly Lazy<Shader> BumpyShapeShader = new(() => GD.Load<Shader>("res://shaders/shape_bumps.gdshader"));
    private static readonly Lazy<Shader> RichShapeShader = new(() => GD.Load<Shader>("res://shaders/shape_extras.gdshader"));
    private static readonly Lazy<Shader> RichBumpyShapeShader = new(() => GD.Load<Shader>("res://shaders/shape_bumps_extras.gdshader"));
    private static readonly Lazy<Shader> PictureShader = new(() => GD.Load<Shader>("res://shaders/picture.gdshader"));
    private readonly SubViewport _average = new()
    {
        Disable3D = true,
        UseHdr2D = true,
        RenderTargetClearMode = ClearMode.Never,
        RenderTargetUpdateMode = UpdateMode.Disabled,
    };

    private readonly LightFitter _fitter = new();
    private readonly ShaderMaterial _averaging = new() { Shader = GD.Load<Shader>("res://shaders/average.gdshader") };
    private readonly TextureRect _drawn = new() { ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize };
    private readonly SceneAssets _assets;
    private readonly Grader _grader;
    private readonly bool _followsGrades;
    private readonly Dictionary<string, Body> _bodies = new(StringComparer.Ordinal);
    private readonly Camera3D _camera = new();
    private Transform3D _seenFrom = Transform3D.Identity;
    private readonly CameraAttributesPractical _optics = new();
    private readonly DirectionalLight3D _sun = new()
    {
        ShadowEnabled = true,
        DirectionalShadowMode = DirectionalLight3D.ShadowMode.Parallel2Splits,
        ShadowBias = 0.04f,
        ShadowNormalBias = 1.6f,
        SkyMode = DirectionalLight3D.SkyModeEnum.LightOnly,
    };

    private readonly ShaderMaterial _floorMaterial = new() { Shader = GD.Load<Shader>("res://shaders/floor.gdshader") };
    private readonly ShaderMaterial _catcherMaterial = new() { Shader = GD.Load<Shader>("res://shaders/catcher.gdshader") };
    private readonly MeshInstance3D _floor = new() { Mesh = new PlaneMesh { Size = Vector2.One }, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off };
    private readonly MeshInstance3D _backdrop = new() { Mesh = new QuadMesh(), CastShadow = GeometryInstance3D.ShadowCastingSetting.Off, GIMode = GeometryInstance3D.GIModeEnum.Disabled };
    private readonly StandardMaterial3D _backdropMaterial = new()
    {
        ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
        TextureFilter = BaseMaterial3D.TextureFilterEnum.LinearWithMipmaps,
    };

    private readonly ShaderMaterial _studioSky = new() { Shader = GD.Load<Shader>("res://shaders/studio_sky.gdshader") };
    private readonly ShaderMaterial _openSky = new() { Shader = GD.Load<Shader>("res://shaders/open_sky.gdshader") };
    private static readonly Color Horizon = new("ccd6de");

    private readonly ShaderMaterial _surroundSky = new() { Shader = GD.Load<Shader>("res://shaders/surround_sky.gdshader") };
    private readonly Sky _sky = new() { RadianceSize = Sky.RadianceSizeEnum.Size256 };
    private readonly Godot.Environment _environment;
    private Scene? _given;

    /// <summary>The same with its lights as rules make them.</summary>
    private Scene? _scene;
    private ISceneSource? _source;
    private IReadOnlyCollection<string>? _alone;
    private bool _plain;
    private bool _isDriven;
    private bool _hidesHelpers;
    private string? _brushed;
    private bool _showsCut;
    private int _still;
    private int? _measured;
    private int _measuring;
    private int _samples = FewSamples;

    /// <param name="assets">What scenes show.</param>
    /// <param name="grader">The color tables.</param>
    /// <param name="followsGrades">Whether tables for grades that aren't shown any more can be dropped. Only one stage should say so.</param>
    public SceneStage(SceneAssets assets, Grader grader, bool followsGrades = true)
    {
        _assets = assets;
        _followsGrades = followsGrades;
        _grader = grader;
        OwnWorld3D = true;
        Msaa3D = Msaa.Msaa4X;
        UseHdr2D = true;
        UseTaa = true;
        PositionalShadowAtlasSize = 4096;
        RenderTargetUpdateMode = UpdateMode.Disabled;
        _openSky.SetShaderParameter("top", new Color("7c9cc2"));
        _openSky.SetShaderParameter("horizon", Horizon);
        _openSky.SetShaderParameter("ground", new Color("6b6a66"));
        _drawn.Material = _averaging;
        _averaging.SetShaderParameter("bleed", Bleed);

        // What is inside another is drawn first: the average takes the last frame of the stage, and the picture takes the average.
        AddChild(_fitter);
        _fitter.AddChild(_average);
        _fitter.Take(_average.GetTexture());
        _average.AddChild(_drawn);
        _drawn.Texture = GetTexture();
        FrameSize = Vector2I.One;
        _environment = new Godot.Environment
        {
            BackgroundMode = Godot.Environment.BGMode.Sky,
            Sky = _sky,
            AmbientLightSource = Godot.Environment.AmbientSource.Sky,
            ReflectedLightSource = Godot.Environment.ReflectionSource.Sky,
            SsaoEnabled = true,
            SsaoRadius = 0.35f,
            SsaoIntensity = 1.6f,
            SsilEnabled = true,
            SsilRadius = 2,
            SsilIntensity = 0.8f,
            SsrMaxSteps = 128,
            SdfgiCascades = 6,
            SdfgiUseOcclusion = true,
        };
        RenderingServer.EnvironmentSetSdfgiRayCount(RenderingServer.EnvironmentSdfgiRayCount.Count64);
        RenderingServer.EnvironmentSetSsrHalfSize(false);
        AddChild(new WorldEnvironment { Environment = _environment });
        _camera.Attributes = _optics;
        AddChild(_camera);
        AddChild(_sun);
        AddChild(_floor);
        _backdrop.MaterialOverride = _backdropMaterial;
        _camera.AddChild(_backdrop);
        assets.Arrived += Refresh;
        grader.Changed += Refresh;
    }

    /// <summary>A frame was asked for, so places in the picture may be others now.</summary>
    public event Action? Drawn;

    /// <summary>Hides what is only there to work with, for a finished picture.</summary>
    public bool HidesHelpers
    {
        get => _hidesHelpers;
        set
        {
            _hidesHelpers = value;
            Smooth();
        }
    }

    /// <summary>Whether files for the scene are still on their way.</summary>
    public bool IsLoading => _assets.Loading > 0;

    /// <summary>
    /// Whether the next picture is almost the same as the last one, as in a
    /// video. Then a few frames are enough, and bounced light isn't measured again.
    /// </summary>
    public bool IsNext { get; set; }

    /// <summary>How many frames are added up.</summary>
    public int Samples
    {
        get => _samples;
        set
        {
            _samples = value;
            Smooth();
            Wake();
        }
    }

    /// <summary>The size of the frame in pixels, without what is drawn beyond it.</summary>
    public Vector2I FrameSize
    {
        get => Size - (Vector2I.One * 2 * Bleed);
        set
        {
            Size = value + (Vector2I.One * 2 * Bleed);
            _average.Size = _fitter.Size = value;
            _drawn.Size = value;
            Wake();
        }
    }

    /// <summary>The frame as it is fitted to a screen, in linear light. It gets better for as long as nothing changes.</summary>
    public Texture2D Picture => _fitter.GetTexture();

    /// <summary>Whether the frame is as good as it gets.</summary>
    public bool IsFinished { get; private set; } = true;

    /// <summary>
    /// Shows a scene. With names of objects to show alone, everything else is
    /// left out. Plain leaves out every look and color correction, to compare.
    /// An image that is brushed is shown as it is, without light on it and
    /// without the floor, and what is cut out of it can be shown in red.
    /// </summary>
    public void Show(Scene scene, ISceneSource source, IReadOnlyCollection<string>? alone = null, bool plain = false, string? brushed = null, bool showsCut = false)
    {
        // Selecting something changes nothing here, and drawing it again would only cost.
        var isSame = ReferenceEquals(scene, _given) && plain == _plain && brushed == _brushed && showsCut == _showsCut && (alone ?? []).SequenceEqual(_alone ?? []);
        (_given, _source, _alone, _plain, _brushed, _showsCut) = (scene, source, alone, plain, brushed, showsCut);
        if (!isSame)
        {
            Apply();
        }
    }

    public void Clear()
    {
        (_given, _scene, _measured) = (null, null, null);
        _environment.SdfgiEnabled = false;
        foreach (var body in _bodies.Values)
        {
            body.Root.QueueFree();
        }

        _bodies.Clear();
    }

    private int Settling => IsNext ? FramesToSettleNext : _environment.SdfgiEnabled || _measuring > 0 ? FramesToSettleBounces : FramesToSettle;

    /// <summary>Everything that bounced light depends on in one number: where things stand and what their surfaces are like.</summary>
    private int Surfaces
    {
        get
        {
            var hash = default(HashCode);
            foreach (var piece in _scene!.Pieces.Where(piece => piece.Kind != PieceKind.Lamp && _bodies[piece.Id].Root.Visible))
            {
                hash.Add((piece.Id, piece.Placement, piece.Cutout, piece.Strokes, piece.Block?.Strokes, _bodies[piece.Id].Key, _plain ? Look.Unset : _scene.LookOf(piece, _source!.TextOf)));
            }

            hash.Add((_scene.Light.Floor, _scene.Light.FloorColor, _environment.SdfgiMinCellSize, ShowsItself));
            return hash.ToHashCode();
        }
    }

    /// <summary>Another file or color table is there. While passes are made, everything for them is, so it is for something else.</summary>
    private void Refresh()
    {
        if (!IsHeld)
        {
            Again();
        }
    }

    /// <summary>Draws the next few frames; effects need more than one to settle.</summary>
    private void Wake() => (IsFinished, _still, _measuring) = (false, 0, 0);

    public override void _Process(double delta)
    {
        if (!_isDriven)
        {
            Step();
        }
    }

    /// <summary>
    /// Draws until the picture is finished, without showing each frame on the
    /// screen, which is much faster. The app goes on in between.
    /// </summary>
    /// <param name="screen">Something on screen, to ask for frames with.</param>
    /// <param name="cancel">Ends it early.</param>
    public async Task FinishAsync(CanvasItem screen, CancellationToken cancel)
    {
        _isDriven = true;
        try
        {
            // What was moved reaches the engine with an ordinary frame. Lights and cameras, which move for each sample, are sent at once.
            await Frames.DrawnAsync(screen);
            while (!IsFinished)
            {
                cancel.ThrowIfCancellationRequested();
                for (var started = Time.GetTicksMsec(); !IsFinished && Time.GetTicksMsec() - started < Burst;)
                {
                    Step();
                    Frames.Force();
                }

                await Frames.DrawnAsync(screen);
            }

            // The average is one frame behind.
            _averaging.SetShaderParameter("weight", Weight(_samples + 1));
            _average.RenderTargetUpdateMode = UpdateMode.Once;
            await Frames.DrawnAsync(() =>
            {
                _fitter.Ask();
                screen.QueueRedraw();
            });
        }
        finally
        {
            _isDriven = false;
        }
    }

    private void Step()
    {
        if (IsFinished || _scene is null)
        {
            return;
        }

        RenderTargetUpdateMode = UpdateMode.Once;
        var bounces = _scene.Light.Bounce > 0;
        if (bounces && !IsNext && _still == FramesToSettle && _measured != Surfaces)
        {
            (_measured, _measuring) = (Surfaces, FramesToMeasure);
        }

        if (_measuring > 0)
        {
            // Without it for one frame, the engine forgets where things stood. The picture isn't changed until it knows again.
            _environment.SdfgiEnabled = _measuring < FramesToMeasure;
            _measuring--;
            return;
        }

        _environment.SdfgiEnabled = bounces;
        _still++;
        var sample = Math.Max(0, _still - Settling);
        IsFinished = sample >= _samples;
        AimSun(_scene.Light, sample);
        PlaceLamps(sample);
        AimCamera(sample);
        foreach (var material in _bodies.Values.SelectMany(body => body.Surfaces).Where(surface => surface.IsRich || surface.Material.Shader != surface.Plain).Select(surface => surface.Material))
        {
            material.SetShaderParameter("moment", (float)sample);
        }

        _sample = sample;
        _averaging.SetShaderParameter("weight", _isLinear ? 1f / (PlaceInBatch(sample) + 1) : Weight(sample));
        _average.RenderTargetUpdateMode = UpdateMode.Once;
        if (!_isDriven && (sample < 2 || sample > LeastShown || IsFinished))
        {
            _fitter.Ask();
        }

        Drawn?.Invoke();
    }

    /// <summary>How much a frame counts when it is added to the average, which happens during the next sample.</summary>
    private float Weight(int sample) => sample < 2 ? 1 : _samples > LeastShown ? 1f / (sample - 1) : 1f / (sample + FirstGuess);

    /// <summary>The main light shines along its -Z.</summary>
    internal static Basis SunTurn(Lighting light) => Basis.FromEuler(new Vector3(-Mathf.DegToRad(Math.Max(1, light.SunHeight)), Mathf.DegToRad(light.SunTurn), 0));

    /// <summary>
    /// A soft light is a disc. One frame can only guess at the shadow it
    /// throws, and always with the same dots. That is good enough while things
    /// move, which is sample zero. After that each frame has its light come
    /// from another point of the disc, and their average is the soft shadow.
    /// </summary>
    private void AimSun(Lighting light, int sample)
    {
        _sun.Basis = SunTurn(light);
        _sun.LightAngularDistance = sample == 0 ? light.Softness * SunSize : 0;
        if (sample > 0)
        {
            var point = sample * Stride % _samples;
            var away = MathF.Sqrt((point + 0.5f) / _samples) * light.Softness * SunSize;
            _sun.RotateObjectLocal(Vector3.Right, Mathf.DegToRad(away * MathF.Cos(point * GoldenAngle)));
            _sun.RotateObjectLocal(Vector3.Up, Mathf.DegToRad(away * MathF.Sin(point * GoldenAngle)));
        }

        _sun.ForceUpdateTransform();
    }

    /// <summary>
    /// For a finished picture each frame is seen from a part of a pixel aside,
    /// so that their average has smooth edges and calm textures. While the
    /// user works it stays put, for else the marks would tremble.
    /// </summary>
    private void AimCamera(int sample)
    {
        var pixel = 2 * MathF.Tan(Mathf.DegToRad(_camera.Fov / 2)) / Size.Y;
        _camera.GlobalTransform = _seenFrom * new Transform3D(Basis.FromEuler(HidesHelpers ? Aside(sample, pixel) : Vector3.Zero), Vector3.Zero);
        _camera.ForceUpdateTransform();
    }

    /// <summary>The same for lamps, whose light comes from all over the bulb, the panel or the tube. With an image, each place shines in its color.</summary>
    private void PlaceLamps(int sample)
    {
        var index = 0;
        foreach (var body in _bodies.Values.Where(body => body.Light is not null))
        {
            var place = Vector3.Zero;
            var radius = LampSize / 2 * body.Scale;
            if (body.Lamp is LampKind.Panel or LampKind.Disc)
            {
                place = sample == 0 ? place : OnLamp(body.Lamp, sample, index) * body.Extent;
                radius = sample == 0 ? Math.Max(body.Extent.X, body.Extent.Z) / 2 : MathF.Sqrt(body.Extent.X * body.Extent.Z / _samples) / 2;
            }
            else if (body.Lamp == LampKind.Tube)
            {
                place = sample == 0 ? place : OnLamp(body.Lamp, sample, index) * body.Extent;
                radius = sample == 0 ? body.Extent.X / 4 : body.Extent.X / _samples;
            }
            else if (sample > 0)
            {
                var point = sample * Stride % _samples;
                var height = 1 - (2 * (point + 0.5f) / _samples);
                var around = MathF.Sqrt(1 - (height * height));
                place = new Vector3(around * MathF.Cos(point * GoldenAngle), height, around * MathF.Sin(point * GoldenAngle)) * radius;
                radius = 0;
            }

            if (body.Image is { } image && body.Lamp is LampKind.Panel or LampKind.Disc or LampKind.Tube)
            {
                if (body.Colors.Length != _samples || body.ColorsOf != (image, index))
                {
                    // Seen from where it shines, with its own -Z upwards.
                    body.Colors = image.At(Enumerable.Range(1, _samples).Select(each => OnLamp(body.Lamp, each, index)).Select(spot =>
                        new Vector2(0.5f - spot.X, body.Lamp == LampKind.Tube ? 0.5f : 0.5f + spot.Z)).ToArray());
                    body.ColorsOf = (image, index);
                }

                Glow(body, sample == 0 ? image.Mean : body.Colors[Math.Min(sample, _samples) - 1]);
            }

            body.Light!.LightSize = radius;
            body.Light.GlobalTransform = body.Aim * new Transform3D(Downward, place);
            body.Light.ForceUpdateTransform();
            index++;
        }
    }

    /// <summary>
    /// A place on a lamp with a size of one, from its middle: steps of a sequence that fills it
    /// evenly, however many there are. Each lamp starts elsewhere.
    /// </summary>
    private static Vector3 OnLamp(LampKind kind, int sample, int index)
    {
        var step = sample + (index * 7);
        var (across, along) = (Mathf.PosMod(step * 0.7548777f, 1), Mathf.PosMod(step * 0.5698403f, 1));
        switch (kind)
        {
            case LampKind.Disc:
                var (away, around) = (MathF.Sqrt(across) / 2, along * MathF.Tau);
                return new Vector3(away * MathF.Cos(around), 0, away * MathF.Sin(around));
            case LampKind.Tube:
                return new Vector3(across - 0.5f, MathF.Cos(along * MathF.Tau) * TubeWidth / 2, MathF.Sin(along * MathF.Tau) * TubeWidth / 2);
            default:
                return new Vector3(across - 0.5f, 0, along - 0.5f);
        }
    }

    /// <summary>Gives a lamp its light, in the color of an image or of a part of it.</summary>
    private static void Glow(Body body, Vector3 tint)
    {
        var color = body.Color.SrgbToLinear();
        var light = new Vector3(color.R, color.G, color.B) * tint;
        var strongest = Math.Max(light.X, Math.Max(light.Y, light.Z));
        light = strongest > 0 ? light / strongest : Vector3.One;
        body.Light!.LightColor = new Color(light.X, light.Y, light.Z).LinearToSrgb();
        body.Light.LightEnergy = body.Energy * strongest;
    }

    /// <summary>
    /// How bright a light is on surfaces and in what shines. The engine has a strength for both together and one for the shine on
    /// top of it, so for shine alone the first gets very small and the second very large.
    /// </summary>
    internal static (float Energy, float Specular) Split(float strength, float usual, float? diffuse, float? shine)
    {
        const float Least = 0.001f;
        var share = Math.Max(Least, diffuse ?? 1);
        return (strength * share, usual * (shine ?? 1) / share);
    }

    /// <summary>The engine's lights shine forward; a lamp that isn't turned shines down.</summary>
    internal static readonly Basis Downward = new(Vector3.Right, -Mathf.Pi / 2);

    /// <summary>Where a ray into the picture starts and goes. The place is in fractions of the frame.</summary>
    public (Vector3 From, Vector3 Direction) Ray(Vector2 place)
    {
        var point = (place * FrameSize) + (Vector2.One * Bleed);
        return (_camera.ProjectRayOrigin(point), _camera.ProjectRayNormal(point));
    }

    /// <summary>Where a point is in the picture, in fractions of the frame, or null behind the camera.</summary>
    public Vector2? Place(Vector3 point) => _camera.IsPositionBehind(point) ? null : (_camera.UnprojectPosition(point) - (Vector2.One * Bleed)) / FrameSize;

    public Basis CameraBasis => _camera.GlobalBasis;

    /// <summary>The nearest object seen at a place in the picture and the point on it. What is transparent or cut out of an image isn't in the way.</summary>
    /// <param name="place">In fractions of the picture.</param>
    /// <param name="which">Leaves out some objects, by their names.</param>
    public (string Id, Vector3 Point)? Pick(Vector2 place, Func<string, bool>? which = null)
    {
        var (from, direction) = Ray(place);
        (string, Vector3)? nearest = null;
        var distance = float.MaxValue;
        foreach (var (id, body) in _bodies)
        {
            if (body.Solid is null || !body.Root.Visible || which?.Invoke(id) == false)
            {
                continue;
            }

            var toBody = body.Root.GlobalTransform.AffineInverse();
            if (Hit(body, toBody * from, (toBody.Basis * direction).Normalized()) is { } at)
            {
                var point = body.Root.GlobalTransform * at;
                if (point.DistanceTo(from) is var away && away < distance)
                {
                    (nearest, distance) = ((id, point), away);
                }
            }
        }

        return nearest;
    }

    /// <summary>Where a ray meets a body, both as the body has them.</summary>
    private static Vector3? Hit(Body body, Vector3 from, Vector3 direction)
    {
        if (body.Picture is not { } picture)
        {
            return body.Solid!.IntersectRay(from, direction).TryGetValue("position", out var at) ? at.AsVector3() : null;
        }

        // An image is flat and seen from both sides.
        var away = -from.Z / direction.Z;
        var point = from + (direction * away);
        var place = new Vector2(0.5f + (point.X / body.Box.Size.X), 0.5f - (point.Y / body.Box.Size.Y));
        return float.IsFinite(away) && away > 0 && new Rect2(0, 0, 1, 1).HasPoint(place) && picture.Shows(place, body.Outline) ? point : null;
    }

    /// <summary>Whether an object is an image that stands in the scene, and not a 3D model.</summary>
    public bool ShowsPicture(string id) => _bodies.GetValueOrDefault(id)?.Picture is not null;

    /// <summary>
    /// Where a point of the scene is on an object: for a 3D model as its file has it, and for an image in fractions from its
    /// upper left. It stays the same however the object is placed. Null when the object isn't shown.
    /// </summary>
    public Vector3? OnBody(string id, Vector3 point)
    {
        if (!_bodies.TryGetValue(id, out var body) || body.Solid is null || !body.Root.Visible)
        {
            return null;
        }

        var place = body.Root.GlobalTransform.AffineInverse() * point;
        return body.Picture is null ? place : new Vector3(0.5f + (place.X / body.Box.Size.X), 0.5f - (place.Y / body.Box.Size.Y), 0);
    }

    /// <summary>The opposite of <see cref="OnBody"/>.</summary>
    public Vector3? InWorld(string id, Vector3 place)
    {
        if (!_bodies.TryGetValue(id, out var body) || body.Solid is null || !body.Root.Visible)
        {
            return null;
        }

        return body.Root.GlobalTransform * (body.Picture is null ? place : new Vector3((place.X - 0.5f) * body.Box.Size.X, (0.5f - place.Y) * body.Box.Size.Y, 0));
    }

    /// <summary>From where the camera sees an object, as the object has it.</summary>
    public NoteView? ViewOf(string id) => _bodies.TryGetValue(id, out var body) && body.Solid is not null
        ? ShapeStage.ViewFrom((body.Root.GlobalTransform.AffineInverse() * _camera.GlobalPosition) - body.Box.GetCenter(), body.Box.Size.Length() / 2, _camera.Fov)
        : null;

    /// <summary>Where an image stands: its middle, and the way from there to its right and its upper edge. Null when it isn't shown.</summary>
    public (Vector3 Middle, Vector3 Right, Vector3 Up)? Board(string id)
    {
        if (!_bodies.TryGetValue(id, out var body) || body.Picture is null || !body.Root.Visible)
        {
            return null;
        }

        var place = body.Root.GlobalTransform;
        return (place * body.Box.GetCenter(), place.Basis.X * body.Box.Size.X / 2, place.Basis.Y * body.Box.Size.Y / 2);
    }

    /// <summary>The corners of the box around an object as it stands, or null when it isn't shown.</summary>
    public Vector3[]? Corners(string id)
    {
        if (!_bodies.TryGetValue(id, out var body) || body.Solid is null || !body.Root.Visible)
        {
            return null;
        }

        return Enumerable.Range(0, 8).Select(corner => body.Root.GlobalTransform * body.Box.GetEndpoint(corner)).ToArray();
    }

    /// <summary>The middle of an object, around which it turns, or null when it isn't shown.</summary>
    public Vector3? CenterOf(string id) => _bodies.TryGetValue(id, out var body) && body.Solid is not null && body.Root.Visible
        ? body.Root.GlobalTransform * body.Box.GetCenter()
        : null;

    /// <summary>How far the lowest point of an object is above the floor, or null when it isn't shown.</summary>
    public float? HeightOf(string id)
    {
        if (!_bodies.TryGetValue(id, out var body) || body.Triangles.Length == 0)
        {
            return null;
        }

        var place = body.Root.GlobalTransform;
        return body.Triangles.Min(point => (place.Basis.Row1.Dot(point)) + place.Origin.Y);
    }

    /// <summary>Looks again at what the scene shows, since images or 3D models may be others now.</summary>
    public void Again()
    {
        if (_scene is not null)
        {
            Apply();
        }
    }

    private void Apply()
    {
        // Rules look at labels too, which can be others now.
        var scene = _scene = _given!.Lit(_source!.TextOf);
        foreach (var gone in _bodies.Keys.Where(id => scene.Find(id) is null).ToArray())
        {
            _bodies[gone].Root.QueueFree();
            _bodies.Remove(gone);
        }

        if (_followsGrades)
        {
            _grader.Want(_plain ? [] : scene.SurfaceGrades(_source!.TextOf).Prepend(scene.Grade));
        }

        MakeShadowRoom(scene);
        var layers = new LightLayers(scene);
        foreach (var piece in scene.Pieces)
        {
            ShowPiece(scene, piece, layers);
        }

        ShowCamera(scene.View);
        ShowLight(scene, layers);
        Wake();
    }

    /// <summary>
    /// The shadows of all lamps share one picture with a fixed number of places. A lamp that finds none throws no
    /// shadow, so there are more of them when they are needed. Each is smaller then.
    /// </summary>
    private void MakeShadowRoom(Scene scene)
    {
        // A lamp that shines around needs two. One that throws an image needs them also without shadows. The engine doesn't fill all places, so there should be some to spare.
        var places = scene.Pieces.Where(piece => piece is { Hidden: false, Lamp: { Strength: > 0 } lamp } && (lamp.Shadow != 0 || (lamp.Picture is not null && !lamp.IsWide))).Sum(piece => piece.Lamp!.ShinesAround ? 2 : 1);
        var (edge, first, second, third, fourth) = places switch
        {
            <= 60 => (4096, PositionalShadowAtlasQuadrantSubdiv.Subdiv4, PositionalShadowAtlasQuadrantSubdiv.Subdiv4, PositionalShadowAtlasQuadrantSubdiv.Subdiv16, PositionalShadowAtlasQuadrantSubdiv.Subdiv64),
            <= 180 => (8192, PositionalShadowAtlasQuadrantSubdiv.Subdiv64, PositionalShadowAtlasQuadrantSubdiv.Subdiv64, PositionalShadowAtlasQuadrantSubdiv.Subdiv64, PositionalShadowAtlasQuadrantSubdiv.Subdiv64),
            _ => (8192, PositionalShadowAtlasQuadrantSubdiv.Subdiv256, PositionalShadowAtlasQuadrantSubdiv.Subdiv256, PositionalShadowAtlasQuadrantSubdiv.Subdiv256, PositionalShadowAtlasQuadrantSubdiv.Subdiv256),
        };
        if (PositionalShadowAtlasSize != edge || PositionalShadowAtlasQuad0 != first)
        {
            (PositionalShadowAtlasSize, PositionalShadowAtlasQuad0, PositionalShadowAtlasQuad1, PositionalShadowAtlasQuad2, PositionalShadowAtlasQuad3) = (edge, first, second, third, fourth);
        }
    }

    private void ShowPiece(Scene scene, Piece piece, LightLayers layers)
    {
        var image = piece.Picture is { } name ? _source!.Find(name) : null;
        var key = piece.Kind switch { PieceKind.Shape => image?.Shape?.File, PieceKind.Lamp => piece.Lamp!.Kind.ToString(), _ => piece.Picture is null ? Painted : image?.Id };
        if (!_bodies.TryGetValue(piece.Id, out var body) || body.Key != key || body.Kind != piece.Kind)
        {
            if (body is { Kind: PieceKind.Picture, Solid: not null } && piece.Kind == PieceKind.Picture && image is not null && _assets.IsComing(image))
            {
                // The one before stays until the next is there, so that looking through versions doesn't flicker.
                return;
            }

            // Another 3D model of the same image takes the place of the old one.
            body?.Root.QueueFree();
            body = _bodies[piece.Id] = new Body(piece.Kind, key);
            AddChild(body.Root);
        }

        if (key == Painted)
        {
            ShowPainted(body, piece.Block!);
        }
        else if (body.Kind == PieceKind.Picture && image is not null)
        {
            _assets.Touch(image);
        }

        if (body.Solid is null)
        {
            Fill(body, image, piece.Lamp);
        }

        body.Root.Visible = body.Solid is not null && !piece.Hidden && (_alone is null || piece.Kind == PieceKind.Lamp || _alone.Contains(piece.Id));
        var placement = piece.Placement;
        if (!body.Root.Visible)
        {
            if (body is { Solid: not null, Surfaces.Count: > 0 })
            {
                // Files get hidden objects too, and ask here what these look like.
                body.Root.Transform = PlaceOf(placement, body.Box);
                foreach (var surface in body.Surfaces)
                {
                    Dress(surface, _plain ? null : scene.LookOf(piece, _source!.TextOf).Material);
                }
            }

            return;
        }

        body.Root.Transform = PlaceOf(placement, body.Box);

        if (body.Light is { } light && piece.Lamp is { } lamp)
        {
            body.Aim = new Transform3D(TurnOf(placement), body.Root.Transform * body.Box.GetCenter());
            body.Scale = ScaleOf(placement, body.Box);
            body.Extent = new Vector3(placement.Stretch.X, placement.Stretch.Y, placement.Stretch.Z) * body.Scale;
            ShowLamp(body, light, lamp, layers);
            return;
        }

        foreach (var part in body.Parts)
        {
            part.Layers = layers.Of(piece);
        }

        var look = _plain ? Look.Unset : scene.LookOf(piece, _source!.TextOf);
        foreach (var surface in body.Surfaces)
        {
            Dress(surface, look.Material);
        }

        foreach (var material in body.Materials)
        {
            ShowLook(material, look);
        }

        if (body.Picture is { } picture)
        {
            if (key != Painted && (body.Outline is null || (body.Cutout, body.Strokes) != (piece.Cutout, piece.Strokes)))
            {
                (body.Cutout, body.Strokes, body.Outline) = (piece.Cutout, piece.Strokes, picture.CutOut(piece));
            }

            var material = body.Materials[0];
            material.SetShaderParameter("brushed", piece.Id == _brushed);
            material.SetShaderParameter("shows_cut", _showsCut);
            material.SetShaderParameter("unlit", piece.Unlit || key == Painted);
            material.SetShaderParameter("outline", body.Outline?.Texture ?? default(Variant));
        }
    }

    /// <summary>Where something with this box stands: on its foot, as large as its longest edge is to be.</summary>
    internal static Transform3D PlaceOf(Placement placement, Aabb box)
    {
        var foot = new Vector3(placement.Position.X, placement.Position.Y, placement.Position.Z);
        var stretch = new Vector3(placement.Stretch.X, placement.Stretch.Y, placement.Stretch.Z) * ScaleOf(placement, box);
        return new Transform3D(TurnOf(placement) * Basis.FromScale(stretch), foot + new Vector3(0, box.Size.Y * stretch.Y / 2, 0))
            * new Transform3D(Basis.Identity, -box.GetCenter());
    }

    internal static Basis TurnOf(Placement placement) =>
        Basis.FromEuler(new Vector3(placement.Turn.X, placement.Turn.Y, placement.Turn.Z) * (Mathf.Pi / 180));

    private static float ScaleOf(Placement placement, Aabb box) => placement.Size / Math.Max(box.Size.X, Math.Max(box.Size.Y, box.Size.Z));

    internal static Aabb BoxOf(LampKind kind)
    {
        var size = kind switch
        {
            LampKind.Panel or LampKind.Disc => new Vector3(1, 0.01f, 1),
            LampKind.Tube => new Vector3(1, TubeWidth, TubeWidth),
            _ => Vector3.One * LampSize,
        };
        return new Aabb(-size / 2, size);
    }

    private void ShowLamp(Body body, Light3D light, Lamp lamp, LightLayers layers)
    {
        var color = new Color(lamp.Color);
        body.Image = !_plain && lamp.Picture is { } name && _source!.Find(name) is { } image ? _assets.Picture(image)?.Light : null;
        (body.Energy, light.LightSpecular) = Split(lamp.Strength, LampShine, lamp.Diffuse, lamp.Shine);
        body.Color = color;
        light.LightColor = color;
        light.LightEnergy = body.Energy;

        // The engine only throws an image where there are shadows, which can be fully transparent.
        var thrown = lamp.IsWide ? null : body.Image?.Thrown(lamp.Kind);
        light.LightProjector = thrown;
        light.ShadowOpacity = lamp.Shadow ?? 1;
        light.ShadowEnabled = thrown is not null || light.ShadowOpacity > 0;
        light.LightCullMask = layers.LitBy(lamp.Link);
        light.ShadowCasterMask = layers.ShadowsIn(lamp.Link);
        switch (light)
        {
            case OmniLight3D bulb:
                bulb.OmniRange = lamp.Reach;
                bulb.OmniAttenuation = lamp.Falloff ?? Lamp.UsualFalloff;
                break;
            case SpotLight3D spot:
                spot.SpotRange = lamp.Reach;
                spot.SpotAttenuation = lamp.Falloff ?? Lamp.UsualFalloff;
                if (lamp.Kind == LampKind.Spot)
                {
                    spot.SpotAngle = lamp.Cone / 2;
                    spot.SpotAngleAttenuation = 24 * MathF.Pow(0.5f / 24, lamp.Edge);
                }

                break;
        }

        foreach (var part in body.Parts)
        {
            ((StandardMaterial3D)part.MaterialOverride).AlbedoColor = color;
            part.Visible = !HidesHelpers;
        }

        if (body.Face is { } face)
        {
            var shown = lamp.Picture is { } its && _source!.Find(its) is { } found ? _assets.Picture(found)?.Texture : null;
            ((StandardMaterial3D)face.MaterialOverride).AlbedoTexture = shown;
            face.Visible = !HidesHelpers && shown is not null;
        }
    }

    /// <summary>From where a point is in a file to where it is for materials: from the middle of the object's foot, with its longest edge as 1.</summary>
    internal static Transform3D HomeOf(Aabb box) =>
        new Transform3D(Basis.FromScale(Vector3.One / Math.Max(box.Size.X, Math.Max(box.Size.Y, box.Size.Z))), Vector3.Zero)
        * new Transform3D(Basis.Identity, new Vector3(-box.GetCenter().X, -box.Position.Y, -box.GetCenter().Z));

    /// <summary>Shows a surface with a material made of nodes, or with none as its file has it.</summary>
    private void Dress(Surface surface, ShaderNetwork? network)
    {
        if (network is null && surface.OfFile is null)
        {
            Give(surface, surface.Plain);
            return;
        }

        if (surface.Written is null || surface.Dressed != network)
        {
            surface.Dressed = network;
            surface.Written = NetworkShaders.Write(surface.OfFile, network, surface.IsBumpy, surface.IsRich, surface.HasHome);
            surface.Made = NetworkShaders.Of(surface.Written);
            surface.Shown.Clear();
            foreach (var value in surface.Written.Values)
            {
                surface.Material.SetShaderParameter(value.Name, NetworkShaders.Of(value));
            }
        }

        Give(surface, surface.Made!);
        foreach (var image in surface.Written!.Images)
        {
            var texture = _assets.Texture(image.File);
            if (!surface.Shown.TryGetValue(image.Name, out var before) || before != texture)
            {
                surface.Shown[image.Name] = texture;
                surface.Material.SetShaderParameter(image.Name, texture ?? default(Variant));
            }
        }

        // The engine makes the whole material anew, even for the same shader.
        static void Give(Surface surface, Shader shader)
        {
            if (surface.Material.Shader != shader)
            {
                surface.Material.Shader = shader;
            }
        }
    }

    private void ShowLook(ShaderMaterial material, Look look)
    {
        material.SetShaderParameter("paint", new Color(look.Paint ?? "ffffff"));
        material.SetShaderParameter("cover", look.Paint is null ? 0 : look.Cover ?? 1);
        material.SetShaderParameter("gloss", look.Gloss ?? 0);
        material.SetShaderParameter("metal", look.Metal ?? 0);
        material.SetShaderParameter("varnish", look.Varnish ?? 0);
        material.SetShaderParameter("glow", look.Glow ?? 0);
        if (look.Grade is not { } grade || grade.Colors.IsNeutral)
        {
            material.SetShaderParameter("table_size", 0f);
        }
        else if (_grader.Find(grade) is { } table)
        {
            // Until a new table arrives, the one before stays, so dragging a slider doesn't flicker.
            material.SetShaderParameter("table", table);
            material.SetShaderParameter("table_size", (float)table.GetWidth());
        }
    }

    /// <summary>Puts into a body what it shows, once that is loaded.</summary>
    private void Fill(Body body, GalleryImage? image, Lamp? lamp)
    {
        switch (body.Kind)
        {
            case PieceKind.Shape when image is not null && _assets.Shape(image) is { } shape:
                foreach (var (mesh, place) in shape.Parts)
                {
                    var part = new MeshInstance3D { Mesh = mesh, Transform = place };
                    for (var surface = 0; surface < mesh.GetSurfaceCount(); surface++)
                    {
                        var made = mesh.SurfaceGetMaterial(surface) as BaseMaterial3D;
                        var material = From(made);
                        material.SetShaderParameter("net_home", new Projection(HomeOf(shape.Box) * place));
                        material.SetShaderParameter("is_loose", ShapeStage.IsLoose(mesh));
                        body.Surfaces.Add(new Surface(material, material.Shader, made is { NormalEnabled: true }, IsRich(made)) { OfFile = SurfaceShelf.Shared?.NetworkOf(made), HasHome = HasHome(mesh, surface) });
                        body.Materials.Add(material);
                        part.SetSurfaceOverrideMaterial(surface, material);
                    }

                    body.Add(part);
                }

                (body.Box, body.Triangles, body.Solid) = (shape.Box, shape.Triangles, shape.Solid);
                break;
            case PieceKind.Picture when image is not null && _assets.Picture(image) is { } picture:
                var size = picture.Size / Math.Max(picture.Size.X, picture.Size.Y);
                var board = new ShaderMaterial { Shader = PictureShader.Value };
                board.SetShaderParameter("colors", picture.Texture);
                body.Materials.Add(board);
                body.Picture = picture;
                body.Add(new MeshInstance3D { Mesh = new QuadMesh { Size = size }, MaterialOverride = board });
                Block(body, new Vector3(size.X, size.Y, 0.01f));
                break;
            case PieceKind.Lamp:
                var box = BoxOf(lamp!.Kind).Size;
                body.Lamp = lamp.Kind;
                body.Light = lamp.Kind switch
                {
                    LampKind.Bulb or LampKind.Tube => new OmniLight3D(),

                    // With these numbers a panel is brightest straight ahead and fades like a lit sheet of paper does.
                    LampKind.Panel or LampKind.Disc => new SpotLight3D { SpotAngle = PanelAngle, SpotAngleAttenuation = 1 },
                    _ => new SpotLight3D(),
                };
                body.Light.TopLevel = true;
                body.Root.AddChild(body.Light);
                body.Add(new MeshInstance3D
                {
                    Mesh = lamp.Kind switch
                    {
                        LampKind.Bulb => new SphereMesh { Radius = LampSize / 2, Height = LampSize },
                        LampKind.Panel => new BoxMesh { Size = box },
                        LampKind.Disc => new CylinderMesh { TopRadius = 0.5f, BottomRadius = 0.5f, Height = box.Y },
                        LampKind.Tube => new BoxMesh { Size = box },
                        _ => new CylinderMesh { TopRadius = LampSize * 0.2f, BottomRadius = LampSize / 2, Height = LampSize },
                    },
                    MaterialOverride = new StandardMaterial3D { ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded },
                    CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
                    GIMode = GeometryInstance3D.GIModeEnum.Disabled,
                });
                if (lamp.Kind == LampKind.Panel)
                {
                    // Its lit side shows what it shines with.
                    body.Face = new MeshInstance3D
                    {
                        Mesh = new QuadMesh { Size = Vector2.One },
                        Transform = new Transform3D(new Basis(Vector3.Left, Vector3.Forward, Vector3.Down), new Vector3(0, -0.006f, 0)),
                        MaterialOverride = new StandardMaterial3D { ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded },
                        CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
                        GIMode = GeometryInstance3D.GIModeEnum.Disabled,
                    };
                    body.Root.AddChild(body.Face);
                }

                Block(body, box);
                break;
        }
    }

    /// <summary>Shows what is painted for an asset, as a board in its color.</summary>
    private static void ShowPainted(Body body, Block block)
    {
        if (body.Painted is { } old && ReferenceEquals(old.Strokes, block.Strokes) && (old.Color, old.Shown) == (block.Color, block.Shown))
        {
            return;
        }

        body.Painted = block;
        var size = new Vector2(block.ShownAspect, 1) / Math.Max(block.ShownAspect, 1);
        var mask = Guiding.Matte(block.Strokes, block.Aspect, block.Shown, Guiding.MatteEdge);
        using var shape = Image.CreateFromData(mask.Width, mask.Height, false, Image.Format.L8, mask.Values);
        using var paint = Image.CreateEmpty(1, 1, false, Image.Format.Rgb8);
        paint.Fill(new Color(block.Color));
        if (body.Parts.Count == 0)
        {
            var material = new ShaderMaterial { Shader = PictureShader.Value };
            body.Materials.Add(material);
            body.Add(new MeshInstance3D { Mesh = new QuadMesh(), MaterialOverride = material });
        }

        body.Outline = new Outline(ImageTexture.CreateFromImage(shape), mask);
        body.Picture = new PictureAsset(ImageTexture.CreateFromImage(paint), size, null, [], default);
        body.Materials[0].SetShaderParameter("colors", body.Picture.Texture);
        ((QuadMesh)body.Parts[0].Mesh).Size = size;
        Block(body, new Vector3(size.X, size.Y, 0.01f));
    }

    /// <summary>A simple box to pick a body by.</summary>
    private static void Block(Body body, Vector3 size)
    {
        body.Box = new Aabb(-size / 2, size);
        body.Triangles = new BoxMesh { Size = size }.GetFaces();
        body.Solid = new TriangleMesh();
        body.Solid.CreateFromFaces(body.Triangles);
    }

    /// <summary>
    /// Whether a surface shines by itself, has holes or glass that are shown, or images that end at their rims.
    /// Only those from USD files do, so that older scenes stay as they are.
    /// </summary>
    internal static bool IsRich(BaseMaterial3D? made) =>
        made?.ResourceName.StartsWith(UsdModel.MaterialPrefix, StringComparison.Ordinal) == true && (made.EmissionEnabled || !made.TextureRepeat || made.Transparency != BaseMaterial3D.TransparencyEnum.Disabled);

    /// <summary>Whether the points of a surface know where they were in the file.</summary>
    internal static bool HasHome(Mesh mesh, int surface) => mesh is ArrayMesh array && array.SurfaceGetFormat(surface).HasFlag(Mesh.ArrayFormat.FormatCustom0 | Mesh.ArrayFormat.FormatCustom1);

    /// <summary>The material of a file, in a form that looks can change.</summary>
    internal static ShaderMaterial From(BaseMaterial3D? made)
    {
        var isRich = IsRich(made);
        var isBumpy = made is { NormalEnabled: true };
        var material = new ShaderMaterial
        {
            Shader = (isRich ? isBumpy ? RichBumpyShapeShader : RichShapeShader : isBumpy ? BumpyShapeShader : ShapeShader).Value,
        };
        if (made is null)
        {
            material.SetShaderParameter("roughness", 0.8f);
            return material;
        }

        material.SetShaderParameter("colors", made.AlbedoTexture);
        material.SetShaderParameter("tint", made.AlbedoColor);
        material.SetShaderParameter("vertex_colors", made.VertexColorUseAsAlbedo);
        material.SetShaderParameter("surface", made.RoughnessTexture ?? made.MetallicTexture);
        material.SetShaderParameter("roughness", made.Roughness);
        material.SetShaderParameter("metallic", made.Metallic);
        if (made.NormalEnabled)
        {
            material.SetShaderParameter("bumps", made.NormalTexture);
            material.SetShaderParameter("bump_depth", made.NormalScale);
        }

        if (isRich)
        {
            material.SetShaderParameter("ends", !made.TextureRepeat);
            material.SetShaderParameter("cut", made.Transparency == BaseMaterial3D.TransparencyEnum.AlphaScissor ? made.AlphaScissorThreshold : 0);
            if (made.EmissionEnabled)
            {
                var shine = made.Emission.SrgbToLinear() * made.EmissionEnergyMultiplier;
                material.SetShaderParameter("shine", made.EmissionTexture);
                material.SetShaderParameter("shine_color", new Vector3(shine.R, shine.G, shine.B));
            }
        }

        return material;
    }

    /// <summary>The color of the main light, which is white at 6000 Kelvin.</summary>
    internal static Color SunColor(Lighting light)
    {
        var (r, g, b) = Kelvin.ToRgb(light.Warmth);
        var (whiteR, whiteG, whiteB) = Kelvin.ToRgb(6000);
        var color = new Color(r / whiteR, g / whiteG, b / whiteB);
        return light.SunColor is { } filter ? (color.SrgbToLinear() * new Color(filter).SrgbToLinear()).LinearToSrgb() : color;
    }

    /// <summary>What is around the scene as a panorama. It must have been drawn before.</summary>
    internal Image DrawSky(Vector2I size) => RenderingServer.SkyBakePanorama(_sky.GetRid(), 1, false, size);

    /// <summary>Whether bounced light is still being measured.</summary>
    internal bool IsMeasuring => _measuring > 0;

    private void ShowLight(Scene scene, LightLayers layers)
    {
        var light = scene.Light;
        _sun.Visible = light.Sun > 0;
        _sun.LightColor = SunColor(light);
        (_sun.LightEnergy, _sun.LightSpecular) = Split(light.Sun, 1, light.SunDiffuse, light.SunShine);
        _sun.ShadowOpacity = light.SunShadow ?? 1;
        _sun.ShadowEnabled = _sun.ShadowOpacity > 0;
        _sun.LightCullMask = layers.LitBy(light.Link);
        _sun.ShadowCasterMask = layers.ShadowsIn(light.Link);
        AimSun(light, 0);
        _sun.DirectionalShadowMaxDistance = scene.View.Distance + 14;

        var backdrop = light.Behind == Backdrop.Picture && light.BackdropPicture is { } name && _source!.Find(name) is { } image ? _assets.Picture(image) : null;
        var around = light.Surround is { } file && light.Behind != Backdrop.Sky ? _assets.Surround(file) : null;
        var isSky = light.Behind == Backdrop.Sky;
        var isAround = light.Behind == Backdrop.Surround && around is not null;
        var color = new Color(light.BackdropColor);
        var filter = new Color(light.SurroundColor ?? LightGain.White).SrgbToLinear();
        foreach (var hidden in new[] { _studioSky, _surroundSky, _openSky })
        {
            hidden.SetShaderParameter("is_hidden", !(isAround || isSky) || !ShowsItself);
            hidden.SetShaderParameter("backdrop", ShowsItself ? color : Colors.Black);

            // The engine has a strength for ambient light, but leaves it out when that comes from a sky.
            hidden.SetShaderParameter("strength", new Vector3(filter.R, filter.G, filter.B) * light.Surroundings);
        }

        // The sky keeps its sun in one place while the light moves for soft shadows.
        var sun = SunColor(light).SrgbToLinear() * light.Sun;
        _openSky.SetShaderParameter("sun", new Vector3(sun.R, sun.G, sun.B));
        _openSky.SetShaderParameter("sun_direction", SunTurn(light).Z);
        _openSky.SetShaderParameter("sun_size", Mathf.DegToRad(light.Softness * SunSize));
        _environment.SkyRotation = new Vector3(0, around is null ? 0 : Mathf.DegToRad(light.SurroundTurn), 0);
        _surroundSky.SetShaderParameter("panorama", around?.Texture ?? default(Variant));
        Material sky = isSky ? _openSky : around is not null ? _surroundSky : _studioSky;
        if (_sky.SkyMaterial != sky)
        {
            _sky.SkyMaterial = sky;
            _sky.RadianceSize = around is not null ? Sky.RadianceSizeEnum.Size512 : Sky.RadianceSizeEnum.Size256;
        }

        // The walls of the studio lend it a little of their color.
        var strongest = Math.Max(0.05f, Math.Max(color.R, Math.Max(color.G, color.B)));
        var tone = Colors.White.Lerp(new Color(color.R / strongest, color.G / strongest, color.B / strongest), 0.45f);
        _studioSky.SetShaderParameter("tone", new Color(tone.R, tone.G, tone.B));
        _environment.BackgroundEnergyMultiplier = 1;
        _environment.TonemapExposure = _brushed is null ? MathF.Pow(2, light.Exposure) : 1;
        _fitter.Fit(light.ExactColors || _brushed is not null, _brushed is null ? light.Bloom : 0);
        _environment.SsrEnabled = backdrop is null && (light.Bounce > 0 || (light.Floor && light.FloorShine > 0.1f));
        _environment.SdfgiEnergy = light.Bounce;
        _environment.SdfgiMinCellSize = CellSize(scene);

        var reach = Math.Max(14, scene.View.Distance * 5);
        _floor.Visible = light.Floor && _brushed is null;
        _floor.MaterialOverride = backdrop is null && !isAround ? _floorMaterial : _catcherMaterial;
        _floor.Layers = layers.OfFloor();
        _floor.Scale = new Vector3(Reach(scene.View) * 2, 1, Reach(scene.View) * 2);
        _floor.Position = new Vector3(scene.View.Target.X, 0, scene.View.Target.Z);
        _floorMaterial.SetShaderParameter("color", new Color(light.FloorColor));
        _floorMaterial.SetShaderParameter("backdrop", isSky ? Horizon : color);
        _floorMaterial.SetShaderParameter("shine", light.FloorShine);
        _floorMaterial.SetShaderParameter("reach", reach);

        _catcherMaterial.SetShaderParameter("has_sun", light.Sun > 0 && light.Link.LightsFloor);
        _catcherMaterial.SetShaderParameter("is_around", isAround);
        _catcherMaterial.SetShaderParameter("turn", Mathf.DegToRad(light.SurroundTurn));
        if (isAround)
        {
            _catcherMaterial.SetShaderParameter("picture", around!.Texture);
        }

        _backdrop.Visible = backdrop is not null;
        if (backdrop is not null)
        {
            // Behind everything, and as large as it takes to fill the frame.
            const float Far = 0.9f;
            _backdropMaterial.AlbedoTexture = backdrop.Texture;
            var height = 2 * MathF.Tan(Mathf.DegToRad(_camera.Fov / 2)) * Reach(scene.View) * Far;
            var aspect = (float)Size.X / Size.Y;
            var picture = backdrop.Size.X / backdrop.Size.Y;
            var size = picture > aspect ? new Vector2(height * picture, height) : new Vector2(height * aspect, height * aspect / picture);
            ((QuadMesh)_backdrop.Mesh).Size = size;
            _catcherMaterial.SetShaderParameter("picture", backdrop.Texture);
            _catcherMaterial.SetShaderParameter("fit", picture > aspect ? new Vector2(aspect / picture, 1) : new Vector2(1, picture / aspect));
            _backdrop.Position = new Vector3(0, 0, -Reach(scene.View) * Far);
        }

        ShowOnly(layers);
    }

    /// <summary>
    /// How finely bounced light is measured: so that the scene lies within the
    /// finest part around the camera. It goes in steps, since each other size
    /// means measuring anew.
    /// </summary>
    private static float CellSize(Scene scene)
    {
        var far = scene.Pieces.Where(piece => piece.Kind != PieceKind.Lamp && !piece.Hidden)
            .Select(piece => piece.Placement.Size + MathF.Max(MathF.Abs(piece.Placement.Position.X), MathF.Abs(piece.Placement.Position.Z)))
            .DefaultIfEmpty(1).Max();
        return Math.Clamp(MathF.Pow(2, MathF.Round(MathF.Log2((scene.View.Distance + far) / 110))), 1 / 64f, 2);
    }

    private static float Reach(Viewpoint view) => Math.Max(300, view.Distance * 30);

    internal static Transform3D CameraPlace(Viewpoint view)
    {
        var (turn, tilt) = (Mathf.DegToRad(view.Turn), Mathf.DegToRad(view.Tilt));
        var away = new Vector3(MathF.Sin(turn) * MathF.Cos(tilt), MathF.Sin(tilt), MathF.Cos(turn) * MathF.Cos(tilt));
        var target = new Vector3(view.Target.X, view.Target.Y, view.Target.Z);
        return new Transform3D(Basis.Identity, target + (away * view.Distance)).LookingAt(target);
    }

    private void ShowCamera(Viewpoint view)
    {
        _camera.Fov = Mathf.RadToDeg(2 * MathF.Atan(MathF.Tan(Mathf.DegToRad(view.FieldOfView / 2)) * Size.Y / Math.Max(1, FrameSize.Y)));
        _camera.Near = Math.Max(0.01f, view.Distance * 0.02f);
        _camera.Far = Reach(view);
        _seenFrom = _camera.GlobalTransform = CameraPlace(view);
        _optics.DofBlurFarEnabled = _optics.DofBlurNearEnabled = view.Blur > 0;
        _optics.DofBlurAmount = view.Blur * 0.3f;
        _optics.DofBlurFarDistance = view.Distance * 1.05f;
        _optics.DofBlurFarTransition = view.Distance * 0.35f;
        _optics.DofBlurNearDistance = view.Distance * 0.92f;
        _optics.DofBlurNearTransition = view.Distance * 0.35f;
    }

    /// <summary>One surface of a 3D model.</summary>
    private sealed class Surface(ShaderMaterial material, Shader plain, bool isBumpy, bool isRich)
    {
        public ShaderMaterial Material { get; } = material;

        /// <summary>The shader for it as its file has it.</summary>
        public Shader Plain { get; } = plain;

        public bool IsBumpy { get; } = isBumpy;

        public bool IsRich { get; } = isRich;

        /// <summary>The nodes that its file has for it.</summary>
        public ShaderNetwork? OfFile { get; init; }

        /// <summary>Whether it knows where its points are in its file.</summary>
        public bool HasHome { get; init; }

        public ShaderNetwork? Dressed { get; set; }

        public WrittenShader? Written { get; set; }

        public Shader? Made { get; set; }

        /// <summary>The images that it has now, by their names in the shader.</summary>
        public Dictionary<string, Texture2D?> Shown { get; } = new(StringComparer.Ordinal);
    }

    /// <summary>What stands for one object. It is empty until its file is loaded.</summary>
    private sealed class Body(PieceKind kind, string? key)
    {
        public PieceKind Kind { get; } = kind;

        public string? Key { get; } = key;

        public Node3D Root { get; } = new();

        public List<ShaderMaterial> Materials { get; } = [];

        /// <summary>The same for a 3D model, with what they are without a material made of nodes.</summary>
        public List<Surface> Surfaces { get; } = [];

        public Aabb Box { get; set; }

        public Vector3[] Triangles { get; set; } = [];

        public TriangleMesh? Solid { get; set; }

        public PictureAsset? Picture { get; set; }

        /// <summary>The asset whose painted shape it shows, if that is what it shows.</summary>
        public Block? Painted { get; set; }

        public float Cutout { get; set; }

        public IReadOnlyList<BrushStroke> Strokes { get; set; } = [];

        /// <summary>What stays of an image, or null when all of it does.</summary>
        public Outline? Outline { get; set; }

        public Light3D? Light { get; set; }

        public LampKind Lamp { get; set; }

        /// <summary>Where a lamp is and which way it is turned, without its size, which lights can't have.</summary>
        public Transform3D Aim { get; set; } = Transform3D.Identity;

        public float Scale { get; set; } = 1;

        /// <summary>For a lamp: its color, its strength, and the image it shines with.</summary>
        public Color Color { get; set; }

        public float Energy { get; set; }

        public LampPicture? Image { get; set; }

        /// <summary>For each frame that is added up, the color of the place that shines in it, and what these were made for.</summary>
        public Vector3[] Colors { get; set; } = [];

        public (LampPicture, int) ColorsOf { get; set; }

        /// <summary>The lit side of a panel.</summary>
        public MeshInstance3D? Face { get; set; }

        /// <summary>The size of a panel.</summary>
        public Vector3 Extent { get; set; }

        /// <summary>Everything of it that can be seen.</summary>
        public List<MeshInstance3D> Parts { get; } = [];

        public void Add(MeshInstance3D part)
        {
            Parts.Add(part);
            Root.AddChild(part);
        }
    }
}
