using Pixapillars.Infrastructure;
using Pixapillars.Bridge;
using Pixapillars.Models;
using Pixapillars.Services;

var tests = new (string Name, Func<Task> Run)[]
{
    ("PathValidator rejects sibling prefix escapes", PathValidatorRejectsSiblingPrefixEscapes),
    ("GeneratedImageStore resolves only allowed import sources", GeneratedImageStoreResolvesOnlyAllowedImportSources),
    ("GeneratedImageStore decodes base64 PNG outputs", GeneratedImageStoreDecodesBase64PngOutputs),
    ("ImageDisplayPathResolver falls back to local image", ImageDisplayPathResolverFallsBackToLocalImage),
    ("FeedDemandPlanner calculates visible fill demand", FeedDemandPlannerCalculatesVisibleFillDemand),
    ("FeedDemandPlanner appends rows near scroll bottom", FeedDemandPlannerAppendsRowsNearScrollBottom),
    ("FeedGenerationCoordinator respects fill bounds", FeedGenerationCoordinatorRespectsFillBounds),
    ("FeedGenerationCoordinator skips filled pages", FeedGenerationCoordinatorSkipsFilledPages),
    ("FeedGenerationCoordinator cancels active demand", FeedGenerationCoordinatorCancelsActiveDemand),
    ("FeedGenerationCoordinator ignores inactive cancel", FeedGenerationCoordinatorCancelWithoutActiveDemandReturnsFalse),
    ("AppStateService defaults page seeds to randomize", AppStateServiceDefaultsPageSeedsToRandomize),
    ("GenerationSeedService auto mode advances seeds", GenerationSeedServiceAutoModeAdvancesSeeds),
    ("GenerationSeedService fixed mode repeats seed", GenerationSeedServiceFixedModeRepeatsSeed),
    ("GenerationSeedService random mode stays in range", GenerationSeedServiceRandomModeStaysInRange),
    ("PantographRunInputBuilder includes seed input", PantographRunInputBuilderIncludesSeedInput),
    ("GenerationServiceOptions defaults output root to app cache runtime", GenerationOptionsDefaultsOutputRootToAppCacheRuntime),
};

var failures = 0;
foreach (var test in tests)
{
    try
    {
        await test.Run();
        Console.WriteLine($"[pass] {test.Name}");
    }
    catch (Exception ex)
    {
        failures++;
        Console.Error.WriteLine($"[fail] {test.Name}: {ex.Message}");
    }
}

if (failures > 0)
{
    Console.Error.WriteLine($"{failures} test(s) failed.");
    return 1;
}

Console.WriteLine($"{tests.Length} test(s) passed.");
return 0;

static Task PathValidatorRejectsSiblingPrefixEscapes()
{
    using var fixture = TempDirectory.Create();
    var allowedRoot = Path.Combine(fixture.Path, "allowed");
    var siblingRoot = Path.Combine(fixture.Path, "allowed-sibling");
    Directory.CreateDirectory(allowedRoot);
    Directory.CreateDirectory(siblingRoot);

    var allowedFile = Path.Combine(allowedRoot, "image.png");
    var siblingFile = Path.Combine(siblingRoot, "secret.png");
    File.WriteAllText(allowedFile, "allowed");
    File.WriteAllText(siblingFile, "secret");

    AssertNotNull(PathValidator.ValidateExistingFileWithinRoot(allowedFile, allowedRoot), "allowed file should resolve");
    AssertNull(PathValidator.ValidateExistingFileWithinRoot(siblingFile, allowedRoot), "sibling file should be rejected");
    return Task.CompletedTask;
}

static Task GeneratedImageStoreResolvesOnlyAllowedImportSources()
{
    using var fixture = TempDirectory.Create();
    var outputRoot = Path.Combine(fixture.Path, "outputs");
    var siblingRoot = Path.Combine(fixture.Path, "outputs-sibling");
    Directory.CreateDirectory(outputRoot);
    Directory.CreateDirectory(siblingRoot);

    var allowedFile = Path.Combine(outputRoot, "generated.txt");
    var siblingFile = Path.Combine(siblingRoot, "secret.txt");
    File.WriteAllText(allowedFile, "allowed");
    File.WriteAllText(siblingFile, "secret");

    AssertNotNull(
        GeneratedImageStore.ResolveImportSourcePath(allowedFile, outputRoot),
        "allowed source should resolve");
    AssertNull(
        GeneratedImageStore.ResolveImportSourcePath(siblingFile, outputRoot),
        "sibling source should be rejected");
    return Task.CompletedTask;
}

