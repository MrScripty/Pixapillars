using System.Text.Json;
using System.Text.Json.Serialization;
using Pixapillars.Library;
using Pixapillars.Scenes;

namespace Pixapillars.Tracking;

/// <summary>
/// Keeps what is tracked of each project in a folder: one file that is
/// replaced as a whole, and a scene and a picture for each version of a shot,
/// which never change.
/// </summary>
public sealed class TrackStore(string root)
{
    private const int SchemaVersion = 1;
    private const string TrackFile = "track.json";
    private const string VersionFolder = "versions";
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly SemaphoreSlim _writes = new(1, 1);

    public string FolderOf(string project) => Path.Combine(root, project);

    /// <summary>The picture of a version. It can be drawn again from its scene.</summary>
    public string PictureOf(string project, string version) => Path.Combine(FolderOf(project), VersionFolder, $"{version}.png");

    /// <summary>
    /// Reads what is tracked of a project. Null means that there is a file but
    /// it can't be read, for example because it is from a later version of the
    /// app. It must not be written then.
    /// </summary>
    public async Task<Track?> LoadAsync(string project, CancellationToken cancellationToken)
    {
        var path = Path.Combine(FolderOf(project), TrackFile);
        try
        {
            if (!File.Exists(path))
            {
                return Track.Empty;
            }

            var bytes = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
            return JsonSerializer.Deserialize<Document>(bytes, Json) is { SchemaVersion: SchemaVersion, Track: { IsValid: true } track } ? track : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    public Task SaveAsync(string project, Track track, CancellationToken cancellationToken) =>
        WriteAsync(Path.Combine(FolderOf(project), TrackFile), JsonSerializer.SerializeToUtf8Bytes(new Document(SchemaVersion, track), Json), cancellationToken);

    /// <summary>Writes what a version shows. It belongs in the track only after that.</summary>
    public Task SaveVersionAsync(string project, string version, Scene alone, CancellationToken cancellationToken) =>
        WriteAsync(SceneOf(project, version), JsonSerializer.SerializeToUtf8Bytes(alone, ShotStill.Json), cancellationToken);

    /// <summary>What a version shows, or null when its file is gone or damaged.</summary>
    public async Task<Scene?> LoadVersionAsync(string project, string version, CancellationToken cancellationToken)
    {
        try
        {
            var bytes = await File.ReadAllBytesAsync(SceneOf(project, version), cancellationToken).ConfigureAwait(false);
            return JsonSerializer.Deserialize<Scene>(bytes, ShotStill.Json) is { IsValid: true, Shots.Count: 1 } alone ? alone : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    public Task SavePictureAsync(string project, string version, ReadOnlyMemory<byte> png, CancellationToken cancellationToken) =>
        WriteAsync(PictureOf(project, version), png, cancellationToken);

    private string SceneOf(string project, string version) => Path.Combine(FolderOf(project), VersionFolder, $"{version}.json");

    private async Task WriteAsync(string path, ReadOnlyMemory<byte> content, CancellationToken cancellationToken)
    {
        await _writes.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await AtomicFile.WriteAsync(path, content, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _writes.Release();
        }
    }

    private sealed record Document(int SchemaVersion, Track? Track);
}
