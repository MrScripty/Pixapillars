namespace Pixapillars.Scenes;

/// <summary>Finds the plain background of an image, starting from its border.</summary>
public static class Cutout
{
    /// <summary>
    /// Returns 255 for what stays and 0 for the background, with a soft step between. Only what is
    /// connected with the border goes, so a white cup on white keeps its white.
    /// </summary>
    /// <param name="rgb">Three bytes a pixel, row after row.</param>
    /// <param name="width">In pixels.</param>
    /// <param name="height">In pixels.</param>
    /// <param name="tolerance">From 0 to 1: how much the background may vary from one pixel to the next and from its border overall.</param>
    public static byte[] Find(ReadOnlySpan<byte> rgb, int width, int height, float tolerance)
    {
        if (rgb.Length != width * height * 3)
        {
            throw new ArgumentException("The pixels don't match the size.", nameof(rgb));
        }

        var stays = new byte[width * height];
        Array.Fill(stays, (byte)255);
        var overall = 30 + (tolerance * 120);
        var step = 3 + (tolerance * 4);
        var (red, green, blue) = BorderColor(rgb, width, height);
        var waiting = new Stack<int>();
        for (var x = 0; x < width; x++)
        {
            Start(rgb, x);
            Start(rgb, ((height - 1) * width) + x);
        }

        for (var y = 0; y < height; y++)
        {
            Start(rgb, y * width);
            Start(rgb, (y * width) + width - 1);
        }

        while (waiting.TryPop(out var at))
        {
            var x = at % width;
            Spread(rgb, at, at - 1, x > 0);
            Spread(rgb, at, at + 1, x < width - 1);
            Spread(rgb, at, at - width, at >= width);
            Spread(rgb, at, at + width, at < (height - 1) * width);
        }

        RemoveSpecks(stays, width, height);
        return Smooth(Smooth(stays, width, height), width, height);

        void Start(ReadOnlySpan<byte> pixels, int at)
        {
            if (stays[at] != 0 && FromBorder(pixels, at) <= overall)
            {
                stays[at] = 0;
                waiting.Push(at);
            }
        }

        void Spread(ReadOnlySpan<byte> pixels, int from, int to, bool inside)
        {
            if (inside && stays[to] != 0 && FromBorder(pixels, to) <= overall
                && Distance(pixels[to * 3] - pixels[from * 3], pixels[(to * 3) + 1] - pixels[(from * 3) + 1], pixels[(to * 3) + 2] - pixels[(from * 3) + 2]) <= step)
            {
                stays[to] = 0;
                waiting.Push(to);
            }
        }

        float FromBorder(ReadOnlySpan<byte> pixels, int at) => Distance(pixels[at * 3] - red, pixels[(at * 3) + 1] - green, pixels[(at * 3) + 2] - blue);
    }

