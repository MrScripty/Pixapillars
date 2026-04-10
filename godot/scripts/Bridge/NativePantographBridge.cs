using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Pixapillars.Infrastructure;
using uniffi.pantograph_headless;

namespace Pixapillars.Bridge;

public sealed class NativePantographBridge : IPantographBridge
{
    private readonly PantographBridgeOptions _options;
    private readonly Lazy<Task<FfiPantographRuntime>> _runtime;

    public NativePantographBridge(PantographBridgeOptions options)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _runtime = new Lazy<Task<FfiPantographRuntime>>(
            CreateRuntimeAsync,
            LazyThreadSafetyMode.ExecutionAndPublication);
    }

    public async Task<PantographSessionResult> CreateSessionAsync(
        PantographSessionRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        try
        {
            var runtime = await GetRuntimeAsync(cancellationToken);
            var responseJson = await runtime.WorkflowCreateSession(JsonSerializer.Serialize(
                new
                {
                    workflow_id = request.WorkflowId,
                    usage_profile = request.UsageProfile,
                    keep_alive = request.KeepAlive,
                },
                AppJson.Default));
            var response = JsonSerializer.Deserialize<CreateSessionResponse>(
                responseJson,
                AppJson.Default);

            if (response == null || string.IsNullOrWhiteSpace(response.SessionId))
            {
                return CreateFailedSessionResult(
                    "invalid_response",
                    "Pantograph native runtime returned an invalid session response.");
            }

            return new PantographSessionResult(
                Success: true,
                SessionId: response.SessionId,
                ErrorCode: null,
                ErrorMessage: null);
        }
        catch (Exception exception) when (IsBridgeException(exception))
        {
            return CreateFailedSessionResult(
                "native_runtime_error",
                BuildErrorMessage("Pantograph native runtime failed to create a session", exception));
        }
    }

    public async Task<PantographRunResult> QueueGenerationAsync(
        PantographRunRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        try
        {
            var runtime = await GetRuntimeAsync(cancellationToken);
            var inputs = BuildRunInputs(request);
            var responseJson = await runtime.WorkflowRunSession(JsonSerializer.Serialize(
                new
                {
                    session_id = request.SessionId,
                    inputs,
                    output_targets = BuildOutputTargets(),
                    run_id = $"{request.PageId}-{Guid.NewGuid():N}",
                    priority = request.Priority,
                    timeout_ms = _options.TimeoutMs,
                },
                AppJson.Default));
            var response = JsonSerializer.Deserialize<RunSessionResponse>(
                responseJson,
                AppJson.Default);

            if (response == null || string.IsNullOrWhiteSpace(response.RunId))
            {
                return CreateFailedRunResult(
                    "invalid_response",
                    "Pantograph native runtime returned an invalid run response.");
            }

            return new PantographRunResult(
                Success: true,
                RunId: response.RunId,
                Outputs: response.Outputs
                    .Select(binding => new PantographOutputBinding(
                        binding.NodeId,
                        binding.PortId,
                        binding.Value.Clone()))
                    .ToArray(),
                ErrorCode: null,
                ErrorMessage: null);
        }
        catch (Exception exception) when (IsBridgeException(exception))
        {
            return CreateFailedRunResult(
                "native_runtime_error",
                BuildErrorMessage("Pantograph native runtime failed to run the session", exception));
        }
    }

    public async Task<PantographSessionStatus> GetSessionStatusAsync(
        string sessionId,
        CancellationToken cancellationToken)
    {
        try
        {
            var runtime = await GetRuntimeAsync(cancellationToken);
            var responseJson = await runtime.WorkflowGetSessionStatus(JsonSerializer.Serialize(
                new
                {
                    session_id = sessionId,
                },
                AppJson.Default));
            var response = JsonSerializer.Deserialize<GetSessionStatusResponse>(
                responseJson,
                AppJson.Default);

            if (response?.Session == null || string.IsNullOrWhiteSpace(response.Session.SessionId))
            {
                return CreateFailedStatus(sessionId);
            }

            return new PantographSessionStatus(
                response.Session.SessionId,
                MapState(response.Session.State),
                response.Session.QueuedRuns,
                ActiveRunId: null);
        }
        catch (Exception exception) when (IsBridgeException(exception))
        {
            return CreateFailedStatus(sessionId);
        }
    }

    public async Task CloseSessionAsync(string sessionId, CancellationToken cancellationToken)
    {
        var runtime = await GetRuntimeAsync(cancellationToken);
        await runtime.WorkflowCloseSession(JsonSerializer.Serialize(
            new
            {
                session_id = sessionId,
            },
            AppJson.Default));
    }

    public async ValueTask DisposeAsync()
    {
        if (!_runtime.IsValueCreated)
        {
            return;
        }

        var runtime = await _runtime.Value;
        await runtime.Shutdown();
        runtime.Dispose();
    }

    private async Task<FfiPantographRuntime> GetRuntimeAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var runtime = await _runtime.Value;
        cancellationToken.ThrowIfCancellationRequested();
        return runtime;
    }

    private async Task<FfiPantographRuntime> CreateRuntimeAsync()
    {
        Directory.CreateDirectory(_options.AppDataDir);
        Directory.CreateDirectory(_options.ProjectRoot);
        var workflowRoots = PrepareWorkflowRoots();

        return await FfiPantographRuntime.FfiPantographRuntimeAsync(
            new FfiEmbeddedRuntimeConfig(
                appDataDir: _options.AppDataDir,
                projectRoot: _options.ProjectRoot,
                workflowRoots: workflowRoots.ToList()),
            pumasApi: null);
    }

    private object[] BuildRunInputs(PantographRunRequest request)
    {
        var inputs = new List<object>
        {
            new
            {
                node_id = _options.PromptNodeId,
                port_id = _options.PromptPortId,
                value = request.Prompt,
            },
        };

        AddNumberInput(inputs, _options.WidthNodeId, _options.ImageWidth);
        AddNumberInput(inputs, _options.HeightNodeId, _options.ImageHeight);

        return inputs.ToArray();
    }

    private void AddNumberInput(List<object> inputs, string? nodeId, int value)
    {
        if (string.IsNullOrWhiteSpace(nodeId) || string.IsNullOrWhiteSpace(_options.DimensionPortId))
        {
            return;
        }

        inputs.Add(new
        {
            node_id = nodeId,
            port_id = _options.DimensionPortId,
            value,
        });
    }

    private object[]? BuildOutputTargets()
    {
        if (string.IsNullOrWhiteSpace(_options.OutputNodeId)
            || string.IsNullOrWhiteSpace(_options.OutputPortId))
        {
            return null;
        }

        return new object[]
        {
            new
            {
                node_id = _options.OutputNodeId,
                port_id = _options.OutputPortId,
            },
        };
    }

    private IReadOnlyList<string> PrepareWorkflowRoots()
    {
        var preparedRoot = Path.Combine(_options.AppDataDir, "workflows");
        Directory.CreateDirectory(preparedRoot);
        InstallPreparedWorkflow(preparedRoot);

        var roots = new List<string> { preparedRoot };
        roots.AddRange(_options.WorkflowRoots);
        roots.Add(Path.Combine(_options.ProjectRoot, ".pantograph", "workflows"));

        return roots
            .Select(Path.GetFullPath)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
    }

    private void InstallPreparedWorkflow(string preparedRoot)
    {
        var sourcePath = ResolveSourceWorkflowPath();
        if (sourcePath == null)
        {
            return;
        }

        var workflow = JsonNode.Parse(File.ReadAllText(sourcePath))?.AsObject();
        var nodes = workflow?["graph"]?["nodes"]?.AsArray();
        if (workflow == null || nodes == null)
        {
            return;
        }

        foreach (var node in nodes.OfType<JsonObject>())
        {
            PatchWorkflowNode(node);
        }

        var targetPath = Path.Combine(preparedRoot, $"{_options.WorkflowId}.json");
        File.WriteAllText(targetPath, workflow.ToJsonString(AppJson.Default));
    }

    private string? ResolveSourceWorkflowPath()
    {
        foreach (var root in BuildSourceWorkflowRoots())
        {
            var path = Path.Combine(root, $"{_options.WorkflowId}.json");
            if (File.Exists(path))
            {
                return path;
            }
        }

        return null;
    }

    private IEnumerable<string> BuildSourceWorkflowRoots()
    {
        foreach (var root in _options.WorkflowRoots)
        {
            yield return root;
        }

        yield return Path.Combine(_options.ProjectRoot, ".pantograph", "workflows");
    }

    private void PatchWorkflowNode(JsonObject node)
    {
        var nodeType = node["node_type"]?.GetValue<string>();
        if (string.IsNullOrWhiteSpace(nodeType))
        {
            return;
        }

        if (node["data"] is not JsonObject data)
        {
            data = new JsonObject();
            node["data"] = data;
        }

        data["node_type"] = nodeType;
        PatchPumasModelPath(data);
        PatchDefaultDimension(node, data);

        if (nodeType == "diffusion-inference")
        {
            data["environment_ref"] = new JsonObject
            {
                ["state"] = "ready",
                ["env_ids"] = new JsonArray("pixapillars-python-env"),
            };
        }
    }

    private void PatchPumasModelPath(JsonObject data)
    {
        if (string.IsNullOrWhiteSpace(_options.PumasLibraryRoot))
        {
            return;
        }

        var modelId = GetOptionalString(data, "model_id") ?? GetOptionalString(data, "dependency_requirements_id");
        if (string.IsNullOrWhiteSpace(modelId))
        {
            return;
        }

        var candidate = Path.Combine(
            _options.PumasLibraryRoot,
            "shared-resources",
            "models",
            Path.Combine(modelId.Split('/', StringSplitOptions.RemoveEmptyEntries)));
        if (!Directory.Exists(candidate) && !File.Exists(candidate))
        {
            return;
        }

        data["modelPath"] = candidate;
        data["model_path"] = candidate;
    }

    private void PatchDefaultDimension(JsonObject node, JsonObject data)
    {
        var nodeId = node["id"]?.GetValue<string>();
        if (nodeId == _options.WidthNodeId)
        {
            data["value"] = _options.ImageWidth;
        }
        else if (nodeId == _options.HeightNodeId)
        {
            data["value"] = _options.ImageHeight;
        }
    }

    private static string? GetOptionalString(JsonObject data, string propertyName)
    {
        return data[propertyName]?.GetValue<string>();
    }

    private static PantographSessionResult CreateFailedSessionResult(string code, string message)
    {
        return new PantographSessionResult(
            Success: false,
            SessionId: null,
            ErrorCode: code,
            ErrorMessage: message);
    }

    private static PantographRunResult CreateFailedRunResult(string code, string message)
    {
        return new PantographRunResult(
            Success: false,
            RunId: null,
            Outputs: Array.Empty<PantographOutputBinding>(),
            ErrorCode: code,
            ErrorMessage: message);
    }

    private static PantographSessionStatus CreateFailedStatus(string sessionId)
    {
        return new PantographSessionStatus(
            sessionId,
            PantographSessionState.Failed,
            QueuedRuns: 0,
            ActiveRunId: null);
    }

    private static PantographSessionState MapState(string? state)
    {
        return state switch
        {
            "idle" => PantographSessionState.Idle,
            "running" => PantographSessionState.Running,
            "queued" => PantographSessionState.Queued,
            "failed" => PantographSessionState.Failed,
            _ => PantographSessionState.Unknown,
        };
    }

    private static bool IsBridgeException(Exception exception)
    {
        return exception is FfiException
            or JsonException
            or DllNotFoundException
            or EntryPointNotFoundException
            or InvalidOperationException
            or IOException
            or UnauthorizedAccessException
            or OperationCanceledException;
    }

    private static string BuildErrorMessage(string prefix, Exception exception)
    {
        return $"{prefix}: {ExtractErrorMessage(exception.Message)}";
    }

    private static string ExtractErrorMessage(string message)
    {
        const string messagePrefix = "@message=";
        var payload = message.StartsWith(messagePrefix, StringComparison.Ordinal)
            ? message[messagePrefix.Length..]
            : message;
        try
        {
            using var document = JsonDocument.Parse(payload);
            if (document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("message", out var messageValue)
                && messageValue.ValueKind == JsonValueKind.String)
            {
                var code = document.RootElement.TryGetProperty("code", out var codeValue)
                    && codeValue.ValueKind == JsonValueKind.String
                    ? codeValue.GetString()
                    : null;
                return string.IsNullOrWhiteSpace(code)
                    ? messageValue.GetString() ?? message
                    : $"{messageValue.GetString()} ({code})";
            }
        }
        catch (JsonException)
        {
            return message;
        }

        return message;
    }

    private sealed record CreateSessionResponse(
        [property: JsonPropertyName("session_id")] string SessionId);

    private sealed record RunSessionResponse(
        [property: JsonPropertyName("run_id")] string RunId,
        [property: JsonPropertyName("outputs")] IReadOnlyList<RunOutputBinding> Outputs,
        [property: JsonPropertyName("timing_ms")] long TimingMs);

    private sealed record RunOutputBinding(
        [property: JsonPropertyName("node_id")] string NodeId,
        [property: JsonPropertyName("port_id")] string PortId,
        [property: JsonPropertyName("value")] JsonElement Value);

    private sealed record GetSessionStatusResponse(
        [property: JsonPropertyName("session")] SessionDocument Session);

    private sealed record SessionDocument(
        [property: JsonPropertyName("session_id")] string SessionId,
        [property: JsonPropertyName("state")] string State,
        [property: JsonPropertyName("queued_runs")] int QueuedRuns);
}
