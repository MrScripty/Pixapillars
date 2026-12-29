using Pixapillars.Library;
using Pixapillars.Scenes;

namespace Pixapillars.App;

/// <summary>A picture that was made: a render, or a finished version of one.</summary>
public sealed record RenderedPicture(string Path, string? Render)
{
    /// <summary>What the finished version was made from, or itself.</summary>
    public string Before => Render ?? Path;

    /// <summary>Where the render passes of the picture are, if they were saved.</summary>
    public string Passes => System.IO.Path.ChangeExtension(Before, SceneRenderer.PassExtension);
}

/// <summary>
/// Makes the pictures the user asked for: first the renders, which need the
/// stage, then the finished versions, for which only the image model is
/// needed. The user can go on working on the scene during the second part.
/// </summary>
public sealed class RenderWork(Studio studio, SceneRenderer renderer)
{
    private readonly List<RenderedPicture> _pictures = [];
    private CancellationTokenSource? _stop;

    public event Action? Changed;

    /// <summary>The first picture of a new piece of work is there to be shown.</summary>
    public event Action? Arrived;

    /// <summary>What is being done, or null.</summary>
    public string? Doing { get; private set; }

    /// <summary>What went wrong the last time, or null.</summary>
    public string? Problem { get; private set; }

    /// <summary>The video or folder of images made last, or null.</summary>
    public string? Film { get; private set; }

    /// <summary>The pictures made since the last start.</summary>
    public IReadOnlyList<RenderedPicture> Pictures => _pictures;

    public string Folder(Project project) => renderer.Folder(project);

    public void Stop()
    {
        _stop?.Cancel();
        if (_stop is not null)
        {
            Tell("Stopping");
        }
    }

    /// <summary>Forgets the pictures. Their files stay.</summary>
    public void Clear()
    {
        if (Doing is null)
        {
            _pictures.Clear();
            Problem = null;
        }
    }

    /// <summary>Makes a video of all shots, or of the open one.</summary>
    public async Task FilmAsync(bool onlyOpen, FilmQuality quality, bool asImages)
    {
        if (Doing is not null || studio.Desk is not { Project: { } project, Whole: { Shots.Count: > 0 } scene } desk)
        {
            return;
        }

        if (!asImages && !Ffmpeg.IsAvailable)
        {
            Problem = Ffmpeg.Missing;
            Tell(null);
            return;
        }

        var placed = onlyOpen && desk.OpenShot is { Id: var id } ? desk.Timeline.Find(id) : null;
        var (from, length) = placed is null ? (0, desk.Timeline.Length) : (placed.Start, placed.Shot.Length);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(studio.Closing);
        _stop = stop;
        Problem = Film = null;
        try
        {
            Tell("Making the video");
            var started = System.Diagnostics.Stopwatch.GetTimestamp();
            var film = await renderer.FilmAsync(
                project,
                scene,
                new FilmPlan(placed is null ? scene.Name : $"{scene.Name} {placed.Shot.Name}", from, length, studio.Preferences.RenderEdge, quality, asImages),
                count =>
                {
                    var left = System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalSeconds / count * (length - count);
                    Tell($"Making frame {count:N0} of {length:N0}{(count >= 12 && left > 5 ? $", {Ui.Words.Duration(left)} left" : string.Empty)}");
                },
                stop.Token);
            Film = film;
            if (film is not null)
            {
                studio.Say($"The {(asImages ? "images were" : "video was")} saved as {Path.GetFileName(film)}.");
            }
        }
        finally
        {
            _stop = null;
            Tell(null);
        }
    }

    public async Task StartAsync()
    {
        if (Doing is not null || studio.Desk is not { Project: { } project, Whole: { Pieces.Count: > 0 } whole } desk)
        {
            return;
        }

        var scene = whole.Seen;
        var choices = studio.Preferences;
        var shots = choices.RendersAllShots && scene.Shots.Count > 0
            ? whole.Shots.Select(shot => (shot.Name, Scene: whole.In(shot), IsCovered: MomentLayer.Covers(shot))).ToArray()
            : [(desk.OpenShot?.Name ?? string.Empty, scene, MomentLayer.Covers(desk.OpenShot))];
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(studio.Closing);
        _stop = stop;
        _pictures.Clear();
        Problem = null;
        try
        {
            var renders = await renderer.RenderAsync(
                project,
                shots.Select(shot => (shot.Name.Length == 0 ? scene.Name : $"{scene.Name} {shot.Name}", shot.Scene, shot.IsCovered)).ToArray(),
                choices.RenderEdge,
                (index, part) => Tell(string.Join(", ", new[] { shots.Length == 1 ? "Rendering" : $"Rendering {shots[index].Name}, {index + 1} of {shots.Length}", part }.OfType<string>())),
                stop.Token);
            _pictures.AddRange(renders.Select(path => new RenderedPicture(path, null)));
            if (renders.Count > 0)
            {
                Arrived?.Invoke();
            }

            if (choices.FinishesRenders && renders.Count == shots.Length && !stop.IsCancellationRequested)
            {
                var all = renders.Count * choices.FinishVersions;
                Tell(studio.Models.Loading ?? "Getting the image model ready");
                Problem = await studio.FinishAsync(
                    renders,
                    scene.Finish,
                    choices.FinishVersions,
                    (count, who) => Tell(all == 1 ? $"{who} is finishing the image" : $"{who} is finishing image {count + 1} of {all}"),
                    (path, render) =>
                    {
                        _pictures.Add(new RenderedPicture(path, render));
                        Changed?.Invoke();
                    },
                    stop.Token);
            }

            if (Problem is not null)
            {
                studio.Say($"{Problem}.");
            }
        }
        finally
        {
            _stop = null;
            Tell(null);
        }
    }

    /// <summary>Saves a picture with other lights beside the one it was made from. Returns whether that worked.</summary>
    public async Task<bool> KeepMixAsync(RenderedPicture from, Godot.Image picture, Grading.Grade grade)
    {
        if (Doing is not null)
        {
            return false;
        }

        Tell("Saving the image");
        try
        {
            if (await renderer.KeepAsync(Path.GetDirectoryName(from.Before)!, $"{Path.GetFileNameWithoutExtension(from.Before)} mix", picture, grade, studio.Closing) is not { } path)
            {
                return false;
            }

            _pictures.Add(new RenderedPicture(path, from.Before));
            return true;
        }
        finally
        {
            Tell(null);
        }
    }

    private void Tell(string? doing)
    {
        Doing = doing;
        Changed?.Invoke();
    }
}