    /// <summary>Softens the steps between pixels, which would show as stairs once the mask is enlarged.</summary>
    private static byte[] Smooth(byte[] stays, int width, int height)
    {
        var smooth = new byte[stays.Length];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var sum = 0;
                for (var dy = -1; dy <= 1; dy++)
                {
                    for (var dx = -1; dx <= 1; dx++)
                    {
                        sum += stays[(Math.Clamp(y + dy, 0, height - 1) * width) + Math.Clamp(x + dx, 0, width - 1)] * (2 - Math.Abs(dx)) * (2 - Math.Abs(dy));
                    }
                }

                smooth[(y * width) + x] = (byte)(sum / 16);
            }
        }

        return smooth;
    }

    /// <summary>Takes away what stayed of the background: patches that are tiny beside the largest one.</summary>
    private static void RemoveSpecks(byte[] stays, int width, int height)
    {
        const float Tiny = 0.03f;
        var patches = new List<List<int>>();
        var seen = new bool[stays.Length];
        for (var start = 0; start < stays.Length; start++)
        {
            if (stays[start] == 0 || seen[start])
            {
                continue;
            }

            var patch = new List<int> { start };
            seen[start] = true;
            for (var next = 0; next < patch.Count; next++)
            {
                var at = patch[next];
                Take(at - 1, at % width > 0);
                Take(at + 1, at % width < width - 1);
                Take(at - width, at >= width);
                Take(at + width, at < (height - 1) * width);
            }

            patches.Add(patch);

            void Take(int at, bool inside)
            {
                if (inside && stays[at] != 0 && !seen[at])
                {
                    seen[at] = true;
                    patch.Add(at);
                }
            }
        }

        var largest = patches.Count == 0 ? 0 : patches.Max(patch => patch.Count);
        foreach (var at in patches.Where(patch => patch.Count < largest * Tiny).SelectMany(patch => patch))
        {
            stays[at] = 0;
        }
    }

    internal static float Distance(float red, float green, float blue) => MathF.Sqrt(((red * red) + (green * green) + (blue * blue)) / 3) * 1.7f;

    /// <summary>The middle value of each channel along the border, which an object that touches it doesn't disturb.</summary>
    private static (float Red, float Green, float Blue) BorderColor(ReadOnlySpan<byte> rgb, int width, int height)
    {
        var channels = new List<byte>[] { [], [], [] };
        for (var at = 0; at < width * height; at++)
        {
            var (x, y) = (at % width, at / width);
            if (x == 0 || y == 0 || x == width - 1 || y == height - 1)
            {
                for (var channel = 0; channel < 3; channel++)
                {
                    channels[channel].Add(rgb[(at * 3) + channel]);
                }
            }
        }

        foreach (var channel in channels)
        {
            channel.Sort();
        }

        return (Middle(channels[0]), Middle(channels[1]), Middle(channels[2]));

        static float Middle(List<byte> values) => values[values.Count / 2];
    }
}

/// <summary>How much there is of an image at each of its pixels, from 0 to 255, row after row.</summary>
public sealed record Mask(byte[] Values, int Width, int Height)
{
    /// <summary>The share from which something shows. The picture shader has the same.</summary>
    private const float Least = 0.6f;

    /// <summary>Whether anything of the image shows at a place, given in fractions of its size from the top left.</summary>
    public bool Shows(float x, float y) => At(x, y) >= Least * 255;

    /// <summary>The value at a place, given in the same way.</summary>
    public float At(float x, float y)
    {
        // Between the pixels as the graphics card does it, since a small mask is drawn much enlarged.
        var (left, right, across) = Neighbors(x, Width);
        var (top, bottom, down) = Neighbors(y, Height);
        return Mix(Mix(Pixel(left, top), Pixel(right, top), across), Mix(Pixel(left, bottom), Pixel(right, bottom), across), down);

        float Pixel(int column, int row) => Values[(row * Width) + column];

        static float Mix(float from, float to, float share) => from + ((to - from) * share);

        static (int, int, float) Neighbors(float place, int count)
        {
            var at = Math.Clamp((place * count) - 0.5f, 0, count - 1);
            return ((int)at, Math.Min((int)at + 1, count - 1), at - (int)at);
        }
    }
}

/// <summary>The color of light by its temperature.</summary>
public static class Kelvin
{
    /// <summary>Red, green and blue from 0 to 1, by Tanner Helland's fit to black body colors.</summary>
    public static (float R, float G, float B) ToRgb(float kelvin)
    {
        var t = kelvin / 100;
        var red = t <= 66 ? 255 : 329.698727446 * Math.Pow(t - 60, -0.1332047592);
        var green = t <= 66 ? (99.4708025861 * Math.Log(t)) - 161.1195681661 : 288.1221695283 * Math.Pow(t - 60, -0.0755148492);
        var blue = t >= 66 ? 255 : t <= 19 ? 0 : (138.5177312231 * Math.Log(t - 10)) - 305.0447927307;
        return (Part(red), Part(green), Part(blue));

        static float Part(double value) => (float)(Math.Clamp(value, 0, 255) / 255);
    }
}
