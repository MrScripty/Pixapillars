using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Pixapillars.Library;

/// <summary>
/// Keeps walls on disk. Each wall is a folder with its prompt, its PNG and GLB
/// files and an append-only log, so saving picture 5,000 costs the same as
/// picture 1 and a crash can only lose the last line.
/// </summary>
public sealed partial class GalleryStore
{
    private const int SchemaVersion = 1;
    private const long MinimumFreeBytes = 512L * 1024 * 1024;
    private const string WallFile = "wall.json";
    private const string LogFile = "images.jsonl";
    private const string ImageFolder = "images";
    private const string ShapeFolder = "models";
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    private readonly SemaphoreSlim _writes = new(1, 1);

    public GalleryStore(string root)
    {
        WallsRoot = Path.Combine(root, "walls");
        ThumbnailRoot = Path.Combine(root, "thumbnails");
        Directory.CreateDirectory(WallsRoot);
        Directory.CreateDirectory(ThumbnailRoot);
    }

    private enum LogAction
    {
        Add,
        Favorite,
        Unfavorite,
        Remove,

        /// <summary>The picture has a 3D model, which replaces an earlier one.</summary>
        Shape,

        /// <summary>A decision model answered questions about the picture.</summary>
        Label,
    }

    public string WallsRoot { get; }

    public string ThumbnailRoot { get; }

    public string ImagePath(Wall wall, GalleryImage image) => Path.Combine(ImageDirectory(wall), image.File);

    public string WallDirectory(Wall wall) => Path.Combine(WallsRoot, wall.Id);

    public string ImageDirectory(Wall wall) => Path.Combine(WallDirectory(wall), ImageFolder);

    public string ShapePath(Wall wall, GalleryShape shape) => Path.Combine(WallDirectory(wall), ShapeFolder, shape.File);

    /// <summary>Thumbnails can always be made again from the picture.</summary>
    public string ThumbnailPath(Wall wall, GalleryImage image) =>
        Path.Combine(ThumbnailRoot, wall.Id, $"{image.Id}.webp");

    /// <summary>What the 3D model looks like on the wall. It can always be drawn again.</summary>
    public string PreviewPath(Wall wall, GalleryShape shape) =>
        Path.Combine(ThumbnailRoot, wall.Id, $"{Path.GetFileNameWithoutExtension(shape.File)}-3d.webp");

    /// <summary>Loads every readable wall, most recently used first.</summary>
    public async Task<(IReadOnlyList<Wall> Walls, int Unreadable)> LoadAsync(CancellationToken cancellationToken)
    {
        var walls = new List<Wall>();
        var unreadable = 0;
        foreach (var directory in Directory.EnumerateDirectories(WallsRoot))
        {
            var wall = await LoadWallAsync(directory, cancellationToken).ConfigureAwait(false);
            if (wall is null)
            {
                unreadable++;
            }
            else
            {
                walls.Add(wall);
            }
        }

        return (walls.OrderByDescending(wall => wall.LastUsedAt).ToArray(), unreadable);
    }

    public async Task<Wall> CreateWallAsync(string prompt, CancellationToken cancellationToken)
    {
        var createdAt = DateTimeOffset.Now;
        var id = $"{createdAt:yyyyMMdd-HHmmss}-{Slug(prompt)}-{Guid.NewGuid().ToString("N")[..6]}";
        var wall = new Wall(id, prompt, createdAt);
        Directory.CreateDirectory(ImageDirectory(wall));
        var document = new WallDocument(SchemaVersion, wall.Prompt, wall.CreatedAt);
        await AtomicFile.WriteAsync(
            Path.Combine(WallsRoot, id, WallFile),
            JsonSerializer.SerializeToUtf8Bytes(document, Json),
            cancellationToken).ConfigureAwait(false);
        return wall;
    }

