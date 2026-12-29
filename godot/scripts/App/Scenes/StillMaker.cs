using Godot;
using Pixapillars.Scenes;

namespace Pixapillars.App;

/// <summary>
/// Makes pictures of shots on a stage of its own, so that the user can go on
/// working meanwhile. They look like those of a render, only with fewer
/// samples. It makes one at a time.
/// </summary>
public sealed partial class StillMaker : Node
{
    /// <summary>After this long without a picture to make, what it loaded is let go, unless a scene is open that uses it.</summary>
    private const double Patience = 20;
    private readonly Studio _studio;
    private readonly SceneStage _stage;
    private readonly FrameComposer _composer;
    private readonly CanvasItem _screen;
    private readonly SemaphoreSlim _turn = new(1, 1);
    private double _idle;
    private bool _isUsed;

    /// <param name="studio">The app's state.</param>
    /// <param name="screen">Something that is always on screen, to ask for frames with.</param>
    public StillMaker(Studio studio, CanvasItem screen)
    {
        (_studio, _screen) = (studio, screen);
        Assets = new SceneAssets(studio.Store, studio.Surrounds, studio.Textures);
        _stage = new SceneStage(Assets, studio.Grader, followsGrades: false) { HidesHelpers = true };
        _composer = new FrameComposer(studio.ShotFiles, studio.Grader);
        AddChild(_stage);
        AddChild(_composer);
    }

    /// <summary>What scenes show. It is shared with the scene the user works on.</summary>
    public SceneAssets Assets { get; }

    public bool IsBusy => _turn.CurrentCount == 0;

    /// <summary>Makes a picture of a shot at one of its frames, or returns null when it wasn't to go on.</summary>
    /// <param name="scene">The scene with the shot.</param>
    /// <param name="source">Finds what it names.</param>
    /// <param name="shot">The shot.</param>
    /// <param name="frame">Counted from its start.</param>
    /// <param name="longEdge">The larger of width and height.</param>
    /// <param name="samples">How many frames are added up. More are smoother.</param>
    /// <param name="goesOn">Asked again and again. Once it says no, this stops.</param>
    /// <param name="seen">Can look where things are in the picture, once it is finished.</param>
    public async Task<Image?> MakeAsync(Scene scene, ISceneSource source, Shot shot, int frame, int longEdge, int samples, Func<bool> goesOn, Action<SceneStage>? seen = null)
    {
        await _turn.WaitAsync(_studio.Closing);
        _isUsed = true;
        try
        {
            var (width, height) = scene.FrameShape.Pixels(longEdge);
            var size = new Vector2I(width, height);
            var now = scene.In(shot, frame);
            var hasScene = !MomentLayer.Covers(shot);
            var grades = now.SurfaceGrades(source.TextOf).Append(now.Grade).ToArray();
            _studio.Grader.WantAside(grades);
            if (hasScene)
            {
                _stage.FrameSize = size;
                _stage.Samples = samples;
                _stage.Show(now, source);
                _stage.Again();
                while (_stage.IsLoading || !_stage.IsFinished || !HasGrades())
                {
                    // Those that couldn't be made are asked for again, for else this would wait for good.
                    _studio.Grader.WantAside(grades);
                    await Frames.DrawnAsync(_screen);
                    if (!goesOn())
                    {
                        return null;
                    }
                }

                seen?.Invoke(_stage);
            }

            return await _composer.ComposeAsync(hasScene ? _stage.Picture : null, now.Grade, size, layer => layer.Show(shot, frame, scene.FrameRate), _screen);

            // Without Crispen there are none to wait for, and the picture goes without.
            bool HasGrades() => !_studio.Grader.IsAvailable || _studio.Grader.Problem is not null || grades.All(_studio.Grader.IsReady);
        }
        finally
        {
            _idle = 0;
            _studio.Grader.WantAside([]);
            _composer.Rest();
            _turn.Release();
        }
    }

    public override void _Process(double delta)
    {
        if (!_isUsed || IsBusy || (_idle += delta) < Patience)
        {
            return;
        }

        _isUsed = false;
        _stage.Clear();
        _stage.FrameSize = Vector2I.One;
        if (_studio.Desk.Whole is null)
        {
            // The graphics memory is needed by the models that make images.
            Assets.Clear();
        }
    }
}
