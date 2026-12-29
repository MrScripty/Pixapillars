using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace Pixapillars.Passes;

/// <summary>How exactly the numbers of a channel are stored.</summary>
public enum ExrKind
{
    /// <summary>16 bits, enough for light and colors.</summary>
    Half = 1,

    /// <summary>32 bits, for distances and names of objects.</summary>
    Float = 2,
}

/// <summary>Fills in one row of a channel, counted from the top.</summary>
public delegate void ExrRow(int row, Span<float> into);

/// <summary>Takes one row of a channel, by its place among those that were asked for. Rows are counted from the top.</summary>
public delegate void ExrTake(int channel, int row, ReadOnlySpan<float> values);

/// <summary>One number for each pixel. Its values are only asked for when they are written, so that large pictures don't need the memory for all of them at once.</summary>
/// <param name="Name">For example "Depth.Z": the pass, and what it is of it.</param>
/// <param name="Kind">How exactly it is stored.</param>
/// <param name="Row">Its values. It is called on several threads at once.</param>
public sealed record ExrChannel(string Name, ExrKind Kind, ExrRow Row);

/// <summary>What is wrong with a file.</summary>
public sealed class ExrException(string message) : Exception(message);

/// <summary>
/// Reads and writes OpenEXR files with any number of named channels, which is how
/// programs such as Blender and Nuke exchange render passes. It reads what it
/// writes: one part, in rows, uncompressed or with ZIP.
/// </summary>
public static class ExrFile
{
    public const int LargestEdge = 16384;
    public const int MostChannels = 2048;

    /// <summary>ZIP can't make anything smaller than this many times.</summary>
    private const int MostPacked = 1100;

    /// <summary>About how many bytes are packed or unpacked at once.</summary>
    private const long MostAtOnce = 512L * 1024 * 1024;

    /// <summary>The longest name that every reader knows about, without its closing zero.</summary>
    private const int LongestName = 255;
    private const int LongestShortName = 31;
    private const int LongestHeader = 16 * 1024 * 1024;
    private const int Magic = 20000630;
    private const int Version = 2;
    private const int LongNames = 0x400;
    private const byte Uncompressed = 0;
    private const byte ZipRow = 2;
    private const byte Zip = 3;
    private const int RowsPerBlock = 16;

