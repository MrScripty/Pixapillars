using Pixapillars.Generation;
using Pixapillars.Grading;
using Pixapillars.Library;
using Pixapillars.Pumas;
using Pixapillars.Reading;
using Pixapillars.Scenes;
using Pixapillars.Shading;
using Pixapillars.Tracking;

namespace Pixapillars.App;

/// <summary>What is being made right now.</summary>
public sealed record ActiveRun(IPictureSet Set, RunPlan Plan)
{
    public int Made { get; init; }

    public int Skipped { get; init; }

    public uint Seed { get; init; }

    /// <summary>The image that is being changed or turned into a 3D model, or null while a new one is being made.</summary>
    public GalleryImage? Source { get; init; }

    /// <summary>How far the 3D model is, or null while an image is being made.</summary>
    public ShapeProgress? Shape { get; init; }

    public DateTimeOffset StartedAt { get; init; }

    public double? EstimatedSeconds { get; init; }

    /// <summary>Why nothing is being made at the moment, while the run waits for Pumas.</summary>
    public string? WaitingFor { get; init; }

    public DateTimeOffset WaitingUntil { get; init; }

    public bool Stopping { get; init; }

    /// <summary>What the run counts, for one and for many.</summary>
    public (string One, string Many) Noun => Plan.Shapes is null ? ("image", "images") : ("3D model", "3D models");
}

/// <summary>
/// The app's state and everything a user can do. Views read from here, call
/// its methods and redraw on its events; all of it runs on the main thread.
/// </summary>
public sealed class Studio : IRunSink, IDisposable
{
    private readonly PreferencesStore _preferencesStore;
    private readonly CancellationTokenSource _closing = new();
    private readonly DurationEstimator _estimator = new();
    private readonly List<Wall> _walls = [];
    private readonly HashSet<string> _leaving = new(StringComparer.Ordinal);
    private CancellationTokenSource? _stopRun;
    private Task _run = Task.CompletedTask;
    private Task _connection = Task.CompletedTask;
    private bool _preferencesChanged;

    public Studio(AppPaths paths)
    {
        Store = new GalleryStore(paths.Gallery);
        Thumbnails = new Thumbnails(Store);
        Models = new ModelChoices(this);
        Sorting = new Sorting(this, new VectorStore(Path.Combine(paths.Gallery, "vectors")));
        Selection = new Selection(this);
        Book = new ProjectBook(this, new ProjectStore(paths.Projects), paths.Exports);
        Desk = new SceneDesk(this);
        Tracker = new Tracker(this, new TrackStore(paths.Tracking));
        Grader = new Grader(CrispenClient.Find(), _closing.Token);
        (Renders, Exports) = (paths.Renders, paths.Exports);
        Surrounds = new Surrounds(paths.Surrounds);
        Textures = new Textures(paths.Textures);
        Materials = new MaterialShelf(paths.Materials);
        ShotFiles = new ShotFiles(paths);
        Imports = new Imports(this);
        Usd = new UsdDesk(this, paths.Usd);
        MaterialFiles = new MaterialFiles(this);
        Agents = new AgentDesk(this, paths.Root);
        _preferencesStore = new PreferencesStore(paths.Preferences);
        (Preferences, PreferencesWereSetAside) = _preferencesStore.Load();
        Pumas.Changed += () =>
        {
            AdoptModels();
            Announce();
        };
    }

    /// <summary>Anything but the open images changed.</summary>
    public event Action? Changed;

    /// <summary>Something else was opened, or its images changed.</summary>
    public event Action? WallChanged;

    /// <summary>Something the user should know, in a short sentence.</summary>
    public event Action<string>? Notice;

    /// <summary>Another number after each change of any wall.</summary>
    public int WallEdition { get; private set; }

    public PumasConnection Pumas { get; } = new();

    /// <summary>Which model does each job.</summary>
    public ModelChoices Models { get; }

    /// <summary>Which of the open images are shown, and what models read from them.</summary>
    public Sorting Sorting { get; }

    /// <summary>The images picked to do something with.</summary>
    public Selection Selection { get; }

    /// <summary>The user's projects and their groups.</summary>
    public ProjectBook Book { get; }

    /// <summary>The scene that is open to work on.</summary>
    public SceneDesk Desk { get; }

    /// <summary>How far the work on shots and assets is.</summary>
    public Tracker Tracker { get; }

