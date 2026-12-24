using System.Buffers.Binary;
using System.Text;
using Pixapillars.Scenes;

namespace Pixapillars.Tests;

public static class FilmTests
{
    public static IEnumerable<(string, Func<Task>)> All =>
    [
        ("a video gets its sounds at their time", SoundsInTime),
        ("a part of the shots has only the sounds in it", PartOnly),
        ("a video without sounds has no track for them", Silent),
        ("loudness is read from a WAV file", ReadsLoudness),
        ("a damaged WAV file is refused", RefusesDamaged),
        ("a PDF finds its pages", WritesPdf),
    ];

    private static readonly Viewpoint View = new(default, 0, 0, 4, 50);

    private static Timeline Shots() => new(new Scene("s", "Yard", DateTimeOffset.Now)
    {
        Shots = [new Shot("1", "1", View) { Length = 48 }, new Shot("2", "2", View) { Length = 48 }],
        Sounds =
        [
            new SoundClip("a", "A", "a.wav", "1", 12, 24) { Seconds = 9, Skip = 6, FadeIn = 12, Volume = 0.5f },
            new SoundClip("b", "B", "b.wav", "1", 36, 48) { Seconds = 9, FadeOut = 24 },
            new SoundClip("c", "C", "c.wav", "2", 0, 24) { Seconds = 9, Volume = 0 },
        ],
    });

    private static string After(IReadOnlyList<string> arguments, string name) => arguments[arguments.ToList().IndexOf(name) + 1];

    private static Task SoundsInTime()
    {
        var arguments = new Film(640, 360, 0, 96).Arguments(Shots(), clip => $"/s/{clip.File}", "/out/x.mp4");
        Check.Equal("pipe:0 /s/a.wav /s/b.wav", string.Join(' ', arguments.Where((_, index) => index > 0 && arguments[index - 1] == "-i")), "inputs");
        var filter = After(arguments, "-filter_complex");
        Check.True(filter.Contains("[1:a]aresample=48000,aformat=channel_layouts=stereo,atrim=start=0.25:duration=1,asetpts=PTS-STARTPTS,volume=0.5,afade=t=in:st=0:d=0.5,adelay=500:all=1[s0]"), filter);
        Check.True(filter.Contains("afade=t=out:st=1:d=1,adelay=1500:all=1[s1];[s0][s1]amix=inputs=2"), filter);
        Check.Equal(("640x360", "4", "/out/x.mp4"), (After(arguments, "-s"), After(arguments, "-t"), arguments[^1]), "size and length");
        return Task.CompletedTask;
    }

    private static Task PartOnly()
    {
        var arguments = new Film(640, 360, 48, 48).Arguments(Shots(), clip => clip.File, "x.mp4");
        var filter = After(arguments, "-filter_complex");
        Check.True(!filter.Contains("[2:a]") && filter.Contains("afade=t=out:st=1:d=1,atrim=start=0.5,asetpts=PTS-STARTPTS[s0]"), filter);
        return Task.CompletedTask;
    }

    private static Task Silent()
    {
        var arguments = new Film(640, 360, 0, 10).Arguments(Shots(), clip => clip.File, "x.mp4");
        Check.True(!arguments.Contains("-filter_complex") && !arguments.Contains("-c:a"), "no sound");
        return Task.CompletedTask;
    }

    private static byte[] Wav(int bits = 16)
    {
        var data = new byte[48000 * 4];
        BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(24000 * 4), -16384);
        var head = new byte[44 + 10];
        "RIFF"u8.CopyTo(head);
        "WAVEfmt "u8.CopyTo(head.AsSpan(8));
        head[16] = 16;
        head[20] = 1;
        head[22] = 2;
        BinaryPrimitives.WriteInt32LittleEndian(head.AsSpan(24), 48000);
        head[32] = 4;
        head[34] = (byte)bits;

        // Another part in between, with an odd length.
        "LIST"u8.CopyTo(head.AsSpan(36));
        head[40] = 1;
        "data"u8.CopyTo(head.AsSpan(46));
        BinaryPrimitives.WriteInt32LittleEndian(head.AsSpan(50), data.Length);
        return [.. head, .. data];
    }

    private static Task ReadsLoudness()
    {
        var (peaks, seconds) = Loudness.Read(Wav());
        Check.Equal((50, 1.0), (peaks.Length, seconds), "one second");
        Check.Equal((0.5f, 0f, 0f), (peaks[25], peaks[24], peaks[26]), "in the middle");
        return Task.CompletedTask;
    }

    private static Task RefusesDamaged()
    {
        foreach (var bytes in new[] { [], Encoding.ASCII.GetBytes("RIFFxxxxWAVEdata"), Wav(24), Wav()[..40] })
        {
            try
            {
                Loudness.Read(bytes);
                Check.True(false, "was read");
            }
            catch (InvalidDataException)
            {
                // As it should be.
            }
        }

        return Task.CompletedTask;
    }

    private static Task WritesPdf()
    {
        using var file = new MemoryStream();
        PdfBook.Write(file, [([1, 2, 3], 20, 10), ([4, 5], 20, 10)], 841.89, 595.28);
        var text = Encoding.Latin1.GetString(file.ToArray());
        var table = int.Parse(text[(text.IndexOf("startxref\n", StringComparison.Ordinal) + 10)..].Split('\n')[0]);
        Check.True(text[table..].StartsWith("xref\n0 9\n", StringComparison.Ordinal), "the table is where it says");
        var starts = text[table..].Split('\n').Skip(3).Take(8).Select(line => int.Parse(line[..10])).ToArray();
        Check.True(starts.Select((start, index) => text[start..].StartsWith($"{index + 1} 0 obj", StringComparison.Ordinal)).All(found => found), "and every object");
        Check.True(text.Contains("/Count 2 /Kids [3 0 R 6 0 R]", StringComparison.Ordinal), "pages");
        return Task.CompletedTask;
    }
}
