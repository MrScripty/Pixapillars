using System.Text.Json;
using System.Text.Json.Serialization;

namespace Pixapillars.Bridge;

public sealed record PantographSessionRequest(
    string WorkflowId,
    string UsageProfile,
    bool KeepAlive);

public sealed record PantographBridgeOptions(
    string ProjectRoot,
    string AppDataDir,
    IReadOnlyList<string> WorkflowRoots,
    string? PumasLibraryRoot,
    string WorkflowId,
    string PromptNodeId,
    string PromptPortId,
    string? OutputNodeId,
    string? OutputPortId,
    string? WidthNodeId,
    string? HeightNodeId,
    string DimensionPortId,
    string? SeedNodeId,
    string SeedPortId,
    int ImageWidth,
    int ImageHeight,
    ulong TimeoutMs);

public sealed record PantographSessionResult(
    bool Success,
    string? SessionId,
    string? ErrorCode,
    string? ErrorMessage);

public sealed record PantographRunRequest(
    string SessionId,
    string PageId,
    string Prompt,
    int Seed,
    int Priority);

public sealed record PantographRunInput(
    [property: JsonPropertyName("node_id")] string NodeId,
    [property: JsonPropertyName("port_id")] string PortId,
    object Value);

public sealed record PantographRunResult(
    bool Success,
    string? RunId,
    IReadOnlyList<PantographOutputBinding> Outputs,
    string? ErrorCode,
    string? ErrorMessage);

public sealed record PantographOutputBinding(
    string NodeId,
    string PortId,
    JsonElement Value);

public sealed record PantographSessionStatus(
    string SessionId,
    PantographSessionState State,
    int QueuedRuns,
    string? ActiveRunId);

public sealed record PantographErrorEnvelope(
    string Code,
    string Message);

public enum PantographSessionState
{
    Unknown = 0,
    Idle = 1,
    Running = 2,
    Queued = 3,
    Failed = 4,
}
