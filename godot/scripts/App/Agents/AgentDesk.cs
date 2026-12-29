using System.Text.Json;
using System.Text.Json.Nodes;
using Godot;
using Pixapillars.Agents;
using Pixapillars.Library;
using Pixapillars.Scenes;
using Pixapillars.Tracking;

namespace Pixapillars.App;

/// <summary>
/// Does what agents ask for, by the same ways as the views do. The rules about
/// what they may do are in <see cref="Track"/> and here, on this side of the
/// connection, whatever the program at the other end checked.
/// </summary>
public sealed class AgentDesk(Studio studio, string root) : IDisposable
{
    private const string Color = "8bd450";
    private const string Approved = "approved";
    private const int MostTries = 5;
    private static readonly TimeSpan MostForDrag = TimeSpan.FromSeconds(20);
    private readonly AgentPictures _pictures = new(studio);
    private readonly Dictionary<ShotName, string> _left = [];
    private readonly SemaphoreSlim _changes = new(1, 1);
    private AgentDoor? _door;
    private bool _isReady;

    /// <summary>An agent asked for something.</summary>
    public event Action? Visited;

    /// <summary>Why agents aren't let in although the user wants that, or null.</summary>
    public string? Problem { get; private set; }

    public bool IsOpen => _door is not null;

    /// <summary>Who did what last, or null when nobody was here yet.</summary>
    public (string Client, DateTimeOffset At)? Last { get; private set; }

    /// <summary>What an agent has to start to connect to this app.</summary>
    public string Command => $"{Launcher} --mcp";

    /// <summary>The same as a command that tells Claude Code about it.</summary>
    public string ClaudeCommand
    {
        get
        {
            var usual = Path.Combine(Folder, ".launcher-state", "pixapillars");
            var where = Path.GetFullPath(root) == Path.GetFullPath(usual) ? string.Empty : $" -e {Quoted($"{AppPaths.RootVariable}={root}")}";
            return $"claude mcp add pixapillars{where} -- {Command}";
        }
    }

    private static string Folder => Path.GetFullPath(Path.Combine(ProjectSettings.GlobalizePath("res://"), ".."));

    private static string Launcher => Quoted(Path.Combine(Folder, "launcher.sh"));

    private Tracker Tracker => studio.Tracker;

    /// <summary>Called once everything is loaded. Before that, agents would see projects without what is in them.</summary>
    public void Start()
    {
        _isReady = true;
        Follow();
    }

    /// <summary>Opens or closes the door as the user wants it.</summary>
    public void Follow()
    {
        if (!studio.Preferences.LetsAgentsIn || !_isReady)
        {
            _door?.Dispose();
            (_door, Problem) = (null, null);
        }
        else if (_door is null && Problem is null)
        {
            try
            {
                var door = new AgentDoor(AgentWire.SocketFor(root), AnswerAsync);
                door.Open();
                _door = door;
            }
            catch (AgentException error)
            {
                Problem = error.Message;
            }
        }
    }

    public void Dispose()
    {
        _door?.Dispose();
        _door = null;
    }

    private async Task<JsonObject> AnswerAsync(AgentCall call, CancellationToken cancel)
    {
        var client = AgentWire.Tidy(call.Client);
        try
        {
            AgentTools.Find(call.Tool).Form.Check(call.Arguments, "The input");
            Last = (client, DateTimeOffset.Now);
            Visited?.Invoke();
            return await DoAsync(call.Tool, call.Arguments, new Author($"agent-{AgentWire.Slug(client)}", client, Color, IsAgent: true), cancel);
        }
        catch (TrackingException error)
        {
            throw new AgentException(error.Message);
        }
        catch (Exception error) when (error is not (AgentException or OperationCanceledException))
        {
            // One call that goes wrong must not end the app, and the agent has to know.
            GD.PushError($"An agent's call failed: {error}");
            throw new AgentException($"Something went wrong in Pixapillars ({error.GetType().Name}). Look at the shot to see whether something was done.");
        }
    }