static Task GeneratedImageStoreDecodesBase64PngOutputs()
{
    AssertTrue(
        GeneratedImageStore.TryDecodeBase64Image(
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMB/axzVn8AAAAASUVORK5CYII=",
            out var bytes),
        "base64 PNG output should decode");
    AssertTrue(bytes.Length > 0, "decoded image should contain bytes");
    return Task.CompletedTask;
}

static Task ImageDisplayPathResolverFallsBackToLocalImage()
{
    using var fixture = TempDirectory.Create();
    var localPath = Path.Combine(fixture.Path, "image.png");
    var missingThumbnailPath = Path.Combine(fixture.Path, "missing-thumb.png");
    File.WriteAllText(localPath, "image");

    var image = new Pixapillars.Models.ImageRecord(
        "image-id",
        "page-id",
        localPath,
        missingThumbnailPath,
        Seed: null,
        false,
        Array.Empty<string>(),
        DateTimeOffset.UtcNow);

    AssertEqual(
        Path.GetFullPath(localPath),
        ImageDisplayPathResolver.ResolveThumbnailOrFallback(image),
        "local image should be used when thumbnail is missing");
    AssertTrue(
        !ImageDisplayPathResolver.HasUsableThumbnail(image),
        "missing thumbnail should not be reported usable");
    return Task.CompletedTask;
}

static Task FeedDemandPlannerCalculatesVisibleFillDemand()
{
    var planner = new FeedDemandPlanner(new FeedLayoutOptions(
        TileWidth: 100.0f,
        TileHeight: 120.0f,
        ThumbnailHeight: 80.0f,
        GridGap: 10.0f,
        BufferRows: 1,
        ScrollAppendRows: 2,
        ScrollThreshold: 200.0f));

    var plan = planner.Plan(
        new FeedViewportMeasurement(320.0f, 250.0f),
        existingImageCount: 0,
        requestAdditionalRows: false);

    AssertEqual(3, plan.Columns, "planner should fit three columns");
    AssertEqual(2, plan.VisibleRows, "planner should count rows fitting with configured gaps");
    AssertEqual(9, plan.TargetImageCount, "planner should include one buffer row");
    return Task.CompletedTask;
}

static Task FeedDemandPlannerAppendsRowsNearScrollBottom()
{
    var planner = new FeedDemandPlanner(new FeedLayoutOptions(
        TileWidth: 100.0f,
        TileHeight: 120.0f,
        ThumbnailHeight: 80.0f,
        GridGap: 10.0f,
        BufferRows: 1,
        ScrollAppendRows: 2,
        ScrollThreshold: 200.0f));

    var plan = planner.Plan(
        new FeedViewportMeasurement(320.0f, 250.0f),
        existingImageCount: 12,
        requestAdditionalRows: true);

    AssertEqual(18, plan.TargetImageCount, "scroll demand should append two rows beyond existing images");
    return Task.CompletedTask;
}

static async Task FeedGenerationCoordinatorRespectsFillBounds()
{
    var appStateService = new AppStateService();
    var page = appStateService.CreatePage("test prompt");
    var generationRunner = new RecordingGenerationRunner(appStateService);
    var coordinator = new FeedGenerationCoordinator(
        appStateService,
        generationRunner,
        new FeedGenerationCoordinatorOptions(MaxRunsPerFillRequest: 2));

    var result = await coordinator.FillPageAsync(
        page.Id,
        page.Prompt,
        targetImageCount: 5,
        CancellationToken.None);

    AssertTrue(result.Success, "coordinator should report successful bounded fill");
    AssertEqual(2, result.SubmittedRuns, "coordinator should stop at the configured run bound");
    AssertEqual(2, generationRunner.CallCount, "coordinator should call generation once per submitted run");
    AssertEqual(2, appStateService.GetImagesForPage(page.Id).Count, "fake runner should publish generated images");
}

