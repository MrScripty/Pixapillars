using Pixapillars.Infrastructure;

namespace Pixapillars.Bridge;

public static class PantographBridgeFactory
{
    private const string ProjectRootEnvVar = "PIXAPILLARS_PANTOGRAPH_PROJECT_ROOT";
    private const string AppDataDirEnvVar = "PIXAPILLARS_PANTOGRAPH_APP_DATA_DIR";
    private const string WorkflowRootsEnvVar = "PIXAPILLARS_PANTOGRAPH_WORKFLOW_ROOTS";
    private const string WorkflowIdEnvVar = "PIXAPILLARS_PANTOGRAPH_WORKFLOW_ID";
    private const string PromptNodeIdEnvVar = "PIXAPILLARS_PANTOGRAPH_PROMPT_NODE_ID";
    private const string PromptPortIdEnvVar = "PIXAPILLARS_PANTOGRAPH_PROMPT_PORT_ID";
    private const string OutputNodeIdEnvVar = "PIXAPILLARS_PANTOGRAPH_OUTPUT_NODE_ID";
    private const string OutputPortIdEnvVar = "PIXAPILLARS_PANTOGRAPH_OUTPUT_PORT_ID";
    private const string DefaultWorkflowId = "Tiny SD Turbo Diffusion";
    private const string DefaultPromptNodeId = "prompt-input";
    private const string DefaultPromptPortId = "text";
    private const string DefaultOutputNodeId = "image-output";
    private const string DefaultOutputPortId = "image";

    public static IPantographBridge CreateDefault(AppPaths appPaths)
    {
        ArgumentNullException.ThrowIfNull(appPaths);

        var options = new PantographBridgeOptions(
            ResolveProjectRoot(),
            ResolveAppDataDir(appPaths),
            ResolveWorkflowRoots(),
            Environment.GetEnvironmentVariable(WorkflowIdEnvVar) ?? DefaultWorkflowId,
            Environment.GetEnvironmentVariable(PromptNodeIdEnvVar) ?? DefaultPromptNodeId,
            Environment.GetEnvironmentVariable(PromptPortIdEnvVar) ?? DefaultPromptPortId,
            Environment.GetEnvironmentVariable(OutputNodeIdEnvVar) ?? DefaultOutputNodeId,
            Environment.GetEnvironmentVariable(OutputPortIdEnvVar) ?? DefaultOutputPortId);

        return new NativePantographBridge(options);
    }

    private static string? NormalizeOptional(string? value)
    {
        return string.IsNullOrWhiteSpace(value)
            ? null
            : value.Trim();
    }

    private static string ResolveProjectRoot()
    {
        var configuredRoot = NormalizeOptional(Environment.GetEnvironmentVariable(ProjectRootEnvVar));
        if (configuredRoot != null)
        {
            return Path.GetFullPath(configuredRoot);
        }

        return Path.GetFullPath(Path.Combine(
            Directory.GetCurrentDirectory(),
            "../../ai-systems/Pantograph"));
    }

    private static string ResolveAppDataDir(AppPaths appPaths)
    {
        var configuredAppDataDir = NormalizeOptional(Environment.GetEnvironmentVariable(AppDataDirEnvVar));
        return configuredAppDataDir == null
            ? Path.Combine(appPaths.CacheRoot, "pantograph-runtime")
            : Path.GetFullPath(configuredAppDataDir);
    }

    private static IReadOnlyList<string> ResolveWorkflowRoots()
    {
        var configuredRoots = NormalizeOptional(Environment.GetEnvironmentVariable(WorkflowRootsEnvVar));
        if (configuredRoots == null)
        {
            return Array.Empty<string>();
        }

        return configuredRoots
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(Path.GetFullPath)
            .ToArray();
    }
}
