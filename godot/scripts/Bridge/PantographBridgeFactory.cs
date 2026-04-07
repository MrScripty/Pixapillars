namespace Pixapillars.Bridge;

public static class PantographBridgeFactory
{
    private const string BaseUrlEnvVar = "PIXAPILLARS_PANTOGRAPH_BASE_URL";
    private const string ApiTokenEnvVar = "PIXAPILLARS_PANTOGRAPH_API_TOKEN";
    private const string WorkflowIdEnvVar = "PIXAPILLARS_PANTOGRAPH_WORKFLOW_ID";
    private const string DefaultWorkflowId = "pixapillars-text-to-image";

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
            Environment.GetEnvironmentVariable(WorkflowIdEnvVar) ?? DefaultWorkflowId);

        var httpClient = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(30),
        };

        return new HttpPantographBridge(httpClient, options);
    }
}