    private async Task<JsonObject> DoAsync(string tool, JsonElement asked, Author by, CancellationToken cancel)
    {
        if (tool == AgentTools.ListProjects)
        {
            return AgentWire.Say(new JsonObject { ["projects"] = new JsonArray(studio.Book.Projects.Select(project => (JsonNode)About(project)).ToArray()) });
        }

        var project = Pick(studio.Book.Projects, asked.Text("project")!, project => project.Id, project => project.Name, "project");
        switch (tool)
        {
            case AgentTools.ListShots:
                return AgentWire.Say(ListShots(project, asked));
            case AgentTools.ListAssets:
                return AgentWire.Say(new JsonObject { ["assets"] = new JsonArray(Tracker.AssetsOf(project).Select(asset => (JsonNode)About(project, asset)).ToArray()) });
            case AgentTools.ListNotes:
                return AgentWire.Say(ListNotes(project, asked));
            case AgentTools.GetShot:
                return AgentWire.Say(GetShot(project, asked));
            case AgentTools.LookAtShot:
                var (scene, shot) = FindShot(project, asked);
                return await _pictures.OfShotAsync(project, scene, shot, asked, cancel);
            case AgentTools.LookAtAsset:
                return await _pictures.OfAssetAsync(FindAsset(project, asked.Text("asset")!), asked, cancel);
            case AgentTools.LookAtNote:
                return await _pictures.OfNoteAsync(project, FindNote(project, asked), asked, cancel);
            case AgentTools.ChangeScene:
                return await InTurnAsync(() => ChangeAsync(project, asked, by, cancel), cancel);
            case AgentTools.KeepVersion:
                return await InTurnAsync(() => KeepAsync(project, asked, by), cancel);
            case AgentTools.Reply:
                var note = FindNote(project, asked);
                Tracker.Put(project, Tracker.Of(project).Reply(note.Id, NewId(), asked.Text("text")!, by, DateTimeOffset.Now));
                studio.Say($"{by.Name} replied to note {note.Number}.");
                return AgentWire.Say($"Your reply is under note {note.Number}. A person decides whether it is resolved.");
            case AgentTools.SetStatus:
                return await SetStatusAsync(project, asked, by);
            default:
                throw new AgentException("There is no such tool.");
        }
    }

    /// <summary>For a shell.</summary>
    private static string Quoted(string text) => $"'{text.Replace("'", "'\\''")}'";

    private static string NewId() => Guid.NewGuid().ToString("N");

    /// <summary>Changes are made one after another, since each looks at how things are first.</summary>
    private async Task<JsonObject> InTurnAsync(Func<Task<JsonObject>> work, CancellationToken cancel)
    {
        await _changes.WaitAsync(cancel);
        try
        {
            return await work();
        }
        finally
        {
            _changes.Release();
        }
    }

    private JsonObject ListShots(Project project, JsonElement asked)
    {
        var scenes = asked.Text("scene") is { } name ? [FindScene(project, name)] : project.Scenes.Select(Now).ToArray();
        var wanted = asked.Text("status");
        return new JsonObject
        {
            ["shots"] = new JsonArray(scenes.SelectMany(scene => scene.Shots
                .Where(shot => wanted is null || NameOf(Tracker.Of(project, scene, shot).Progress) == wanted)
                .Select(shot => (JsonNode)About(project, scene, shot))).ToArray()),
        };
    }

    private JsonObject ListNotes(Project project, JsonElement asked)
    {
        var shot = asked.Has("shot") ? FindShot(project, asked) : ((Scene Scene, Shot Shot)?)null;
        var scene = asked.Text("scene") is { } name ? FindScene(project, name) : null;
        var filter = new NoteFilter
        {
            Resolved = asked.Text("state") switch { "resolved" => true, "all" => null, _ => false },
            Text = asked.Text("search") ?? string.Empty,
        };
        return new JsonObject
        {
            ["notes"] = new JsonArray(Tracker.Of(project).Notes.Values
                .Where(note => filter.Has(note) && (shot is not var (of, only) || note.Anchor.OfShot == new ShotName(of.Id, only.Id)) && (scene is null || note.Anchor.Scene == scene.Id))
                .OrderBy(note => note.Number).Select(note => (JsonNode)About(project, note)).ToArray()),
        };
    }

    private JsonObject GetShot(Project project, JsonElement asked)
    {
        var (scene, shot) = FindShot(project, asked);
        var json = About(project, scene, shot);
        json["versions"] = new JsonArray(Tracker.Of(project).VersionsOf(new ShotName(scene.Id, shot.Id)).Select(version => (JsonNode)new JsonObject
        {
            ["version"] = version.Number,
            ["words"] = version.Words,
            ["by"] = version.By.Name,
            ["at"] = version.At.ToString("yyyy-MM-dd HH:mm"),
        }).ToArray());
        json["scene"] = scene.Name;
        json["now"] = SceneReport.Of(scene, shot, FrameOf(shot, asked), Tracker.KeyOf, id => project.Groups.FirstOrDefault(group => group.Id == id)?.Name);
        return json;
    }

