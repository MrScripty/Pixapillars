using System.Text.Json;
using System.Text.Json.Serialization;
using Pixapillars.Scenes;

namespace Pixapillars.Library;

/// <summary>Keeps each project in one small file, which is replaced as a whole whenever the project changes.</summary>
public sealed class ProjectStore
{
    public const int LongestName = 80;
    private const int SchemaVersion = 6;

    /// <summary>Written before assets could be painted, and otherwise the same.</summary>
    private const int VersionWithoutAssets = 5;

    /// <summary>Written before shots had a length and anything could move, and otherwise the same.</summary>
    private const int VersionWithoutTime = 4;

    /// <summary>Written before a brush could change what is cut out of an image, and otherwise the same.</summary>
    private const int VersionWithoutStrokes = 3;

    /// <summary>
    /// Written before there were kinds of lamps, look rules and shots with
    /// their own light. What is missing in such a scene has the meaning it had.
    /// </summary>
    private const int VersionWithSimpleScenes = 2;

    /// <summary>Written before there were scenes, and otherwise the same.</summary>
    private const int VersionWithoutScenes = 1;
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly string _root;
    private readonly SemaphoreSlim _writes = new(1, 1);

    public ProjectStore(string root)
    {
        _root = root;
        Directory.CreateDirectory(root);
    }

    public string PathOf(Project project) => Path.Combine(_root, $"{project.Id}.json");

    /// <summary>Loads every readable project, oldest first. Files that can't be read are counted and left alone.</summary>
    public async Task<(IReadOnlyList<Project> Projects, int Unreadable)> LoadAsync(
        IReadOnlyList<Wall> walls, CancellationToken cancellationToken)
    {
        var byId = walls.ToDictionary(wall => wall.Id, StringComparer.Ordinal);
        var projects = new List<Project>();
        var unreadable = 0;
        foreach (var path in Directory.EnumerateFiles(_root, "*.json"))
        {
            try
            {
                var bytes = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
                if (Read(Path.GetFileNameWithoutExtension(path), JsonSerializer.Deserialize<ProjectDocument>(bytes, Json), byId) is { } project)
                {
                    projects.Add(project);
                    continue;
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
            {
                // Counted below.
            }

            unreadable++;
        }

        return (projects.OrderBy(project => project.CreatedAt).ToArray(), unreadable);
    }

    /// <summary>Saves the project as it is now; changes made while this waits are saved by their own call.</summary>
    public async Task SaveAsync(Project project, CancellationToken cancellationToken)
    {
        var content = JsonSerializer.SerializeToUtf8Bytes(
            new ProjectDocument(
                SchemaVersion,
                project.Name,
                project.CreatedAt,
                project.Groups.Select(group => new GroupDocument(
                    group.Id,
                    group.Name,
                    group.Members.Select(member => new MemberDocument(member.WallId, member.ImageId)).ToArray())).ToArray(),
                project.Scenes,
                project.Looks),
            Json);
        await _writes.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await AtomicFile.WriteAsync(PathOf(project), content, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _writes.Release();
        }
    }

    private static Project? Read(string id, ProjectDocument? document, Dictionary<string, Wall> walls)
    {
        if (document is not { SchemaVersion: SchemaVersion or VersionWithoutAssets or VersionWithoutTime or VersionWithoutStrokes or VersionWithSimpleScenes or VersionWithoutScenes, Name.Length: > 0, Groups: { } groups }
            || groups.Any(group => group is not { Id.Length: > 0, Name.Length: > 0, Images: not null }
                || group.Images.Any(member => member is not { Wall: not null, Image: not null }))
            || groups.DistinctBy(group => group.Id).Count() != groups.Count
            || (document.SchemaVersion == VersionWithoutScenes) == (document is { Scenes: not null, Looks: not null })
            || document.Scenes?.Any(scene => scene is not { IsValid: true }) == true
            || document.Looks?.Any(look => look is not { Id.Length: > 0, Name.Length: > 0, Look.IsValid: true }) == true)
        {
            return null;
        }

        var project = new Project(id, document.Name, document.CreatedAt);
        foreach (var saved in groups)
        {
            var group = project.AddGroup(saved.Id!, saved.Name!);
            foreach (var member in saved.Images!)
            {
                group.Add(member.Wall!, member.Image!, walls.GetValueOrDefault(member.Wall!));
            }
        }

        foreach (var scene in document.Scenes ?? [])
        {
            project.Keep(scene);
        }

        project.Looks = document.Looks ?? [];
        return project;
    }

    private sealed record ProjectDocument(
        int SchemaVersion,
        string? Name,
        DateTimeOffset CreatedAt,
        IReadOnlyList<GroupDocument>? Groups,
        IReadOnlyList<Scene>? Scenes,
        IReadOnlyList<SavedLook>? Looks);

    private sealed record GroupDocument(string? Id, string? Name, IReadOnlyList<MemberDocument>? Images);

    private sealed record MemberDocument(string? Wall, string? Image);
}
