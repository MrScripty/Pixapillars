using System.Diagnostics;
using Godot;
using Pixapillars.Library;
using Pixapillars.Scenes;
using Pixapillars.Tracking;

namespace Pixapillars.App;

/// <summary>An asset of a project: all versions of an image, from the oldest to the newest.</summary>
/// <param name="Key">What identifies it.</param>
/// <param name="Versions">Never empty.</param>
/// <param name="Shown">The version that the project uses, which is the newest of those in its groups and scenes.</param>
public sealed record TrackedAsset(string Key, IReadOnlyList<GalleryImage> Versions, GalleryImage Shown);

/// <summary>That a shot uses a version of an asset.</summary>
public sealed record AssetUse(Scene Scene, Shot Shot, ShotUse Use);

/// <summary>
/// Follows the work on every project: how far shots and assets are, the kept
/// versions of shots, and which shot uses what. Runs on the main thread like
/// <see cref="Studio"/>, which owns it. A change shows at once and is saved
/// soon after.
/// </summary>
public sealed class Tracker(Studio studio, TrackStore store)
{
    private const int PictureEdge = 1600;
    private const int PictureSamples = 48;
    private const double QuietTime = 0.3;
    private static readonly TimeSpan MostPerFrame = TimeSpan.FromMilliseconds(4);
    private static readonly string[] AuthorColors = ["e8a13c", "6fb7ff", "d58cff", "ff8f7a", "7fd1ae", "e5d352"];
    private readonly Dictionary<string, Track> _tracks = new(StringComparer.Ordinal);
    private readonly HashSet<string> _locked = new(StringComparer.Ordinal);
    private readonly HashSet<string> _changed = new(StringComparer.Ordinal);
    private readonly Dictionary<ShotName, Seen> _seen = [];
    private readonly Dictionary<string, Task> _drawing = new(StringComparer.Ordinal);
    private ILookup<string, GalleryImage>? _images;
    private int _imagesOf = -1;
    private TimeSpan _spent;
    private double _quiet = double.PositiveInfinity;

    /// <summary>A status, a version or the picture of one changed.</summary>
    public event Action? Changed;

    /// <summary>Makes the pictures of versions. Set once the window is built.</summary>
    public StillMaker? Stills { get; set; }

    /// <summary>The user, as others see them.</summary>
    public Author Me
    {
        get
        {
            if (studio.Preferences.AuthorId is not { Length: > 0 and <= Author.LongestId } id)
            {
                id = Guid.NewGuid().ToString("N");
                studio.ChangePreferences(preferences => preferences with { AuthorId = id });
            }

            var name = studio.Preferences.AuthorName.Trim();
            return new Author(id, name.Length == 0 ? "Me" : name[..Math.Min(name.Length, Author.LongestName)], AuthorColors[Math.Abs(id[0] + id[^1]) % AuthorColors.Length]);
        }
    }

    /// <summary>Returns for how many projects the file can't be read. Nothing is tracked in those until it can.</summary>
    public async Task<int> OpenAsync(IEnumerable<Project> projects)
    {
        foreach (var project in projects.ToArray())
        {
            if (await store.LoadAsync(project.Id, studio.Closing) is { } track)
            {
                _tracks[project.Id] = track;
            }
            else
            {
                _locked.Add(project.Id);
            }
        }

        return _locked.Count;
    }

    public Track Of(Project project) => _tracks.GetValueOrDefault(project.Id) ?? Track.Empty;

    /// <summary>Whether the file of a project can't be read, so that nothing can be changed.</summary>
    public bool IsLocked(Project project) => _locked.Contains(project.Id);

    /// <summary>How far a shot is, and whether it was approved but is different since.</summary>
    public (Progress Progress, bool HasChanged) Of(Project project, Scene scene, Shot shot)
    {
        // What it shows only matters for an approval, and takes a moment to find out.
        var name = new ShotName(scene.Id, shot.Id);
        var track = Of(project);
        return track.Of(name, track.Shots.GetValueOrDefault(name.ToString()) is { Progress: Progress.Approved } or { Standing: not null } ? PrintToShow(scene, shot) : string.Empty);
    }

    public (Progress Progress, bool HasChanged) Of(Project project, TrackedAsset asset) => Of(project).OfAsset(asset.Key, ShotUses.PrintOf(asset.Shown));

