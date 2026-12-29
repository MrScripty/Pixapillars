using System.Runtime.InteropServices;
using Godot;
using Pixapillars.Passes;
using Pixapillars.Scenes;

namespace Pixapillars.App;

/// <summary>
/// Saves what the stage shows as an EXR file with render passes: its light
/// without any correction, and what is where. The stage must be finished.
/// </summary>
public sealed class PassMaker(SceneStage stage, SceneCanvas canvas, Func<string, string?> groupName)
{
    /// <summary>How often each pixel is looked at. Edges are as smooth as this has steps.</summary>
    public const int ManyLooks = 32;
    public const int FewLooks = 16;
    private const int LeastSamples = 16;
    private const string About = "Linear light with the colors of Rec. 709. Normals are in the space of the scene with Z up. Depth is the distance from the plane of the camera in meters.";
    private readonly float[] _halves = Enumerable.Range(0, ushort.MaxValue + 1).Select(bits => (float)BitConverter.UInt16BitsToHalf((ushort)bits)).ToArray();

    /// <summary>Makes the passes and writes them. Afterwards the stage has to be drawn anew.</summary>
    /// <param name="choice">Which passes.</param>
    /// <param name="path">The file. It is written under another name first.</param>
    /// <param name="looks">How often to look at each pixel for data.</param>
    /// <param name="cancel">Ends it early.</param>
    /// <param name="atLight">Is told which light is next, and of how many.</param>
    public async Task SaveAsync(PassChoice choice, string path, int looks, CancellationToken cancel, Action<int, int>? atLight = null)
    {
        var size = stage.FrameSize;
        var channels = new List<ExrChannel>();
        var notes = new Dictionary<string, string>(StringComparer.Ordinal) { ["software"] = "Pixapillars", ["comments"] = About };
        using var shown = stage.Picture.GetImage();
        using var still = ImageTexture.CreateFromImage(shown);
        canvas.Hold(still);
        var samples = stage.Samples;
        PixelStore? lights = null;
        try
        {
            stage.IsHeld = true;

            // Frames of a quick video have too few for soft shadows.
            stage.Samples = Math.Max(samples, LeastSamples);
            stage.IsLinear = true;
            channels.AddRange(Color(string.Empty, await LightAsync(new float[size.X * size.Y * PixelStore.Parts], cancel), size.X, ExrKind.Half));
            if (choice.Lights)
            {
                notes[MixNotes.Name] = stage.MixNotes(PassNames.Plain).Write();
                var store = lights = new PixelStore(path + ".lights", size.X, size.Y);
                var light = new float[size.X * size.Y * PixelStore.Parts];
                var parts = stage.LightParts(PassNames.Plain);
                foreach (var (part, index) in parts.Select((part, index) => (part, index)))
                {
                    atLight?.Invoke(index + 1, parts.Count);
                    stage.Only = part;
                    await LightAsync(light, cancel);
                    var number = await Task.Run(() => store.Add(light), cancel);
                    channels.AddRange("RGB".Select((color, place) =>
                        new ExrChannel($"{PassNames.Light} {part.Name}.{color}", ExrKind.Half, (row, into) => store.Read(number, place, row, into))));
                }

                stage.Only = null;
            }

            stage.IsLinear = false;
            if (choice.HasData)
            {
                await AddDataAsync(choice, channels, notes, size, looks, cancel);
            }

            await Task.Run(() => Save(path, size, channels, notes, cancel), cancel);
        }
        finally
        {
            lights?.Dispose();
            stage.IsHeld = false;
            stage.Only = null;
            stage.IsLinear = false;
            stage.Samples = samples;
            canvas.Hold(null);
        }
    }

    /// <summary>What the stage shows in linear light. It is as bright as in the finished picture, but nothing is fitted to a screen.</summary>
    /// <param name="sum">Gets it, as three numbers for each pixel.</param>
    /// <param name="cancel">Ends it early.</param>
    private async Task<float[]> LightAsync(float[] sum, CancellationToken cancel)
    {
        Array.Clear(sum);
        await stage.SumAsync(canvas, (pixels, share) => Add(pixels, sum, value => value * share), cancel);
        return sum;
    }

