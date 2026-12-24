using System.Globalization;

namespace Pixapillars.Grading;

/// <summary>What every color becomes: a cube of RGB values, red running fastest, then green, then blue.</summary>
public sealed class ColorTable
{
    private const int LargestSize = 129;

    private ColorTable(int size, float[] values) => (Size, Values) = (size, values);

    public int Size { get; }

    public float[] Values { get; }

    /// <summary>Reads a <c>.cube</c> file. Throws <see cref="CrispenException"/> when it isn't a whole table from 0 to 1.</summary>
    public static ColorTable Parse(string cube)
    {
        var size = 0;
        float[] values = [];
        var count = 0;
        Span<float> domain = stackalloc float[3];
        foreach (var line in cube.AsSpan().EnumerateLines())
        {
            var text = line.Trim();
            if (text.IsEmpty || text[0] == '#' || text.StartsWith("TITLE", StringComparison.Ordinal))
            {
                continue;
            }

            if (text.StartsWith("LUT_3D_SIZE", StringComparison.Ordinal))
            {
                if (size != 0 || !int.TryParse(text["LUT_3D_SIZE".Length..], NumberStyles.Integer | NumberStyles.AllowLeadingWhite, CultureInfo.InvariantCulture, out size)
                    || size is < 2 or > LargestSize)
                {
                    throw Broken();
                }

                values = new float[size * size * size * 3];
                continue;
            }

            if (text.StartsWith("DOMAIN_", StringComparison.Ordinal))
            {
                var expected = text.StartsWith("DOMAIN_MIN", StringComparison.Ordinal) ? 0f : 1f;
                if (!TryReadThree(text["DOMAIN_MIN".Length..], domain) || domain[0] != expected || domain[1] != expected || domain[2] != expected)
                {
                    throw Broken();
                }

                continue;
            }

            if (count + 3 > values.Length || !TryReadThree(text, values.AsSpan(count, 3)))
            {
                throw Broken();
            }

            count += 3;
        }

        return size > 0 && count == values.Length ? new ColorTable(size, values) : throw Broken();
    }

    private static bool TryReadThree(ReadOnlySpan<char> text, Span<float> three)
    {
        for (var index = 0; index < 3; index++)
        {
            text = text.TrimStart();
            var end = text.IndexOf(' ');
            var word = end < 0 ? text : text[..end];
            if (!float.TryParse(word, NumberStyles.Float, CultureInfo.InvariantCulture, out three[index]) || !float.IsFinite(three[index]))
            {
                return false;
            }

            text = end < 0 ? default : text[end..];
        }

        return text.Trim().IsEmpty;
    }

    private static CrispenException Broken() => new("Crispen sent a color table that can't be read");
}
