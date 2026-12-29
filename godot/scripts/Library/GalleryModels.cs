using System.Text.Json.Serialization;
using Pixapillars.Generation;
using Pixapillars.Scenes;

namespace Pixapillars.Library;

/// <summary>The 3D model made from a picture, and how it was made.</summary>
public sealed record GalleryShape(
    string File,
    int Vertices,
    int Faces,
    long Bytes,
    uint Seed,
    string Model,
    ShapeSettings Settings,
    double Seconds,
    DateTimeOffset MadeAt);

/// <summary>How a decision model answered one question about a picture. The key names the exact question.</summary>
public sealed record PictureLabel(string Question, string Label, double Confidence);

/// <summary>That a picture was made by changing another one on its wall, and how.</summary>
public sealed record PictureChange(string Of, string Prompt)
{
    /// <summary>What <see cref="Versions.KeyOf"/> said of that image, so that it is still known when images between are deleted. Null for changes from before it was written down.</summary>
    public string? First { get; init; }
}

/// <summary>One stored picture and how it was made.</summary>
public sealed record GalleryImage(
    string Id,
    int Number,
    string File,
    int Width,
    int Height,
    uint Seed,
    string Model,
    GenerationSettings Settings,
    double Seconds,
    DateTimeOffset MadeAt)
{
    public bool Favorite { get; init; }

    /// <summary>What it is called, for one that came from a file.</summary>
    public string? Name { get; init; }

    /// <summary>Set when the picture is a changed version of another one.</summary>
    public PictureChange? Change { get; init; }

    /// <summary>Set when the picture was made for an asset of a scene.</summary>
    public PictureGuide? Guide { get; init; }

    /// <summary>The wall it is on. Set by the wall when the picture joins it.</summary>
    [JsonIgnore]
    public Wall Wall { get; init; } = null!;

    /// <summary>Added later, by its own line in the log.</summary>
    [JsonIgnore]
    public GalleryShape? Shape { get; init; }

    /// <summary>Added later, by their own lines in the log. One per question.</summary>
    [JsonIgnore]
    public IReadOnlyList<PictureLabel> Labels { get; init; } = [];

    [JsonIgnore]
    public double Aspect => (double)Width / Height;

    /// <summary>The words it was made with.</summary>
    [JsonIgnore]
    public string Prompt => Change?.Prompt ?? Wall.Prompt;

    public PictureLabel? Answer(string question) => Labels.FirstOrDefault(label => label.Question == question);

    /// <summary>The picture with new answers, which replace older ones to the same questions.</summary>
    public GalleryImage With(IReadOnlyList<PictureLabel> labels) => this with
    {
        Labels = Labels.Where(old => labels.All(label => label.Question != old.Question)).Concat(labels).ToArray(),
    };
}

/// <summary>All pictures made from one prompt and the changed versions of them, oldest first.</summary>
public sealed class Wall(string id, string prompt, DateTimeOffset createdAt) : IPictureSet
{
    private readonly List<GalleryImage> _images = [];
    private readonly Dictionary<string, GalleryImage> _byId = new(StringComparer.Ordinal);

    public string Id { get; } = id;

    public string Prompt { get; } = prompt;

    public string Title => Prompt;

    public DateTimeOffset CreatedAt { get; } = createdAt;

    public IReadOnlyList<GalleryImage> Images => _images;

    public DateTimeOffset LastUsedAt => _images.Count > 0 ? _images[^1].MadeAt : CreatedAt;

    public int NextNumber { get; private set; } = 1;

    /// <summary>Lines of the picture log that couldn't be read. They stay in the file.</summary>
    public int UnreadableEntries { get; internal set; }

    internal void Add(GalleryImage image)
    {
        image = image with { Wall = this };
        _images.Add(image);
        _byId[image.Id] = image;
        NextNumber = Math.Max(NextNumber, image.Number + 1);
    }

    /// <summary>Changes one picture. Returns whether it is still on the wall.</summary>
    internal bool Change(string imageId, Func<GalleryImage, GalleryImage> change)
    {
        var index = IndexOf(imageId);
        if (index < 0)
        {
            return false;
        }

        _byId[imageId] = _images[index] = change(_images[index]);
        return true;
    }

    internal bool Remove(string imageId)
    {
        var index = IndexOf(imageId);
        if (index < 0)
        {
            return false;
        }

        _images.RemoveAt(index);
        _byId.Remove(imageId);
        return true;
    }

    public GalleryImage? Find(string imageId) => _byId.GetValueOrDefault(imageId);

    private int IndexOf(string imageId) => _images.FindLastIndex(image => image.Id == imageId);
}