    /// <summary>The color tables of the grades in view.</summary>
    public Grader Grader { get; }

    /// <summary>Does what agents ask for, when the user lets them in.</summary>
    public AgentDesk Agents { get; }

    /// <summary>The folder for finished pictures of scenes.</summary>
    public string Renders { get; }

    /// <summary>Where copies for other programs go.</summary>
    public string Exports { get; }

    /// <summary>Opens USD files as scenes.</summary>
    public UsdDesk Usd { get; }

    /// <summary>Materials from and for other programs.</summary>
    public MaterialFiles MaterialFiles { get; }

    /// <summary>The panoramas that scenes can be lit with.</summary>
    public Surrounds Surrounds { get; }

    /// <summary>The images that materials made of nodes use.</summary>
    public Textures Textures { get; }

    /// <summary>Materials made of nodes that were kept to use again.</summary>
    public MaterialShelf Materials { get; }

    /// <summary>The pictures, videos and sounds of shots.</summary>
    public ShotFiles ShotFiles { get; }

    /// <summary>Brings in 3D models from elsewhere.</summary>
    public Imports Imports { get; }

    /// <summary>Cancelled when the app closes.</summary>
    public CancellationToken Closing => _closing.Token;

    public GalleryStore Store { get; }

    public Thumbnails Thumbnails { get; }

    public Preferences Preferences { get; private set; }

    public bool PreferencesWereSetAside { get; }

    /// <summary>Most recently used first.</summary>
    public IReadOnlyList<Wall> Walls => _walls;

    /// <summary>The wall, group or project whose images are shown.</summary>
    public IPictureSet? Open { get; private set; }

    public ActiveRun? Run { get; private set; }

    public ImageModel? Model { get; private set; }

    /// <summary>The settings for the next run, always valid for <see cref="Model"/>.</summary>
    public GenerationSettings? Settings { get; private set; }

    /// <summary>The loaded model that turns images into 3D models, or null.</summary>
    public ShapeModel? ShapeModel { get; private set; }

    /// <summary>The 3D settings for the next run, always valid for <see cref="ShapeModel"/>.</summary>
    public ShapeSettings? ShapeSettings { get; private set; }

    /// <summary>
    /// Why the last run ended early. It stays until something changes, for
    /// someone who comes back hours later.
    /// </summary>
    public string? RunProblem { get; private set; }

    /// <summary>Whether the next run works on images that are there instead of making new ones from the prompt.</summary>
    public bool UsesShown => Preferences.Making == MakeMode.Shapes ? Preferences.ShapesFromWall : Preferences.ChangesShown;

    /// <summary>
    /// The images such a run works through, in the order they are seen: the
    /// selected ones or else all shown, without those that have a 3D model
    /// when it makes 3D models.
    /// </summary>
    public IReadOnlyList<GalleryImage> Sources
    {
        get
        {
            var chosen = Selection.IsActive ? Selection.Images : Sorting.Shown.Reverse();
            return (Preferences.Making == MakeMode.Shapes ? chosen.Where(image => image.Shape is null) : chosen).ToArray();
        }
    }

    /// <summary>Why a run can't start now, or null when it can.</summary>
    public string? CannotStart
    {
        get
        {
            if (IsFinishing)
            {
                return "Wait until the work on the scene is done";
            }

            var makesShapes = Preferences.Making == MakeMode.Shapes;
            if ((makesShapes && UsesShown ? null : NotReady(ModelJob.Pictures)) is { } noImages)
            {
                return noImages;
            }

            if ((makesShapes ? NotReady(ModelJob.Shapes) : null) is { } noShapes)
            {
                return noShapes;
            }

            if (UsesShown && !makesShapes && Model is { Reference: null } model)
            {
                return $"{model.DisplayName} can only make new images, not change them";
            }

            if (UsesShown && Sources.Count == 0)
            {
                return Sorting.Shown.Count == 0 ? "There are no images here to work on"
                    : Selection.IsActive ? "Every selected image already has a 3D model"
                    : "Every image shown already has a 3D model";
            }

            if (makesShapes && UsesShown)
            {
                return null;
            }

            var prompt = RunPrompt;
            return prompt.Length == 0
                ? UsesShown ? "Describe the change to start" : "Write a prompt to start"
                : Model?.MaxPromptCharacters is { } limit && prompt.Length > limit
                    ? $"The prompt is {prompt.Length - limit:N0} characters too long"
                    : null;
        }
    }

