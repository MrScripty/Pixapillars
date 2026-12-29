using System.Text.Json;
using Pixapillars.Passes;

namespace Pixapillars.Tests;

/// <summary>Files with render passes.</summary>
public static class PassTests
{
    public static IEnumerable<(string, Func<Task>)> All =>
    [
        ("an EXR file has back what was put in", RoundTrip),
        ("an EXR file begins as the format wants it", Beginning),
        ("a damaged EXR file is refused", Damaged),
        ("names of objects have the numbers Cryptomatte gives them", Hashes),
        ("masks say how much of a pixel each object covers", Shares),
        ("more objects than fit in a pixel are left out", TooMany),
        ("each object gets a name of its own", Names),
        ("passes can be looked at", Pictures),
        ("a small file that claims to be a huge picture is refused", Huge),
        ("names of masks are written as they are", Manifest),
        ("pictures of lights wait in a file", Store),
        ("lights add up with their own strength and color", Sums),
        ("small pictures of lights are as bright as the large ones", Smaller),
    ];

    private static ExrChannel Channel(string name, ExrKind kind, float[] values, int width) => new(name, kind, (row, into) => values.AsSpan(row * width, width).CopyTo(into));

    private static MemoryStream File(int width, int height, params ExrChannel[] channels)
    {
        var file = new MemoryStream();
        ExrFile.Write(file, width, height, channels, new Dictionary<string, string> { ["a/note"] = "Jug, übergroß" });
        return file;
    }

    private static MemoryStream Lit(int width, int height)
    {
        float[] Of(float start) => Enumerable.Range(0, width * height).Select(index => start + (index % 5)).ToArray();
        var file = File(width, height, [.. new[] { "Key", "Fill" }.SelectMany((light, place) => "RGB".Select((color, part) => Channel($"Light {light}.{color}", ExrKind.Half, Of((place * 10) + part), width))), Channel("Depth.Z", ExrKind.Float, Of(0), width)]);
        file.Position = 0;
        return file;
    }

    private static Task Sums()
    {
        using var file = Lit(7, 40);
        var picture = ExrFile.Read(file);
        Check.True(LightPictures.Has(picture, "Key") && !LightPictures.Has(picture, "Sun"), "which lights it has");
        var sum = LightPictures.Sum(file, picture, ["Key", "Fill"], [(1, 1, 1), (2, 0.5f, 0)]);
        for (var index = 0; index < 7 * 40; index++)
        {
            var step = index % 5;
            Check.Equal((step + (2 * (10f + step)), 1f + step + (0.5f * (11 + step)), 2f + step), (sum[index * 3], sum[(index * 3) + 1], sum[(index * 3) + 2]), $"pixel {index}");
        }

        Check.True(LightPictures.Sum(file, picture, ["Key", "Fill"], [(0, 0, 0), (0, 0, 0)]).All(value => value == 0), "all off");

        // Files from elsewhere can have anything in them.
        using var odd = File(4, 1, [.. "RGB".Select(color => Channel($"Light Key.{color}", ExrKind.Float, [float.NaN, float.PositiveInfinity, -3, 2], 4))]);
        odd.Position = 0;
        Check.Equal("0 65504 0 2", string.Join(' ', LightPictures.Sum(odd, ExrFile.Read(odd), ["Key"], [(1, 1, 1)]).Where((_, index) => index % 3 == 0)), "what light can't be");
        return Task.CompletedTask;
    }

    private static Task Smaller()
    {
        using var file = Lit(50, 40);
        var picture = ExrFile.Read(file);
        var small = LightPictures.Small(file, picture, ["Key", "Fill"], 10, 7);
        Check.Equal((2, 10 * 7 * 4 * 2), (small.Length, small[0].Length), "size");
        var pixels = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, Half>(small[1]);

        // Five neighbours have each of the five steps once.
        Check.Equal((12f, 13f, 14f, 1f), ((float)pixels[0], (float)pixels[1], (float)pixels[2], (float)pixels[3]), "the mean of what a pixel covers");
        var same = LightPictures.Small(file, picture, ["Key"], 50, 40);
        Check.Equal(4f, (float)System.Runtime.InteropServices.MemoryMarshal.Cast<byte, Half>(same[0])[4 * 4], "as large as it was");
        return Task.CompletedTask;
    }

    private static Task Huge()
    {
        using var file = File(64, 64, Channel("R", ExrKind.Float, new float[64 * 64], 64));
        var bytes = file.ToArray();
        var picture = ExrFile.Read(new MemoryStream(bytes));
        var claim = picture with { Width = ExrFile.LargestEdge, Height = ExrFile.LargestEdge };
        var before = GC.GetAllocatedBytesForCurrentThread();
        try
        {
            ExrFile.ReadChannels(new MemoryStream(bytes), claim, ["R"]);
            Check.True(false, "it was read");
        }
        catch (ExrException)
        {
            Check.True(GC.GetAllocatedBytesForCurrentThread() - before < 10_000_000, "without asking for the memory first");
        }

        return Task.CompletedTask;
    }

