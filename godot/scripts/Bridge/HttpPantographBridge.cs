using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Pixapillars.Infrastructure;

namespace Pixapillars.Bridge;

public sealed class HttpPantographBridge : IPantographBridge
{
    private readonly HttpClient _httpClient;
    private readonly PantographBridgeOptions _options;

    public HttpPantographBridge(HttpClient httpClient, PantographBridgeOptions options)
    {
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        _options = options ?? throw new ArgumentNullException(nameof(options));
    }

    public async Task<PantographSessionResult> CreateSessionAsync(
        PantographSessionRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var payload = new
        {
            workflow_id = request.WorkflowId,
            usage_profile = request.UsageProfile,
            keep_alive = request.KeepAlive,
        };

        var response = await SendAsync(
            HttpMethod.Post,
            "pixapillars/v1/sessions",
            payload,
            cancellationToken);

        if (!response.IsSuccessStatusCode)
        {
            return await CreateFailedSessionResultAsync(response, cancellationToken);
        }

        var document = await ReadJsonOrNullAsync<CreateSessionResponse>(response, cancellationToken);
        if (document == null || string.IsNullOrWhiteSpace(document.SessionId))
        {
            return CreateInvalidSessionResult("Pantograph session creation returned an invalid response.");
        }

        return new PantographSessionResult(
            Success: true,
            SessionId: document.SessionId,
            ErrorCode: null,
            ErrorMessage: null);
    }

    public async Task<PantographRunResult> QueueGenerationAsync(
        PantographRunRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var payload = new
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
            priority = request.Priority,
            run_id = $"{request.PageId}-{Guid.NewGuid():N}",
        };

        var response = await SendAsync(
            HttpMethod.Post,
            $"pixapillars/v1/sessions/{request.SessionId}/runs",
            payload,
            cancellationToken);

        if (!response.IsSuccessStatusCode)
        {
            return await CreateFailedRunResultAsync(response, cancellationToken);
        }

        var document = await ReadJsonOrNullAsync<QueueRunResponse>(response, cancellationToken);
        if (document == null || string.IsNullOrWhiteSpace(document.RunId))
        {
            return CreateInvalidRunResult("Pantograph generation queue returned an invalid response.");
        }