    /// <summary>What the next run is told: the prompt, or how to change the images.</summary>
    private string RunPrompt => (Preferences.Making == MakeMode.Pictures && UsesShown ? Preferences.ChangePrompt : Preferences.Prompt).Trim();

    /// <summary>Whether models work on something of a scene, such as finishing its rendered pictures.</summary>
    public bool IsFinishing { get; private set; }

    /// <summary>Why work that isn't a run can't start now, or null when it can.</summary>
    public string? CannotWork => IsFinishing ? "Wait until the work on the scene is done" : Run is not null ? "Wait until the current run ends, or stop it" : null;

    /// <summary>Why no 3D model can be made of a chosen image now, or null when one can.</summary>
    public string? CannotMakeShape => CannotWork is { } busy ? busy
        : Models.LoadingFor == ModelJob.Shapes ? Models.Loading
        : Models.Missing(ModelJob.Shapes);

    public async Task OpenAsync()
    {
        var (walls, unreadable) = await Store.LoadAsync(_closing.Token);
        _walls.AddRange(walls);
        unreadable += await Book.OpenAsync(walls);
        unreadable += await Tracker.OpenAsync(Book.Projects);
        Open = _walls.FirstOrDefault(wall => wall.Prompt == Preferences.Prompt.Trim()) ?? _walls.FirstOrDefault();
        if (PreferencesWereSetAside)
        {
            Say("Your saved settings couldn't be read, so the defaults are used. The old file was kept.");
        }
        else if (unreadable + _walls.Count(wall => wall.UnreadableEntries > 0) is > 0 and var damaged)
        {
            Say($"{Ui.Words.Count(damaged, "wall or project", "walls or projects")} couldn't be read completely. Nothing was deleted.");
        }

        AnnounceWall();
        _connection = Pumas.RunAsync(Preferences.PumasAddress, _closing.Token);
        Agents.Start();
    }

    /// <summary>Stops the current image and the connection. Finished images are already saved.</summary>
    public async Task CloseAsync()
    {
        Agents.Dispose();
        _stopRun?.Cancel();
        _closing.Cancel();
        await Task.WhenAny(Task.WhenAll(_run, _connection, Sorting.CloseAsync()), Task.Delay(TimeSpan.FromSeconds(3)));
        await Book.SaveChangedAsync();
        await Tracker.SaveChangedAsync();
        await SavePreferencesAsync();
    }

    public void Dispose()
    {
        Grader.Dispose();
        Thumbnails.Dispose();
        Pumas.Dispose();
        _closing.Dispose();
    }

    public void ChangePreferences(Func<Preferences, Preferences> change)
    {
        var next = change(Preferences);
        if (next == Preferences)
        {
            return;
        }

        var before = Preferences;
        Preferences = next;
        _preferencesChanged = true;
        RunProblem = null;
        AdoptModels();
        Agents.Follow();
        if (before.SearchModelId != next.SearchModelId)
        {
            Sorting.ForgetSearch();
        }

        if (before.SearchModelId != next.SearchModelId || before.Questions != next.Questions)
        {
            AnnounceWall();
        }
        else
        {
            Announce();
        }
    }

    /// <summary>Tells the user something, in a short sentence.</summary>
    public void Say(string message) => Notice?.Invoke(message);

    /// <summary>Has every view show the current state.</summary>
    public void Announce() => Changed?.Invoke();

    /// <summary>Works out which of the open images to show, then has every view show them.</summary>
    public void AnnounceWall()
    {
        WallEdition++;
        Sorting.Rearrange();
        Changed?.Invoke();
        WallChanged?.Invoke();
    }

    /// <summary>Called on a timer so typing doesn't write a file per key.</summary>
    public async Task SavePreferencesAsync()
    {
        if (!_preferencesChanged)
        {
            return;
        }

        _preferencesChanged = false;
        try
        {
            await _preferencesStore.SaveAsync(Preferences);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Say($"Your settings couldn't be saved. {error.Message}");
        }
    }

    public void ChangeSettings(Func<GenerationSettings, GenerationSettings> change)
    {
        if (Model is null || Settings is null)
        {
            return;
        }

        var next = change(Settings).FitTo(Model);
        if (next == Settings)
        {
            // The typed value was adjusted back to the current one; the fields must show that.
            Announce();
            return;
        }

        var modelId = Model.ModelId;
        ChangePreferences(preferences => preferences with
        {
            SettingsByModel = new Dictionary<string, GenerationSettings>(preferences.SettingsByModel) { [modelId] = next },
        });
    }

