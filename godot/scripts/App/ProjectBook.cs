using Pixapillars.Library;
using Pixapillars.Scenes;

namespace Pixapillars.App;

/// <summary>
/// The user's projects and what can be done with their groups. Runs on the
/// main thread like <see cref="Studio"/>, which owns it. A change shows at once
/// and the project's file is then replaced as a whole, so a save that failed
/// is made good by the next one.
/// </summary>
public sealed class ProjectBook(Studio studio, ProjectStore store, string exports)
{
    private readonly List<Project> _projects = [];
    private readonly HashSet<Project> _changed = [];
    private bool _isExporting;

    public IReadOnlyList<Project> Projects => _projects;

    /// <summary>The project of the group used last, which a new group most likely belongs to.</summary>
    public Project? Current { get; private set; }

    public IEnumerable<PictureGroup> Groups => _projects.SelectMany(project => project.Groups);

    public IEnumerable<PictureGroup> GroupsOf(GalleryImage image) => Groups.Where(group => group.Contains(image.Id));

    /// <summary>The groups an open set consists of; a wall has none.</summary>
    public static IReadOnlyList<PictureGroup> Within(IPictureSet? set) => set switch
    {
        PictureGroup group => [group],
        Project project => project.Groups,
        _ => [],
    };

    /// <summary>Why a set can't be deleted now, or null when it can.</summary>
    public string? CannotDelete(IPictureSet set) => studio.Run is { } run && Within(set).Concat<IPictureSet>([set]).Contains(run.Set)
        ? "Stop the run in it first"
        : null;

    /// <summary>Returns how many project files couldn't be read.</summary>
    public async Task<int> OpenAsync(IReadOnlyList<Wall> walls)
    {
        var (projects, unreadable) = await store.LoadAsync(walls, studio.Closing);
        _projects.AddRange(projects);
        Current = _projects.LastOrDefault();
        return unreadable;
    }

    /// <summary>Finds the project by its name or starts it.</summary>
    public async Task<Project> CreateProjectAsync(string name)
    {
        name = Tidy(name);
        if (_projects.FirstOrDefault(project => IsSame(project.Name, name)) is { } existing)
        {
            Current = existing;
            return existing;
        }

        var project = new Project(Guid.NewGuid().ToString("N"), name, DateTimeOffset.Now);
        _projects.Add(project);
        Current = project;
        await SaveAsync(project);
        return project;
    }

    /// <summary>Finds the group by its name or adds it.</summary>
    public async Task<PictureGroup> CreateGroupAsync(Project project, string name)
    {
        name = Tidy(name);
        Current = project;
        if (project.Groups.FirstOrDefault(group => IsSame(group.Name, name)) is { } existing)
        {
            return existing;
        }

        var group = project.AddGroup(Guid.NewGuid().ToString("N"), name);
        await SaveAsync(project);
        return group;
    }

    /// <summary>Renames a group or a project. Returns whether the name was free.</summary>
    public async Task<bool> RenameAsync(IPictureSet set, string name)
    {
        name = Tidy(name);
        switch (set)
        {
            case PictureGroup group when !group.Project.Groups.Any(other => other != group && IsSame(other.Name, name)):
                group.Name = name;
                await SaveAsync(group.Project);
                return true;
            case Project project when !_projects.Any(other => other != project && IsSame(other.Name, name)):
                project.Name = name;
                await SaveAsync(project);
                return true;
            default:
                return false;
        }
    }

    public async Task AddAsync(PictureGroup group, IReadOnlyList<GalleryImage> images)
    {
        Current = group.Project;

        // The last one to join is seen first, so this keeps the order they were seen in.
        var added = images.Reverse().Count(image => group.Add(image.Wall.Id, image.Id, image.Wall));
        if (added > 0)
        {
            await SaveAsync(group.Project);
        }

        studio.Say(added == 0 ? $"Already in {group.Name}." : $"Added {Ui.Words.Count(added, "image", "images")} to {group.Name}.");
    }

    /// <summary>A changed version joins the groups of the image it was made from, as far as they are part of the set.</summary>
    public async Task JoinAsync(IPictureSet set, string sourceId, GalleryImage image)
    {
        foreach (var group in Within(set).Where(group => group.Contains(sourceId)).ToArray())
        {
            group.Add(image.Wall.Id, image.Id, image.Wall);
            await SaveAsync(group.Project);
        }
    }

    /// <summary>Takes images out of these groups on the user's request. The images themselves stay on their walls.</summary>
    public async Task TakeOutAsync(IReadOnlyList<PictureGroup> groups, IReadOnlyList<GalleryImage> images)
    {
        await RemoveAsync(groups, images);
        var name = groups.Count == 1 ? groups[0].Name : groups[0].Project.Name;
        studio.Say($"Took {Ui.Words.Count(images.Count, "image", "images")} out of {name}. Nothing was deleted.");
    }

    /// <summary>Removes images from these groups without a word, for example because they were trashed.</summary>
    public async Task RemoveAsync(IReadOnlyList<PictureGroup> groups, IReadOnlyList<GalleryImage> images)
    {
        foreach (var project in Remove(groups, images))
        {
            await SaveAsync(project);
        }
    }

    public async Task DeleteAsync(IPictureSet set)
    {
        if (CannotDelete(set) is not null)
        {
            return;
        }

        switch (set)
        {
            case PictureGroup group:
                group.Project.RemoveGroup(group);
                await SaveAsync(group.Project);
                break;
            case Project project:
                var path = store.PathOf(project);
                if (File.Exists(path) && Godot.OS.MoveToTrash(path) != Godot.Error.Ok)
                {
                    studio.Say("The project couldn't be moved to the trash.");
                    return;
                }

                _projects.Remove(project);
                studio.Tracker.Forget(project);
                Current = _projects.LastOrDefault();
                break;
        }

        studio.Leave(set);
        studio.Say($"{(set is Project ? ((Project)set).Name : ((PictureGroup)set).Name)} was deleted. Its images are still on their walls.");
    }