    private static Task Manifest()
    {
        string[] names = ["Käfer 🐛", "a\"b", "c\\d", "e\tf"];
        var text = Cryptomatte.Notes("CryptoObject", names).Single(note => note.Key.EndsWith("/manifest", StringComparison.Ordinal)).Value;
        Check.True(text.Contains("\"Käfer 🐛\"", StringComparison.Ordinal), "as it is");
        Check.Equal(string.Join('|', names), string.Join('|', JsonSerializer.Deserialize<Dictionary<string, string>>(text)!.Keys), "it is JSON");
        return Task.CompletedTask;
    }

    private static Task Store()
    {
        var path = Path.Combine(Path.GetTempPath(), $"pixapillars-{Guid.NewGuid():n}");
        using (var store = new PixelStore(path, 2, 2))
        {
            store.Add(new float[12]);
            Check.Equal(1, store.Add([1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12]), "its number");
            var row = new float[2];
            store.Read(1, 2, 1, row);
            Check.Equal("9 12", string.Join(' ', row), "blue in the second row");
        }

        Check.True(!System.IO.File.Exists(path), "nothing is left");
        return Task.CompletedTask;
    }

    private static Task RoundTrip()
    {
        // Heights around the 16 rows that are packed together, smooth and wild values.
        foreach (var (width, height) in new[] { (1, 1), (7, 15), (33, 16), (20, 17), (5, 100) })
        {
            var random = new Random(width);
            var smooth = Enumerable.Range(0, width * height).Select(index => index / 8f).ToArray();
            var wild = smooth.Select(_ => (random.NextSingle() - 0.5f) * 1e9f).ToArray();
            using var file = File(width, height, Channel("Sun.R", ExrKind.Half, smooth, width), Channel("Depth.Z", ExrKind.Float, wild, width), Channel("R", ExrKind.Half, smooth, width));
            file.Position = 0;
            var picture = ExrFile.Read(file);
            Check.Equal("Depth.Z R Sun.R", string.Join(' ', picture.Channels.Select(channel => channel.Name)), "channels in order");
            Check.Equal((width, height), (picture.Width, picture.Height), "size");
            Check.Equal("Jug, übergroß", picture.Notes["a/note"], "note");
            var values = ExrFile.ReadChannels(file, picture, ["Sun.R", "Depth.Z"]);
            Check.True(values[0].SequenceEqual(smooth.Select(value => (float)(Half)value)), $"smooth values at {width} x {height}");
            Check.True(values[1].SequenceEqual(wild), $"wild values at {width} x {height}");
        }

        return Task.CompletedTask;
    }

    private static Task Beginning()
    {
        var name = new string('n', 40);
        var bytes = File(1, 1, Channel("R", ExrKind.Half, [1], 1)).ToArray();
        Check.Equal("762f310102000000", Convert.ToHexString(bytes, 0, 8).ToLowerInvariant(), "the sign and version of the format");
        Check.Equal(4, File(1, 1, Channel(name, ExrKind.Half, [1], 1)).ToArray()[5], "long names are announced");
        return Task.CompletedTask;
    }

    private static async Task Damaged()
    {
        var whole = File(20, 40, Channel("R", ExrKind.Half, new float[800], 20)).ToArray();
        foreach (var length in new[] { 0, 3, 8, 60, 200, whole.Length - 5 })
        {
            await Check.Throws<ExrException>(() => Task.FromResult(ReadAll(whole[..length])), $"cut off after {length} bytes");
        }

        // Whatever is changed, it is refused or read, but nothing else happens.
        var random = new Random(1);
        for (var round = 0; round < 2000; round++)
        {
            var bytes = whole.ToArray();
            bytes[random.Next(8, bytes.Length)] = (byte)random.Next(256);
            try
            {
                ReadAll(bytes);
            }
            catch (ExrException)
            {
                // As it should be.
            }
        }

        static float[] ReadAll(byte[] bytes)
        {
            using var file = new MemoryStream(bytes);
            var picture = ExrFile.Read(file);
            return ExrFile.ReadChannels(file, picture, [picture.Channels[0].Name])[0];
        }
    }

    private static Task Hashes()
    {
        // From the test file of the specification and from Blender.
        Check.Equal(0x13851a76u, Cryptomatte.Hash("bunny"), "a name");
        Check.Equal(Cryptomatte.Hash("Käse"), Cryptomatte.FromFloat(Cryptomatte.ToFloat(Cryptomatte.Hash("Käse"))), "there and back");
        for (var index = 0; index < 20000; index++)
        {
            Check.True(float.IsNormal(Cryptomatte.ToFloat(Cryptomatte.Hash($"object {index}"))), "a number that every program keeps");
        }

        var notes = Cryptomatte.Notes("CryptoObject", [null, "Kettle", "Käse \"1\"", "Kettle"]).ToDictionary(note => note.Key, note => note.Value);
        var manifest = JsonSerializer.Deserialize<Dictionary<string, string>>(notes.Single(note => note.Key.EndsWith("/manifest")).Value)!;
        Check.Equal(2, manifest.Count, "each name once");
        Check.Equal(Cryptomatte.Hash("Kettle").ToString("x8"), manifest["Kettle"], "its number");
        return Task.CompletedTask;
    }