    public void ResetSettings()
    {
        if (Model is { } model)
        {
            ChangeSettings(_ => GenerationSettings.DefaultsFor(model));
        }
    }

    public void ChangeShapeSettings(Func<ShapeSettings, ShapeSettings> change)
    {
        if (ShapeModel is { } model && ShapeSettings is { } settings)
        {
            var next = change(settings).FitTo(model);
            ChangePreferences(preferences => preferences with
            {
                ShapeSettingsByModel = new Dictionary<string, ShapeSettings>(preferences.ShapeSettingsByModel) { [model.ModelId] = next },
            });
        }
    }

    public void Show(IPictureSet set)
    {
        SetOpen(set);
        if (set is Wall wall)
        {
            ChangePreferences(preferences => preferences with { Prompt = wall.Prompt });
        }

        AnnounceWall();
    }

    /// <summary>Shows something else when a deleted group or project, or one of its groups, is open.</summary>
    public void Leave(IPictureSet deleted)
    {
        if (Open == deleted || (Open is PictureGroup group && group.Project == deleted))
        {
            SetOpen(deleted is PictureGroup { Project: var project } ? project : _walls.FirstOrDefault());
        }

        AnnounceWall();
    }

    /// <summary>Clears the prompt and the wall for something new.</summary>
    public void StartFresh()
    {
        SetOpen(null);
        ChangePreferences(preferences => preferences with { Prompt = string.Empty, ShapesFromWall = false, ChangesShown = false });
        AnnounceWall();
    }

    /// <summary>Copies how an image, and its 3D model if it has one, was made into the panel, counting up from its seed.</summary>
    public void Reuse(GalleryImage image)
    {
        ChangePreferences(preferences => preferences with
        {
            Prompt = image.Wall.Prompt,
            ChangePrompt = image.Change?.Prompt ?? preferences.ChangePrompt,
            ChangesShown = image.Change is not null,
            SeedMode = SeedMode.Sequence,
            FirstSeed = image.Seed,
            Making = image.Shape is null ? MakeMode.Pictures : MakeMode.Shapes,
            ShapesFromWall = false,
        });
        ChangeSettings(_ => image.Settings);
        if (image.Shape is { } shape)
        {
            ChangeShapeSettings(_ => shape.Settings);
        }

        Say("Prompt, settings and seed copied to the panel.");
    }

    public void Start()
    {
        if (Run is not null || CannotStart is not null)
        {
            return;
        }

        var makesShapes = Preferences.Making == MakeMode.Shapes;
        _run = RunAsync(new RunPlan(
            makesShapes && UsesShown
                ? null
                : new PicturePlan(Model!, RunPrompt, Settings!, Preferences.SeedMode, Preferences.FirstSeed),
            makesShapes ? new ShapePlan(ShapeModel!, ShapeSettings!) : null)
        {
            Limit = UsesShown ? null : Preferences.Limit,
            Sources = UsesShown ? Ids(Sources) : null,
        }, UsesShown ? Open : null);
    }

    /// <summary>
    /// Turns open images into 3D models, which replace the ones they have.
    /// Loads the model for it first if needed.
    /// </summary>
    public async Task MakeShapesAsync(IReadOnlyList<GalleryImage> images)
    {
        if (CannotMakeShape is not null || images.Count == 0 || Open is not { } set)
        {
            return;
        }

        try
        {
            await Models.EnsureAsync<ShapeModel>(ModelJob.Shapes, Closing);
        }
        catch (PumasException error)
        {
            Say(error.Message);
            return;
        }
        catch (OperationCanceledException)
        {
            // The app is closing.
            return;
        }

        // Loading takes a moment, and something else may have been started in it.
        if (CannotMakeShape is null)
        {
            _run = RunAsync(new RunPlan(null, new ShapePlan(ShapeModel!, ShapeSettings!)) { Sources = Ids(images) }, set);
        }
    }