static async Task FeedGenerationCoordinatorSkipsFilledPages()
{
    var appStateService = new AppStateService();
    var page = appStateService.CreatePage("test prompt");
    appStateService.UpsertImage(CreateTestImage(page.Id));
    var generationRunner = new RecordingGenerationRunner(appStateService);
    var coordinator = new FeedGenerationCoordinator(
        appStateService,
        generationRunner,
        new FeedGenerationCoordinatorOptions(MaxRunsPerFillRequest: 2));

    var result = await coordinator.FillPageAsync(
        page.Id,
        page.Prompt,
        targetImageCount: 1,
        CancellationToken.None);

    AssertTrue(result.Success, "filled page should be successful without more work");
    AssertEqual(0, result.SubmittedRuns, "filled page should not submit generation");
    AssertEqual(0, generationRunner.CallCount, "filled page should not call generation");
}

static async Task FeedGenerationCoordinatorCancelsActiveDemand()
{
    var appStateService = new AppStateService();
    var page = appStateService.CreatePage("test prompt");
    var generationRunner = new DelayedGenerationRunner(appStateService);
    var coordinator = new FeedGenerationCoordinator(
        appStateService,
        generationRunner,
        new FeedGenerationCoordinatorOptions(MaxRunsPerFillRequest: 5));

    var fillTask = coordinator.FillPageAsync(
        page.Id,
        page.Prompt,
        targetImageCount: 5,
        CancellationToken.None);
    await generationRunner.WaitForFirstCallAsync();

    AssertTrue(coordinator.CancelActiveDemand(), "active fill should accept cancellation");
    generationRunner.Release();
    var result = await fillTask;

    AssertTrue(result.Cancelled, "coordinator should return a cancelled result");
    AssertEqual(1, generationRunner.CallCount, "coordinator should not submit another run after cancellation");
}

static Task FeedGenerationCoordinatorCancelWithoutActiveDemandReturnsFalse()
{
    var appStateService = new AppStateService();
    var generationRunner = new RecordingGenerationRunner(appStateService);
    var coordinator = new FeedGenerationCoordinator(appStateService, generationRunner);

    AssertTrue(!coordinator.CancelActiveDemand(), "inactive coordinator should not report cancellation");
    return Task.CompletedTask;
}

static Task AppStateServiceDefaultsPageSeedsToRandomize()
{
    var appStateService = new AppStateService();
    var page = appStateService.CreatePage("seed test");
    var settings = appStateService.GetGenerationSettingsForPage(page.Id);

    AssertEqual(SeedMode.Randomize, settings.SeedMode, "new pages should randomize seeds by default");
    AssertEqual(0, settings.BaseSeed, "random seed mode should not imply a fixed base seed");
    AssertEqual(0, settings.NextSeedOffset, "new page seed offsets should start at zero");
    return Task.CompletedTask;
}

static Task GenerationSeedServiceAutoModeAdvancesSeeds()
{
    var appStateService = new AppStateService();
    var page = appStateService.CreatePage("seed test");
    var seedService = new GenerationSeedService(appStateService);
    seedService.ConfigureSeedMode(page.Id, SeedMode.Auto, baseSeed: 7);

    AssertEqual(7, seedService.ReserveNextSeed(page.Id).Seed, "first auto seed should use the base");
    AssertEqual(8, seedService.ReserveNextSeed(page.Id).Seed, "second auto seed should increment");
    AssertEqual(9, seedService.ReserveNextSeed(page.Id).Seed, "third auto seed should increment");
    AssertEqual(
        3,
        appStateService.GetGenerationSettingsForPage(page.Id).NextSeedOffset,
        "auto mode should persist the next seed offset");
    return Task.CompletedTask;
}

