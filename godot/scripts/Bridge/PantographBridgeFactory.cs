using Pixapillars.Infrastructure;

namespace Pixapillars.Bridge;

public static class PantographBridgeFactory
{
    private const string ProjectRootEnvVar = "PIXAPILLARS_PANTOGRAPH_PROJECT_ROOT";
    private const string AppDataDirEnvVar = "PIXAPILLARS_PANTOGRAPH_APP_DATA_DIR";
    private const string WorkflowRootsEnvVar = "PIXAPILLARS_PANTOGRAPH_WORKFLOW_ROOTS";
    private const string PumasLibraryRootEnvVar = "PIXAPILLARS_PUMAS_LIBRARY_ROOT";
    private const string WorkflowIdEnvVar = "PIXAPILLARS_PANTOGRAPH_WORKFLOW_ID";
    private const string PromptNodeIdEnvVar = "PIXAPILLARS_PANTOGRAPH_PROMPT_NODE_ID";
    private const string PromptPortIdEnvVar = "PIXAPILLARS_PANTOGRAPH_PROMPT_PORT_ID";
    private const string OutputNodeIdEnvVar = "PIXAPILLARS_PANTOGRAPH_OUTPUT_NODE_ID";
    private const string OutputPortIdEnvVar = "PIXAPILLARS_PANTOGRAPH_OUTPUT_PORT_ID";
    private const string WidthNodeIdEnvVar = "PIXAPILLARS_PANTOGRAPH_WIDTH_NODE_ID";
    private const string HeightNodeIdEnvVar = "PIXAPILLARS_PANTOGRAPH_HEIGHT_NODE_ID";
    private const string DimensionPortIdEnvVar = "PIXAPILLARS_PANTOGRAPH_DIMENSION_PORT_ID";
    private const string SeedNodeIdEnvVar = "PIXAPILLARS_PANTOGRAPH_SEED_NODE_ID";
    private const string SeedPortIdEnvVar = "PIXAPILLARS_PANTOGRAPH_SEED_PORT_ID";
    private const string ImageWidthEnvVar = "PIXAPILLARS_PANTOGRAPH_IMAGE_WIDTH";
    private const string ImageHeightEnvVar = "PIXAPILLARS_PANTOGRAPH_IMAGE_HEIGHT";
    private const string TimeoutMsEnvVar = "PIXAPILLARS_PANTOGRAPH_TIMEOUT_MS";
    private const string DefaultWorkflowId = "Tiny SD Turbo Diffusion";
    private const string DefaultPromptNodeId = "prompt-input";
    private const string DefaultPromptPortId = "text";
    private const string DefaultOutputNodeId = "image-output";
    private const string DefaultOutputPortId = "image";
    private const string DefaultWidthNodeId = "width-input";
    private const string DefaultHeightNodeId = "height-input";
    private const string DefaultDimensionPortId = "value";
    private const string DefaultSeedNodeId = "seed-input";
    private const string DefaultSeedPortId = "value";
    // Pantograph currently validates returned output binding payloads against a
    // 32 KiB cap, so keep the default inline PNG payload comfortably below it.
    private const int DefaultImageEdge = 96;
    private const ulong DefaultTimeoutMs = 120_000;

    public static IPantographBridge CreateDefault(AppPaths appPaths)
    {
        ArgumentNullException.ThrowIfNull(appPaths);

        var projectRoot = ResolveProjectRoot();
        var appDataDir = ResolveAppDataDir(appPaths);
        var options = new PantographBridgeOptions(
            projectRoot,
            appDataDir,
            ResolveWorkflowRoots(),
            ResolvePumasLibraryRoot(projectRoot),
            Environment.GetEnvironmentVariable(WorkflowIdEnvVar) ?? DefaultWorkflowId,
            Environment.GetEnvironmentVariable(PromptNodeIdEnvVar) ?? DefaultPromptNodeId,
            Environment.GetEnvironmentVariable(PromptPortIdEnvVar) ?? DefaultPromptPortId,
            Environment.GetEnvironmentVariable(OutputNodeIdEnvVar) ?? DefaultOutputNodeId,
            Environment.GetEnvironmentVariable(OutputPortIdEnvVar) ?? DefaultOutputPortId,
            Environment.GetEnvironmentVariable(WidthNodeIdEnvVar) ?? DefaultWidthNodeId,
            Environment.GetEnvironmentVariable(HeightNodeIdEnvVar) ?? DefaultHeightNodeId,
            Environment.GetEnvironmentVariable(DimensionPortIdEnvVar) ?? DefaultDimensionPortId,
            Environment.GetEnvironmentVariable(SeedNodeIdEnvVar) ?? DefaultSeedNodeId,
            Environment.GetEnvironmentVariable(SeedPortIdEnvVar) ?? DefaultSeedPortId,
            ResolvePositiveInt(ImageWidthEnvVar, DefaultImageEdge),
            ResolvePositiveInt(ImageHeightEnvVar, DefaultImageEdge),
            ResolvePositiveUlong(TimeoutMsEnvVar, DefaultTimeoutMs));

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

    private static string? ResolvePumasLibraryRoot(string projectRoot)
    {
        var configuredRoot = NormalizeOptional(Environment.GetEnvironmentVariable(PumasLibraryRootEnvVar));
        if (configuredRoot != null)
        {
            return Path.GetFullPath(configuredRoot);
        }

        var siblingRoot = Path.GetFullPath(Path.Combine(projectRoot, "..", "Pumas-Library"));
        return Directory.Exists(siblingRoot)
            ? siblingRoot
            : null;
    }

    private static int ResolvePositiveInt(string variableName, int fallback)
    {
        return int.TryParse(Environment.GetEnvironmentVariable(variableName), out var value) && value > 0
            ? value
            : fallback;
    }

    private static ulong ResolvePositiveUlong(string variableName, ulong fallback)
    {
        return ulong.TryParse(Environment.GetEnvironmentVariable(variableName), out var value) && value > 0
            ? value
            : fallback;
    }
}
