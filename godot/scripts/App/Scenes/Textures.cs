using System.Security.Cryptography;
using Godot;
using Pixapillars.Library;
using Pixapillars.Scenes;

namespace Pixapillars.App;

/// <summary>
/// The images that materials made of nodes use. They are copies with a part of their fingerprint in their names, so the same image is
/// there once, and a material stays as it is when the original is changed or deleted.
/// </summary>
public sealed class Textures(string folder)
{
    /// <summary>Larger ones are shown smaller, since they take much memory. The file stays as it is.</summary>
    private const int Largest = 4096;
    private const long LargestFile = 200_000_000;

    public static IReadOnlyList<string> Extensions { get; } = [".png", ".jpg", ".jpeg", ".webp", ".exr", ".hdr", ".tga", ".bmp"];

    public static bool CanBe(string path) => Extensions.Contains(Path.GetExtension(path).ToLowerInvariant());

    public string PathOf(string file) => Path.Combine(folder, file);

    /// <summary>Keeps a copy of an image and returns its name there.</summary>
    /// <param name="path">The image.</param>
    /// <param name="called">What it was called before, when that is another name.</param>
    /// <exception cref="InvalidDataException">The file isn't an image that can be shown.</exception>
    public Task<string> AddAsync(string path, string? called = null) => Task.Run(async () =>
    {
        var extension = Path.GetExtension(path).ToLowerInvariant();
        if (!Extensions.Contains(extension) || new FileInfo(path) is not { Exists: true, Length: <= LargestFile and > 0 })
        {
            throw new InvalidDataException("This file can't be used. A texture is a PNG, JPG, WebP, EXR, HDR, TGA or BMP image.");
        }

        using var image = Image.LoadFromFile(path);
        if (image is null || image.IsEmpty())
        {
            throw new InvalidDataException("This image can't be read.");
        }

        await using var stream = File.OpenRead(path);
        var sum = Convert.ToHexString(await SHA256.HashDataAsync(stream).ConfigureAwait(false))[..12].ToLowerInvariant();
        var name = AssetExport.SafeName(Path.GetFileNameWithoutExtension(called ?? path));
        var file = $"{name[..Math.Min(name.Length, 80)]}-{sum}{extension}";
        if (!File.Exists(PathOf(file)))
        {
            Directory.CreateDirectory(folder);
            await AtomicFile.CopyAsync(path, PathOf(file), CancellationToken.None).ConfigureAwait(false);
        }

        return file;
    });

    /// <summary>Returns null when the file is gone or can't be read.</summary>
    public async Task<Texture2D?> ReadAsync(string file)
    {
        var image = await Task.Run(() =>
        {
            if (!Sound.IsFileName(file) || !File.Exists(PathOf(file)) || Image.LoadFromFile(PathOf(file)) is not { } read || read.IsEmpty())
            {
                return null;
            }

            if (Math.Max(read.GetWidth(), read.GetHeight()) is var edge && edge > Largest)
            {
                read.Resize(Math.Max(1, read.GetWidth() * Largest / edge), Math.Max(1, read.GetHeight() * Largest / edge), Image.Interpolation.Lanczos);
            }

            read.GenerateMipmaps();
            return read;
        });
        return image is null ? null : ImageTexture.CreateFromImage(image);
    }
}