static Task GenerationSeedServiceFixedModeRepeatsSeed()
{
    var appStateService = new AppStateService();
    var page = appStateService.CreatePage("seed test");
    var seedService = new GenerationSeedService(appStateService);
    seedService.ConfigureSeedMode(page.Id, SeedMode.Fixed, baseSeed: 42);

    AssertEqual(42, seedService.ReserveNextSeed(page.Id).Seed, "first fixed seed should use the base");
    AssertEqual(42, seedService.ReserveNextSeed(page.Id).Seed, "second fixed seed should repeat the base");
    AssertEqual(
        0,
        appStateService.GetGenerationSettingsForPage(page.Id).NextSeedOffset,
        "fixed mode should not advance the seed offset");
    return Task.CompletedTask;
}

static Task GenerationSeedServiceRandomModeStaysInRange()
{
    var appStateService = new AppStateService();
    var page = appStateService.CreatePage("seed test");
    var seedService = new GenerationSeedService(appStateService);
    seedService.ConfigureSeedMode(page.Id, SeedMode.Randomize, baseSeed: 0);

    var seed = seedService.ReserveNextSeed(page.Id).Seed;

    AssertTrue(seed >= 0, "random seed should not be negative");
    AssertTrue(seed <= GenerationSeedService.MaxSeed, "random seed should stay within the supported range");
    AssertEqual(
        1,
        appStateService.GetGenerationSettingsForPage(page.Id).NextSeedOffset,
        "random mode should record that a seed was reserved");
    return Task.CompletedTask;
}

static Task PantographRunInputBuilderIncludesSeedInput()
{
    var options = new PantographBridgeOptions(
        ProjectRoot: "/tmp/pantograph",
        AppDataDir: "/tmp/pixapillars",
        WorkflowRoots: Array.Empty<string>(),
        PumasLibraryRoot: null,
        WorkflowId: "workflow",
        PromptNodeId: "prompt-input",
        PromptPortId: "text",
        OutputNodeId: "image-output",
        OutputPortId: "image",
        WidthNodeId: "width-input",
        HeightNodeId: "height-input",
        DimensionPortId: "value",
        SeedNodeId: "seed-input",
        SeedPortId: "value",
        ImageWidth: 128,
        ImageHeight: 128,
        TimeoutMs: 120_000);
    var request = new PantographRunRequest(
        "session",
        "page",
        "prompt",
        Seed: 1234,
        Priority: 0);

    var inputs = PantographRunInputBuilder.Build(options, request);
    var seedInput = inputs.FirstOrDefault(input => input.NodeId == "seed-input");

    AssertNotNull(seedInput, "seed input should be included");
    AssertEqual("value", seedInput!.PortId, "seed input should target the configured port");
    AssertEqual(1234, seedInput.Value, "seed input should carry the request seed");
    return Task.CompletedTask;
}

static Task GenerationOptionsDefaultsOutputRootToAppCacheRuntime()
{
    using var fixture = TempDirectory.Create();
    var previousOutputRoot = Environment.GetEnvironmentVariable("PIXAPILLARS_PANTOGRAPH_OUTPUT_ROOT");
    Environment.SetEnvironmentVariable("PIXAPILLARS_PANTOGRAPH_OUTPUT_ROOT", null);
    var appPaths = new AppPaths(
        fixture.Path,
        Path.Combine(fixture.Path, "cache"),
        Path.Combine(fixture.Path, "images"),
        Path.Combine(fixture.Path, "cache", "thumbnails"),
        Path.Combine(fixture.Path, "app-state.json"));
    try
    {
        var options = GenerationService.GenerationServiceOptions.CreateDefault(appPaths);

        AssertEqual(
            Path.Combine(appPaths.CacheRoot, "pantograph-runtime"),
            options.OutputRoot,
            "default output root should point at app-managed Pantograph runtime cache");
        return Task.CompletedTask;
    }
    finally
    {
        Environment.SetEnvironmentVariable("PIXAPILLARS_PANTOGRAPH_OUTPUT_ROOT", previousOutputRoot);
    }
}

static ImageRecord CreateTestImage(string pageId)
{
    return new ImageRecord(
        Guid.NewGuid().ToString("N"),
        pageId,
        "/tmp/full.png",
        "/tmp/thumb.png",
        Seed: null,
        false,
        Array.Empty<string>(),
        DateTimeOffset.UtcNow);
}