    /// <summary>
    /// Has the image model finish rendered pictures and saves the results
    /// beside them. Loads the model first if needed.
    /// </summary>
    /// <param name="renders">The rendered pictures.</param>
    /// <param name="finish">What to tell the model.</param>
    /// <param name="versions">How many to make of each.</param>
    /// <param name="starting">Called before each, with how many are done and the name of the model or what is being waited for.</param>
    /// <param name="made">Called with each result, and the picture it was made from.</param>
    /// <param name="cancellationToken">Ends it early. What is made by then stays.</param>
    /// <returns>What went wrong, or null.</returns>
    public async Task<string?> FinishAsync(
        IReadOnlyList<string> renders, Scenes.Finish finish, int versions, Action<int, string> starting, Action<string, string> made, CancellationToken cancellationToken)
    {
        return await WorkAsync(async () =>
        {
            var model = await Models.EnsureAsync<ImageModel>(ModelJob.Pictures, cancellationToken);
            if (model.Reference is not { } limits)
            {
                return $"{model.DisplayName} can only make new images. Choose a model that can change images, such as FLUX.3, in the Create panel";
            }

            if (model.MaxPromptCharacters is { } most && finish.Prompt.Length > most)
            {
                return $"The description is {finish.Prompt.Length - most:N0} characters too long for {model.DisplayName}";
            }

            var plan = new PicturePlan(model, finish.Prompt, Settings ?? GenerationSettings.DefaultsFor(model), SeedMode.Random, 0);
            var seeds = new SeedPlan(SeedMode.Random, 0, model.Seed);
            var count = 0;
            var maker = new PictureMaker(Pumas, new Patience((_, _) => starting(count, "Waiting for Pumas")));
            foreach (var render in renders)
            {
                if (await Pictures.ReadAsync(render, limits.Edge, limits, cancellationToken) is not { } reference)
                {
                    return "The rendered image can't be read";
                }

                for (var version = 0; version < versions; version++, count++)
                {
                    var result = await maker.MakeAsync(plan, seeds.Next(), new PictureSource(reference), _ => starting(count, model.DisplayName), cancellationToken);
                    if (result?.Outcome is not PictureResult picture)
                    {
                        return (result?.Outcome as PumasFailure)?.Message.TrimEnd('.') ?? "The rendered image can't be read";
                    }

                    var target = FreeVersion(render);
                    await File.WriteAllBytesAsync(target, picture.Png, CancellationToken.None);
                    made(target, render);
                }
            }

            return null;
        });
    }