    /// <summary>The fingerprint of what a shot shows.</summary>
    public string PrintOf(Scene scene, Shot shot) => Look(scene, shot).Print;

    public IReadOnlyList<ShotUse> UsesOf(Scene scene, Shot shot) => Look(scene, shot).Uses;

    /// <summary>All shots of a project that use any version of an asset.</summary>
    public IReadOnlyList<AssetUse> UsesOf(Project project, string asset) => project.Scenes
        .SelectMany(scene => scene.Shots.SelectMany(shot => UsesOf(scene, shot).Where(use => KeyOf(use.Picture) == asset).Take(1).Select(use => new AssetUse(scene, shot, use))))
        .ToArray();

    public string? KeyOf(PictureName picture) => studio.Desk.Find(picture) is { } image ? ShotUses.KeyOf(image) : null;

    /// <summary>All versions of an asset on any wall, from the oldest to the newest.</summary>
    public IReadOnlyList<GalleryImage> VersionsOf(string asset)
    {
        if (_images is null || _imagesOf != studio.WallEdition)
        {
            (_images, _imagesOf) = (studio.Walls.SelectMany(wall => wall.Images).ToLookup(ShotUses.KeyOf, StringComparer.Ordinal), studio.WallEdition);
        }

        return _images[asset].OrderBy(image => image.MadeAt).ToArray();
    }

    public TrackedAsset? FindAsset(Project project, string key)
    {
        var versions = VersionsOf(key);
        if (versions.Count == 0)
        {
            return null;
        }

        var used = PicturesOf(project);
        return new TrackedAsset(key, versions, versions.LastOrDefault(image => used.Contains(image.Id)) ?? versions[^1]);
    }

    /// <summary>Everything in the groups and scenes of a project.</summary>
    public IReadOnlyList<TrackedAsset> AssetsOf(Project project)
    {
        var used = PicturesOf(project);
        return project.Images.Concat(project.Scenes.SelectMany(ShotUses.In).Distinct().Select(studio.Desk.Find).OfType<GalleryImage>())
            .Select(ShotUses.KeyOf).Distinct()
            .Select(key => VersionsOf(key) is { Count: > 0 } versions ? new TrackedAsset(key, versions, versions.LastOrDefault(image => used.Contains(image.Id)) ?? versions[^1]) : null)
            .OfType<TrackedAsset>().ToArray();
    }

    /// <summary>What an asset is called: its own name, or that of the object it is in a scene, or else its prompt.</summary>
    public string NameOf(Project project, TrackedAsset asset) =>
        (asset.Shown.Name
            ?? project.Scenes.SelectMany(scene => scene.Pieces).FirstOrDefault(piece => piece.Picture is { } picture && KeyOf(picture) == asset.Key)?.Name
            ?? asset.Versions[0].Prompt).ReplaceLineEndings(" ");

    /// <summary>The project an image is tracked in: the open one if it is there, or else the first that has it.</summary>
    public Project? ProjectOf(GalleryImage image)
    {
        var key = ShotUses.KeyOf(image);
        var ids = VersionsOf(key).Select(version => version.Id).ToHashSet(StringComparer.Ordinal);
        var open = studio.Open as Project ?? (studio.Open as PictureGroup)?.Project;
        return studio.Book.Projects.Where(project => PicturesOf(project).Overlaps(ids)).OrderByDescending(project => project == open).ThenByDescending(project => project == studio.Book.Current).FirstOrDefault();
    }

    /// <summary>Gives a shot a status. With an approval, a version of what was approved is kept.</summary>
    /// <param name="project">The project of the shot.</param>
    /// <param name="scene">The scene.</param>
    /// <param name="shot">The shot.</param>
    /// <param name="progress">The status.</param>
    /// <param name="by">Who gives it.</param>
    /// <param name="seen">The fingerprint of what they were shown, so that they don't approve something else.</param>
    public async Task SetAsync(Project project, string scene, string shot, Progress progress, Author by, string? seen = null)
    {
        if (Find(project, scene, shot) is not var (now, open))
        {
            return;
        }

        // An agent may change the shot while the version is saved. That isn't what was approved.
        var print = PrintOf(now, open);
        if (progress == Progress.Approved && !by.IsAgent)
        {
            if (seen is not null && seen != print)
            {
                throw new TrackingException($"“{open.Name}” has just changed. Look at it again before you approve it.");
            }

            await KeepAsync(project, scene, shot, "Approved", by);
        }

        Put(project, Of(project).With(new ShotName(scene, shot), progress, by, DateTimeOffset.Now, print));
    }

