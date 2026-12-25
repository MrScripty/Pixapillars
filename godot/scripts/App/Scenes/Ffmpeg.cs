using System.Diagnostics;
using System.Text;

namespace Pixapillars.App;

public sealed class FfmpegException(string message) : Exception(message);

/// <summary>
/// FFmpeg, which reads and writes videos and sounds. It isn't part of the app
/// but of most Linux desktops, so everything else works without it.
/// </summary>
public static class Ffmpeg
{
    public const string Missing = "FFmpeg isn't installed. Pixapillars needs it for videos and sounds";
    private const int MostWords = 4000;
    private static readonly Lazy<string?> Program = new(() => (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
        .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
        .Where(Path.IsPathRooted)
        .Select(folder => Path.Combine(folder, "ffmpeg"))
        .FirstOrDefault(File.Exists));

    public static bool IsAvailable => Program.Value is not null;

    /// <summary>Runs it to its end. What <paramref name="feed"/> writes is its input.</summary>
    /// <exception cref="FfmpegException">It isn't there or it failed.</exception>
    public static async Task RunAsync(IEnumerable<string> arguments, Func<Stream, Task>? feed, CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo(Program.Value ?? throw new FfmpegException(Missing))
        {
            RedirectStandardInput = true,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        using var process = Process.Start(start) ?? throw new FfmpegException("FFmpeg couldn't be started");
        try
        {
            var words = ReadAsync(process.StandardError);
            var output = ReadAsync(process.StandardOutput);
            IOException? broken = null;
            try
            {
                if (feed is not null)
                {
                    await feed(process.StandardInput.BaseStream);
                }

                process.StandardInput.Close();
            }
            catch (IOException error)
            {
                // It ended before it had everything. Its own words say why.
                broken = error;
            }

            await process.WaitForExitAsync(cancellationToken);
            await output;
            var said = await words;
            if (process.ExitCode != 0 || broken is not null)
            {
                throw new FfmpegException(said.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault() ?? "FFmpeg failed");
            }
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync(CancellationToken.None);
            }
        }
    }

    /// <summary>Reads everything, so that it never waits, and keeps the end.</summary>
    private static async Task<string> ReadAsync(StreamReader reader)
    {
        var words = new StringBuilder();
        var buffer = new char[1024];
        int read;
        while ((read = await reader.ReadAsync(buffer)) > 0)
        {
            words.Append(buffer, 0, read);
            if (words.Length > MostWords)
            {
                words.Remove(0, words.Length - MostWords);
            }
        }

        return words.ToString();
    }
}
