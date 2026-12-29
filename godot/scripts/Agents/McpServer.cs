using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Pixapillars.Agents;

/// <summary>
/// Speaks the Model Context Protocol over a pair of streams, with one JSON
/// message in each line. Since July 2026 every request says by itself which
/// version it is in; clients from before open with a handshake. Both work.
/// </summary>
/// <param name="version">The version of the app.</param>
/// <param name="tools">What agents can do.</param>
/// <param name="call">Does it. The arguments have been checked.</param>
public sealed class McpServer(string version, IReadOnlyList<AgentTool> tools, Func<AgentCall, CancellationToken, Task<JsonObject>> call)
{
    public const string Modern = "2026-07-28";
    private const string Prefix = "io.modelcontextprotocol/";
    private const int LongestLine = AgentWire.LongestQuestion;
    private const int CacheMilliseconds = 3_600_000;
    private const int BadJson = -32700;
    private const int BadRequest = -32600;
    private const int NoMethod = -32601;
    private const int BadParams = -32602;
    private const int Broken = -32603;
    private const int OtherVersion = -32022;

    /// <summary>Those with a handshake, the newest first.</summary>
    private static readonly string[] Legacy = ["2025-11-25", "2025-06-18", "2025-03-26", "2024-11-05"];
    private static readonly TimeSpan LastWords = TimeSpan.FromSeconds(2);
    private readonly ConcurrentDictionary<string, CancellationTokenSource> _running = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _writes = new(1, 1);
    private bool _hasShakenHands;
    private string _client = AgentWire.UnknownAgent;

    /// <summary>Answers until the input ends.</summary>
    public async Task RunAsync(Stream input, Stream output, CancellationToken cancel = default)
    {
        using var closing = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        var lines = new LineReader(input, LongestLine);
        var work = new List<Task>();
        while (await lines.NextAsync(cancel) is { } line)
        {
            work.RemoveAll(task => task.IsCompleted);
            work.Add(TakeAsync(line, output, closing.Token));
        }

        closing.CancelAfter(LastWords);
        await Task.WhenAll(work);
    }

    /// <summary>Begins to work on a message. What has to happen in order is done before this returns.</summary>
    private Task TakeAsync(ReadLine line, Stream output, CancellationToken closing)
    {
        JsonElement message;
        try
        {
            if (line.IsTooLong)
            {
                return WriteAsync(output, Failure(null, BadRequest, $"A message can have {LongestLine} bytes."));
            }

            using var document = JsonDocument.Parse(line.Bytes);
            message = document.RootElement.Clone();
        }
        catch (JsonException)
        {
            return WriteAsync(output, Failure(null, BadJson, "This isn't JSON."));
        }

        if (message.ValueKind != JsonValueKind.Object || !(message.TryGetProperty("jsonrpc", out var protocol) && protocol.ValueKind == JsonValueKind.String && protocol.ValueEquals("2.0")))
        {
            return WriteAsync(output, Failure(null, BadRequest, "Each line has to be one JSON-RPC 2.0 message."));
        }

        var hasId = message.TryGetProperty("id", out var id);
        if (hasId && !(id.ValueKind == JsonValueKind.String || (id.ValueKind == JsonValueKind.Number && id.TryGetInt64(out _))))
        {
            return WriteAsync(output, Failure(null, BadRequest, "An id has to be text or a whole number."));
        }

        if (!AgentWire.IsReadable(message))
        {
            return WriteAsync(output, Failure(hasId && AgentWire.IsReadable(id) ? id : null, BadParams, AgentWire.Unreadable));
        }

        if (!message.TryGetProperty("method", out var named) || named.ValueKind != JsonValueKind.String)
        {
            // Nothing was asked of the client, so an answer from it means nothing.
            return message.TryGetProperty("result", out _) || message.TryGetProperty("error", out _)
                ? Task.CompletedTask
                : WriteAsync(output, Failure(hasId ? id : null, BadRequest, "There is no method."));
        }

        var method = named.GetString()!;
        var parameters = message.TryGetProperty("params", out var given) && given.ValueKind == JsonValueKind.Object ? given : default;
        if (!hasId)
        {
            if (method == "notifications/cancelled" && Get(parameters, "requestId") is { } other && _running.TryGetValue(other.GetRawText(), out var running))
            {
                Cancel(running);
            }

            return Task.CompletedTask;
        }

        // The handshake counts for whatever comes after it, so it isn't left for later.
        if (method == "initialize")
        {
            return WriteAsync(output, Success(id, ShakeHands(parameters)));
        }

        var stopping = CancellationTokenSource.CreateLinkedTokenSource(closing);
        if (!_running.TryAdd(id.GetRawText(), stopping))
        {
            stopping.Dispose();
            return WriteAsync(output, Failure(id, BadRequest, "A request with this id is under way."));
        }

        return AnswerAsync(id, method, parameters, output, stopping);
    }

    private async Task AnswerAsync(JsonElement id, string method, JsonElement parameters, Stream output, CancellationTokenSource stopping)
    {
        // Reading goes on meanwhile.
        await Task.Yield();
        JsonObject answer;
        try
        {
            answer = await AnswerAsync(id, method, parameters, stopping.Token);
        }
        catch (OperationCanceledException)
        {
            // Nobody waits for an answer to what was cancelled.
            return;
        }
        catch (Exception error)
        {
            // Whatever went wrong, the client mustn't wait for good.
            answer = Failure(id, Broken, $"Something went wrong ({error.GetType().Name}).");
        }
        finally
        {
            _running.TryRemove(id.GetRawText(), out _);
            stopping.Dispose();
        }

        await WriteAsync(output, answer);
    }

