using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Pixapillars.Grading;

/// <summary>Crispen refused something, or isn't answering. The message can be shown to the user.</summary>
public sealed class CrispenException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// Has Crispen, the color grading library, do its work in a program of its
/// own without a window. They talk through its standard input and output, so
/// no port is open and it ends with this app, however that ends. It starts
/// with the first request, and again if it was lost. Requests are answered
/// one at a time.
/// </summary>
public sealed class CrispenClient(string program, string folder) : IDisposable
{
    public const string ProgramVariable = "PIXAPILLARS_CRISPEN";

    /// <summary>
    /// What all pictures are given to Crispen as. A grade depends on it, so a
    /// file in another color space would come out unlike its color table.
    /// </summary>
    private const string ColorSpace = "srgb";
    private const string ProgramName = "crispen-rpc";
    private const string Protocol = "2025-06-18";
    private const int TableSize = 33;
    private static readonly TimeSpan StartLimit = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan AnswerLimit = TimeSpan.FromSeconds(60);
    private readonly SemaphoreSlim _turn = new(1, 1);
    private Process? _process;
    private long _lastId;
    private long _sampleClip;
    private bool _disposed;

    /// <summary>The program named by the environment or found on the path, or null.</summary>
    public static string? Find()
    {
        if (Environment.GetEnvironmentVariable(ProgramVariable) is { Length: > 0 } named)
        {
            return File.Exists(named) ? named : null;
        }

        return (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Select(place => Path.Combine(place, ProgramName))
            .FirstOrDefault(File.Exists);
    }

    /// <summary>Turns the colors of a grade into a table that takes and gives sRGB.</summary>
    public Task<ColorTable> BakeAsync(Grade grade, CancellationToken cancellationToken) => InTurnAsync(
        async () =>
        {
            var path = Path.Combine(folder, "grade.cube");
            await CallAsync("adjust_node", new JsonObject { ["clip"] = _sampleClip, ["params"] = grade.Colors.ToParams() }, cancellationToken).ConfigureAwait(false);
            var answer = await CallAsync(
                "export_lut",
                new JsonObject { ["clip"] = _sampleClip, ["path"] = path, ["size"] = TableSize, ["overwrite"] = true },
                cancellationToken).ConfigureAwait(false);
            if (answer["left_out"] is not JsonArray { Count: 0 })
            {
                throw new CrispenException("Crispen couldn't put this grade in a color table");
            }

            return ColorTable.Parse(await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false));
        },
        cancellationToken);

    /// <summary>Grades an image file with sRGB values at full quality, with everything a table can't hold, into a new sRGB PNG file.</summary>
    public Task FinishAsync(string source, Grade grade, string target, CancellationToken cancellationToken) => InTurnAsync(
        async () =>
        {
            var clip = await ImportAsync(source, cancellationToken).ConfigureAwait(false);
            await CallAsync("adjust_node", new JsonObject { ["clip"] = clip, ["params"] = grade.ToParams() }, cancellationToken).ConfigureAwait(false);
            await CallAsync("export_frame", new JsonObject { ["clip"] = clip, ["path"] = target, ["format"] = "png8" }, cancellationToken).ConfigureAwait(false);
            await CallAsync("remove_clip", new JsonObject { ["clip"] = clip }, cancellationToken).ConfigureAwait(false);
            return true;
        },
        cancellationToken);

    public void Dispose()
    {
        _disposed = true;
        Stop();
    }

    private async Task<T> InTurnAsync<T>(Func<Task<T>> work, CancellationToken cancellationToken)
    {
        await _turn.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_process is not { HasExited: false })
            {
                await StartAsync(cancellationToken).ConfigureAwait(false);
            }

