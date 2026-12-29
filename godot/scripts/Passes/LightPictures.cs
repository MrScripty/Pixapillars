namespace Pixapillars.Passes;

/// <summary>The pictures of the lights in a file, put together anew.</summary>
public static class LightPictures
{
    private const string Colors = "RGB";

    /// <summary>Whether the file has the picture of a light.</summary>
    public static bool Has(ExrPicture picture, string light) => Colors.All(color => picture.Has(ChannelOf(light, color)));

    /// <summary>Adds up lights, each with a factor for red, green and blue. Gives three numbers for each pixel.</summary>
    public static float[] Sum(Stream from, ExrPicture picture, IReadOnlyList<string> lights, IReadOnlyList<(float Red, float Green, float Blue)> factors, CancellationToken cancel = default)
    {
        // What is dark needn't be read.
        var lit = lights.Zip(factors).Where(pair => pair.Second != (0, 0, 0)).ToArray();
        var each = lit.SelectMany(pair => new[] { pair.Second.Red, pair.Second.Green, pair.Second.Blue }).ToArray();
        var sum = new float[picture.Width * picture.Height * 3];
        if (lit.Length > 0)
        {
            // All channels of a row come one after another, so nothing else writes there meanwhile.
            ExrFile.VisitRows(from, picture, Channels(lit.Select(pair => pair.First)), (channel, row, values) =>
            {
                var into = (row * picture.Width * 3) + (channel % 3);
                var factor = each[channel];
                foreach (var value in values)
                {
                    sum[into] += Sound(value) * factor;
                    into += 3;
                }
            }, cancel);
        }

        return sum;
    }

    /// <summary>Each light as a smaller picture with four half floats for each pixel, for the graphics card.</summary>
    public static byte[][] Small(Stream from, ExrPicture picture, IReadOnlyList<string> lights, int width, int height, CancellationToken cancel = default)
    {
        var sums = lights.Select(_ => new float[width * height * 3]).ToArray();
        var columns = Enumerable.Range(0, picture.Width).Select(x => (int)((long)x * width / picture.Width)).ToArray();
        var locks = Enumerable.Range(0, height).Select(_ => new object()).ToArray();
        ExrFile.VisitRows(from, picture, Channels(lights), (channel, row, values) =>
        {
            var y = (int)((long)row * height / picture.Height);
            var sum = sums[channel / 3].AsSpan(((y * width) * 3) + (channel % 3), (width * 3) - 2);
            lock (locks[y])
            {
                for (var x = 0; x < values.Length; x++)
                {
                    sum[columns[x] * 3] += Sound(values[x]);
                }
            }
        }, cancel);

        var across = columns.CountBy(width);
        var down = Enumerable.Range(0, picture.Height).Select(y => (int)((long)y * height / picture.Height)).CountBy(height);
        return sums.AsParallel().AsOrdered().Select(sum =>
        {
            var pixels = new Half[width * height * 4];
            for (var index = 0; index < width * height; index++)
            {
                var share = 1f / Math.Max(1, across[index % width] * down[index / width]);
                for (var part = 0; part < 3; part++)
                {
                    pixels[(index * 4) + part] = (Half)Math.Min(sum[(index * 3) + part] * share, (float)Half.MaxValue);
                }

                pixels[(index * 4) + 3] = Half.One;
            }

            return System.Runtime.InteropServices.MemoryMarshal.AsBytes(pixels.AsSpan()).ToArray();
        }).ToArray();
    }

    /// <summary>A file from elsewhere can have anything in it.</summary>
    private static float Sound(float value) => float.IsNaN(value) ? 0 : Math.Clamp(value, 0, (float)Half.MaxValue);

    /// <summary>How often each number below a limit is there.</summary>
    private static int[] CountBy(this IEnumerable<int> numbers, int limit)
    {
        var counts = new int[limit];
        foreach (var number in numbers)
        {
            counts[number]++;
        }

        return counts;
    }

    private static string[] Channels(IEnumerable<string> lights) => lights.SelectMany(light => Colors.Select(color => ChannelOf(light, color))).ToArray();

    private static string ChannelOf(string light, char color) => $"{PassNames.Light} {light}.{color}";
}
