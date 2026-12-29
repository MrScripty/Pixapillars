using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace Pixapillars.Passes;

/// <summary>
/// Stores masks for any number of objects in a few channels, as the Cryptomatte
/// specification 1.2 describes it: each pixel names the objects it shows and
/// says how much of it each of them covers. Blender, Nuke and others can then
/// pick objects by clicking on them or by name.
/// </summary>
public static class Cryptomatte
{
    /// <summary>The channels of one kind of masks.</summary>
    /// <param name="layer">What they are called, for example "CryptoObject".</param>
    /// <param name="width">In pixels.</param>
    /// <param name="coverage">Which object is seen where.</param>
    /// <param name="names">What each object counts as, by its number. Null for one without a mask.</param>
    public static IEnumerable<ExrChannel> Channels(string layer, int width, Coverage coverage, IReadOnlyList<string?> names)
    {
        var hashes = names.Select(name => name is null ? 0 : Hash(name)).ToArray();

        // All channels of a row are asked for one after another, and are worked out once.
        var rows = new ThreadLocal<(int Row, (uint Name, float Share)[] Found)>(() => (-1, new (uint, float)[width * Coverage.Most]));
        for (var rank = 0; rank < Coverage.Most; rank++)
        {
            var (place, pair) = (rank, rank % 2 == 0 ? "rg" : "ba");
            var part = $"{layer}{rank / 2:00}";
            yield return new ExrChannel($"{part}.{pair[0]}", ExrKind.Float, (row, into) => Fill(row, into, found => ToFloat(found.Name)));
            yield return new ExrChannel($"{part}.{pair[1]}", ExrKind.Float, (row, into) => Fill(row, into, found => found.Share));

            void Fill(int row, Span<float> into, Func<(uint Name, float Share), float> value)
            {
                var found = rows.Value.Found;
                if (rows.Value.Row != row)
                {
                    Array.Clear(found);
                    for (var x = 0; x < width; x++)
                    {
                        coverage.Of(x, row, hashes, found.AsSpan(x * Coverage.Most, Coverage.Most));
                    }

                    rows.Value = (row, found);
                }

                for (var x = 0; x < width; x++)
                {
                    into[x] = value(found[(x * Coverage.Most) + place]);
                }
            }
        }
    }

    /// <summary>What has to stand beside the channels, so that programs find them and know the names.</summary>
    public static IEnumerable<KeyValuePair<string, string>> Notes(string layer, IEnumerable<string?> names)
    {
        var key = $"cryptomatte/{Hash(layer):x8}"[..^1];
        var manifest = names.OfType<string>().Distinct().ToDictionary(name => name, name => Hash(name).ToString("x8", CultureInfo.InvariantCulture));
        yield return new($"{key}/name", layer);
        yield return new($"{key}/hash", "MurmurHash3_32");
        yield return new($"{key}/conversion", "uint32_to_float32");
        yield return new($"{key}/manifest", $"{{{string.Join(',', manifest.Select(pair => $"{Quoted(pair.Key)}:\"{pair.Value}\""))}}}");
    }

    /// <summary>A name as JSON has it. Programs such as Blender don't know every way to write a letter there, so all are written as they are.</summary>
    private static string Quoted(string name)
    {
        var text = new StringBuilder("\"");
        foreach (var letter in name)
        {
            _ = letter is '"' or '\\' ? text.Append('\\').Append(letter) : letter < ' ' ? text.Append(CultureInfo.InvariantCulture, $"\\u{(int)letter:x4}") : text.Append(letter);
        }

        return text.Append('"').ToString();
    }

    /// <summary>The number of a name: MurmurHash3, changed a little where the number would be infinite or no number.</summary>
    public static uint Hash(string name)
    {
        var data = Encoding.UTF8.GetBytes(name);
        var hash = 0u;
        var at = 0;
        for (; at + 4 <= data.Length; at += 4)
        {
            hash = (uint.RotateLeft(hash ^ Mixed(BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(at))), 13) * 5) + 0xe6546b64;
        }

        var rest = 0u;
        for (var index = data.Length - 1; index >= at; index--)
        {
            rest = (rest << 8) | data[index];
        }

        hash ^= Mixed(rest) ^ (uint)data.Length;
        hash = (hash ^ (hash >> 16)) * 0x85ebca6b;
        hash = (hash ^ (hash >> 13)) * 0xc2b2ae35;
        hash ^= hash >> 16;
        var exponent = (hash >> 23) & 255;
        return exponent is 0 or 255 ? hash ^ (1u << 23) : hash;

        static uint Mixed(uint part) => uint.RotateLeft(part * 0xcc9e2d51, 15) * 0x1b873593;
    }

    public static float ToFloat(uint hash) => BitConverter.UInt32BitsToSingle(hash);

    public static uint FromFloat(float value) => BitConverter.SingleToUInt32Bits(value);
}