    /// <summary>
    /// Does work with models that isn't a run. There is one such work or one
    /// run at a time, since they share the graphics card.
    /// </summary>
    /// <param name="work">Returns what went wrong, or null.</param>
    /// <returns>The same, also for what the work threw. A cancelled work has no problem.</returns>
    public async Task<string?> WorkAsync(Func<Task<string?>> work)
    {
        if (CannotWork is { } busy)
        {
            return busy;
        }

        IsFinishing = true;
        Announce();
        try
        {
            return await work();
        }
        catch (PumasException error)
        {
            return error.Message.TrimEnd('.');
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return $"The result couldn't be saved. {error.Message.TrimEnd('.')}";
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        finally
        {
            IsFinishing = false;
            Announce();
        }
    }

    /// <summary>Saves a changed version of an image beside it, and in the same groups of a set.</summary>
    public async Task<GalleryImage> AddVersionAsync(
        GalleryImage source, PictureResult result, string model, GenerationSettings settings, string words, TimeSpan duration, IPictureSet? set)
    {
        var image = await AddPictureAsync(source.Wall, result, model, settings, new PictureChange(source.Id, words) { First = Versions.KeyOf(source) }, duration, CancellationToken.None, source.Guide);
        if (set is not null)
        {
            await Book.JoinAsync(set, source.Id, image);
        }

        AnnounceWall();
        return image;
    }

    /// <summary>Saves a picture that was made for an asset of a scene, on the wall of its words.</summary>
    public async Task<GalleryImage> AddAssetAsync(
        string words, PictureResult result, string model, GenerationSettings settings, PictureGuide guide, TimeSpan duration)
    {
        var image = await AddPictureAsync(await WallOfAsync(words), result, model, settings, null, duration, CancellationToken.None, guide);
        AnnounceWall();
        return image;
    }

    /// <summary>Saves the 3D model of an image, which replaces the one it has.</summary>
    public async Task AddShapeAsync(
        GalleryImage image, ShapeResult result, ShapeModel model, ShapeSettings settings, TimeSpan duration, CancellationToken cancellationToken)
    {
        var wall = image.Wall;
        var glb = settings.Textured ? result.Glb : await Task.Run(() => WithoutTextures(result.Glb), cancellationToken);
        var shape = new GalleryShape(
            $"{image.Number:D5}-{result.Seed}-{Guid.NewGuid().ToString("N")[..6]}.glb",
            result.Vertices,
            result.Faces,
            glb.Length,
            result.Seed,
            model.DisplayName,
            settings,
            Math.Round(duration.TotalSeconds, 2),
            DateTimeOffset.Now);
        await Store.AddShapeAsync(wall, image.Id, shape, glb, cancellationToken);
        _estimator.Record(model.ModelId, settings, duration.TotalSeconds);
        var replaced = wall.Find(image.Id)?.Shape;
        wall.Change(image.Id, latest => latest with { Shape = shape });
        if (replaced is not null)
        {
            await TrashLeftoverAsync(Store.ShapePath(wall, replaced));
            Thumbnails.Forget(wall, replaced);
        }

        AnnounceWall();
    }

    private async Task<GalleryImage> AddPictureAsync(
        Wall wall, PictureResult result, string model, GenerationSettings settings, PictureChange? change, TimeSpan duration, CancellationToken cancellationToken,
        PictureGuide? guide = null)
    {
        var number = wall.NextNumber;
        var image = new GalleryImage(
            Guid.NewGuid().ToString("N"),
            number,
            $"{number:D5}-{result.Seed}.png",
            result.Width,
            result.Height,
            result.Seed,
            model,
            settings,
            Math.Round(duration.TotalSeconds, 2),
            DateTimeOffset.Now)
        {
            Change = change,
            Guide = guide,
        };
        await Store.AddAsync(wall, image, result.Png, cancellationToken);
        await Thumbnails.PrepareAsync(wall, image, result.Png);
        wall.Add(image);
        image = wall.Find(image.Id)!;
        Sorting.Added(image);
        return image;
    }

    private static string FreeVersion(string render)
    {
        for (var number = 1; ; number++)
        {
            var path = Path.Combine(Path.GetDirectoryName(render)!, $"{Path.GetFileNameWithoutExtension(render)}-finished-{number}.png");
            if (!File.Exists(path))
            {
                return path;
            }
        }
    }

    /// <summary>The newest wall with this prompt, or a new one, which isn't opened.</summary>
    public async Task<Wall> WallOfAsync(string prompt)
    {
        var wall = _walls.FirstOrDefault(item => item.Prompt == prompt);
        if (wall is null)
        {
            wall = await Store.CreateWallAsync(prompt, _closing.Token);
            _walls.Insert(0, wall);
        }

        return wall;
    }

    public void Stop()
    {
        if (Run is { Stopping: false } run)
        {
            Run = run with { Stopping = true };
            _stopRun?.Cancel();
            Announce();
        }
    }

    public async Task SetFavoriteAsync(IReadOnlyList<GalleryImage> images, bool favorite)
    {
        try
        {
            foreach (var image in images.Where(image => image.Wall.Find(image.Id) is { } current && current.Favorite != favorite))
            {
                await Store.SetFavoriteAsync(image.Wall, image.Id, favorite, CancellationToken.None);
                image.Wall.Change(image.Id, latest => latest with { Favorite = favorite });
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Say($"The favorite couldn't be saved. {error.Message}");
        }

        AnnounceWall();
    }

    /// <summary>
    /// What the Delete key does: takes images out of the open group or project,
    /// or moves them to the trash when a wall is open.
    /// </summary>
    public Task RemoveAsync(IReadOnlyList<GalleryImage> images) =>
        ProjectBook.Within(Open) is { Count: > 0 } groups ? Book.TakeOutAsync(groups, images) : TrashAsync(images);

    /// <summary>Moves the images' files to the desktop's trash and takes them off their walls and out of every group.</summary>
    public async Task TrashAsync(IReadOnlyList<GalleryImage> images)
    {
        // Asking the desktop takes a moment for each file, so another request can come in between.
        var leaving = images.Where(image => _leaving.Add(image.Id)).ToArray();
        var trashed = new List<GalleryImage>();
        foreach (var image in leaving)
        {
            var path = Store.ImagePath(image.Wall, image);
            if (!await Task.Run(() => TryTrash(path)))
            {
                Say("An image couldn't be moved to the trash.");
                break;
            }

            if (image.Wall.Find(image.Id)?.Shape is { } shape)
            {
                await TrashLeftoverAsync(Store.ShapePath(image.Wall, shape));
            }

            trashed.Add(image);
            try
            {
                image.Wall.Remove(image.Id);
                await Store.RemoveAsync(image.Wall, image.Id, CancellationToken.None);
                Thumbnails.Forget(image.Wall, image);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // The file is gone, so the image won't be listed next time either.
                Godot.GD.PushWarning($"Couldn't record a removal: {error.Message}");
            }

            AnnounceWall();
        }

        _leaving.ExceptWith(leaving.Select(image => image.Id));
        await Book.RemoveAsync(Book.Groups.ToArray(), trashed);
        AnnounceWall();
        if (trashed.Count > 0)
        {
            Say(trashed.Count == 1 ? "Moved to the trash." : $"{trashed.Count:N0} images moved to the trash.");
        }
    }

    void IRunSink.PictureStarted(uint seed, GenerationSettings settings, string? source)
    {
        var plan = Run!.Plan.Pictures!;
        Run = Run with
        {
            Seed = seed,
            // If the source was trashed before another attempt, its wall is still where the new version goes.
            Source = source is null ? null : FindImage(source) ?? Run.Source,
            Shape = null,
            StartedAt = DateTimeOffset.Now,
            EstimatedSeconds = _estimator.Estimate(EstimateKey(plan, source), settings),
            WaitingFor = null,
        };
        Announce();
    }

    async Task<string> IRunSink.SavePictureAsync(
        PictureResult result, GenerationSettings settings, string? source, TimeSpan duration, CancellationToken cancellationToken)
    {
        // A changed version stays with the image it was made from, even if that one was removed in the meantime.
        var wall = Run!.Source?.Wall ?? (Wall)Run.Set;
        var plan = Run.Plan.Pictures!;
        var change = source is null ? null : new PictureChange(source, plan.Prompt) { First = wall.Find(source) is { } from ? Versions.KeyOf(from) : null };
        var image = await AddPictureAsync(wall, result, plan.Model.DisplayName, settings, change, duration, cancellationToken);
        _estimator.Record(EstimateKey(plan, source), settings, duration.TotalSeconds);
        if (source is not null)
        {
            await Book.JoinAsync(Run!.Set, source, image);
        }

        Run = Run! with { Made = Run.Made + (Run.Plan.Shapes is null ? 1 : 0), Source = null };
        AnnounceWall();
        return image.Id;
    }

    async Task<byte[]?> IRunSink.ReadPictureAsync(string pictureId, PictureLimits limits, CancellationToken cancellationToken) =>
        FindImage(pictureId) is { } image
            ? await Pictures.ReadAsync(Store.ImagePath(image.Wall, image), limits.Edge, limits, cancellationToken)
            : null;

    void IRunSink.ShapeStarted(string pictureId)
    {
        var plan = Run!.Plan.Shapes!;
        Run = Run with
        {
            Source = FindImage(pictureId),
            Shape = ShapeProgress.None,
            StartedAt = DateTimeOffset.Now,
            EstimatedSeconds = _estimator.Estimate(plan.Model.ModelId, plan.Settings),
            WaitingFor = null,
        };
        AnnounceWall();
    }

    void IRunSink.ShapeAdvanced(JobProgress progress)
    {
        // Reports are posted, so the last ones can arrive after the run is over.
        if (Run is { Shape: { } shape } run)
        {
            Run = run with { Shape = shape.Advance(progress) };
            Announce();
        }
    }

    async Task IRunSink.SaveShapeAsync(string pictureId, ShapeResult result, TimeSpan duration, CancellationToken cancellationToken)
    {
        var plan = Run!.Plan.Shapes!;
        if (FindImage(pictureId) is not { } image)
        {
            // The image went to the trash in the meantime, and its 3D model would have no place.
            return;
        }

        await AddShapeAsync(image, result, plan.Model, plan.Settings, duration, cancellationToken);
        Run = Run! with { Made = Run.Made + 1, Source = null, Shape = null };
        AnnounceWall();
    }

    void IRunSink.Skipped(string problem)
    {
        Run = Run! with { Skipped = Run.Skipped + 1, Source = null, Shape = null };
        Say($"One {Run.Noun.One} was skipped. {problem}");
        AnnounceWall();
    }

    void IRunSink.Waiting(PumasFailure failure, TimeSpan delay)
    {
        Run = Run! with
        {
            WaitingFor = failure.Kind == FailureKind.Unreachable ? "No answer yet"
                : failure.ModelIsGone ? "The model is restarting"
                : "Pumas is busy",
            WaitingUntil = DateTimeOffset.Now + delay,
        };
        Announce();
    }

    private static byte[] WithoutTextures(byte[] glb)
    {
        try
        {
            return Glb.WithoutTextures(glb);
        }
        catch (InvalidDataException error)
        {
            throw new IOException(error.Message, error);
        }
    }

    /// <summary>Returns whether the file is gone, also when it already was.</summary>
    private static bool TryTrash(string path) => !File.Exists(path) || Godot.OS.MoveToTrash(path) == Godot.Error.Ok;

    /// <summary>For a file that no longer belongs to anything shown; when it can't be moved it only takes up space.</summary>
    private static async Task TrashLeftoverAsync(string path)
    {
        if (!await Task.Run(() => TryTrash(path)))
        {
            Godot.GD.PushWarning($"Couldn't move a 3D model to the trash: {path}");
        }
    }

    private static string[] Ids(IEnumerable<GalleryImage> images) => images.Select(image => image.Id).ToArray();

    /// <summary>Changing an image takes longer than making one, so the two are timed separately.</summary>
    private static string EstimateKey(PicturePlan plan, string? source) =>
        source is null ? plan.Model.ModelId : $"{plan.Model.ModelId} change";

    private GalleryImage? FindImage(string imageId) =>
        _walls.Select(wall => wall.Find(imageId)).FirstOrDefault(image => image is not null);

    private void SetOpen(IPictureSet? set)
    {
        if (Open != set)
        {
            Open = set;
            Selection.Clear();
        }
    }

    private string? NotReady(ModelJob job) =>
        Models.LoadingFor == job ? Models.Loading
        : Models.Missing(job) ?? (Models.Current(job) is null ? $"Load {Models.ToLoad(job)!.DisplayName} to start" : null);

    /// <summary>Works through images of the given wall, group or project, or makes new ones on the wall of their prompt.</summary>
    private async Task RunAsync(RunPlan plan, IPictureSet? set)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(_closing.Token);
        _stopRun = stop;
        RunProblem = null;
        try
        {
            if (set is null)
            {
                var prompt = plan.Pictures!.Prompt;
                var wall = Open is Wall open && open.Prompt == prompt ? open : await WallOfAsync(prompt);
                _walls.Remove(wall);
                _walls.Insert(0, wall);
                SetOpen(wall);
                set = wall;
            }

            Run = new ActiveRun(set, plan) { StartedAt = DateTimeOffset.Now };
            var noun = Run.Noun;
            AnnounceWall();
            var summary = await new GenerationRun(Pumas, this).RunAsync(plan, stop.Token);
            Run = null;
            if (!_closing.IsCancellationRequested)
            {
                Report(summary, noun);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Say($"The wall couldn't be created. {error.Message}");
        }
        catch (OperationCanceledException)
        {
            // Stopped before the first image.
        }
        finally
        {
            Run = null;
            _stopRun = null;
            if (!_closing.IsCancellationRequested)
            {
                AnnounceWall();
            }
        }
    }

    private void Report(RunSummary summary, (string One, string Many) noun)
    {
        var made = Ui.Words.Count(summary.Made, noun.One, noun.Many);
        if (summary.End == RunEnd.Failed)
        {
            RunProblem = $"Stopped after {made}. {summary.Problem}";
            return;
        }

        Say(summary.End switch
        {
            RunEnd.Finished => $"Done. {made} made.",
            _ => $"Stopped after {made}.",
        });
    }

    /// <summary>Takes up the chosen models and the settings last used with them.</summary>
    private void AdoptModels()
    {
        // Without a model the last settings stay on screen, for example while Pumas restarts.
        Model = Models.Current(ModelJob.Pictures) as ImageModel;
        if (Model is { } model)
        {
            Settings = Preferences.SettingsByModel.TryGetValue(model.ModelId, out var saved) && saved is not null
                ? saved.FitTo(model)
                : GenerationSettings.DefaultsFor(model);
        }

        ShapeModel = Models.Current(ModelJob.Shapes) as ShapeModel;
        if (ShapeModel is { } shapeModel)
        {
            ShapeSettings = Preferences.ShapeSettingsByModel.TryGetValue(shapeModel.ModelId, out var saved) && saved is not null
                ? saved.FitTo(shapeModel)
                : ShapeSettings.DefaultsFor(shapeModel);
        }
    }
}