    private async Task<JsonObject> ChangeAsync(Project project, JsonElement asked, Author by, CancellationToken cancel)
    {
        for (var tries = 0; tries < MostTries; tries++)
        {
            await WaitForDragAsync(cancel);
            var (scene, shot) = FindShot(project, asked);
            var frame = FrameOf(shot, asked);
            var (next, added) = SceneOrders.Apply(scene, shot.Id, frame, asked.GetProperty("changes"), id => PickAsset(project, id), NewId);
            if (next == scene)
            {
                return AgentWire.Say("The scene is like that already, so nothing changed.");
            }

            var changed = scene.Shots.Where(before => next.FindShot(before.Id) is { } after && Tracker.PrintOf(scene, before) != ShotStill.Print(next, after)).ToArray();
            RequireNoneApproved();
            if (studio.Desk.Whole?.Id != scene.Id && !SceneOrders.CanBeBroughtBack(scene, next, changed))
            {
                throw new AgentException("Nothing was changed, because this scene isn't open, and there the user couldn't undo it: it would change words, or something that no shot shows. Ask them to open the scene.");
            }

            // What the agent didn't make itself can always be brought back, also when the scene isn't open and there is no undo.
            foreach (var before in changed)
            {
                var name = new ShotName(scene.Id, before.Id);
                if (_left.GetValueOrDefault(name) != Tracker.PrintOf(scene, before))
                {
                    await Tracker.KeepAsync(project, scene.Id, before.Id, $"Before changes by {by.Name}", by, draws: before.Id == shot.Id);
                }
            }

            // The user may have changed something while that was saved.
            if (studio.Desk.IsHeld || Tracker.Find(project, scene.Id, shot.Id) is not var (now, _) || Still(now) != Still(scene))
            {
                continue;
            }

            // They may also have approved something meanwhile. Nothing is waited for from here on.
            RequireNoneApproved();
            var follows = studio.Desk.Whole?.Id == scene.Id && studio.Desk.OpenShot?.Id == shot.Id && studio.Desk.IsThroughCamera;
            Tracker.ChangeScene(project, scene.Id, latest => next with { View = latest.View, OpenShot = latest.OpenShot, Playhead = latest.Playhead });
            if (follows)
            {
                studio.Desk.LookThroughCamera();
            }

            foreach (var before in changed)
            {
                _left[new ShotName(scene.Id, before.Id)] = ShotStill.Print(next, next.FindShot(before.Id)!);
            }

            studio.Say($"{by.Name} changed “{shot.Name}”.");
            return AgentWire.Say(new JsonObject
            {
                ["done"] = true,
                ["shotsThatLookDifferent"] = new JsonArray(changed.Select(other => (JsonNode)other.Name).ToArray()),
                ["added"] = new JsonArray(added.Select(piece => (JsonNode)new JsonObject { ["id"] = piece.Id, ["name"] = piece.Name }).ToArray()),
            });

            void RequireNoneApproved()
            {
                var approved = scene.Shots.Where(before => (changed.Contains(before) || SceneOrders.HasOtherWords(before, next)) && Tracker.Of(project, scene, before).Progress == Progress.Approved).ToArray();
                if (approved.Any(before => before.Id == shot.Id))
                {
                    throw new AgentException($"Nothing was changed, because a person approved \"{shot.Name}\". Only a person can take that back. Say in a reply what you would change.");
                }

                if (approved.Length > 0)
                {
                    throw new AgentException($"Nothing was changed, because it would change what a person approved: {Names(approved)}. Give your shot its own light, looks or color first ({{\"shot\": {{\"ownLooks\": true}}}}), or place objects with \"for\": \"shot\".");
                }
            }
        }

        throw new AgentException("Nothing was changed, because the user is working on this scene. Try again later.");

        // Looking around isn't a change.
        static Scene Still(Scene scene) => scene with { View = Viewpoint.Default, OpenShot = null, Playhead = 0 };
    }

    private async Task WaitForDragAsync(CancellationToken cancel)
    {
        for (var waited = TimeSpan.Zero; studio.Desk.IsHeld; waited += TimeSpan.FromMilliseconds(100))
        {
            if (waited > MostForDrag)
            {
                throw new AgentException("Nothing was changed, because the user is just dragging something. Try again later.");
            }

            await Task.Delay(100, cancel);
        }
    }

