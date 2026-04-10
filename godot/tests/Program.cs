using Pixapillars.Infrastructure;

var tests = new (string Name, Func<Task> Run)[]
{
    ("PathValidator rejects sibling prefix escapes", PathValidatorRejectsSiblingPrefixEscapes),
    ("GeneratedImageStore resolves only allowed import sources", GeneratedImageStoreResolvesOnlyAllowedImportSources),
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
