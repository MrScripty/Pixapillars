using Godot;
using Pixapillars.Library;
using Pixapillars.Scenes;

namespace Pixapillars.App;

/// <summary>
/// Pictures, videos and sounds of shots. They are copies the user doesn't
/// see, so a scene stays as it is when the original is moved or deleted.
/// </summary>
public sealed class ShotFiles(AppPaths paths)
{
    /// <summary>Larger pictures are made smaller, which is still enough for a finished video.</summary>
    private const int LongestEdge = 4096;

    /// <summary>Videos are kept as pictures of at most this size, which play smoothly.</summary>
    private const int ClipEdge = 1920;

    /// <summary>How many pictures of a video are kept in memory.</summary>
    private const int MostFrames = 48;
    private const string FrameName = "%06d.jpg";
    private readonly Dictionary<string, Texture2D?> _pictures = new(StringComparer.Ordinal);
    private readonly Dictionary<string, SoundFile?> _sounds = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Texture2D?> _frames = new(StringComparer.Ordinal);
    private readonly Queue<string> _order = new();

    /// <summary>A sound was read and can be drawn and played now.</summary>
    public event Action? Arrived;

    public static IReadOnlyList<string> PictureExtensions { get; } = [".png", ".jpg", ".jpeg", ".webp"];

    public static IReadOnlyList<string> ClipExtensions { get; } = [".mp4", ".webm", ".mov", ".mkv", ".avi", ".m4v"];

    public static IReadOnlyList<string> SoundExtensions { get; } = [".wav", ".mp3", ".ogg", ".flac", ".m4a", ".opus", ".aac"];

    public static bool IsPicture(string path) => Is(path, PictureExtensions);

    public static bool IsClip(string path) => Is(path, ClipExtensions);

    public static bool IsSound(string path) => Is(path, SoundExtensions);

    /// <summary>Keeps a copy of a picture and returns its name.</summary>
    /// <exception cref="InvalidDataException">It can't be read.</exception>
    public Task<string> AddPictureAsync(string path) => Task.Run(() =>
    {
        using var image = Image.LoadFromFile(path);
        if (image is null || image.IsEmpty())
        {
            throw new InvalidDataException("This image can't be read");
        }

        var scale = Math.Min(1, LongestEdge / (float)Math.Max(image.GetWidth(), image.GetHeight()));
        if (scale < 1)
        {
            image.Resize(Math.Max(1, (int)(image.GetWidth() * scale)), Math.Max(1, (int)(image.GetHeight() * scale)), Image.Interpolation.Lanczos);
        }

        Directory.CreateDirectory(paths.Boards);
        var name = $"{Guid.NewGuid():N}.png";
        File.WriteAllBytes(Path.Combine(paths.Boards, name), image.SavePngToBuffer());
        return name;
    });

    /// <summary>Takes a video apart into pictures, and its sound if it has one.</summary>
    /// <exception cref="FfmpegException">It can't be read.</exception>
    public async Task<(ShotClip Clip, SoundFile? Sound, string? SoundName)> AddClipAsync(string path, CancellationToken cancellationToken)
    {
        // A name in the arguments could be taken for an option or an address.
        path = Path.GetFullPath(path);
        var name = Guid.NewGuid().ToString("N");
        var folder = Path.Combine(paths.Clips, name);
        Directory.CreateDirectory(folder);
        try
        {
            // The rate of the pictures is fixed, whatever that of the video was.
            const int Rate = 24;
            await Ffmpeg.RunAsync(
                [
                    "-hide_banner", "-loglevel", "error", "-nostdin", "-y", "-protocol_whitelist", "file", "-i", path, "-map", "0:v:0",
                    "-vf", $"fps={Rate},scale='min({ClipEdge},iw)':'min({ClipEdge},ih)':force_original_aspect_ratio=decrease", "-frames:v", $"{Shot.Longest}", "-q:v", "2",
                    Path.Combine(folder, FrameName),
                ],
                null,
                cancellationToken);
            var count = Directory.EnumerateFiles(folder, "*.jpg").Count();
            if (count == 0)
            {
                throw new FfmpegException("This video has no pictures");
            }

            string? sound = null;
            try
            {
                sound = await AddSoundAsync(path, cancellationToken);
            }
            catch (FfmpegException)
            {
                // Most videos made by models have no sound.
            }

            return (new ShotClip(name, count, Rate), sound is null ? null : await ReadSoundAsync(sound), sound);
        }
        catch
        {
            Directory.Delete(folder, recursive: true);
            throw;
        }
    }