    public void SetAsset(Project project, string asset, Progress progress, Author by)
    {
        if (FindAsset(project, asset) is { } found)
        {
            Put(project, Of(project).WithAsset(asset, progress, by, DateTimeOffset.Now, ShotUses.PrintOf(found.Shown)));
        }
    }

    /// <summary>Keeps a shot as it is now. If it is still like its last version, that is returned instead of a new one. Its picture can also wait until someone wants to see it.</summary>
    public async Task<(ShotVersion Version, bool IsNew)?> KeepAsync(Project project, string scene, string shot, string words, Author by, bool draws = true)
    {
        if (Find(project, scene, shot) is not var (now, open))
        {
            return null;
        }

        var name = new ShotName(scene, shot);
        var alone = ShotStill.Of(now, open);
        var print = PrintOf(now, open);
        if (Of(project).VersionsOf(name).LastOrDefault() is { } last && last.Print == print)
        {
            return (last, false);
        }

        RequireOpen(project);
        var id = Guid.NewGuid().ToString("N");
        try
        {
            await store.SaveVersionAsync(project.Id, id, alone, CancellationToken.None);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw new TrackingException($"The version couldn't be saved. {error.Message}");
        }

        var next = Of(project).Keep(name, id, print, words, by, DateTimeOffset.Now);
        Put(project, next);
        if (draws)
        {
            _ = DrawAsync(project, next.Versions[^1], alone);
        }

        return (next.Versions[^1], true);
    }

    /// <summary>What a version shows, or null when its file can't be read.</summary>
    public Task<Scene?> LoadAsync(Project project, ShotVersion version) => store.LoadVersionAsync(project.Id, version.Id, studio.Closing);

    /// <summary>Has a shot show an earlier version again. It is one step to undo when the scene is open.</summary>
    public async Task BringBackAsync(Project project, ShotVersion version)
    {
        if (await LoadAsync(project, version) is not { } alone)
        {
            throw new TrackingException("The file of this version is gone or damaged.");
        }

        if (Find(project, version.Scene, version.Shot) is null)
        {
            throw new TrackingException("The shot of this version isn't there any more.");
        }

        var hasRoom = true;
        ChangeScene(project, version.Scene, scene =>
        {
            var next = ShotStill.BringBack(scene, version.Shot, alone, () => Guid.NewGuid().ToString("N"));
            hasRoom = next is not null;
            return next ?? scene;
        });
        if (!hasRoom)
        {
            throw new TrackingException($"A scene can hold {Scene.MostPieces} objects, and this version needs more.");
        }

        if (studio.Desk.OpenShot?.Id == version.Shot && studio.Desk.Whole?.Id == version.Scene)
        {
            studio.Desk.LookThroughCamera();
        }
    }

    /// <summary>Changes a scene of a project with all its shots, also when it is the one that is open.</summary>
    public void ChangeScene(Project project, string scene, Func<Scene, Scene> change)
    {
        if (studio.Desk.Whole?.Id == scene)
        {
            studio.Desk.ChangeShots(change);
        }
        else if (project.Scenes.FirstOrDefault(other => other.Id == scene) is { } closed && change(closed) is { IsValid: true } next && next != closed)
        {
            studio.Book.ChangeScene(project, next);
            studio.Announce();
        }
    }

    /// <summary>Shows one version of an asset wherever the scenes of a project use another. Returns in how many places.</summary>
    public int UseVersion(Project project, GalleryImage image)
    {
        var key = ShotUses.KeyOf(image);
        var name = new PictureName(image.Wall.Id, image.Id);
        var count = 0;
        foreach (var scene in project.Scenes.ToArray())
        {
            var others = scene.Pieces.Where(piece => piece.Picture is { } picture && picture != name && KeyOf(picture) == key && (piece.Kind != PieceKind.Shape || image.Shape is not null)).ToArray();
            if (others.Length > 0)
            {
                count += others.Length;
                ChangeScene(project, scene.Id, now => others.Aggregate(now, (all, piece) => image.Guide is { } guide && piece.Block?.Key == guide.Asset
                    ? Guiding.Show(all, piece.Id, name, guide)
                    : all.With(other => other.Id == piece.Id, other => other with { Picture = name })));
            }

            if (ShotUses.ByLights(scene).Count(picture => picture != name && KeyOf(picture) == key) is > 0 and var lights)
            {
                count += lights;
                ChangeScene(project, scene.Id, now => ShotUses.WithLights(now, picture => KeyOf(picture) == key ? name : picture));
            }
        }

        return count;
    }