    /// <param name="to">Must be able to seek, since the places of the blocks are only known at the end.</param>
    /// <param name="width">In pixels.</param>
    /// <param name="height">In pixels.</param>
    /// <param name="channels">In any order. Their names must differ.</param>
    /// <param name="notes">Text to store beside the picture, by name.</param>
    /// <param name="cancel">Ends it early.</param>
    public static void Write(Stream to, int width, int height, IReadOnlyList<ExrChannel> channels, IReadOnlyDictionary<string, string> notes, CancellationToken cancel = default)
    {
        if (width is < 1 or > LargestEdge || height is < 1 or > LargestEdge || channels.Count is 0 or > MostChannels)
        {
            throw new ArgumentException("A picture of this size or with this many channels can't be written.");
        }

        var ordered = channels.OrderBy(channel => channel.Name, StringComparer.Ordinal).ToArray();
        var names = ordered.Select(channel => channel.Name).Concat(notes.Keys).ToArray();
        if (names.Any(name => Encoding.UTF8.GetByteCount(name) is 0 or > LongestName || name.Contains('\0')) || ordered.DistinctBy(channel => channel.Name).Count() != ordered.Length)
        {
            throw new ArgumentException("A channel has no name, one that is too long, or that of another channel.");
        }

        using var writer = new BinaryWriter(to, Encoding.UTF8, leaveOpen: true);
        writer.Write(Magic);
        writer.Write(Version | (names.Any(name => Encoding.UTF8.GetByteCount(name) > LongestShortName) ? LongNames : 0));
        Attribute("channels", "chlist", inside =>
        {
            foreach (var channel in ordered)
            {
                Text(inside, channel.Name);
                inside.Write((int)channel.Kind);
                inside.Write(0);
                inside.Write(1);
                inside.Write(1);
            }

            inside.Write((byte)0);
        });
        Attribute("compression", "compression", inside => inside.Write(Zip));
        Attribute("dataWindow", "box2i", Window);
        Attribute("displayWindow", "box2i", Window);
        Attribute("lineOrder", "lineOrder", inside => inside.Write((byte)0));
        Attribute("pixelAspectRatio", "float", inside => inside.Write(1f));
        Attribute("screenWindowCenter", "v2f", inside => inside.Write(0L));
        Attribute("screenWindowWidth", "float", inside => inside.Write(1f));
        foreach (var (name, note) in notes.OrderBy(note => note.Key, StringComparer.Ordinal))
        {
            Attribute(name, "string", inside => inside.Write(Encoding.UTF8.GetBytes(note)));
        }

        writer.Write((byte)0);
        writer.Flush();
        var table = to.Position;
        var blocks = (height + RowsPerBlock - 1) / RowsPerBlock;
        var places = new long[blocks];
        to.Write(new byte[blocks * sizeof(long)]);

        // Blocks are packed at once and written in order, a few at a time so that they don't pile up.
        var together = AtOnce(ordered.Sum(channel => (long)width * Bytes(channel.Kind)) * RowsPerBlock);
        var packed = new byte[together][];
        for (var first = 0; first < blocks; first += together)
        {
            cancel.ThrowIfCancellationRequested();
            var count = Math.Min(together, blocks - first);
            Parallel.For(0, count, index => packed[index] = Pack(ordered, width, height, (first + index) * RowsPerBlock));
            for (var index = 0; index < count; index++)
            {
                places[first + index] = to.Position;
                writer.Write((first + index) * RowsPerBlock);
                writer.Write(packed[index].Length);
                writer.Write(packed[index]);
                writer.Flush();
            }
        }

        var end = to.Position;
        to.Position = table;
        foreach (var place in places)
        {
            writer.Write(place);
        }

        writer.Flush();
        to.Position = end;

        void Window(BinaryWriter inside)
        {
            inside.Write(0L);
            inside.Write(width - 1);
            inside.Write(height - 1);
        }

        void Attribute(string name, string type, Action<BinaryWriter> fill)
        {
            using var value = new MemoryStream();
            using (var inside = new BinaryWriter(value, Encoding.UTF8, leaveOpen: true))
            {
                fill(inside);
            }

            Text(writer, name);
            Text(writer, type);
            writer.Write((int)value.Length);
            writer.Write(value.GetBuffer(), 0, (int)value.Length);
        }

        static void Text(BinaryWriter to, string text)
        {
            to.Write(Encoding.UTF8.GetBytes(text));
            to.Write((byte)0);
        }
    }

    /// <summary>Opens a file and reads what is in it, but no pixels yet.</summary>
    /// <exception cref="ExrException">It isn't a file of the kind this writes, or it is damaged.</exception>
    public static ExrPicture Read(Stream from) => Guarded(() =>
    {
        var reader = new BinaryReader(from, Encoding.UTF8, leaveOpen: true);
        if (reader.ReadInt32() != Magic || reader.ReadInt32() is var version && (version & ~LongNames) != Version)
        {
            throw new ExrException("It isn't an EXR file with one part and rows.");
        }

        var channels = new List<(string, ExrKind)>();
        var notes = new Dictionary<string, string>(StringComparer.Ordinal);
        (int Width, int Height)? size = null;
        byte? compression = null;
        while (Text(reader) is { Length: > 0 } name)
        {
            var type = Text(reader);
            var length = reader.ReadInt32();
            if (length is < 0 or > LongestHeader || length > from.Length - from.Position)
            {
                throw new ExrException("It is damaged.");
            }

            var end = from.Position + length;
            switch (name, type)
            {
                case ("channels", "chlist"):
                    while (Text(reader) is { Length: > 0 } channel)
                    {
                        var kind = (ExrKind)reader.ReadInt32();
                        reader.ReadInt32();
                        if (!Enum.IsDefined(kind) || reader.ReadInt32() != 1 || reader.ReadInt32() != 1 || channels.Count == MostChannels)
                        {
                            throw new ExrException("It has channels of another kind.");
                        }

                        channels.Add((channel, kind));
                    }

                    break;
                case ("compression", _):
                    compression = reader.ReadByte();
                    break;
                case ("dataWindow", "box2i"):
                    var (left, top, right, bottom) = (reader.ReadInt32(), reader.ReadInt32(), reader.ReadInt32(), reader.ReadInt32());
                    size = (left, top) == (0, 0) && right is >= 0 and < LargestEdge && bottom is >= 0 and < LargestEdge
                        ? (right + 1, bottom + 1)
                        : throw new ExrException("It has a size that can't be read.");
                    break;
                case (_, "string"):
                    notes[name] = Encoding.UTF8.GetString(reader.ReadBytes(length));
                    break;
            }

            from.Position = end;
        }

        if (size is not var (width, height) || channels.Count == 0 || compression is not (Uncompressed or ZipRow or Zip))
        {
            throw new ExrException("It is packed in another way.");
        }

        var rows = compression == Zip ? RowsPerBlock : 1;
        var places = new long[(height + rows - 1) / rows];
        for (var index = 0; index < places.Length; index++)
        {
            places[index] = reader.ReadInt64();
        }

        return new ExrPicture(width, height, channels, notes, rows, places);

        static string Text(BinaryReader from)
        {
            var bytes = new List<byte>();
            for (var next = from.ReadByte(); next != 0; next = from.ReadByte())
            {
                if (bytes.Count == LongestName)
                {
                    throw new ExrException("It is damaged.");
                }

                bytes.Add(next);
            }

            return Encoding.UTF8.GetString(bytes.ToArray());
        }
    });

