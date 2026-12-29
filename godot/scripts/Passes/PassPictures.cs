namespace Pixapillars.Passes;

/// <summary>Turns the passes of a file into pictures to look at.</summary>
public static class PassPictures
{
    private const string Linear = "Linear light";

    /// <summary>The passes a file has, by the names that <see cref="Draw"/> takes.</summary>
    public static IReadOnlyList<string> Of(ExrPicture picture)
    {
        var found = new List<string>();
        Add(Linear, "R");
        foreach (var channel in picture.Channels.Select(channel => channel.Name).Where(IsLight))
        {
            found.Add(channel[..^2]);
        }

        Add("Depth", PassNames.Depth);
        Add("Normals", $"{PassNames.Normal}.X");
        Add("Base color", $"{PassNames.BaseColor}.R");
        Add("Object masks", $"{PassNames.Objects}00.r");
        Add("Group masks", $"{PassNames.Groups}00.r");
        return found;

        void Add(string name, string channel)
        {
            if (picture.Has(channel))
            {
                found.Add(name);
            }
        }
    }

    /// <summary>Draws a pass with three bytes for each pixel. Null when the file doesn't have it.</summary>
    public static byte[]? Draw(Stream from, ExrPicture picture, string pass, CancellationToken cancel = default)
    {
        return !Of(picture).Contains(pass) ? null : pass switch
        {
            Linear => Each(Read("R", "G", "B"), (values, into) => Paint(into, Screen(values[0]), Screen(values[1]), Screen(values[2]))),
            _ when IsLight($"{pass}.R") => Each(Read(Parts(pass, "RGB")), (values, into) => Paint(into, Screen(values[0]), Screen(values[1]), Screen(values[2]))),
            "Base color" => Each(Read(Parts(PassNames.BaseColor, "RGB")), (values, into) => Paint(into, Screen(values[0]), Screen(values[1]), Screen(values[2]))),
            "Normals" => Each(Read(Parts(PassNames.Normal, "XYZ")), (values, into) => Paint(into, (values[0] + 1) / 2, (values[1] + 1) / 2, (values[2] + 1) / 2)),
            "Depth" => Near(Read(PassNames.Depth)),
            _ => Masks(pass == "Object masks" ? PassNames.Objects : PassNames.Groups),
        };

        float[][] Read(params string[] channels) => ExrFile.ReadChannels(from, picture, channels, cancel);

        byte[] Masks(string layer)
        {
            var ranks = Enumerable.Range(0, Coverage.Most / 2).SelectMany(part => Parts($"{layer}{part:00}", "rgba")).Where(picture.Has).ToArray();
            var channels = Read(ranks);

            // Neighbours in this order get colors that lie far apart, and the same file always gets the same ones.
            var colors = channels[0].Select(Cryptomatte.FromFloat).Concat(channels[2].Select(Cryptomatte.FromFloat)).Where(name => name != 0).Distinct().Order()
                .Select((name, place) => (name, Color: ColorOf(place))).ToDictionary(pair => pair.name, pair => pair.Color);
            return Each(channels, (values, into) =>
            {
                var (red, green, blue) = (0f, 0f, 0f);
                for (var rank = 0; rank + 1 < values.Length; rank += 2)
                {
                    var color = colors.GetValueOrDefault(Cryptomatte.FromFloat(values[rank]));
                    (red, green, blue) = (red + (color.Red * values[rank + 1]), green + (color.Green * values[rank + 1]), blue + (color.Blue * values[rank + 1]));
                }

                Paint(into, red, green, blue);
            });
        }
    }

    private static bool IsLight(string channel) => channel.StartsWith($"{PassNames.Light} ", StringComparison.Ordinal) && channel.EndsWith(".R", StringComparison.Ordinal);

    private static string[] Parts(string pass, string parts) => parts.Select(part => $"{pass}.{part}").ToArray();

    private static byte[] Each(float[][] channels, ActionOfPixel draw)
    {
        var pixels = new byte[channels[0].Length * 3];
        Parallel.For(0, (channels[0].Length + 65535) / 65536, part =>
        {
            Span<float> values = stackalloc float[channels.Length];
            for (var index = part * 65536; index < Math.Min(channels[0].Length, (part + 1) * 65536); index++)
            {
                for (var channel = 0; channel < channels.Length; channel++)
                {
                    values[channel] = channels[channel][index];
                }

                draw(values, pixels.AsSpan(index * 3, 3));
            }
        });
        return pixels;
    }

    private delegate void ActionOfPixel(ReadOnlySpan<float> values, Span<byte> into);

    /// <summary>What is near is bright.</summary>
    private static byte[] Near(float[][] depth)
    {
        var nearest = depth[0].Min();
        return Each(depth, (values, into) =>
        {
            var shade = nearest / values[0];
            Paint(into, shade, shade, shade);
        });
    }

    private static void Paint(Span<byte> into, float red, float green, float blue) => (into[0], into[1], into[2]) = (Byte(red), Byte(green), Byte(blue));

    private static byte Byte(float value) => (byte)((Math.Clamp(float.IsNaN(value) ? 0 : value, 0, 1) * 255) + 0.5f);

    private static float Screen(float light) => light <= 0.0031308f ? light * 12.92f : (1.055f * MathF.Pow(light, 1 / 2.4f)) - 0.055f;

    private static (float Red, float Green, float Blue) ColorOf(int place)
    {
        // Steps of the golden section around the circle of colors, and three brightnesses.
        var hue = (place * 0.618034f) % 1;
        var bright = 0.95f - (place % 3 * 0.2f);
        return (Part(0), Part(2 / 3f), Part(1 / 3f));

        float Part(float turn) => bright * (0.35f + (0.65f * Math.Clamp(MathF.Abs((((hue + turn) % 1) * 6) - 3) - 1, 0, 1)));
    }
}
