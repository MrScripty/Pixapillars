using Godot;
using Pixapillars.Grading;
using Pixapillars.Scenes;

namespace Pixapillars.App;

/// <summary>
/// Small pictures of the shots for the board and the timeline. They are drawn
/// one after another on a stage of their own, a moment after the user stopped
/// changing things.
/// </summary>
public sealed partial class ShotPictures : Node
{
    private const int LongEdge = 768;
    private const int Samples = 6;
    private const double Quiet = 0.5;
    private readonly SceneDesk _desk;
    private readonly StillMaker _stills;
    private readonly Dictionary<string, (Subject Of, Texture2D Picture)> _made = new(StringComparer.Ordinal);
    private double _wait;
    private bool _isDrawing;
    private bool _isComplete;

    public ShotPictures(Studio studio, StillMaker stills)
    {
        (_desk, _stills) = (studio.Desk, stills);
        _desk.Changed += Again;
        studio.Grader.Changed += Again;
        stills.Assets.Arrived += Again;
    }

    /// <summary>There is a new picture.</summary>
    public event Action? Changed;

    /// <summary>Whether anything shows the pictures now, and the graphics card is free for them.</summary>
    public Func<bool> IsWanted { get; set; } = () => false;

    /// <summary>Whether every shot has its newest picture.</summary>
    public bool IsComplete => _isComplete && _wait <= 0;

    /// <summary>The newest picture of a shot, which may be a little behind, or null.</summary>
    public Texture2D? Find(string id) => _made.TryGetValue(id, out var made) ? made.Picture : null;

    public void Clear() => _made.Clear();

    public override void _Process(double delta)
    {
        _wait -= delta;
        if (!_isDrawing && !_stills.IsBusy && !_isComplete && _wait <= 0 && _desk.Whole is { } scene && !_desk.IsPlaying && IsWanted())
        {
            _ = DrawAsync(scene);
        }
    }

    private void Again() => (_isComplete, _wait) = (false, Quiet);

    private async Task DrawAsync(Scene scene)
    {
        _isDrawing = true;
        try
        {
            var next = scene.Shots.OrderByDescending(shot => shot.Id == scene.OpenShot)
                .Select(shot => (shot.Id, Shot: shot, Of: Subject.Of(scene, shot)))
                .FirstOrDefault(shot => !_made.TryGetValue(shot.Id, out var made) || made.Of != shot.Of);
            if (next.Shot is null)
            {
                _isComplete = true;
                foreach (var gone in _made.Keys.Where(id => scene.FindShot(id) is null).ToArray())
                {
                    _made.Remove(gone);
                }

                return;
            }

            // When the user goes on working this ends, and is done again later.
            using var picture = await _stills.MakeAsync(
                scene, _desk, next.Shot, Math.Min(next.Shot.Poster, next.Shot.Length - 1), LongEdge, Samples, () => IsWanted() && _desk.Whole is not null && _wait <= 0);
            if (picture is null)
            {
                return;
            }

            picture.Convert(Image.Format.Rgb8);
            picture.GenerateMipmaps();
            if (_desk.Whole?.Id == scene.Id)
            {
                _made[next.Id] = (next.Of, ImageTexture.CreateFromImage(picture));
                Changed?.Invoke();
            }
        }
        finally
        {
            _isDrawing = false;
        }
    }

    /// <summary>Everything a shot's picture depends on. The lists in it stay the same ones until they change.</summary>
    private sealed record Subject(
        IReadOnlyList<Piece> Pieces, Look Look, object GroupLooks, IReadOnlyList<LookRule> Rules, Lighting Light, Grade Grade, string Frame, int Rate, Shot Shot)
    {
        public static Subject Of(Scene scene, Shot shot) => new(
            scene.Pieces, scene.Look, scene.GroupLooks, scene.Rules, scene.Light, scene.Grade, scene.Frame, scene.FrameRate, shot with
            {
                Name = string.Empty,
                Action = string.Empty,
                Dialogue = string.Empty,
                Poster = Math.Min(shot.Poster, shot.Length - 1),
                Length = 1,
                Start = ShotStart.Cut,
                StartFrames = 0,
                FadeOut = 0,
            });
    }
}
