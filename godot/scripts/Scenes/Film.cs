using System.Buffers.Binary;
using System.Globalization;

namespace Pixapillars.Scenes;

/// <summary>What a video is made of, for the program that writes it: FFmpeg, which gets the pictures one after another.</summary>
/// <param name="Width">In pixels, like the height an even number.</param>
/// <param name="Height">In pixels.</param>
/// <param name="From">The first frame of the whole that is in it.</param>
/// <param name="Length">How many frames it has.</param>
public sealed record Film(int Width, int Height, int From, int Length)
{
    /// <summary>The arguments that make an MP4 file with the sounds of the timeline.</summary>
    /// <param name="timeline">Where the sounds are.</param>
    /// <param name="pathOf">The path of a sound's file.</param>
    /// <param name="target">The file to write.</param>
    public IReadOnlyList<string> Arguments(Timeline timeline, Func<SoundClip, string> pathOf, string target)
    {
        List<string> arguments =
        [
            "-hide_banner", "-loglevel", "error", "-nostdin", "-y",
            "-f", "rawvideo", "-pix_fmt", "rgb24", "-s", $"{Width}x{Height}", "-r", Text(timeline.Rate), "-i", "pipe:0",
        ];
        var heard = timeline.Sounds.Where(sound => sound.Clip.Volume > 0 && sound.Start < From + Length && sound.Start + sound.Clip.Length > From).ToArray();
        foreach (var (clip, _) in heard)
        {
            arguments.AddRange(["-i", pathOf(clip)]);
        }

        if (heard.Length > 0)
        {
            var parts = heard.Select((sound, index) => $"[{index + 1}:a]{Filter(sound.Clip, sound.Start - From, timeline.Rate)}[s{index}]");
            var all = string.Concat(Enumerable.Range(0, heard.Length).Select(index => $"[s{index}]"));
            arguments.AddRange(
            [
                "-filter_complex", $"{string.Join(';', parts)};{all}amix=inputs={heard.Length}:normalize=0:dropout_transition=0,alimiter=limit=0.97:level=disabled,apad[sound]",
                "-map", "0:v", "-map", "[sound]", "-c:a", "aac", "-b:a", "192k",
            ]);
        }

        // Without the matrix, players guess how the colors were stored.
        arguments.AddRange(
        [
            "-vf", "scale=out_color_matrix=bt709:out_range=tv",
            "-c:v", "libx264", "-preset", "medium", "-crf", "17", "-pix_fmt", "yuv420p",
            "-colorspace", "bt709", "-color_primaries", "bt709", "-color_trc", "iec61966-2-1", "-color_range", "tv",
            "-movflags", "+faststart", "-t", Text(Length / (double)timeline.Rate), "-f", "mp4", target,
        ]);
        return arguments;
    }

    /// <summary>What happens to one sound that starts some frames after the video does, or before it.</summary>
    private static string Filter(SoundClip clip, int start, int rate)
    {
        var length = clip.Length / (double)rate;
        var filter = $"aresample=48000,aformat=channel_layouts=stereo,atrim=start={Text(clip.Skip / (double)rate)}:duration={Text(length)},asetpts=PTS-STARTPTS,volume={Text(clip.Volume)}";
        if (clip.FadeIn > 0)
        {
            filter += $",afade=t=in:st=0:d={Text(clip.FadeIn / (double)rate)}";
        }

        if (clip.FadeOut > 0)
        {
            filter += $",afade=t=out:st={Text(Math.Max(0, length - (clip.FadeOut / (double)rate)))}:d={Text(clip.FadeOut / (double)rate)}";
        }

        return start >= 0
            ? $"{filter},adelay={Text(Math.Round(start * 1000.0 / rate))}:all=1"
            : $"{filter},atrim=start={Text(-start / (double)rate)},asetpts=PTS-STARTPTS";
    }

    private static string Text(double number) => number.ToString("0.######", CultureInfo.InvariantCulture);
}

/// <summary>How loud a sound is over its length, to draw it.</summary>
public static class Loudness
{
    /// <summary>How many values there are for each second.</summary>
    public const int PerSecond = 50;

    /// <summary>The loudest value of each part of a WAV file with 16 bits, between 0 and 1.</summary>
    /// <exception cref="InvalidDataException">It isn't such a file.</exception>
    public static (float[] Peaks, double Seconds) Read(ReadOnlySpan<byte> wav)
    {
        if (wav.Length < 12 || !wav[..4].SequenceEqual("RIFF"u8) || !wav[8..12].SequenceEqual("WAVE"u8))
        {
            throw new InvalidDataException("This isn't a WAV file.");
        }

        var (rate, frame) = (0, 0);
        for (var at = 12; at + 8 <= wav.Length;)
        {
            var name = wav.Slice(at, 4);
            var size = (int)Math.Min(BinaryPrimitives.ReadUInt32LittleEndian(wav[(at + 4)..]), (uint)(wav.Length - at - 8));
            var body = wav.Slice(at + 8, size);
            if (name.SequenceEqual("fmt "u8) && size >= 16)
            {
                rate = BinaryPrimitives.ReadInt32LittleEndian(body[4..]);
                frame = BinaryPrimitives.ReadUInt16LittleEndian(body[12..]);
                if (BinaryPrimitives.ReadUInt16LittleEndian(body[14..]) != 16)
                {
                    break;
                }
            }
            else if (name.SequenceEqual("data"u8) && rate > 0 && frame >= 2)
            {
                var part = Math.Max(1, rate / PerSecond) * frame;
                var peaks = new float[(size + part - 1) / part];
                for (var index = 0; index < peaks.Length; index++)
                {
                    var loudest = 0;
                    var end = Math.Min(size, (index + 1) * part);
                    for (var sample = index * part; sample + 1 < end; sample += 2)
                    {
                        loudest = Math.Max(loudest, Math.Abs((int)BinaryPrimitives.ReadInt16LittleEndian(body[sample..])));
                    }

                    peaks[index] = loudest / 32768f;
                }

                return (peaks, size / (double)frame / rate);
            }

            at += 8 + size + (size & 1);
        }

        throw new InvalidDataException("This WAV file can't be read.");
    }
}