        return new PantographRunResult(
            Success: true,
            RunId: document.RunId,
            Outputs: document.Outputs?
                .Select(binding => new PantographOutputBinding(
                    binding.NodeId,
                    binding.PortId,
                    binding.Value))
                .ToArray() ?? Array.Empty<PantographOutputBinding>(),
            ErrorCode: null,
            ErrorMessage: null);
    }

    public async Task<PantographSessionStatus> GetSessionStatusAsync(
        string sessionId,
        CancellationToken cancellationToken)
    {
        var response = await SendAsync(
            HttpMethod.Get,
            $"pixapillars/v1/sessions/{sessionId}",
            payload: null,
            cancellationToken);

        if (!response.IsSuccessStatusCode)
        {
            return new PantographSessionStatus(
                sessionId,
                PantographSessionState.Failed,
                QueuedRuns: 0,
                ActiveRunId: null);
        }

        var document = await ReadJsonOrNullAsync<GetSessionStatusResponse>(response, cancellationToken);
        if (document?.Session == null || string.IsNullOrWhiteSpace(document.Session.SessionId))
        {
            return new PantographSessionStatus(
                sessionId,
                PantographSessionState.Failed,
                QueuedRuns: 0,
                ActiveRunId: null);
        }

        return new PantographSessionStatus(
            document.Session.SessionId,
            MapState(document.Session.State),
            document.Session.QueuedRuns,
            document.Session.ActiveRunId);
    }

    public async Task CloseSessionAsync(string sessionId, CancellationToken cancellationToken)
    {
        var response = await SendAsync(
            HttpMethod.Delete,
            $"pixapillars/v1/sessions/{sessionId}",
            payload: null,
            cancellationToken);

        response.EnsureSuccessStatusCode();
    }

    private async Task<HttpResponseMessage> SendAsync(
        HttpMethod method,
        string relativePath,
        object? payload,
        CancellationToken cancellationToken)
    {
        var request = new HttpRequestMessage(method, BuildUri(relativePath));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

        if (!string.IsNullOrWhiteSpace(_options.ApiToken))
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _options.ApiToken);
        }

        if (payload != null)
        {
            var json = JsonSerializer.Serialize(payload, AppJson.Default);
            request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        }

        return await _httpClient.SendAsync(request, cancellationToken);
    }

    private Uri BuildUri(string relativePath)
    {
        var normalizedBaseUrl = _options.BaseUrl.TrimEnd('/');
        return new Uri($"{normalizedBaseUrl}/{relativePath}");
    }

    private static PantographSessionState MapState(string? state)
    {
        return state switch
        {
            "idle" => PantographSessionState.Idle,
            "running" => PantographSessionState.Running,
            "queued" => PantographSessionState.Queued,
            _ => PantographSessionState.Unknown,
        };
    }

    private static async Task<PantographSessionResult> CreateFailedSessionResultAsync(
        HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        var error = await TryReadErrorEnvelopeAsync(response, cancellationToken);
        return new PantographSessionResult(
            Success: false,
            SessionId: null,
            ErrorCode: error?.Code ?? response.StatusCode.ToString(),
            ErrorMessage: error?.Message ?? "Pantograph session creation failed.");
    }

    private static async Task<PantographRunResult> CreateFailedRunResultAsync(
        HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        var error = await TryReadErrorEnvelopeAsync(response, cancellationToken);
        return new PantographRunResult(
            Success: false,
            RunId: null,
            Outputs: Array.Empty<PantographOutputBinding>(),
            ErrorCode: error?.Code ?? response.StatusCode.ToString(),
            ErrorMessage: error?.Message ?? "Pantograph generation queue request failed.");
    }

    private static async Task<PantographErrorEnvelope?> TryReadErrorEnvelopeAsync(
        HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        return await ReadJsonOrNullAsync<PantographErrorEnvelope>(response, cancellationToken);
    }

    private static async Task<T?> ReadJsonOrNullAsync<T>(
        HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        try
        {
            return await response.Content.ReadFromJsonAsync<T>(
                AppJson.Default,
                cancellationToken);
        }
        catch (JsonException)
        {
            return default;
        }
        catch (NotSupportedException)
        {
            return default;
        }
        catch (InvalidOperationException)
        {
            return default;
        }
    }

    private static PantographSessionResult CreateInvalidSessionResult(string message)
    {
        return new PantographSessionResult(
            Success: false,
            SessionId: null,
            ErrorCode: "invalid_response",
            ErrorMessage: message);
    }

    private static PantographRunResult CreateInvalidRunResult(string message)
    {
        return new PantographRunResult(
            Success: false,
            RunId: null,
            Outputs: Array.Empty<PantographOutputBinding>(),
            ErrorCode: "invalid_response",
            ErrorMessage: message);
    }

    private object[]? BuildOutputTargets()
    {
        if (string.IsNullOrWhiteSpace(_options.OutputNodeId) || string.IsNullOrWhiteSpace(_options.OutputPortId))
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

    private sealed record CreateSessionResponse(
        [property: JsonPropertyName("session_id")] string SessionId);

    private sealed record QueueRunResponse(
        [property: JsonPropertyName("run_id")] string RunId,
        [property: JsonPropertyName("outputs")] IReadOnlyList<QueueRunOutput> Outputs,
        [property: JsonPropertyName("timing_ms")] long TimingMs);

    private sealed record QueueRunOutput(
        [property: JsonPropertyName("node_id")] string NodeId,
        [property: JsonPropertyName("port_id")] string PortId,
        [property: JsonPropertyName("value")] JsonElement Value);

    private sealed record GetSessionStatusResponse(
        [property: JsonPropertyName("session")] SessionDocument Session);

    private sealed record SessionDocument(
        [property: JsonPropertyName("session_id")] string SessionId,
        [property: JsonPropertyName("state")] string State,
        [property: JsonPropertyName("queued_runs")] int QueuedRuns,
        [property: JsonPropertyName("active_run_id")] string? ActiveRunId);
}