    private async Task<JsonObject> KeepAsync(Project project, JsonElement asked, Author by)
    {
        var (scene, shot) = FindShot(project, asked);
        if (await Tracker.KeepAsync(project, scene.Id, shot.Id, asked.Text("words")!, by) is not var (version, isNew))
        {
            throw new AgentException("This shot isn't there any more.");
        }

        if (!isNew)
        {
            return AgentWire.Say($"The shot is still like version {version.Number}, so no new one was kept.");
        }

        studio.Say($"{by.Name} kept version {version.Number} of “{shot.Name}”.");
        return AgentWire.Say($"This is version {version.Number} of \"{shot.Name}\" now.");
    }

    private async Task<JsonObject> SetStatusAsync(Project project, JsonElement asked, Author by)
    {
        if (asked.Has("shot") == asked.Has("asset"))
        {
            throw new AgentException("Name a shot or an asset.");
        }

        var (status, about) = (asked.Text("status")!, string.Empty);
        if (asked.Text("asset") is { } key)
        {
            var asset = FindAsset(project, key);
            Tracker.SetAsset(project, asset.Key, AgentTools.Statuses[status], by);
            about = Tracker.NameOf(project, asset);
        }
        else
        {
            var (scene, shot) = FindShot(project, asked);
            await Tracker.SetAsync(project, scene.Id, shot.Id, AgentTools.Statuses[status], by);
            about = shot.Name;
        }

        studio.Say($"{by.Name} marked “{about}” as {status}.");
        return AgentWire.Say($"\"{about}\" is marked as {status}.");
    }

    private JsonObject About(Project project)
    {
        var scenes = project.Scenes.Select(Now).ToArray();
        var states = scenes.SelectMany(scene => scene.Shots.Select(shot => NameOf(Tracker.Of(project, scene, shot).Progress))).GroupBy(name => name);
        return new JsonObject
        {
            ["id"] = project.Id,
            ["name"] = project.Name,
            ["scenes"] = new JsonArray(scenes.Select(scene => (JsonNode)new JsonObject { ["id"] = scene.Id, ["name"] = scene.Name, ["shots"] = scene.Shots.Count }).ToArray()),
            ["shotsByStatus"] = new JsonObject(states.Select(state => KeyValuePair.Create(state.Key, (JsonNode?)state.Count()))),
            ["openNotes"] = Tracker.Of(project).Notes.Values.Count(note => note.Resolved is null),
        };
    }

    private JsonObject About(Project project, Scene scene, Shot shot)
    {
        var name = new ShotName(scene.Id, shot.Id);
        var (progress, hasChanged) = Tracker.Of(project, scene, shot);
        var json = new JsonObject
        {
            ["id"] = shot.Id,
            ["name"] = shot.Name,
            ["scene"] = scene.Name,
            ["status"] = NameOf(progress),
            ["frames"] = shot.Length,
            ["seconds"] = SceneReport.Number(shot.Length / (double)scene.FrameRate),
            ["versions"] = Tracker.Of(project).VersionsOf(name).Count,
            ["openNotes"] = Tracker.OpenNotes(project, name),
            ["assets"] = new JsonArray(Tracker.UsesOf(scene, shot).Select(use => (JsonNode)new JsonObject { ["id"] = Tracker.KeyOf(use.Picture), ["name"] = use.Name, ["isInPicture"] = use.IsSeen }).ToArray()),
        };
        if (hasChanged)
        {
            json["changedSinceApproved"] = true;
        }

        if (shot.Action.Length > 0)
        {
            json["action"] = shot.Action;
        }

        if (shot.Dialogue.Length > 0)
        {
            json["dialogue"] = shot.Dialogue;
        }

        return json;
    }

    private JsonObject About(Project project, TrackedAsset asset)
    {
        var (progress, hasChanged) = Tracker.Of(project, asset);
        var json = new JsonObject
        {
            ["id"] = asset.Key,
            ["name"] = Tracker.NameOf(project, asset),
            ["kind"] = asset.Shown.Shape is null ? "image" : "3D model",
            ["prompt"] = asset.Versions[0].Prompt,
            ["status"] = NameOf(progress),
            ["versions"] = asset.Versions.Count,
            ["openNotes"] = Tracker.OpenNotes(project, asset),
            ["usedIn"] = new JsonArray(Tracker.UsesOf(project, asset.Key).Select(use => (JsonNode)new JsonObject { ["scene"] = use.Scene.Name, ["shot"] = use.Shot.Name }).ToArray()),
        };
        if (hasChanged)
        {
            json["changedSinceApproved"] = true;
        }

        return json;
    }