    private async Task<JsonObject> AnswerAsync(JsonElement id, string method, JsonElement parameters, CancellationToken cancel)
    {
        var meta = Get(parameters, "_meta");
        var spoken = Get(meta, $"{Prefix}protocolVersion");
        var isModern = spoken is not null;
        if (isModern)
        {
            if (spoken!.Value.ValueKind != JsonValueKind.String)
            {
                return Failure(id, BadParams, "The protocol version has to be text.");
            }

            if (!spoken.Value.ValueEquals(Modern))
            {
                return Failure(id, OtherVersion, "Unsupported protocol version", new JsonObject { ["supported"] = new JsonArray(Modern), ["requested"] = spoken.Value.GetString() });
            }

            if (Get(meta, $"{Prefix}clientCapabilities") is not { ValueKind: JsonValueKind.Object })
            {
                return Failure(id, BadParams, $"_meta needs \"{Prefix}clientCapabilities\".");
            }
        }
        else if (method == "ping")
        {
            return Success(id, []);
        }
        else if (!_hasShakenHands)
        {
            return Failure(id, BadParams, $"Say the protocol version in _meta (\"{Prefix}protocolVersion\": \"{Modern}\"), or begin with \"initialize\" for {string.Join(", ", Legacy)}.");
        }

        switch (method)
        {
            case "server/discover" when isModern:
                return Success(id, Stamp(new JsonObject
                {
                    ["supportedVersions"] = new JsonArray(Modern),
                    ["capabilities"] = Capabilities(),
                    ["instructions"] = AgentTools.Instructions,
                    ["ttlMs"] = CacheMilliseconds,
                    ["cacheScope"] = "public",
                }));
            case "tools/list":
                var list = new JsonObject { ["tools"] = new JsonArray(tools.Select(tool => (JsonNode?)tool.ToJson()).ToArray()) };
                if (isModern)
                {
                    (list["ttlMs"], list["cacheScope"]) = (CacheMilliseconds, "public");
                    Stamp(list);
                }

                return Success(id, list);
            case "tools/call":
                if (Get(parameters, "name") is not { ValueKind: JsonValueKind.String } name || tools.FirstOrDefault(tool => name.ValueEquals(tool.Name)) is not { } tool)
                {
                    return Failure(id, BadParams, "There is no such tool.");
                }

                var arguments = Get(parameters, "arguments") ?? JsonDocument.Parse("{}").RootElement;
                var client = isModern ? NameOf(Get(meta, $"{Prefix}clientInfo")) : _client;
                var result = await CallAsync(tool, new AgentCall(tool.Name, arguments, client), cancel);
                return Success(id, isModern ? Stamp(result) : result);
            default:
                return Failure(id, NoMethod, "There is no such method.");
        }
    }

    /// <summary>What is wrong with a call is said in its result, where the agent can read it and do better.</summary>
    private async Task<JsonObject> CallAsync(AgentTool tool, AgentCall asked, CancellationToken cancel)
    {
        try
        {
            tool.Form.Check(asked.Arguments, "The input");
            return await call(asked, cancel);
        }
        catch (AgentException error)
        {
            return AgentWire.Say(error.Message, isError: true);
        }
    }

    private JsonObject ShakeHands(JsonElement parameters)
    {
        _hasShakenHands = true;
        _client = NameOf(Get(parameters, "clientInfo"));
        var asked = Get(parameters, "protocolVersion") is { ValueKind: JsonValueKind.String } wanted ? wanted.GetString() : null;
        return new JsonObject
        {
            ["protocolVersion"] = Legacy.Contains(asked) ? asked : Legacy[0],
            ["capabilities"] = Capabilities(),
            ["serverInfo"] = Info(),
            ["instructions"] = AgentTools.Instructions,
        };
    }

    private static void Cancel(CancellationTokenSource running)
    {
        try
        {
            running.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // It was answered at just this moment.
        }
    }

    private static JsonObject Capabilities() => new() { ["tools"] = new JsonObject() };

    private JsonObject Info() => new() { ["name"] = "pixapillars", ["title"] = "Pixapillars", ["version"] = version };

    private JsonObject Stamp(JsonObject result)
    {
        result["resultType"] = "complete";
        result["_meta"] = new JsonObject { [$"{Prefix}serverInfo"] = Info() };
        return result;
    }

    private static string NameOf(JsonElement? info) =>
        AgentWire.Tidy((Get(info, "title") ?? Get(info, "name")) is { ValueKind: JsonValueKind.String } name ? name.GetString() : null);

    private static JsonElement? Get(JsonElement? from, string name) => from is { ValueKind: JsonValueKind.Object } value && value.TryGetProperty(name, out var found) ? found : null;

    private static JsonObject Success(JsonElement id, JsonObject result) => new() { ["jsonrpc"] = "2.0", ["id"] = JsonNode.Parse(id.GetRawText()), ["result"] = result };

    private static JsonObject Failure(JsonElement? id, int code, string message, JsonObject? data = null)
    {
        var error = new JsonObject { ["code"] = code, ["message"] = message };
        if (data is not null)
        {
            error["data"] = data;
        }

        var answer = new JsonObject { ["jsonrpc"] = "2.0", ["error"] = error };
        if (id is { } known)
        {
            answer["id"] = JsonNode.Parse(known.GetRawText());
        }

        return answer;
    }

    private async Task WriteAsync(Stream output, JsonObject message)
    {
        var line = AgentWire.Line(message);
        await _writes.WaitAsync();
        try
        {
            await output.WriteAsync(line);
            await output.FlushAsync();
        }
        finally
        {
            _writes.Release();
        }
    }
}
