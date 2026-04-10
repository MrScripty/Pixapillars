using System.Net;
using System.Text;
using Pixapillars.Bridge;
using Pixapillars.Infrastructure;

var tests = new (string Name, Func<Task> Run)[]
{
    ("PathValidator rejects sibling prefix escapes", PathValidatorRejectsSiblingPrefixEscapes),
    ("GeneratedImageStore resolves only allowed import sources", GeneratedImageStoreResolvesOnlyAllowedImportSources),
    ("HttpPantographBridge rejects invalid session success payloads", HttpBridgeRejectsInvalidSessionSuccessPayloads),
    ("HttpPantographBridge rejects invalid run success payloads", HttpBridgeRejectsInvalidRunSuccessPayloads),
    ("HttpPantographBridge maps malformed status payloads to failed state", HttpBridgeMapsMalformedStatusPayloadsToFailedState),
    ("HttpPantographBridge reads non-success error envelopes", HttpBridgeReadsNonSuccessErrorEnvelopes),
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

static async Task HttpBridgeRejectsInvalidSessionSuccessPayloads()
{
    var bridge = CreateBridge("""{}""");
    var result = await bridge.CreateSessionAsync(
        new PantographSessionRequest("workflow", "usage", KeepAlive: true),
        CancellationToken.None);

    AssertFalse(result.Success, "invalid session response should fail");
    AssertEqual("invalid_response", result.ErrorCode, "invalid session response should use invalid_response code");
}

static async Task HttpBridgeRejectsInvalidRunSuccessPayloads()
{
    var bridge = CreateBridge("""{"outputs":[]}""");
    var result = await bridge.QueueGenerationAsync(
        new PantographRunRequest("session-1", "page-1", "prompt", Priority: 0),
        CancellationToken.None);

    AssertFalse(result.Success, "invalid run response should fail");
    AssertEqual("invalid_response", result.ErrorCode, "invalid run response should use invalid_response code");
}

static async Task HttpBridgeMapsMalformedStatusPayloadsToFailedState()
{
    var bridge = CreateBridge("""{}""");
    var status = await bridge.GetSessionStatusAsync("session-1", CancellationToken.None);

    AssertEqual(PantographSessionState.Failed, status.State, "malformed status response should be failed");
}

static async Task HttpBridgeReadsNonSuccessErrorEnvelopes()
{
    var bridge = CreateBridge(
        """{"code":"bad_request","message":"No workflow."}""",
        HttpStatusCode.BadRequest);
    var result = await bridge.CreateSessionAsync(
        new PantographSessionRequest("workflow", "usage", KeepAlive: true),
        CancellationToken.None);

    AssertFalse(result.Success, "non-success response should fail");
    AssertEqual("bad_request", result.ErrorCode, "error code should come from response envelope");
    AssertEqual("No workflow.", result.ErrorMessage, "error message should come from response envelope");
}

static HttpPantographBridge CreateBridge(string responseBody, HttpStatusCode statusCode = HttpStatusCode.OK)
{
    var httpClient = new HttpClient(new StubHttpMessageHandler(statusCode, responseBody));
    var options = new PantographBridgeOptions(
        "http://localhost:4000",
        string.Empty,
        "workflow",
        "prompt",
        "text",
        OutputNodeId: null,
        OutputPortId: null);
    return new HttpPantographBridge(httpClient, options);
}

static void AssertEqual<T>(T expected, T actual, string message)
{
    if (!EqualityComparer<T>.Default.Equals(expected, actual))
    {
        throw new InvalidOperationException($"{message}. Expected {expected}, got {actual}.");
    }
}

static void AssertFalse(bool value, string message)
{
    if (value)
    {
        throw new InvalidOperationException(message);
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

sealed class StubHttpMessageHandler : HttpMessageHandler
{
    private readonly HttpStatusCode _statusCode;
    private readonly string _responseBody;

    public StubHttpMessageHandler(HttpStatusCode statusCode, string responseBody)
    {
        _statusCode = statusCode;
        _responseBody = responseBody;
    }

    protected override Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        var response = new HttpResponseMessage(_statusCode)
        {
            Content = new StringContent(_responseBody, Encoding.UTF8, "application/json"),
        };
        return Task.FromResult(response);
    }
}
