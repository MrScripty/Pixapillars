namespace Pixapillars.Passes;

/// <summary>
/// Counts which objects are seen in each pixel over several looks at it, each
/// from a part of a pixel aside. At the edge of an object, that is how much of
/// the pixel it covers.
/// </summary>
public sealed class Coverage(int width, int height)
{
    /// <summary>How many objects one pixel can have. Any further ones are left out.</summary>
    public const int Most = 6;
    private readonly ushort[] _objects = new ushort[width * height * Most];
    private readonly byte[] _counts = new byte[width * height * Most];

    /// <summary>How often it was looked at.</summary>
    public int Looks { get; private set; }

    /// <summary>Adds one look.</summary>
    /// <param name="objects">The number of the object in each pixel, counted from 1, and 0 where there is none.</param>
    public void Add(ReadOnlyMemory<ushort> objects)
    {
        if (objects.Length != width * height || Looks == byte.MaxValue)
        {
            throw new ArgumentException("This isn't another look at the same picture.", nameof(objects));
        }

        Looks++;
        Parallel.For(0, height, row =>
        {
            var seen = objects.Span.Slice(row * width, width);
            for (var x = 0; x < width; x++)
            {
                if (seen[x] == 0)
                {
                    continue;
                }

                var first = ((row * width) + x) * Most;
                for (var place = first; place < first + Most; place++)
                {
                    if (_counts[place] == 0 || _objects[place] == seen[x])
                    {
                        _objects[place] = seen[x];
                        _counts[place]++;
                        break;
                    }
                }
            }
        });
    }

    /// <summary>What a pixel shows, the most of it first. Things that <paramref name="name"/> gives the same number count as one, and those with 0 are left out.</summary>
    /// <param name="x">From the left.</param>
    /// <param name="y">From the top.</param>
    /// <param name="name">What an object is, by its number.</param>
    /// <param name="into">Has room for <see cref="Most"/>.</param>
    /// <returns>How many there are.</returns>
    public int Of(int x, int y, ReadOnlySpan<uint> name, Span<(uint Name, float Share)> into)
    {
        var first = ((y * width) + x) * Most;
        var count = 0;
        for (var place = first; place < first + Most && _counts[place] > 0; place++)
        {
            var (what, share) = (name[_objects[place]], _counts[place] / (float)Looks);
            if (what == 0)
            {
                continue;
            }

            var same = 0;
            while (same < count && into[same].Name != what)
            {
                same++;
            }

            into[same] = (what, same < count ? into[same].Share + share : share);
            count = Math.Max(count, same + 1);
        }

        into[..count].Sort((one, other) => other.Share != one.Share ? other.Share.CompareTo(one.Share) : one.Name.CompareTo(other.Name));
        return count;
    }
}
