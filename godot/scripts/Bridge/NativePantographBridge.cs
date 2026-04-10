using System.Text.Json;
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
            var responseJson = await runtime.WorkflowRunSession(JsonSerializer.Serialize(
                new
                {
                    session_id = request.SessionId,
                    inputs = new object[]
                    {
                        new
                        {
                            node_id = _options.PromptNodeId,
                            port_id = _options.PromptPortId,
                            value = request.Prompt,
                        },
                    },
                    output_targets = BuildOutputTargets(),
                    run_id = $"{request.PageId}-{Guid.NewGuid():N}",
                    priority = request.Priority,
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

        return await FfiPantographRuntime.FfiPantographRuntimeAsync(
            new FfiEmbeddedRuntimeConfig(
                appDataDir: _options.AppDataDir,
                projectRoot: _options.ProjectRoot,
                workflowRoots: _options.WorkflowRoots.ToList()),
            pumasApi: null);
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
            or OperationCanceledException;
    }

    private static string BuildErrorMessage(string prefix, Exception exception)
    {
        return $"{prefix}: {exception.Message}";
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
