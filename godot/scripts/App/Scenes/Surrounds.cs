using System.Runtime.InteropServices;
using Godot;
using Pixapillars.Library;
using Pixapillars.Scenes;

namespace Pixapillars.App;

/// <summary>A panorama to light a scene with, and where its brightest light is.</summary>
public sealed record SurroundAsset(Texture2D Texture, float BrightTurn, float BrightHeight);

/// <summary>
/// The panoramas the user added. They are copies, so a scene stays as it is
/// when the original is moved or deleted.
/// </summary>
public sealed class Surrounds(string folder)
{
    /// <summary>Wider ones are made smaller. More shows only in a sharp backdrop, and takes much memory.</summary>
    private const int Widest = 4096;
    private const long LargestFile = 400_000_000;

    /// <summary>What can be read, for the window that asks for a file.</summary>
    public static IReadOnlyList<string> Extensions { get; } = [".hdr", ".exr", ".png", ".jpg", ".jpeg", ".webp"];

    public static bool CanBe(string path) => Extensions.Contains(Path.GetExtension(path).ToLowerInvariant());

    public string PathOf(string file) => Path.Combine(folder, file);

    public IReadOnlyList<string> List() => Directory.Exists(folder)
        ? Directory.EnumerateFiles(folder).Where(CanBe).Select(path => Path.GetFileName(path)).Where(Sound.IsFileName).Order(StringComparer.CurrentCultureIgnoreCase).ToArray()
        : [];

    /// <summary>The name of a copy that has the same content as a file, or null when there is none.</summary>
    public Task<string?> FindAsync(string path) => Task.Run(() =>
    {
        var length = new FileInfo(path).Length;
        var same = List().Where(file => new FileInfo(PathOf(file)).Length == length).ToArray();
        return same.Length == 0 ? null : same.FirstOrDefault(file => File.ReadAllBytes(PathOf(file)).AsSpan().SequenceEqual(File.ReadAllBytes(path)));
    });

    /// <summary>Keeps a copy of a file and returns its name there.</summary>
    /// <param name="path">The file.</param>
    /// <param name="stretches">Whether an image of other proportions is stretched all around, as USD does, and not refused.</param>
    /// <exception cref="InvalidDataException">The file isn't a panorama.</exception>
    public Task<string> AddAsync(string path, bool stretches = false) => Task.Run(() =>
    {
        if (!CanBe(path) || new FileInfo(path) is not { Exists: true, Length: <= LargestFile and > 0 })
        {
            throw new InvalidDataException("This file can't be used. A panorama is an HDR, EXR, PNG, JPG or WebP file.");
        }

        using var image = Image.LoadFromFile(path);
        if (image is null || image.IsEmpty())
        {
            throw new InvalidDataException("This file can't be read.");
        }

        var isOne = Panorama.IsOne(image.GetWidth(), image.GetHeight());
        if (!isOne && !stretches)
        {
            throw new InvalidDataException($"A panorama is twice as wide as high. This image has {image.GetWidth()} × {image.GetHeight()} pixels.");
        }

        Directory.CreateDirectory(folder);
        var isMade = !isOne || image.GetWidth() > Widest;
        var target = Free(AssetExport.SafeName(Path.GetFileNameWithoutExtension(path)), isMade ? ".exr" : Path.GetExtension(path).ToLowerInvariant());
        if (isMade)
        {
            // Another size of a photo needs its light as numbers too, not as they are stored for screens.
            var isPhoto = image.GetFormat() is Image.Format.Rgb8 or Image.Format.Rgba8;
            image.Convert(Image.Format.Rgbaf);
            if (isPhoto)
            {
                // The engine only does this for whole numbers, which are too coarse for it.
                var pixels = MemoryMarshal.Cast<byte, float>(image.GetData()).ToArray();
                for (var at = 0; at < pixels.Length; at++)
                {
                    pixels[at] = at % 4 == 3 ? 1 : pixels[at] <= 0.04045f ? pixels[at] / 12.92f : MathF.Pow((pixels[at] + 0.055f) / 1.055f, 2.4f);
                }

                image.SetData(image.GetWidth(), image.GetHeight(), false, Image.Format.Rgbaf, MemoryMarshal.AsBytes(pixels.AsSpan()).ToArray());
            }

            // Even, and not smaller than it is in either direction.
            var width = Math.Clamp(Math.Max(image.GetWidth(), image.GetHeight() * 2) / 2 * 2, 2, Widest);
            image.Resize(width, width / 2, Image.Interpolation.Lanczos);
            image.Convert(Image.Format.Rgbh);
            File.WriteAllBytes(target, image.SaveExrToBuffer());
        }
        else
        {
            File.Copy(path, target);
        }

        return Path.GetFileName(target);
    });

    /// <summary>Returns null when the file is gone or can't be read.</summary>
    public async Task<SurroundAsset?> ReadAsync(string file)
    {
        var path = PathOf(file);
        var read = await Task.Run<(Image Image, float Turn, float Height)?>(() =>
        {
            if (!Sound.IsFileName(file) || !File.Exists(path) || Image.LoadFromFile(path) is not { } image || image.IsEmpty())
            {
                return null;
            }

            const int Columns = 128;
            using var small = (Image)image.Duplicate();
            small.Convert(Image.Format.Rgbaf);
            while (small.GetWidth() >= Columns * 2)
            {
                small.ShrinkX2();
            }

            var pixels = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, float>(small.GetData());
            var brightness = new float[small.GetWidth() * small.GetHeight()];
            for (var at = 0; at < brightness.Length; at++)
            {
                brightness[at] = (pixels[at * 4] * 0.21f) + (pixels[(at * 4) + 1] * 0.72f) + (pixels[(at * 4) + 2] * 0.07f);
            }

            var (turn, height) = Panorama.Brightest(brightness, small.GetWidth());
            return (image, turn, height);
        });
        if (read is not { } panorama)
        {
            return null;
        }

        using (panorama.Image)
        {
            return new SurroundAsset(ImageTexture.CreateFromImage(panorama.Image), panorama.Turn, panorama.Height);
        }
    }

    private string Free(string name, string extension)
    {
        name = name.Length > 100 ? name[..100] : name;
        var target = PathOf(name + extension);
        for (var number = 2; File.Exists(target); number++)
        {
            target = PathOf($"{name} {number}{extension}");
        }

        return target;
    }
}
