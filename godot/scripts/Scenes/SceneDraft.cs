namespace Pixapillars.Scenes;

/// <summary>
/// The scene being worked on and the way back. Changes of one kind that
/// follow each other closely, such as those of one drag, are undone together.
/// </summary>
public sealed class SceneDraft(Scene scene, Func<DateTimeOffset>? clock = null)
{
    private const int MostSteps = 200;
    private static readonly TimeSpan SameDrag = TimeSpan.FromSeconds(1);
    private readonly Func<DateTimeOffset> _clock = clock ?? (() => DateTimeOffset.UtcNow);
    private readonly LinkedList<Scene> _before = new();
    private readonly Stack<Scene> _after = new();
    private string? _kind;
    private DateTimeOffset _changedAt;
    private Scene? _held;

    public Scene Scene { get; private set; } = scene;

    /// <summary>Whether a change is under way that can still be taken back as a whole.</summary>
    public bool IsHeld => _held is not null;

    public bool CanUndo => _before.Count > 0;

    public bool CanRedo => _after.Count > 0;

    /// <summary>
    /// Returns whether anything changed. Without a kind the change is always
    /// a step of its own. Moving the camera is no step: undo is for the scene.
    /// </summary>
    public bool Change(Func<Scene, Scene> change, string? kind = null)
    {
        var next = change(Scene);
        if (next == Scene)
        {
            return false;
        }

        if (!next.IsValid)
        {
            throw new ArgumentException("A change made the scene invalid.", nameof(change));
        }

        if (_held is not null)
        {
            Scene = next;
            return true;
        }

        var now = _clock();
        if (kind is null || kind != _kind || now - _changedAt > SameDrag)
        {
            Remember(Scene);
        }

        (_kind, _changedAt) = (kind, now);
        _after.Clear();
        Scene = next;
        return true;
    }

    /// <summary>
    /// Changes the scene as if it had always been so, also before every step
    /// that can be undone. For what happens by itself, such as a picture that
    /// arrives: undo is for what the user did.
    /// </summary>
    public bool Amend(Func<Scene, Scene> change)
    {
        Scene Next(Scene scene) => change(scene) is { IsValid: true } next ? next : scene;
        var before = Scene;
        Scene = Next(Scene);
        for (var step = _before.First; step is not null; step = step.Next)
        {
            step.Value = Next(step.Value);
        }

        var after = _after.Reverse().Select(Next).ToArray();
        _after.Clear();
        foreach (var scene in after)
        {
            _after.Push(scene);
        }

        _held = _held is null ? null : Next(_held);
        return !ReferenceEquals(before, Scene);
    }

    /// <summary>Looks from elsewhere, which undo doesn't take back.</summary>
    public bool Look(Viewpoint view)
    {
        if (view == Scene.View)
        {
            return false;
        }

        Scene = Scene with { View = view };
        return true;
    }

    /// <summary>Goes into a shot and looks from there, or leaves it. Undo doesn't take that back either.</summary>
    public bool Enter(Shot? shot)
    {
        if (shot?.Id == Scene.OpenShot && (shot is null || shot.ViewAt(Scene.Playhead) == Scene.View))
        {
            return false;
        }

        Scene = Scene with { OpenShot = shot?.Id, View = shot?.ViewAt(0) ?? Scene.View, Playhead = 0 };
        return true;
    }

    /// <summary>Goes to a frame of the open shot. The camera moves with it, unless the user looks from elsewhere.</summary>
    public bool Seek(int frame)
    {
        if (Scene is not { OpenShot: { } id } || Scene.FindShot(id) is not { } shot || (frame = Math.Clamp(frame, 0, shot.Length - 1)) == Scene.Playhead)
        {
            return false;
        }

        Scene = Scene with { Playhead = frame, View = shot.ViewAt(Scene.Playhead) == Scene.View ? shot.ViewAt(frame) : Scene.View };
        return true;
    }

    /// <summary>All changes from here to <see cref="Settle"/> are one step, however long they take, and <see cref="Cancel"/> takes them back.</summary>
    public void Begin()
    {
        Settle();
        _held = Scene;
    }

    /// <summary>The next change starts a new step, whatever its kind.</summary>
    public void Settle()
    {
        _kind = null;
        if (_held is { } held)
        {
            _held = null;
            if (Scene with { View = held.View, OpenShot = held.OpenShot, Playhead = held.Playhead } != held)
            {
                Remember(held);
                _after.Clear();
            }
        }
    }

    /// <summary>Returns to how the scene was at <see cref="Begin"/>, as if nothing had happened since.</summary>
    public bool Cancel()
    {
        if (_held is not { } held)
        {
            return false;
        }

        _held = null;
        Return(held);
        return true;
    }

    public bool Undo()
    {
        Settle();
        if (_before.Last is not { Value: var before })
        {
            return false;
        }

        _before.RemoveLast();
        _after.Push(Scene);
        Return(before);
        return true;
    }

    public bool Redo()
    {
        Settle();
        if (!_after.TryPop(out var after))
        {
            return false;
        }

        _before.AddLast(Scene);
        Return(after);
        return true;
    }

    private void Remember(Scene scene)
    {
        _before.AddLast(scene);
        if (_before.Count > MostSteps)
        {
            _before.RemoveFirst();
        }
    }

    /// <summary>The camera stays where it is and the shot open, so the user sees what changed.</summary>
    private void Return(Scene scene)
    {
        _kind = null;
        var open = Scene.OpenShot is { } id ? scene.FindShot(id) : null;
        var isInShot = Scene.OpenShot is { } now && Scene.FindShot(now)?.ViewAt(Scene.Playhead) == Scene.View;
        var playhead = open is null ? 0 : Math.Min(Scene.Playhead, open.Length - 1);
        Scene = scene with { View = open is not null && isInShot ? open.ViewAt(playhead) : Scene.View, OpenShot = open?.Id, Playhead = playhead };
    }
}
