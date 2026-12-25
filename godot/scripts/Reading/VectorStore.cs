using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace Pixapillars.Reading;

/// <summary>
/// Keeps picture vectors, one append-only file per wall and model, because
/// vectors of different models can't be compared. They can always be computed
/// again from the pictures, so an unreadable file is simply started over.
/// </summary>
public sealed class VectorStore(string root)
{
    private const int HeaderLength = 12;
    private const int IdLength = 64;
    private const int MaxLength = 8192;
    private static readonly byte[] Magic = "PXVEC01\n"u8.ToArray();
    private readonly SemaphoreSlim _writes = new(1, 1);

    public async Task<Dictionary<string, float[]>> LoadAsync(string wallId, string modelId, CancellationToken cancellationToken)
    {
        var vectors = new Dictionary<string, float[]>(StringComparer.Ordinal);
        var path = PathOf(wallId, modelId);
        if (!File.Exists(path))
        {
            return vectors;
        }

        var bytes = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
        if (LengthOf(bytes) is not { } length)
        {
            File.Delete(path);
            return vectors;
        }

        var record = IdLength + (length * sizeof(float));
        for (var offset = HeaderLength; offset + record <= bytes.Length; offset += record)
        {
            var id = Encoding.ASCII.GetString(bytes, offset, IdLength).TrimEnd('\0');
            vectors[id] = MemoryMarshal.Cast<byte, float>(bytes.AsSpan(offset + IdLength, length * sizeof(float))).ToArray();
        }

        return vectors;
    }

    public async Task AddAsync(string wallId, string modelId, string pictureId, float[] vector, CancellationToken cancellationToken)
    {
        var record = new byte[IdLength + (vector.Length * sizeof(float))];
        Encoding.ASCII.GetBytes(pictureId, record.AsSpan(0, IdLength));
        MemoryMarshal.AsBytes(vector.AsSpan()).CopyTo(record.AsSpan(IdLength));
        await _writes.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var path = PathOf(wallId, modelId);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await using var stream = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read);
            var header = new byte[HeaderLength];
            var read = await stream.ReadAtLeastAsync(header, HeaderLength, throwOnEndOfStream: false, cancellationToken).ConfigureAwait(false);
            if (LengthOf(header.AsSpan(0, read)) != vector.Length)
            {
                Magic.CopyTo(header, 0);
                BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(Magic.Length), vector.Length);
                stream.SetLength(0);
                await stream.WriteAsync(header, cancellationToken).ConfigureAwait(false);
            }

            // A crash can leave part of a record; the next one takes its place.
            stream.Position = HeaderLength + ((stream.Length - HeaderLength) / record.Length * record.Length);
            await stream.WriteAsync(record, cancellationToken).ConfigureAwait(false);
            stream.SetLength(stream.Position);
        }
        finally
        {
            _writes.Release();
        }
    }

    private static int? LengthOf(ReadOnlySpan<byte> header) =>
        header.Length >= HeaderLength
        && header[..Magic.Length].SequenceEqual(Magic)
        && BinaryPrimitives.ReadInt32LittleEndian(header[Magic.Length..]) is > 0 and <= MaxLength and var length
            ? length
            : null;

    private string PathOf(string wallId, string modelId) => Path.Combine(
        root,
        wallId,
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(modelId)))[..16].ToLowerInvariant() + ".vec");
}

public static class Vectors
{
    /// <summary>Scales a vector to length one, so that a dot product is the similarity of two.</summary>
    public static float[] Normalize(float[] vector)
    {
        var length = MathF.Sqrt(Similarity(vector, vector));
        return length > 0 ? Array.ConvertAll(vector, value => value / length) : vector;
    }

    /// <summary>From -1 to 1 for normalized vectors; vectors of different lengths have nothing in common.</summary>
    public static float Similarity(float[] left, float[] right)
    {
        if (left.Length != right.Length)
        {
            return -1;
        }

        var sum = 0f;
        for (var index = 0; index < left.Length; index++)
        {
            sum += left[index] * right[index];
        }

        return sum;
    }

    /// <summary>How a model wants a search to be worded. EmbeddingGemma expects a task in front; others take the words alone.</summary>
    public static string SearchText(string modelId, string query) =>
        modelId.Contains("embeddinggemma", StringComparison.OrdinalIgnoreCase) ? $"task: search result | query: {query}" : query;
}