            return await work().ConfigureAwait(false);
        }
        catch (Exception error) when (error is IOException or InvalidOperationException or System.ComponentModel.Win32Exception or JsonException or OperationCanceledException)
        {
            // An answer may still be under way, which the next request must not mistake for its own.
            Stop();
            if (cancellationToken.IsCancellationRequested || _disposed)
            {
                throw new OperationCanceledException("Color grading was stopped", error, cancellationToken);
            }

            throw new CrispenException(error is OperationCanceledException ? "Crispen didn't answer in time" : $"Crispen stopped working. {error.Message}", error);
        }
        finally
        {
            _turn.Release();
        }
    }

    private async Task StartAsync(CancellationToken cancellationToken)
    {
        Stop();
        Directory.CreateDirectory(folder);
        var start = new ProcessStartInfo(program)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            WorkingDirectory = folder,
        };
        start.ArgumentList.Add("mcp");
        _process = Process.Start(start) ?? throw new CrispenException("Crispen didn't start");

        // Its log is of no use here, but a full pipe would stop it.
        _process.ErrorDataReceived += (_, _) => { };
        _process.BeginErrorReadLine();
        await RequestAsync(
            "initialize",
            new JsonObject
            {
                ["protocolVersion"] = Protocol,
                ["capabilities"] = new JsonObject(),
                ["clientInfo"] = new JsonObject { ["name"] = "pixapillars", ["version"] = "1" },
            },
            StartLimit,
            cancellationToken).ConfigureAwait(false);
        await SendAsync(new JsonObject { ["jsonrpc"] = "2.0", ["method"] = "notifications/initialized" }, cancellationToken).ConfigureAwait(false);

        // Tables are baked from a clip's grade, so it needs one, whatever it shows.
        var sample = Path.Combine(folder, "sample.png");
        await File.WriteAllBytesAsync(sample, SamplePng, cancellationToken).ConfigureAwait(false);
        _sampleClip = await ImportAsync(sample, cancellationToken).ConfigureAwait(false);
    }

    private async Task<long> ImportAsync(string path, CancellationToken cancellationToken)
    {
        var clip = await CallAsync("import_media", new JsonObject { ["path"] = path, ["color_space"] = ColorSpace }, cancellationToken).ConfigureAwait(false);
        return clip["clip"] is JsonValue value && value.TryGetValue<long>(out var id)
            ? id
            : throw new CrispenException("Crispen didn't take the image");
    }

    /// <summary>Calls one of Crispen's methods and returns its answer, which is always an object.</summary>
    private async Task<JsonObject> CallAsync(string method, JsonObject arguments, CancellationToken cancellationToken)
    {
        var result = await RequestAsync(
            "tools/call", new JsonObject { ["name"] = method, ["arguments"] = arguments }, AnswerLimit, cancellationToken).ConfigureAwait(false);
        return CrispenContract.ReadToolAnswer(result);
    }

    private async Task<JsonObject> RequestAsync(string method, JsonObject parameters, TimeSpan limit, CancellationToken cancellationToken)
    {
        using var timer = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timer.CancelAfter(limit);
        var id = ++_lastId;
        await SendAsync(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = method, ["params"] = parameters }, timer.Token).ConfigureAwait(false);
        while (await _process!.StandardOutput.ReadLineAsync(timer.Token).ConfigureAwait(false) is { } line)
        {
            if (CrispenContract.ReadResult(line, id) is { } result)
            {
                return result;
            }
        }

        throw new IOException("It ended without an answer.");
    }

    private async Task SendAsync(JsonObject message, CancellationToken cancellationToken)
    {
        await _process!.StandardInput.WriteLineAsync(message.ToJsonString().AsMemory(), cancellationToken).ConfigureAwait(false);
        await _process.StandardInput.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    private void Stop()
    {
        if (Interlocked.Exchange(ref _process, null) is not { } process)
        {
            return;
        }

        try
        {
            process.Kill();
        }
        catch (InvalidOperationException)
        {
            // It had ended already.
        }

        process.Dispose();
    }

    /// <summary>A small grey square.</summary>
    private static byte[] SamplePng => Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAABAAAAAQCAIAAACQkWg2AAAAFElEQVR42mNoIBEwjGoY1TB8NQAAJYSAELxv8c8AAAAASUVORK5CYII=");
}

/// <summary>Checks what Crispen sends before anything uses it.</summary>
public static class CrispenContract
{
    /// <summary>Returns the result of the request with this number, or null for a line that isn't its answer.</summary>
    public static JsonObject? ReadResult(string line, long id)
    {
        if (string.IsNullOrWhiteSpace(line))
        {
            return null;
        }

        if (JsonNode.Parse(line) is not JsonObject message)
        {
            throw new JsonException("It sent something that isn't an answer.");
        }

        if (message["id"] is not JsonValue number || !number.TryGetValue<long>(out var answered) || answered != id)
        {
            return null;
        }

        if (message["error"] is JsonObject error)
        {
            throw new CrispenException($"Crispen refused: {Text(error["message"]) ?? "no reason given"}");
        }

        return message["result"] as JsonObject ?? throw new JsonException("Its answer has no result.");
    }

    public static JsonObject ReadToolAnswer(JsonObject result)
    {
        var text = (result["content"] as JsonArray)?.OfType<JsonObject>().Select(part => Text(part["text"])).FirstOrDefault(part => part is not null);
        if (result["isError"] is JsonValue failed && failed.TryGetValue<bool>(out var hasFailed) && hasFailed)
        {
            throw new CrispenException($"Crispen refused: {text ?? "no reason given"}");
        }

        return text is null ? [] : JsonNode.Parse(text) as JsonObject ?? throw new JsonException("Its answer isn't an object.");
    }

    private static string? Text(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
}