    /// <summary>The picture of a version. If there is none it is drawn, and this returns null when that isn't possible.</summary>
    public async Task<string?> PictureOfAsync(Project project, ShotVersion version)
    {
        var path = store.PictureOf(project.Id, version.Id);
        if (!File.Exists(path) && await LoadAsync(project, version) is { } alone)
        {
            await DrawAsync(project, version, alone);
        }

        return File.Exists(path) ? path : null;
    }

    /// <summary>A picture of a shot as it is now, or null when none can be made.</summary>
    public Task<Image?> DrawAsync(Project project, Scene scene, Shot shot, int? frame, int longEdge) => Stills is null
        ? Task.FromResult<Image?>(null)
        : Stills.MakeAsync(scene, new SceneSource(studio, () => project), shot, frame ?? Math.Min(shot.Poster, shot.Length - 1), longEdge, PictureSamples, () => true);

    /// <summary>Called for every frame. Shows what had to wait while the user was changing things.</summary>
    public void Advance(double delta)
    {
        _spent = TimeSpan.Zero;
        if (double.IsFinite(_quiet) && (_quiet -= delta) <= 0)
        {
            _quiet = double.PositiveInfinity;
            Changed?.Invoke();
        }
    }

    /// <summary>Called on a timer and at the end.</summary>
    public async Task SaveChangedAsync()
    {
        var changed = _changed.ToArray();
        _changed.Clear();
        foreach (var project in changed)
        {
            try
            {
                await store.SaveAsync(project, _tracks[project], CancellationToken.None);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                _changed.Add(project);
                studio.Say($"The statuses couldn't be saved. {error.Message}");
            }
        }
    }

    /// <summary>Moves what is tracked of a deleted project to the trash.</summary>
    public void Forget(Project project)
    {
        _changed.Remove(project.Id);
        _tracks.Remove(project.Id);
        var folder = store.FolderOf(project.Id);
        if (Directory.Exists(folder))
        {
            OS.MoveToTrash(folder);
        }
    }

    /// <summary>Runs something that may not be allowed or possible, and tells the user why.</summary>
    public async void Try(Func<Task> work)
    {
        try
        {
            await work();
        }
        catch (TrackingException error)
        {
            studio.Say(error.Message);
        }
        catch (OperationCanceledException)
        {
            // The app is closing.
        }
    }

    /// <inheritdoc cref="Try(Func{Task})"/>
    public void Try(Action work) => Try(() =>
    {
        work();
        return Task.CompletedTask;
    });

    /// <summary>The open notes about a shot, or about objects as it shows them.</summary>
    public int OpenNotes(Project project, ShotName shot) => Of(project).Notes.Values.Count(note => note.Resolved is null && note.Anchor.OfShot == shot);

    /// <summary>The open notes about any version of an asset.</summary>
    public int OpenNotes(Project project, TrackedAsset asset) =>
        Of(project).Notes.Values.Count(note => note.Resolved is null && asset.Versions.Any(version => version.Id == note.Anchor.OfImage));

    /// <summary>Whether what a note is about looks different now, or null when it is gone.</summary>
    public bool? HasChangedSince(Project project, Note note)
    {
        if (note.Anchor.OfImage is { } image)
        {
            var found = FindImage(image);
            return found is null ? null : note.Anchor.Print is { } before && before != ShotUses.PrintOf(found);
        }

        return note.Anchor.OfShot is { } name && Find(project, name.Scene, name.Shot) is var (scene, shot) ? note.Anchor.Print is { } print && print != PrintToShow(scene, shot) : null;
    }

    public GalleryImage? FindImage(string id) => studio.Walls.Select(wall => wall.Find(id)).FirstOrDefault(image => image is not null);