    /// <summary>Keeps a sound as a WAV file, which every part of the app can read, and returns its name.</summary>
    /// <exception cref="FfmpegException">It can't be read.</exception>
    public async Task<string> AddSoundAsync(string path, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(paths.Sounds);
        var name = $"{Guid.NewGuid():N}.wav";
        var target = Path.Combine(paths.Sounds, name);
        var part = target + ".part";
        try
        {
            await Ffmpeg.RunAsync(
                ["-hide_banner", "-loglevel", "error", "-nostdin", "-y", "-protocol_whitelist", "file", "-i", Path.GetFullPath(path), "-map", "0:a:0", "-ac", "2", "-ar", "48000", "-c:a", "pcm_s16le", "-f", "wav", part],
                null,
                cancellationToken);
            File.Move(part, target);
            return name;
        }
        finally
        {
            File.Delete(part);
        }
    }

    public string PathOf(SoundClip sound) => Path.Combine(paths.Sounds, sound.File);

    /// <summary>The sound if it was read. Otherwise that begins now.</summary>
    public SoundFile? Sound(string file)
    {
        if (!_sounds.TryGetValue(file, out var sound))
        {
            _sounds[file] = null;
            _ = LoadAsync();
        }

        return sound;

        async Task LoadAsync()
        {
            if (await ReadSoundAsync(file) is { } read)
            {
                _sounds[file] = read;
                Arrived?.Invoke();
            }
        }
    }

    /// <summary>What a shot shows instead of its scene, or null when that can't be read.</summary>
    public Texture2D? PictureOf(Shot shot, int frame, int rate) => shot switch
    {
        { Shows: ShotContent.Picture, Picture: { } file } => Get(_pictures, file, Path.Combine(paths.Boards, file)),
        { Shows: ShotContent.Clip, Clip: { } clip } => Frame(clip, clip.At((frame + shot.ClipSkip) / (double)rate)),
        _ => null,
    };

    /// <summary>Lets go of everything that can be read again.</summary>
    public void Clear()
    {
        _pictures.Clear();
        _sounds.Clear();
        _frames.Clear();
        _order.Clear();
    }

    private static bool Is(string path, IReadOnlyList<string> extensions) => extensions.Contains(Path.GetExtension(path).ToLowerInvariant());

    private Texture2D? Frame(ShotClip clip, int index)
    {
        var key = $"{clip.Folder}/{index}";
        if (!_frames.ContainsKey(key))
        {
            _order.Enqueue(key);
            if (_order.Count > MostFrames)
            {
                _frames.Remove(_order.Dequeue());
            }
        }

        // The files are numbered from one.
        return Get(_frames, key, Path.Combine(paths.Clips, clip.Folder, $"{index + 1:000000}.jpg"));
    }

    private static Texture2D? Get(Dictionary<string, Texture2D?> all, string key, string path)
    {
        if (!all.TryGetValue(key, out var texture))
        {
            using var image = File.Exists(path) ? Image.LoadFromFile(path) : null;
            texture = image is null || image.IsEmpty() ? null : ImageTexture.CreateFromImage(image);
            all[key] = texture;
        }

        return texture;
    }

    private async Task<SoundFile?> ReadSoundAsync(string file)
    {
        try
        {
            var path = Path.Combine(paths.Sounds, file);
            var (peaks, seconds) = await Task.Run(() => Loudness.Read(File.ReadAllBytes(path)));
            return AudioStreamWav.LoadFromFile(path) is { } stream ? new SoundFile(stream, peaks, seconds) : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            GD.PushWarning($"A sound couldn't be read: {error.Message}");
            return null;
        }
    }
}

/// <summary>A sound to play and to draw.</summary>
public sealed record SoundFile(AudioStream Stream, float[] Peaks, double Seconds);
