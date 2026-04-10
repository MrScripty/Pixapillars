using Pixapillars.Bridge;
using Pixapillars.Infrastructure;
using Pixapillars.Models;
using System.Text.Json;

namespace Pixapillars.Services;

public sealed class GenerationService : IGenerationRunner
{
    private const string DefaultWorkflowId = "Tiny SD Turbo Diffusion";
    private const string DefaultUsageProfile = "pixapillars-feed";
    private const string WorkflowIdEnvVar = "PIXAPILLARS_PANTOGRAPH_WORKFLOW_ID";
    private const string UsageProfileEnvVar = "PIXAPILLARS_PANTOGRAPH_USAGE_PROFILE";
    private const string OutputRootEnvVar = "PIXAPILLARS_PANTOGRAPH_OUTPUT_ROOT";

    private readonly AppStateService _appStateService;
    private readonly IPantographBridge _bridge;
    private readonly GeneratedImageStore _generatedImageStore;
    private readonly GenerationSeedService _generationSeedService;
    private readonly GenerationServiceOptions _options;

    public GenerationService(
        AppStateService appStateService,
        IPantographBridge bridge,
        GeneratedImageStore generatedImageStore,
        GenerationSeedService generationSeedService,
        GenerationServiceOptions? options = null)
    {
        _appStateService = appStateService ?? throw new ArgumentNullException(nameof(appStateService));
        _bridge = bridge ?? throw new ArgumentNullException(nameof(bridge));
        _generatedImageStore = generatedImageStore ?? throw new ArgumentNullException(nameof(generatedImageStore));
        _generationSeedService = generationSeedService ?? throw new ArgumentNullException(nameof(generationSeedService));
        _options = options ?? throw new ArgumentNullException(nameof(options));
    }

    public async Task<GenerationSubmissionResult> QueuePageGenerationAsync(
        string pageId,
        string prompt,
        CancellationToken cancellationToken)
    {
        var sessionResult = await EnsureSessionAsync(pageId, cancellationToken);
        if (!sessionResult.Success || sessionResult.Session == null)
        {
            return new GenerationSubmissionResult(
                false,
                sessionResult.ErrorMessage ?? "Failed to prepare a Pantograph session.",
                null);
        }

        var session = sessionResult.Session;
        var seedReservation = _generationSeedService.ReserveNextSeed(pageId);
        var runRequest = new PantographRunRequest(
            session.SessionId,
            pageId,
            prompt,
            seedReservation.Seed,
            Priority: 0);

        var createdAt = DateTimeOffset.UtcNow;
        var job = new GenerationJob(
            Guid.NewGuid().ToString("N"),
            pageId,
            session.SessionId,
            RunId: null,
            prompt,
            GenerationJobState.Queued,
            "Preparing generation request.",
            createdAt,
            createdAt);

        _appStateService.UpsertJob(job);

        var runResult = await _bridge.QueueGenerationAsync(runRequest, cancellationToken);
        var finalState = GenerationJobState.Failed;
        var finalMessage = runResult.ErrorMessage ?? "Pantograph rejected the generation request.";

        if (runResult.Success)
        {
            var importedCount = await ImportGeneratedOutputsAsync(
                pageId,
                runResult.Outputs,
                seedReservation.Seed,
                cancellationToken);

            if (importedCount > 0)
            {
                finalState = GenerationJobState.Completed;
                finalMessage = BuildCompletedMessage(runResult.RunId, importedCount);
            }
            else
            {
                finalState = GenerationJobState.Failed;
                finalMessage = "Run completed but no importable image outputs were returned.";
            }
        }

        var updatedJob = job with
        {
            RunId = runResult.RunId,
            State = finalState,
            StatusMessage = finalMessage,
            UpdatedAt = DateTimeOffset.UtcNow,
        };

        _appStateService.UpsertJob(updatedJob);
        return new GenerationSubmissionResult(
            runResult.Success,
            finalMessage,
            updatedJob);
    }

    public async Task<PantographSessionStatus> RefreshSessionStatusAsync(
        string sessionId,
        CancellationToken cancellationToken)
    {
        return await _bridge.GetSessionStatusAsync(sessionId, cancellationToken);
    }

