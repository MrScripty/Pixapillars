using System.Runtime.InteropServices;

namespace Pixapillars.Passes;

/// <summary>
/// Keeps pictures in a file until they are written, since a scene can have hundreds of lights, and the picture of each would take a
/// hundred megabytes of memory. The file is deleted at the end.
/// </summary>
/// <param name="path">Of a file only for this. One left behind by a crash is replaced.</param>
/// <param name="width">In pixels.</param>
/// <param name="height">In pixels.</param>
public sealed class PixelStore(string path, int width, int height) : IDisposable
{
    /// <summary>Red, green and blue.</summary>
    public const int Parts = 3;
    private readonly FileStream _file = new(path, FileMode.Create, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
    private int _count;

    /// <summary>Keeps a picture with three numbers for each pixel, as half floats. Returns its number.</summary>
    public int Add(float[] picture)
    {
        ArgumentOutOfRangeException.ThrowIfNotEqual(picture.Length, width * height * Parts);
        var row = new Half[width * Parts];
        var bytes = MemoryMarshal.AsBytes(row.AsSpan());
        for (var y = 0; y < height; y++)
        {
            for (var index = 0; index < row.Length; index++)
            {
                row[index] = (Half)picture[(y * row.Length) + index];
            }

            RandomAccess.Write(_file.SafeFileHandle, bytes, Place(_count, y));
        }

        return _count++;
    }

    /// <summary>Reads one row of a part of a picture. It can be called on several threads at once.</summary>
    public void Read(int picture, int part, int row, Span<float> into)
    {
        var values = new Half[width * Parts];
        var bytes = MemoryMarshal.AsBytes(values.AsSpan());
        for (var done = 0; done < bytes.Length;)
        {
            var read = RandomAccess.Read(_file.SafeFileHandle, bytes[done..], Place(picture, row) + done);
            done += read > 0 ? read : throw new EndOfStreamException("A picture of a light is missing.");
        }

        for (var x = 0; x < width; x++)
        {
            into[x] = (float)values[(x * Parts) + part];
        }
    }

    public void Dispose() => _file.Dispose();

    private long Place(int picture, int row) => ((((long)picture * height) + row) * width) * Parts * 2;
}