static void AssertEqual<T>(T expected, T actual, string message)
{
    if (!EqualityComparer<T>.Default.Equals(expected, actual))
    {
        throw new InvalidOperationException($"{message}. Expected {expected}, got {actual}.");
    }
}

static void AssertNull(object? value, string message)
{
    if (value != null)
    {
        throw new InvalidOperationException(message);
    }
}

static void AssertNotNull(object? value, string message)
{
    if (value == null)
    {
        throw new InvalidOperationException(message);
    }
}

static void AssertTrue(bool value, string message)
{
    if (!value)
    {
        throw new InvalidOperationException(message);
    }
}

sealed class TempDirectory : IDisposable
{
    public string Path { get; }

    private TempDirectory(string path)
    {
        Path = path;
    }

    public static TempDirectory Create()
    {
        var path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"pixapillars-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return new TempDirectory(path);
    }

    public void Dispose()
    {
        if (Directory.Exists(Path))
        {
            Directory.Delete(Path, recursive: true);
        }
    }
}

sealed class RecordingGenerationRunner : IGenerationRunner
{
    private readonly AppStateService _appStateService;

    public RecordingGenerationRunner(AppStateService appStateService)
    {
        _appStateService = appStateService;
    }

    public int CallCount { get; private set; }

    public Task<GenerationSubmissionResult> QueuePageGenerationAsync(
        string pageId,
        string prompt,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        CallCount++;
        var createdAt = DateTimeOffset.UtcNow;
        var job = new GenerationJob(
            Guid.NewGuid().ToString("N"),
            pageId,
            "test-session",
            $"test-run-{CallCount}",
            prompt,
            GenerationJobState.Completed,
            "test generation completed",
            createdAt,
            createdAt);
        _appStateService.UpsertJob(job);
        _appStateService.UpsertImage(CreateRecordedImage(pageId));
        return Task.FromResult(new GenerationSubmissionResult(
            true,
            "test generation completed",
            job));
    }

    private static ImageRecord CreateRecordedImage(string pageId)
    {
        return new ImageRecord(
            Guid.NewGuid().ToString("N"),
            pageId,
            "/tmp/full.png",
            "/tmp/thumb.png",
            Seed: null,
            false,
            Array.Empty<string>(),
            DateTimeOffset.UtcNow);
    }
}

sealed class DelayedGenerationRunner : IGenerationRunner
{
    private readonly AppStateService _appStateService;
    private readonly TaskCompletionSource _firstCallStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public DelayedGenerationRunner(AppStateService appStateService)
    {
        _appStateService = appStateService;
    }

    public int CallCount { get; private set; }

    public async Task<GenerationSubmissionResult> QueuePageGenerationAsync(
        string pageId,
        string prompt,
        CancellationToken cancellationToken)
    {
        CallCount++;
        _firstCallStarted.TrySetResult();
        await _release.Task.WaitAsync(cancellationToken);
        var createdAt = DateTimeOffset.UtcNow;
        var job = new GenerationJob(
            Guid.NewGuid().ToString("N"),
            pageId,
            "test-session",
            $"test-run-{CallCount}",
            prompt,
            GenerationJobState.Completed,
            "test generation completed",
            createdAt,
            createdAt);
        _appStateService.UpsertJob(job);
        _appStateService.UpsertImage(CreateDelayedImage(pageId));
        return new GenerationSubmissionResult(
            true,
            "test generation completed",
            job);
    }

    public Task WaitForFirstCallAsync()
    {
        return _firstCallStarted.Task;
    }

    public void Release()
    {
        _release.TrySetResult();
    }

    private static ImageRecord CreateDelayedImage(string pageId)
    {
        return new ImageRecord(
            Guid.NewGuid().ToString("N"),
            pageId,
            "/tmp/full.png",
            "/tmp/thumb.png",
            Seed: null,
            false,
            Array.Empty<string>(),
            DateTimeOffset.UtcNow);
    }
}