    /// <summary>Starts a scene where the user is: in the open project, the one used last, or else a first one.</summary>
    public async Task<(Project Project, Scene Scene)> StartSceneAsync()
    {
        var project = await HomeAsync();
        return (project, await CreateSceneAsync(project, "Scene"));
    }

    /// <summary>The project where the user is: the open one, the one used last, or else a first one.</summary>
    public async Task<Project> HomeAsync() => studio.Open as Project ?? (studio.Open as PictureGroup)?.Project ?? Current ?? await CreateProjectAsync("My project");

    /// <summary>Starts a scene in the project. Its name gets a number if it is taken.</summary>
    /// <param name="project">Where it goes.</param>
    /// <param name="name">What it is called.</param>
    /// <param name="fill">Puts something into it.</param>
    /// <param name="before">What must be done before the project is saved with it.</param>
    public async Task<Scene> CreateSceneAsync(Project project, string name, Func<Scene, Scene>? fill = null, Func<Task>? before = null)
    {
        var scene = new Scene(Guid.NewGuid().ToString("N"), FreeName(project, name), DateTimeOffset.Now) { Light = Presets.Start };
        scene = fill?.Invoke(scene) ?? scene;
        if (before is not null)
        {
            await before();
        }

        if (!scene.IsValid)
        {
            // Saved with it, the project couldn't be read any more.
            throw new InvalidDataException("There is something in it that a scene can't have.");
        }

        project.Keep(scene);
        Current = project;
        await SaveAsync(project);
        return scene;
    }

    /// <summary>Copies a scene, for example to try another light without losing this one.</summary>
    public async Task<Scene> DuplicateSceneAsync(Project project, Scene scene)
    {
        var copy = scene with { Id = Guid.NewGuid().ToString("N"), Name = FreeName(project, scene.Name), CreatedAt = DateTimeOffset.Now };
        project.Keep(copy);
        await SaveAsync(project);
        return copy;
    }

    /// <summary>Returns whether the name was free.</summary>
    public async Task<bool> RenameSceneAsync(Project project, Scene scene, string name)
    {
        name = Tidy(name);
        if (project.Scenes.Any(other => other.Id != scene.Id && IsSame(other.Name, name)))
        {
            return false;
        }

        project.Keep(scene with { Name = name });
        await SaveAsync(project);
        return true;
    }

    public async Task DeleteSceneAsync(Project project, Scene scene)
    {
        if (project.RemoveScene(scene.Id))
        {
            await SaveAsync(project);
            studio.Say($"{scene.Name} was deleted. Its images and 3D models are still there.");
        }
    }

    /// <summary>Puts a changed scene in the place of the one before. It is saved with the next <see cref="SaveChangedAsync"/>.</summary>
    public void ChangeScene(Project project, Scene scene)
    {
        project.Keep(scene);
        _changed.Add(project);
    }

    public void ChangeLooks(Project project, IReadOnlyList<SavedLook> looks)
    {
        project.Looks = looks;
        _changed.Add(project);
    }

    /// <summary>Called on a timer and at the end, so that a drag doesn't write a file per step.</summary>
    public async Task SaveChangedAsync()
    {
        var changed = _changed.ToArray();
        _changed.Clear();
        foreach (var project in changed.Where(_projects.Contains))
        {
            await WriteAsync(project);
        }
    }

    /// <summary>Copies the files of a group or project into a plain folder and opens it.</summary>
    public async Task ExportAsync(IPictureSet set)
    {
        if (_isExporting || Within(set) is not { Count: > 0 } groups)
        {
            return;
        }

        _isExporting = true;
        studio.Say("Copying the files");
        try
        {
            var summary = await AssetExport.CopyAsync(studio.Store, groups, exports, studio.Closing, Imports.PackAsync);
            studio.Say(summary.Copied == 0
                ? "Every file was already in the folder."
                : $"{Ui.Words.Count(summary.Copied, "file", "files")} copied.");
            Godot.OS.ShellOpen(summary.Folder);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            studio.Say($"The files couldn't be copied. {error.Message}");
        }
        catch (OperationCanceledException)
        {
            // The app is closing. Exporting again copies the rest.
        }
        finally
        {
            _isExporting = false;
        }
    }

    private static string FreeName(Project project, string name)
    {
        name = Tidy(name);
        var free = name;
        for (var number = 2; project.Scenes.Any(scene => IsSame(scene.Name, free)); number++)
        {
            free = $"{name} {number}";
        }

        return free;
    }

    private static bool IsSame(string left, string right) => string.Equals(left, right, StringComparison.CurrentCultureIgnoreCase);

    private static string Tidy(string name)
    {
        name = name.Trim();
        return name.Length > ProjectStore.LongestName ? name[..ProjectStore.LongestName].Trim() : name;
    }

    /// <summary>Returns the projects that changed.</summary>
    private static Project[] Remove(IReadOnlyList<PictureGroup> groups, IReadOnlyList<GalleryImage> images) => groups
        .Where(group => images.Count(image => group.Remove(image.Id)) > 0)
        .Select(group => group.Project)
        .Distinct()
        .ToArray();

    private async Task SaveAsync(Project project)
    {
        studio.AnnounceWall();
        await WriteAsync(project);
    }

    private async Task WriteAsync(Project project)
    {
        try
        {
            await store.SaveAsync(project, CancellationToken.None);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            studio.Say($"The project couldn't be saved. {error.Message}");
        }
    }
}
