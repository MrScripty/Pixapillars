using Pixapillars.Library;
using Pixapillars.Scenes;

namespace Pixapillars.App;

/// <summary>A picture that was made: a render, or a finished version of one.</summary>
public sealed record RenderedPicture(string Path, string? Render)
{
    /// <summary>What the finished version was made from, or itself.</summary>
    public string Before => Render ?? Path;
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

    public async Task StartAsync()
    {
        if (Doing is not null || studio.Desk is not { Project: { } project, Whole: { Pieces.Count: > 0 } whole } desk)
        {
            return;
        }

        var scene = whole.Seen;
        var choices = studio.Preferences;
        var shots = choices.RendersAllShots && scene.Shots.Count > 0
            ? whole.Shots.Select(shot => (shot.Name, Scene: whole.In(shot))).ToArray()
            : [(desk.OpenShot?.Name ?? string.Empty, scene)];
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(studio.Closing);
        _stop = stop;
        _pictures.Clear();
        Problem = null;
        try
        {
            var renders = await renderer.RenderAsync(
                project,
                shots.Select(shot => (shot.Name.Length == 0 ? scene.Name : $"{scene.Name} {shot.Name}", shot.Scene)).ToArray(),
                choices.RenderEdge,
                index => Tell(shots.Length == 1 ? "Rendering" : $"Rendering {shots[index].Name}, {index + 1} of {shots.Length}"),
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

    private void Tell(string? doing)
    {
        Doing = doing;
        Changed?.Invoke();
    }
}