    /// <summary>Writes the PNG, then records it. An image is only listed once its file is complete.</summary>
    public async Task AddAsync(Wall wall, GalleryImage image, ReadOnlyMemory<byte> png, CancellationToken cancellationToken)
    {
        RequireSpace(png.Length);
        await AtomicFile.WriteAsync(ImagePath(wall, image), png, cancellationToken).ConfigureAwait(false);
        await AppendAsync(wall, new LogEntry(LogAction.Add, image.Id) { Image = image }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Writes the GLB, then records it with its picture.</summary>
    public async Task AddShapeAsync(
        Wall wall, string imageId, GalleryShape shape, ReadOnlyMemory<byte> glb, CancellationToken cancellationToken)
    {
        RequireSpace(glb.Length);
        var path = ShapePath(wall, shape);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await AtomicFile.WriteAsync(path, glb, cancellationToken).ConfigureAwait(false);
        await AppendAsync(wall, new LogEntry(LogAction.Shape, imageId) { Shape = shape }, cancellationToken).ConfigureAwait(false);
    }

    public Task SetLabelsAsync(Wall wall, string imageId, IReadOnlyList<PictureLabel> labels, CancellationToken cancellationToken) =>
        AppendAsync(wall, new LogEntry(LogAction.Label, imageId) { Labels = labels }, cancellationToken);

    public Task SetFavoriteAsync(Wall wall, string imageId, bool favorite, CancellationToken cancellationToken) =>
        AppendAsync(wall, new LogEntry(favorite ? LogAction.Favorite : LogAction.Unfavorite, imageId), cancellationToken);

    /// <summary>Records that an image left the wall. The caller moves the file to the trash.</summary>
    public Task RemoveAsync(Wall wall, string imageId, CancellationToken cancellationToken) =>
        AppendAsync(wall, new LogEntry(LogAction.Remove, imageId), cancellationToken);

    private void RequireSpace(long bytes)
    {
        if (new DriveInfo(WallsRoot).AvailableFreeSpace < MinimumFreeBytes + bytes)
        {
            throw new IOException("The disk is almost full.");
        }
    }

    private async Task AppendAsync(Wall wall, LogEntry entry, CancellationToken cancellationToken)
    {
        await _writes.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var path = Path.Combine(WallsRoot, wall.Id, LogFile);
            await using var stream = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read);

            // A crash can leave half a line; start a new one so this entry stays readable.
            var startsMidLine = false;
            if (stream.Length > 0)
            {
                stream.Seek(-1, SeekOrigin.End);
                startsMidLine = stream.ReadByte() != '\n';
            }

            stream.Seek(0, SeekOrigin.End);
            var line = (startsMidLine ? "\n" : string.Empty) + JsonSerializer.Serialize(entry, Json) + "\n";
            await stream.WriteAsync(Encoding.UTF8.GetBytes(line), cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _writes.Release();
        }
    }

    private static async Task<Wall?> LoadWallAsync(string directory, CancellationToken cancellationToken)
    {
        WallDocument? document;
        try
        {
            var bytes = await File.ReadAllBytesAsync(Path.Combine(directory, WallFile), cancellationToken).ConfigureAwait(false);
            document = JsonSerializer.Deserialize<WallDocument>(bytes, Json);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }

        if (document is null || document.SchemaVersion != SchemaVersion || document.Prompt is null)
        {
            return null;
        }

        var wall = new Wall(Path.GetFileName(directory), document.Prompt, document.CreatedAt);
        var log = Path.Combine(directory, LogFile);
        if (!File.Exists(log))
        {
            return wall;
        }

        try
        {
            await foreach (var line in File.ReadLinesAsync(log, cancellationToken).ConfigureAwait(false))
            {
                if (!string.IsNullOrWhiteSpace(line) && !Apply(wall, line, directory))
                {
                    wall.UnreadableEntries++;
                }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return null;
        }

        return wall;
    }

    private static bool Apply(Wall wall, string line, string directory)
    {
        LogEntry? entry;
        try
        {
            entry = JsonSerializer.Deserialize<LogEntry>(line, Json);
        }
        catch (JsonException)
        {
            return false;
        }

        switch (entry)
        {
            case { Action: LogAction.Add, Image: { } image }:
                if (!IsUsable(image))
                {
                    return false;
                }

                // A file removed by hand simply isn't shown.
                if (File.Exists(Path.Combine(directory, ImageFolder, image.File)))
                {
                    wall.Add(image);
                }

                return true;
            case { Action: LogAction.Favorite or LogAction.Unfavorite, Id: { } id }:
                wall.Change(id, image => image with { Favorite = entry.Action == LogAction.Favorite });
                return true;
            case { Action: LogAction.Shape, Id: { } id, Shape: { } shape }:
                if (!IsUsable(shape))
                {
                    return false;
                }

                if (File.Exists(Path.Combine(directory, ShapeFolder, shape.File)))
                {
                    wall.Change(id, image => image with { Shape = shape });
                }

                return true;
            case { Action: LogAction.Label, Id: { } id, Labels: { } labels }:
                if (labels.Any(label => label is not { Question: not null, Label: not null, Confidence: >= 0 and <= 1 }))
                {
                    return false;
                }

                wall.Change(id, image => image.With(labels));
                return true;
            case { Action: LogAction.Remove, Id: { } id }:
                wall.Remove(id);
                return true;
            default:
                return false;
        }
    }

    /// <summary>The log is a file anyone can edit, so names from it must stay inside the wall's folder.</summary>
    private static bool IsUsable(GalleryImage image) =>
        image.Id is { Length: > 0 and <= 64 } id && id.All(char.IsAsciiLetterOrDigit)
        && IsPlainName(image.File)
        && image.Width > 0 && image.Height > 0 && image.Settings is not null && image.Model is not null
        && image.Change is null or { Of: not null, Prompt: not null }
        && image.Guide is null or { IsValid: true };

    private static bool IsUsable(GalleryShape shape) =>
        IsPlainName(shape.File) && shape.Vertices > 0 && shape.Faces > 0 && shape.Settings is not null && shape.Model is not null;

    private static bool IsPlainName(string? file) =>
        file is { Length: > 0 } && file == Path.GetFileName(file) && file is not ("." or "..");

    /// <summary>The prompt's first words as part of a file name.</summary>
    public static string Slug(string prompt)
    {
        var slug = NotSlug().Replace(prompt.ToLowerInvariant(), "-").Trim('-');
        slug = slug.Length > 32 ? slug[..32].Trim('-') : slug;
        return slug.Length == 0 ? "wall" : slug;
    }

    [GeneratedRegex("[^a-z0-9]+")]
    private static partial Regex NotSlug();

    private sealed record WallDocument(int SchemaVersion, string? Prompt, DateTimeOffset CreatedAt);

    private sealed record LogEntry(LogAction Action, string? Id)
    {
        public GalleryImage? Image { get; init; }

        public GalleryShape? Shape { get; init; }

        public IReadOnlyList<PictureLabel>? Labels { get; init; }
    }
}
