namespace Pixapillars.Bridge;

public static class PantographBridgeFactory
{
    private const string BaseUrlEnvVar = "PIXAPILLARS_PANTOGRAPH_BASE_URL";
    private const string ApiTokenEnvVar = "PIXAPILLARS_PANTOGRAPH_API_TOKEN";
    private const string WorkflowIdEnvVar = "PIXAPILLARS_PANTOGRAPH_WORKFLOW_ID";
    private const string PromptNodeIdEnvVar = "PIXAPILLARS_PANTOGRAPH_PROMPT_NODE_ID";
    private const string PromptPortIdEnvVar = "PIXAPILLARS_PANTOGRAPH_PROMPT_PORT_ID";
    private const string OutputNodeIdEnvVar = "PIXAPILLARS_PANTOGRAPH_OUTPUT_NODE_ID";
    private const string OutputPortIdEnvVar = "PIXAPILLARS_PANTOGRAPH_OUTPUT_PORT_ID";
    private const string DefaultWorkflowId = "pixapillars-text-to-image";
    private const string DefaultPromptNodeId = "prompt-input";
    private const string DefaultPromptPortId = "text";

    public static IPantographBridge CreateDefault()
    {
        var baseUrl = Environment.GetEnvironmentVariable(BaseUrlEnvVar);
        if (string.IsNullOrWhiteSpace(baseUrl))
        {
            return new UnavailablePantographBridge(
                $"Pantograph bridge is not configured. Set {BaseUrlEnvVar} to enable generation.");
        }

        var options = new PantographBridgeOptions(
            baseUrl.Trim(),
            Environment.GetEnvironmentVariable(ApiTokenEnvVar) ?? string.Empty,
            Environment.GetEnvironmentVariable(WorkflowIdEnvVar) ?? DefaultWorkflowId,
            Environment.GetEnvironmentVariable(PromptNodeIdEnvVar) ?? DefaultPromptNodeId,
            Environment.GetEnvironmentVariable(PromptPortIdEnvVar) ?? DefaultPromptPortId,
            NormalizeOptional(Environment.GetEnvironmentVariable(OutputNodeIdEnvVar)),
            NormalizeOptional(Environment.GetEnvironmentVariable(OutputPortIdEnvVar)));

        var httpClient = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(30),
        };

        return new HttpPantographBridge(httpClient, options);
    }

    private static string? NormalizeOptional(string? value)
    {
        return string.IsNullOrWhiteSpace(value)
            ? null
            : value.Trim();
    }
}