    public async Task<string> RefreshPageGenerationAsync(
        string pageId,
        CancellationToken cancellationToken)
    {
        var latestJob = _appStateService.GetLatestJobForPage(pageId);
        if (latestJob == null)
        {
            return "No generation jobs exist for the selected page.";
        }

        var status = await _bridge.GetSessionStatusAsync(latestJob.SessionId, cancellationToken);
        var jobs = _appStateService.GetJobsForSession(latestJob.SessionId);
        var updatedAt = DateTimeOffset.UtcNow;

        foreach (var job in jobs.Where(job => !IsTerminal(job.State)))
        {
            var updatedJob = job with
            {
                State = MapRefreshedState(job.State, status.State),
                StatusMessage = BuildRefreshMessage(status),
                UpdatedAt = updatedAt,
            };

            _appStateService.UpsertJob(updatedJob);
        }

        return BuildRefreshMessage(status);
    }

    public async Task ClosePageSessionAsync(string sessionId, CancellationToken cancellationToken)
    {
        await _bridge.CloseSessionAsync(sessionId, cancellationToken);
        _appStateService.RemoveSession(sessionId);
    }

    private async Task<SessionResolutionResult> EnsureSessionAsync(
        string pageId,
        CancellationToken cancellationToken)
    {
        var existingJob = _appStateService.GetLatestJobForPage(pageId);
        if (existingJob != null)
        {
            var status = await _bridge.GetSessionStatusAsync(existingJob.SessionId, cancellationToken);
            if (status.State is PantographSessionState.Idle or PantographSessionState.Running or PantographSessionState.Queued)
            {
                return new SessionResolutionResult(
                    true,
                    new SessionHandle(
                        existingJob.SessionId,
                        _options.WorkflowId,
                        KeepAlive: true,
                        DateTimeOffset.UtcNow),
                    null);
            }
        }

        var createRequest = new PantographSessionRequest(
            _options.WorkflowId,
            _options.UsageProfile,
            KeepAlive: true);

        var createResult = await _bridge.CreateSessionAsync(createRequest, cancellationToken);
        if (!createResult.Success || string.IsNullOrWhiteSpace(createResult.SessionId))
        {
            return new SessionResolutionResult(
                false,
                null,
                createResult.ErrorMessage ?? "Failed to create Pantograph session.");
        }

        var session = new SessionHandle(
            createResult.SessionId,
            _options.WorkflowId,
            KeepAlive: true,
            DateTimeOffset.UtcNow);

        _appStateService.UpsertSession(session);
        return new SessionResolutionResult(true, session, null);
    }

    private sealed record SessionResolutionResult(
        bool Success,
        SessionHandle? Session,
        string? ErrorMessage);

    private static string BuildCompletedMessage(string? runId, int importedCount)
    {
        var runIdSuffix = string.IsNullOrWhiteSpace(runId)
            ? string.Empty
            : $" ({runId})";
        return $"Imported {importedCount} generated image(s){runIdSuffix}.";
    }

    private static bool IsTerminal(GenerationJobState state)
    {
        return state is GenerationJobState.Completed or GenerationJobState.Failed or GenerationJobState.Cancelled;
    }

    private static GenerationJobState MapRefreshedState(
        GenerationJobState currentState,
        PantographSessionState sessionState)
    {
        return sessionState switch
        {
            PantographSessionState.Queued => GenerationJobState.Queued,
            PantographSessionState.Running => GenerationJobState.Running,
            PantographSessionState.Failed => GenerationJobState.Failed,
            PantographSessionState.Idle => currentState,
            _ => currentState,
        };
    }

    private static string BuildRefreshMessage(PantographSessionStatus status)
    {
        return status.State switch
        {
            PantographSessionState.Queued =>
                $"Session queued with {status.QueuedRuns} pending run(s).",
            PantographSessionState.Running when string.IsNullOrWhiteSpace(status.ActiveRunId) =>
                "Session is running.",
            PantographSessionState.Running =>
                $"Session is running {status.ActiveRunId}.",
            PantographSessionState.Idle =>
                "Session is idle. Result ingestion is not wired yet.",
            PantographSessionState.Failed =>
                "Session entered a failed state.",
            _ => "Session status is unknown.",
        };
    }