    /// <summary>Reads channels of a picture that was opened from this stream, each from the upper left, row by row.</summary>
    public static float[][] ReadChannels(Stream from, ExrPicture picture, IReadOnlyList<string> names, CancellationToken cancel = default)
    {
        float[][]? values = null;
        VisitRows(
            from,
            picture,
            names,
            () => values = names.Select(_ => new float[picture.Width * picture.Height]).ToArray(),
            (channel, row, read) => read.CopyTo(values![channel].AsSpan(row * picture.Width)),
            cancel);
        return values!;
    }

    /// <summary>
    /// Reads channels of a picture that was opened from this stream and gives away each row, so that many large ones never have to be in memory together.
    /// Rows come in any order and several at once, but each only once.
    /// </summary>
    public static void VisitRows(Stream from, ExrPicture picture, IReadOnlyList<string> names, ExrTake take, CancellationToken cancel = default) =>
        VisitRows(from, picture, names, () => { }, take, cancel);

    /// <param name="begin">Called when the file is known to be large enough for what it claims to have.</param>
    private static void VisitRows(Stream from, ExrPicture picture, IReadOnlyList<string> names, Action begin, ExrTake take, CancellationToken cancel) => Guarded(() =>
    {
        var (width, height) = (picture.Width, picture.Height);
        var starts = new Dictionary<string, (int Start, ExrKind Kind)>(StringComparer.Ordinal);
        var stride = 0;
        foreach (var (name, kind) in picture.Channels)
        {
            starts[name] = (stride, kind);
            stride += width * Bytes(kind);
        }

        // A small file can claim to be a huge picture.
        if ((long)stride * height / MostPacked > from.Length)
        {
            throw new ExrException("It is damaged.");
        }

        var wanted = names.Select(name => starts.TryGetValue(name, out var found) ? found : throw new ExrException($"It has no channel {name}.")).ToArray();
        begin();
        var head = new byte[8];
        var together = AtOnce((long)stride * picture.RowsPerBlock);
        var packed = new byte[together][];
        for (var first = 0; first < picture.Places.Count; first += together)
        {
            cancel.ThrowIfCancellationRequested();
            var count = Math.Min(together, picture.Places.Count - first);
            for (var index = 0; index < count; index++)
            {
                from.Position = picture.Places[first + index] is var place && place >= 0 && place < from.Length ? place : throw new ExrException("It is damaged.");
                from.ReadExactly(head);
                var length = BinaryPrimitives.ReadInt32LittleEndian(head.AsSpan(4));
                if (BinaryPrimitives.ReadInt32LittleEndian(head) != (first + index) * picture.RowsPerBlock || length < 0 || length > (long)stride * picture.RowsPerBlock || length > from.Length - from.Position)
                {
                    throw new ExrException("It is damaged.");
                }

                packed[index] = new byte[length];
                from.ReadExactly(packed[index]);
            }

            var isWhole = true;
            Parallel.For(0, count, index =>
            {
                if (!Take(packed[index], (first + index) * picture.RowsPerBlock))
                {
                    isWhole = false;
                }
            });
            if (!isWhole)
            {
                throw new ExrException("It is damaged.");
            }
        }

        return true;

        bool Take(byte[] block, int first)
        {
            var rows = Math.Min(picture.RowsPerBlock, height - first);
            var whole = stride * rows;
            if ((block.Length == whole ? block : block.Length > whole ? null : Unpack(block, whole)) is not { } data)
            {
                return false;
            }

            for (var index = 0; index < wanted.Length; index++)
            {
                var (start, kind) = wanted[index];
                for (var row = 0; row < rows; row++)
                {
                    var bytes = data.AsSpan((row * stride) + start, width * Bytes(kind));
                    var into = System.Buffers.ArrayPool<float>.Shared.Rent(width);
                    for (var x = 0; x < width; x++)
                    {
                        into[x] = kind == ExrKind.Half ? (float)BinaryPrimitives.ReadHalfLittleEndian(bytes[(x * 2)..]) : BinaryPrimitives.ReadSingleLittleEndian(bytes[(x * 4)..]);
                    }

                    take(index, first + row, into.AsSpan(0, width));
                    System.Buffers.ArrayPool<float>.Shared.Return(into);
                }
            }

            return true;
        }
    });