    private static Task Shares()
    {
        // Two pixels: an edge between the first two objects, which are in one group, and one with the third before nothing.
        var coverage = new Coverage(2, 1);
        coverage.Add(new ushort[] { 1, 3 });
        coverage.Add(new ushort[] { 2, 0 });
        coverage.Add(new ushort[] { 2, 0 });
        coverage.Add(new ushort[] { 2, 3 });
        var objects = Read("CryptoObject", [null, "a", "b", "c"]);
        Check.Equal((Cryptomatte.Hash("b"), 0.75f), objects(0, 0), "the most of it first");
        Check.Equal((Cryptomatte.Hash("a"), 0.25f), objects(0, 1), "then the other");
        Check.Equal((Cryptomatte.Hash("c"), 0.5f), objects(1, 0), "half of it is nothing");
        Check.Equal((0u, 0f), objects(1, 1), "which has no name");
        var groups = Read("CryptoGroup", [null, "g", "g", null]);
        Check.Equal((Cryptomatte.Hash("g"), 1f), groups(0, 0), "both are in the group");
        Check.Equal((0u, 0f), groups(1, 0), "the third is in none");
        return Task.CompletedTask;

        Func<int, int, (uint, float)> Read(string layer, string?[] names)
        {
            var channels = Cryptomatte.Channels(layer, 2, coverage, names).ToArray();
            Check.Equal($"{layer}00.r {layer}00.g {layer}00.b {layer}00.a {layer}01.r", string.Join(' ', channels.Take(5).Select(channel => channel.Name)), "names of channels");
            return (pixel, rank) =>
            {
                var values = new float[2];
                channels[rank * 2].Row(0, values);
                var name = Cryptomatte.FromFloat(values[pixel]);
                channels[(rank * 2) + 1].Row(0, values);
                return (name, values[pixel]);
            };
        }
    }

    private static Task TooMany()
    {
        var coverage = new Coverage(1, 1);
        for (ushort index = 1; index <= 9; index++)
        {
            coverage.Add(new[] { index });
        }

        var names = Enumerable.Range(0, 10).Select(index => (uint)index).ToArray();
        var found = new (uint, float)[Coverage.Most];
        Check.Equal(Coverage.Most, coverage.Of(0, 0, names, found), "as many as fit");
        return Task.CompletedTask;
    }

    private static Task Names()
    {
        Check.Equal("Cup|Cup 2|Pot|Cup 3", string.Join('|', PassNames.Different(["Cup", "Cup 2", "Pot", "Cup"])), "counted");
        Check.Equal("Key light 2", PassNames.Plain("Key.light: \"2\""), "without what divides names");
        Check.Equal("Unnamed", PassNames.Plain("…"), "never empty");
        Check.Equal("Vase tall blue é", PassNames.ForMask("Vase, \"tall\", blue é"), "a mask that can be found by name");
        Check.Equal("Unnamed", PassNames.ForMask(" ,"), "a mask is never without a name");
        return Task.CompletedTask;
    }

    private static Task Pictures()
    {
        using var file = File(2, 1,
            Channel("R", ExrKind.Half, [0, 1], 2), Channel("G", ExrKind.Half, [0, 1], 2), Channel("B", ExrKind.Half, [0, 4], 2), Channel("Depth.Z", ExrKind.Float, [2, PassNames.Nothing], 2));
        file.Position = 0;
        var picture = ExrFile.Read(file);
        Check.Equal("Linear light, Depth", string.Join(", ", PassPictures.Of(picture)), "what there is");
        Check.Equal("0 0 0 255 255 255", string.Join(' ', PassPictures.Draw(file, picture, "Linear light")!), "light");
        using var lit = File(1, 1,
            Channel("Light Key.R", ExrKind.Half, [0], 1), Channel("Light Key.G", ExrKind.Half, [1], 1), Channel("Light Key.B", ExrKind.Half, [0], 1));
        lit.Position = 0;
        var lights = ExrFile.Read(lit);
        Check.Equal("Light Key", string.Join(", ", PassPictures.Of(lights)), "a light by its name");
        Check.Equal("0 255 0", string.Join(' ', PassPictures.Draw(lit, lights, "Light Key")!), "the light of one lamp");
        Check.Equal("255 255 255 0 0 0", string.Join(' ', PassPictures.Draw(file, picture, "Depth")!), "what is near is bright");
        Check.True(PassPictures.Draw(file, picture, "Normals") is null, "what isn't there");
        return Task.CompletedTask;
    }
}