    private async Task<int> ImportGeneratedOutputsAsync(
        string pageId,
        IReadOnlyList<PantographOutputBinding> outputs,
        int seed,
        CancellationToken cancellationToken)
    {
        var imageOutputs = ExtractImageOutputs(outputs);
        if (imageOutputs.Paths.Count == 0 && imageOutputs.Base64Payloads.Count == 0)
        {
            return 0;
        }

        var importedAssets = new List<ImportedImageAsset>();
        if (imageOutputs.Paths.Count > 0 && !string.IsNullOrWhiteSpace(_options.OutputRoot))
        {
            importedAssets.AddRange(await _generatedImageStore.ImportFilesAsync(
                pageId,
                imageOutputs.Paths,
                _options.OutputRoot,
                cancellationToken));
        }

        if (imageOutputs.Base64Payloads.Count > 0)
        {
            importedAssets.AddRange(await _generatedImageStore.ImportBase64PngsAsync(
                pageId,
                imageOutputs.Base64Payloads,
                cancellationToken));
        }

        foreach (var asset in importedAssets)
        {
            var image = new ImageRecord(
                Guid.NewGuid().ToString("N"),
                pageId,
                asset.LocalPath,
                asset.ThumbnailPath,
                seed,
                false,
                Array.Empty<string>(),
                asset.ImportedAt);

            _appStateService.UpsertImage(image);
        }

        return importedAssets.Count;
    }

    private static ImageOutputExtraction ExtractImageOutputs(IReadOnlyList<PantographOutputBinding> outputs)
    {
        var paths = new List<string>();
        var base64Payloads = new List<string>();
        foreach (var output in outputs)
        {
            ExtractImagesFromValue(output.Value, paths, base64Payloads);
        }

        return new ImageOutputExtraction(
            paths.Distinct(StringComparer.Ordinal).ToArray(),
            base64Payloads.Distinct(StringComparer.Ordinal).ToArray());
    }

    private static void ExtractImagesFromValue(
        JsonElement value,
        List<string> paths,
        List<string> base64Payloads)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.String:
            {
                var stringValue = value.GetString();
                if (!string.IsNullOrWhiteSpace(stringValue))
                {
                    if (Path.IsPathFullyQualified(stringValue))
                    {
                        paths.Add(stringValue);
                    }
                    else if (GeneratedImageStore.TryDecodeBase64Image(stringValue, out _))
                    {
                        base64Payloads.Add(stringValue);
                    }
                }
                break;
            }
            case JsonValueKind.Array:
            {
                foreach (var child in value.EnumerateArray())
                {
                    ExtractImagesFromValue(child, paths, base64Payloads);
                }
                break;
            }
            case JsonValueKind.Object:
            {
                if (value.TryGetProperty("path", out var pathValue))
                {
                    ExtractImagesFromValue(pathValue, paths, base64Payloads);
                }
                else if (value.TryGetProperty("image", out var imageValue))
                {
                    ExtractImagesFromValue(imageValue, paths, base64Payloads);
                }
                break;
            }
        }
    }

    private sealed record ImageOutputExtraction(
        IReadOnlyList<string> Paths,
        IReadOnlyList<string> Base64Payloads);

    public sealed record GenerationServiceOptions(
        string WorkflowId,
        string UsageProfile,
        string? OutputRoot)
    {
        public static GenerationServiceOptions CreateDefault(AppPaths appPaths)
        {
            ArgumentNullException.ThrowIfNull(appPaths);
            var defaultOutputRoot = Path.Combine(appPaths.CacheRoot, "pantograph-runtime");
            return new GenerationServiceOptions(
                NormalizeOptional(Environment.GetEnvironmentVariable(WorkflowIdEnvVar)) ?? DefaultWorkflowId,
                NormalizeOptional(Environment.GetEnvironmentVariable(UsageProfileEnvVar)) ?? DefaultUsageProfile,
                NormalizeOptional(Environment.GetEnvironmentVariable(OutputRootEnvVar)) ?? defaultOutputRoot);
        }

        private static string? NormalizeOptional(string? value)
        {
            return string.IsNullOrWhiteSpace(value)
                ? null
                : value.Trim();
        }
    }
}
