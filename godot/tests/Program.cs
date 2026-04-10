using Pixapillars.Infrastructure;
using Pixapillars.Services;

var tests = new (string Name, Func<Task> Run)[]
{
    ("PathValidator rejects sibling prefix escapes", PathValidatorRejectsSiblingPrefixEscapes),
    ("GeneratedImageStore resolves only allowed import sources", GeneratedImageStoreResolvesOnlyAllowedImportSources),
    ("GeneratedImageStore decodes base64 PNG outputs", GeneratedImageStoreDecodesBase64PngOutputs),
    ("ImageDisplayPathResolver falls back to local image", ImageDisplayPathResolverFallsBackToLocalImage),
    ("FeedDemandPlanner calculates visible fill demand", FeedDemandPlannerCalculatesVisibleFillDemand),
    ("FeedDemandPlanner appends rows near scroll bottom", FeedDemandPlannerAppendsRowsNearScrollBottom),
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