    /// <summary>Puts a changed track in the place of the one before.</summary>
    public void Put(Project project, Track track)
    {
        RequireOpen(project);
        _tracks[project.Id] = track;
        _changed.Add(project.Id);
        Changed?.Invoke();
    }

    /// <summary>A shot and its scene as they are now, also when the user works on them.</summary>
    public (Scene Scene, Shot Shot)? Find(Project project, string scene, string shot)
    {
        var now = studio.Desk.Whole is { } open && open.Id == scene ? open : project.Scenes.FirstOrDefault(other => other.Id == scene);
        return now?.FindShot(shot) is { } found ? (now, found) : null;
    }

    private void RequireOpen(Project project)
    {
        if (_locked.Contains(project.Id))
        {
            throw new TrackingException("What is tracked of this project can't be read, so it can't be changed. A later version of the app may have written it.");
        }
    }

    private HashSet<string> PicturesOf(Project project) => project.Groups.SelectMany(group => group.Members.Select(member => member.ImageId))
        .Concat(project.Scenes.SelectMany(ShotUses.In).Select(picture => picture.Image)).ToHashSet(StringComparer.Ordinal);

    /// <summary>Draws the picture of a version, or waits for it when that is under way.</summary>
    private async Task DrawAsync(Project project, ShotVersion version, Scene alone)
    {
        if (_drawing.TryGetValue(version.Id, out var underway))
        {
            await underway;
            return;
        }

        var drawing = SaveDrawnAsync(project, version, alone);
        _drawing[version.Id] = drawing;
        try
        {
            await drawing;
        }
        finally
        {
            _drawing.Remove(version.Id);
        }
    }

    private async Task SaveDrawnAsync(Project project, ShotVersion version, Scene alone)
    {
        try
        {
            using var picture = await DrawAsync(project, alone, alone.Shots[0], null, PictureEdge);
            if (picture is not null)
            {
                picture.Convert(Image.Format.Rgb8);
                await store.SavePictureAsync(project.Id, version.Id, await Task.Run(picture.SavePngToBuffer), CancellationToken.None);
                Changed?.Invoke();
            }
        }
        catch (Exception error) when (error is OperationCanceledException or IOException or UnauthorizedAccessException)
        {
            // It can be drawn again when someone wants to see it.
        }
    }

    /// <summary>
    /// The fingerprint for showing a status. With many approved shots all of them would take too long for one frame while
    /// something is dragged, so the rest keep the one they had until it is quiet.
    /// </summary>
    private string PrintToShow(Scene scene, Shot shot)
    {
        if (_spent > MostPerFrame && _seen.TryGetValue(new ShotName(scene.Id, shot.Id), out var before) && before.HasPrint)
        {
            _quiet = QuietTime;
            return before.Print;
        }

        var began = Stopwatch.GetTimestamp();
        var print = Look(scene, shot).Print;
        _spent += Stopwatch.GetElapsedTime(began);
        return print;
    }

    /// <summary>What is known about how a shot looks now. It is worked out again only after something in it changed.</summary>
    private Seen Look(Scene scene, Shot shot)
    {
        var name = new ShotName(scene.Id, shot.Id);
        var of = new Subject(scene.Pieces, scene.Look, scene.GroupLooks, scene.Rules, scene.Light, scene.Grade, scene.Frame, scene.FrameRate, shot);
        if (!_seen.TryGetValue(name, out var seen) || seen.Of != of)
        {
            _seen[name] = seen = new Seen(of, scene, shot);
        }

        return seen;
    }

    private sealed record Subject(
        IReadOnlyList<Piece> Pieces, Look Look, object GroupLooks, IReadOnlyList<LookRule> Rules, Lighting Light, Grading.Grade Grade, string Frame, int Rate, Shot Shot);

    private sealed class Seen(Subject of, Scene scene, Shot shot)
    {
        private readonly Lazy<string> _print = new(() => ShotStill.Print(scene, shot));
        private readonly Lazy<IReadOnlyList<ShotUse>> _uses = new(() => ShotUses.Of(scene, shot));

        public Subject Of { get; } = of;

        public string Print => _print.Value;

        public bool HasPrint => _print.IsValueCreated;

        public IReadOnlyList<ShotUse> Uses => _uses.Value;
    }
}
