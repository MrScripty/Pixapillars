using Pixapillars.Scenes;

namespace Pixapillars.Library;

/// <summary>Pictures that are shown and worked on together: a wall, a group or a whole project.</summary>
public interface IPictureSet
{
    string Title { get; }

    /// <summary>In the order they joined; the last one is the first one seen.</summary>
    IReadOnlyList<GalleryImage> Images { get; }

    GalleryImage? Find(string imageId);
}

/// <summary>
/// Pictures chosen for one purpose, from any wall. It only names them: the
/// picture, its 3D model and its labels stay with the wall it was made on.
/// </summary>
public sealed class PictureGroup(string id, string name, Project project) : IPictureSet
{
    private readonly List<Member> _members = [];
    private readonly HashSet<string> _ids = new(StringComparer.Ordinal);

    public string Id { get; } = id;

    public string Name { get; internal set; } = name;

    public Project Project { get; } = project;

    public string Title => $"{Project.Name} / {Name}";

    public IReadOnlyList<GalleryImage> Images => _members.Select(member => member.Wall?.Find(member.ImageId)).OfType<GalleryImage>().ToArray();

    /// <summary>
    /// Every member, also those whose wall couldn't be read this time, so that
    /// saving the group never loses them.
    /// </summary>
    internal IEnumerable<(string WallId, string ImageId)> Members => _members.Select(member => (member.WallId, member.ImageId));

    public GalleryImage? Find(string imageId) => _members.Find(member => member.ImageId == imageId)?.Wall?.Find(imageId);

    public bool Contains(string imageId) => _ids.Contains(imageId);

    /// <summary>Returns whether the picture wasn't in the group yet.</summary>
    internal bool Add(string wallId, string imageId, Wall? wall)
    {
        if (!_ids.Add(imageId))
        {
            return false;
        }

        _members.Add(new Member(wallId, imageId, wall));
        return true;
    }

    internal bool Remove(string imageId) => _ids.Remove(imageId) && _members.RemoveAll(member => member.ImageId == imageId) > 0;

    private sealed record Member(string WallId, string ImageId, Wall? Wall);
}

/// <summary>
/// Groups that belong together, and the scenes and looks made with them.
/// Opened, it shows the pictures of all groups.
/// </summary>
public sealed class Project(string id, string name, DateTimeOffset createdAt) : IPictureSet
{
    private readonly List<PictureGroup> _groups = [];
    private readonly List<Scene> _scenes = [];

    public string Id { get; } = id;

    public string Name { get; internal set; } = name;

    public DateTimeOffset CreatedAt { get; } = createdAt;

    public IReadOnlyList<PictureGroup> Groups => _groups;

    public IReadOnlyList<Scene> Scenes => _scenes;

    public IReadOnlyList<SavedLook> Looks { get; internal set; } = [];

    public string Title => Name;

    public IReadOnlyList<GalleryImage> Images => _groups.SelectMany(group => group.Images).DistinctBy(image => image.Id).ToArray();

    public GalleryImage? Find(string imageId) => _groups.Select(group => group.Find(imageId)).FirstOrDefault(image => image is not null);

    internal PictureGroup AddGroup(string id, string name)
    {
        var group = new PictureGroup(id, name, this);
        _groups.Add(group);
        return group;
    }

    internal void RemoveGroup(PictureGroup group) => _groups.Remove(group);

    /// <summary>Adds the scene, or puts it in the place of its earlier version.</summary>
    internal void Keep(Scene scene)
    {
        var index = _scenes.FindIndex(other => other.Id == scene.Id);
        if (index < 0)
        {
            _scenes.Add(scene);
        }
        else
        {
            _scenes[index] = scene;
        }
    }

    internal bool RemoveScene(string id) => _scenes.RemoveAll(scene => scene.Id == id) > 0;
}