    private async Task AddDataAsync(PassChoice choice, List<ExrChannel> channels, Dictionary<string, string> notes, Vector2I size, int looks, CancellationToken cancel)
    {
        var pixels = size.X * size.Y;
        var color = choice.BaseColor ? new float[pixels * 3] : null;
        var normal = choice.Normals ? new float[pixels * 3] : null;
        var coverage = choice.Masks ? new Coverage(size.X, size.Y) : null;
        var things = stage.BeginData();
        var rested = Time.GetTicksMsec();
        try
        {
            for (var look = 0; look < looks; look++)
            {
                if (color is not null)
                {
                    await TakeAsync(SurfaceData.Color, look, data => Add(data, color, value => value / looks));
                }

                if (normal is not null)
                {
                    await TakeAsync(SurfaceData.Normal, look, data => Add(data, normal, value => ((value * 2) - 1) / looks, leavesNothing: true));
                }

                if (coverage is not null)
                {
                    await TakeAsync(SurfaceData.Mark, look, data => coverage.Add(Marks(data)));
                }
            }

            if (choice.Depth)
            {
                // Distances aren't averaged: between two objects there is nothing.
                var depth = new float[pixels];
                var furthest = stage.Furthest;
                await TakeAsync(SurfaceData.Distance, 0, data => Distances(data, depth, furthest));
                channels.Add(new ExrChannel(PassNames.Depth, ExrKind.Float, (row, into) => depth.AsSpan(row * size.X, size.X).CopyTo(into)));
            }
        }
        finally
        {
            stage.EndData();
        }

        if (color is not null)
        {
            channels.AddRange(Color($"{PassNames.BaseColor}.", color, size.X, ExrKind.Half));
        }

        if (normal is not null)
        {
            channels.AddRange(Color($"{PassNames.Normal}.", normal, size.X, ExrKind.Half, "XYZ"));
        }

        if (coverage is not null)
        {
            var objects = PassNames.Different(things.Select(thing => PassNames.ForMask(thing.Name)));
            var ids = things.Select(thing => thing.Group).OfType<string>().Distinct().ToArray();
            var called = ids.Zip(PassNames.Different(ids.Select(id => PassNames.ForMask(groupName(id) ?? id)))).ToDictionary(pair => pair.First, pair => pair.Second);
            var groups = things.Select(thing => thing.Group is { } group ? called[group] : null);
            AddMasks(PassNames.Objects, [null, .. objects]);
            AddMasks(PassNames.Groups, [null, .. groups]);

            void AddMasks(string layer, string?[] names)
            {
                if (names.Any(name => name is not null))
                {
                    channels.AddRange(Cryptomatte.Channels(layer, size.X, coverage, names));
                    foreach (var (name, note) in Cryptomatte.Notes(layer, names))
                    {
                        notes[name] = note;
                    }
                }
            }
        }

        async Task TakeAsync(SurfaceData data, int look, Action<byte[]> take)
        {
            cancel.ThrowIfCancellationRequested();
            if (Time.GetTicksMsec() - rested > SceneStage.Burst)
            {
                await Frames.DrawnAsync(canvas);
                rested = Time.GetTicksMsec();
            }

            stage.DrawData(data, look, looks);
            Frames.Force();
            take(stage.ReadData());
        }
    }

    private static IEnumerable<ExrChannel> Color(string pass, float[] values, int width, ExrKind kind, string parts = "RGB") => parts.Select((part, place) =>
        new ExrChannel($"{pass}{part}", kind, (row, into) =>
        {
            for (int x = 0, from = (row * width * 3) + place; x < width; x++, from += 3)
            {
                into[x] = values[from];
            }
        }));

    private static void Save(string path, Vector2I size, IReadOnlyList<ExrChannel> channels, IReadOnlyDictionary<string, string> notes, CancellationToken cancel)
    {
        var part = path + ".part";
        try
        {
            using (var file = File.Create(part))
            {
                ExrFile.Write(file, size.X, size.Y, channels, notes, cancel);
            }

            File.Move(part, path);
        }
        finally
        {
            File.Delete(part);
        }
    }

    /// <summary>Adds the colors of a picture to a sum.</summary>
    private void Add(byte[] data, float[] sum, Func<float, float> change, bool leavesNothing = false)
    {
        var changed = _halves.Select(change).ToArray();
        Parallel.For(0, Math.Max(1, sum.Length / 30000), (part, _) =>
        {
            var parts = Math.Max(1, sum.Length / 30000);
            var pixels = MemoryMarshal.Cast<byte, ushort>(data);
            var count = sum.Length / 3;
            for (var pixel = (int)((long)count * part / parts); pixel < (long)count * (part + 1) / parts; pixel++)
            {
                var (from, to) = (pixel * 4, pixel * 3);
                if (leavesNothing && pixels[from] == 0 && pixels[from + 1] == 0 && pixels[from + 2] == 0)
                {
                    continue;
                }

                sum[to] += changed[pixels[from]];
                sum[to + 1] += changed[pixels[from + 1]];
                sum[to + 2] += changed[pixels[from + 2]];
            }
        });
    }

    private ushort[] Marks(byte[] data)
    {
        var marks = new ushort[data.Length / 8];
        var pixels = MemoryMarshal.Cast<byte, ushort>(data);
        for (var index = 0; index < marks.Length; index++)
        {
            marks[index] = (ushort)_halves[pixels[index * 4]];
        }

        return marks;
    }

    private void Distances(byte[] data, float[] depth, float furthest)
    {
        var pixels = MemoryMarshal.Cast<byte, ushort>(data);
        for (var index = 0; index < depth.Length; index++)
        {
            var (far, middle, near) = (_halves[pixels[index * 4]], _halves[pixels[(index * 4) + 1]], _halves[pixels[(index * 4) + 2]]);
            var part = (far + ((middle + (near / 1024)) / 1024)) / 1024;
            depth[index] = part == 0 ? PassNames.Nothing : part * furthest;
        }
    }
}
