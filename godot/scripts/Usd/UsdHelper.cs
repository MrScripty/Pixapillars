using System.Diagnostics;
using System.Text.Json;

namespace Pixapillars.Usd;

/// <summary>A file couldn't be read or written. The message can be shown to the user.</summary>
public sealed class UsdException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>How far the helper is.</summary>
public sealed record UsdProgress(int Done, int Total, string Words);

/// <summary>
/// Runs the helper program that has OpenUSD. It is a program of its own, so a
/// broken file can't take the app down with it. It runs once for each task and
/// says a line of JSON for each thing that happened.
/// </summary>
public sealed class UsdHelper(string python, string program)
{
    /// <summary>Names the Python that has OpenUSD.</summary>
    public const string PythonVariable = "PIXAPILLARS_USD";

    /// <summary>The version of what the helper writes that this app understands.</summary>
    public const int Version = 1;

    private const int LongestLine = 1 << 20;
    private const int MostErrors = 4000;
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(4);

    /// <summary>The Python named by the environment, or null.</summary>
    public static string? FindPython() =>
        Environment.GetEnvironmentVariable(PythonVariable) is { Length: > 0 } named && File.Exists(named) ? named : null;

    /// <summary>Has it do one thing, and returns what came of it.</summary>
    /// <exception cref="UsdException">It didn't work.</exception>
    public async Task<JsonElement> RunAsync(IReadOnlyList<string> arguments, IProgress<UsdProgress>? progress, CancellationToken cancellationToken)
    {
        // Isolated: neither the folder it starts in nor the environment can lead it to other code.
        var start = new ProcessStartInfo(python)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Path.GetTempPath(),
        };
        foreach (var argument in arguments.Prepend(program).Prepend("-B").Prepend("-I"))
        {
            start.ArgumentList.Add(argument);
        }

        using var process = new Process { StartInfo = start };
        try
        {
            process.Start();
        }
        catch (System.ComponentModel.Win32Exception error)
        {
            throw new UsdException("The program that reads USD can't be started.", error);
        }

        try
        {
            // It works for as long as this stays open.
            var errors = LastOfAsync(process.StandardError, cancellationToken);
            JsonElement? result = null;
            string? refusal = null;
            while (await process.StandardOutput.ReadLineAsync(cancellationToken).ConfigureAwait(false) is { } line)
            {
                switch (Read(line))
                {
                    case UsdProgress step:
                        progress?.Report(step);
                        break;
                    case string words:
                        refusal = words;
                        break;
                    case JsonElement found:
                        result = found;
                        break;
                }
            }

            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            if (process.ExitCode == 0 && result is { } answer)
            {
                return answer;
            }

            throw new UsdException(refusal ?? Problem(await errors.ConfigureAwait(false)));
        }
        finally
        {
            await EndAsync(process).ConfigureAwait(false);
        }
    }

    /// <summary>Asks it to clean up and end, and ends it when it doesn't.</summary>
    private static async Task EndAsync(Process process)
    {
        try
        {
            process.StandardInput.Close();
        }
        catch (IOException)
        {
            // It is gone.
        }

        using var patience = new CancellationTokenSource(Patience);
        try
        {
            await process.WaitForExitAsync(patience.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
        }
    }

    /// <summary>What a line says: progress, a refusal in words, a result, or null when it isn't one of the helper's.</summary>
    public static object? Read(string line)
    {
        if (line.Length > LongestLine || !line.StartsWith('{'))
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(line);
            var root = document.RootElement;
            if (root.TryGetProperty("error", out var error))
            {
                return error.GetString() ?? string.Empty;
            }

            if (root.TryGetProperty("result", out var result))
            {
                return result.Clone();
            }

            return new UsdProgress(root.GetProperty("done").GetInt32(), root.GetProperty("total").GetInt32(), root.GetProperty("words").GetString() ?? string.Empty);
        }
        catch (Exception problem) when (problem is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            return null;
        }
    }

    private static string Problem(string errors)
    {
        if (errors.Contains("No module named", StringComparison.Ordinal))
        {
            return "OpenUSD isn't installed as it should be. Run ./launcher.sh --get-usd again.";
        }

        var last = errors.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault();
        return last is null ? "The program that reads USD stopped." : $"The program that reads USD stopped. {(last.Length > 300 ? last[..300] : last)}";
    }

    /// <summary>The end of what a program complains about. All of it is read, or the program would wait.</summary>
    private static async Task<string> LastOfAsync(StreamReader reader, CancellationToken cancellationToken)
    {
        var kept = string.Empty;
        var buffer = new char[4096];
        try
        {
            while (await reader.ReadAsync(buffer, cancellationToken).ConfigureAwait(false) is > 0 and var count)
            {
                kept += new string(buffer, 0, count);
                kept = kept.Length > MostErrors ? kept[^MostErrors..] : kept;
            }
        }
        catch (Exception error) when (error is OperationCanceledException or IOException or ObjectDisposedException)
        {
            // It was stopped, so nobody asks.
        }

        return kept;
    }
}