    private JsonObject About(Project project, Note note)
    {
        var on = note.Anchor;
        var json = new JsonObject { ["note"] = note.Number, ["about"] = note.About, ["state"] = note.Resolved is null ? "open" : "resolved" };
        if (on.OfShot is { } name && Tracker.Find(project, name.Scene, name.Shot) is var (scene, shot))
        {
            (json["shot"], json["scene"]) = (shot.Name, scene.Name);
            json["frame"] = on.Frame;
        }

        if (on.OfImage is { } id)
        {
            json["asset"] = Tracker.FindImage(id) is { } image ? ShotUses.KeyOf(image) : null;
            json["object"] = on.Piece;
        }

        if (on.Area is { } area)
        {
            json["spot"] = new JsonObject { ["fromLeft"] = SceneReport.Number(area.X), ["fromTop"] = SceneReport.Number(area.Y) };
        }

        json["hasChangedSince"] = Tracker.HasChangedSince(project, note) switch { true => "yes", false => "no", _ => "it is gone" };
        json["messages"] = new JsonArray(note.Messages.Where(message => !message.Deleted).Select(message => (JsonNode)new JsonObject
        {
            ["by"] = message.Name,
            ["isAgent"] = message.IsAgent,
            ["at"] = message.When.ToLocalTime().ToString("yyyy-MM-dd HH:mm"),
            ["text"] = message.Text,
        }).ToArray());
        return json;
    }

    private static string NameOf(Progress progress) => progress == Progress.Approved ? Approved : AgentTools.Statuses.First(status => status.Value == progress).Key;

    private static string Names(IEnumerable<Shot> shots) => string.Join(", ", shots.Select(shot => $"\"{shot.Name}\""));

    private static int FrameOf(Shot shot, JsonElement asked)
    {
        var frame = asked.Whole("frame") ?? Math.Min(shot.Poster, shot.Length - 1);
        return frame < shot.Length ? frame : throw new AgentException($"The shot has {shot.Length} frames, from 0 to {shot.Length - 1}.");
    }

    /// <summary>A scene as it is now, also when the user works on it.</summary>
    private Scene Now(Scene scene) => studio.Desk.Whole is { } open && open.Id == scene.Id ? open : scene;

    private Scene FindScene(Project project, string name) => Now(Pick(project.Scenes, name, scene => scene.Id, scene => scene.Name, "scene"));

    private (Scene Scene, Shot Shot) FindShot(Project project, JsonElement asked)
    {
        var scenes = asked.Text("scene") is { } name ? [FindScene(project, name)] : project.Scenes.Select(Now);
        return Pick(scenes.SelectMany(scene => scene.Shots.Select(shot => (Scene: scene, Shot: shot))).ToArray(), asked.Text("shot")!, pair => pair.Shot.Id, pair => pair.Shot.Name, "shot");
    }

    private TrackedAsset FindAsset(Project project, string key) =>
        Tracker.AssetsOf(project).FirstOrDefault(asset => asset.Key == key) ?? throw new AgentException($"The project has no asset \"{key}\". list_assets lists them.");

    private AssetPick? PickAsset(Project project, string key) => Tracker.AssetsOf(project).FirstOrDefault(asset => asset.Key == key) is { Shown: var image } asset
        ? new AssetPick(new PictureName(image.Wall.Id, image.Id), image.Shape is null ? PieceKind.Picture : PieceKind.Shape, Short(Tracker.NameOf(project, asset)))
        : null;

    private Note FindNote(Project project, JsonElement asked) =>
        Tracker.Of(project).Notes.Values.FirstOrDefault(note => note.Number == asked.Whole("note")) ?? throw new AgentException($"The project has no note {asked.Whole("note")}. list_notes lists them.");

    private static string Short(string name) => name.Length > 40 ? $"{name[..40].TrimEnd()}…" : name;

    private static T Pick<T>(IReadOnlyList<T> all, string wanted, Func<T, string> id, Func<T, string> name, string what)
    {
        var found = all.Where(one => id(one) == wanted).ToArray();
        found = found.Length > 0 ? found : all.Where(one => name(one).Equals(wanted, StringComparison.OrdinalIgnoreCase)).ToArray();
        return found.Length switch
        {
            1 => found[0],
            0 => throw new AgentException($"There is no {what} \"{wanted}\". There are: {string.Join(", ", all.Take(30).Select(one => $"\"{name(one)}\""))}{(all.Count > 30 ? " and more" : string.Empty)}."),
            _ => throw new AgentException($"{found.Length} {what}s are \"{wanted}\". Use the id of one: {string.Join(", ", found.Take(10).Select(id))}."),
        };
    }
}