    /// <summary>How many blocks to work on at once: one for each processor, but fewer when they are large.</summary>
    private static int AtOnce(long block) => (int)Math.Clamp(MostAtOnce / Math.Max(1, block), 1, Math.Max(1, Environment.ProcessorCount));

    private static int Bytes(ExrKind kind) => kind == ExrKind.Half ? 2 : 4;

    private static T Guarded<T>(Func<T> read)
    {
        try
        {
            return read();
        }
        catch (Exception error) when (error is EndOfStreamException or InvalidDataException)
        {
            throw new ExrException("It is damaged.");
        }
    }

    private static byte[] Pack(ExrChannel[] channels, int width, int height, int first)
    {
        var rows = Math.Min(RowsPerBlock, height - first);
        var plain = new byte[rows * width * channels.Sum(channel => Bytes(channel.Kind))];
        var values = new float[width];
        var at = 0;
        for (var row = 0; row < rows; row++)
        {
            foreach (var channel in channels)
            {
                channel.Row(first + row, values);
                foreach (var value in values)
                {
                    if (channel.Kind == ExrKind.Half)
                    {
                        BinaryPrimitives.WriteHalfLittleEndian(plain.AsSpan(at), (Half)value);
                        at += 2;
                    }
                    else
                    {
                        BinaryPrimitives.WriteSingleLittleEndian(plain.AsSpan(at), value);
                        at += 4;
                    }
                }
            }
        }

        // The high and low bytes of numbers apart, and each as the difference to the one before: that packs much better.
        var apart = new byte[plain.Length];
        var half = (plain.Length + 1) / 2;
        for (var index = 0; index < plain.Length; index++)
        {
            apart[(index / 2) + (index % 2 == 0 ? 0 : half)] = plain[index];
        }

        for (var index = apart.Length - 1; index > 0; index--)
        {
            apart[index] = (byte)(apart[index] - apart[index - 1] + 128);
        }

        using var packed = new MemoryStream();
        using (var zip = new ZLibStream(packed, CompressionLevel.Fastest, leaveOpen: true))
        {
            zip.Write(apart);
        }

        return packed.Length < plain.Length ? packed.ToArray() : plain;
    }

    /// <summary>Null when it is damaged.</summary>
    private static byte[]? Unpack(byte[] packed, int length)
    {
        var apart = new byte[length];
        try
        {
            using var zip = new ZLibStream(new MemoryStream(packed), CompressionMode.Decompress);
            zip.ReadExactly(apart);
        }
        catch (Exception error) when (error is EndOfStreamException or InvalidDataException)
        {
            return null;
        }

        for (var index = 1; index < length; index++)
        {
            apart[index] = (byte)(apart[index] + apart[index - 1] - 128);
        }

        var plain = new byte[length];
        var half = (length + 1) / 2;
        for (var index = 0; index < length; index++)
        {
            plain[index] = apart[(index / 2) + (index % 2 == 0 ? 0 : half)];
        }

        return plain;
    }
}

/// <summary>What is in an EXR file.</summary>
/// <param name="Width">In pixels.</param>
/// <param name="Height">In pixels.</param>
/// <param name="Channels">As they are ordered in the file.</param>
/// <param name="Notes">Text beside the picture, by name.</param>
/// <param name="RowsPerBlock">How many rows are packed together.</param>
/// <param name="Places">Where each block begins.</param>
public sealed record ExrPicture(
    int Width, int Height, IReadOnlyList<(string Name, ExrKind Kind)> Channels, IReadOnlyDictionary<string, string> Notes, int RowsPerBlock, IReadOnlyList<long> Places)
{
    public bool Has(string channel) => Channels.Any(other => other.Name == channel);
}
