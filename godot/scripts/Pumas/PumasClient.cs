using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Pixapillars.Pumas;

/// <summary>Talks to one Pumas backend on this computer.</summary>
public sealed class PumasClient : IDisposable
{
    private const long MaxDocumentBytes = 16 * 1024 * 1024;
    private const long MaxAdvertisementBytes = 64 * 1024;
    private const int MaxEventBytes = 256 * 1024;
    private const int FetchAttempts = 3;
    private static readonly TimeSpan QueryTimeout = TimeSpan.FromSeconds(10);
    private readonly HttpClient _http;

    public PumasClient()
    {
        // Loopback only: no proxy, and a redirect elsewhere is never followed.
        _http = new HttpClient(new SocketsHttpHandler
        {
            UseProxy = false,
            AllowAutoRedirect = false,
            ConnectTimeout = TimeSpan.FromSeconds(3),
        })
        {
            // An image can take minutes; callers bound the short queries themselves.
            Timeout = Timeout.InfiniteTimeSpan,
        };
    }

    public async Task<PumasEndpoint> DescribeAsync(Uri address, CancellationToken cancellationToken)
    {
        var bytes = await GetAsync(new Uri(address, ".well-known/pumas"), MaxAdvertisementBytes, cancellationToken).ConfigureAwait(false);
        return PumasContract.ParseAdvertisement(bytes);
    }

    public async Task<ServedModels> GetServedModelsAsync(PumasEndpoint endpoint, CancellationToken cancellationToken)
    {
        var bytes = await GetAsync(new Uri(endpoint.BaseUri, "v1/served-models"), MaxDocumentBytes, cancellationToken).ConfigureAwait(false);
        return PumasContract.ParseServedModels(bytes);
    }

    /// <summary>
    /// Generates one image. Cancelling closes the connection, which is how
    /// Pumas is told to stop the job. The same request is never sent twice here.
    /// </summary>
    public Task<PumasOutcome> GenerateAsync(
        PumasEndpoint endpoint,
        ImageRequest request,
        long maxResponseBytes,
        CancellationToken cancellationToken) =>
        OperateAsync(
            endpoint,
            PumasContract.EncodeRequest(request),
            async (response, token) => PumasContract.ParsePicture(
                await ReadBoundedAsync(response, maxResponseBytes, token).ConfigureAwait(false), request.RequestId),
            cancellationToken);

    /// <summary>
    /// Makes one 3D model and fetches it. Progress arrives on the calling
    /// context's scheduler through <paramref name="progress"/>.
    /// </summary>
    public async Task<PumasOutcome> GenerateAsync(
        PumasEndpoint endpoint,
        ShapeRequest request,
        IProgress<JobProgress> progress,
        CancellationToken cancellationToken)
    {
        var outcome = await OperateAsync(
            endpoint,
            PumasContract.EncodeRequest(request),
            (response, token) => ReadEventsAsync(response, data => PumasContract.ParseShapeEvent(data.Span, request.RequestId), progress, token),
            cancellationToken).ConfigureAwait(false);
        return outcome is ShapeArtifact artifact
            ? await FetchAsync(endpoint, artifact, glb => new ShapeResult(glb, artifact.Vertices, artifact.Faces, artifact.Seed), cancellationToken).ConfigureAwait(false)
            : outcome;
    }

    /// <summary>Makes one video and fetches it, with progress in the same way.</summary>
    public async Task<PumasOutcome> GenerateAsync(
        PumasEndpoint endpoint,
        VideoRequest request,
        IProgress<JobProgress> progress,
        CancellationToken cancellationToken)
    {
        var outcome = await OperateAsync(
            endpoint,
            PumasContract.EncodeRequest(request),
            (response, token) => ReadEventsAsync(response, data => PumasContract.ParseVideoEvent(data.Span, request.RequestId), progress, token),
            cancellationToken).ConfigureAwait(false);
        return outcome is VideoArtifact artifact
            ? await FetchAsync(endpoint, artifact, file => new VideoResult(file, artifact.Extension, artifact.Seed), cancellationToken).ConfigureAwait(false)
            : outcome;
    }

    /// <summary>Asks a decision model about one picture.</summary>
    public Task<PumasOutcome> AskAsync(
        PumasEndpoint endpoint,
        ReadingModel model,
        ReadOnlyMemory<byte> png,
        IReadOnlyList<ChoiceQuestion> questions,
        CancellationToken cancellationToken)
    {
        var id = NewRequestId();
        return OperateAsync(
            endpoint,
            PumasContract.EncodeQuestions(id, model, png, questions),
            async (response, token) => PumasContract.ParseAnswers(
                await ReadBoundedAsync(response, MaxDocumentBytes, token).ConfigureAwait(false), id, questions),
            cancellationToken);
    }

    public Task<PumasOutcome> EmbedAsync(
        PumasEndpoint endpoint, ReadingModel model, ReadOnlyMemory<byte> png, CancellationToken cancellationToken)
    {
        var id = NewRequestId();
        return EmbedAsync(endpoint, id, PumasContract.EncodeEmbedding(id, model, png), cancellationToken);
    }

    public Task<PumasOutcome> EmbedAsync(
        PumasEndpoint endpoint, ReadingModel model, string text, CancellationToken cancellationToken)
    {
        var id = NewRequestId();
        return EmbedAsync(endpoint, id, PumasContract.EncodeEmbedding(id, model, text), cancellationToken);
    }

    public static string NewRequestId() => $"pixapillars:{Guid.NewGuid():N}";

    /// <summary>Calls one of Pumas's management methods and returns its result.</summary>
    public async Task<JsonObject> CallAsync(
        PumasEndpoint endpoint,
        string method,
        JsonObject parameters,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        var body = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = method, ["params"] = parameters };
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(timeout);
        using var message = new HttpRequestMessage(HttpMethod.Post, new Uri(endpoint.BaseUri, "rpc"))
        {
            Content = JsonContent(JsonSerializer.SerializeToUtf8Bytes(body)),
        };
        var root = await GuardAsync(
            async token =>
            {
                using var response = await _http
                    .SendAsync(message, HttpCompletionOption.ResponseHeadersRead, token)
                    .ConfigureAwait(false);
                var bytes = await ReadBoundedAsync(response, MaxDocumentBytes, token).ConfigureAwait(false);
                return PumasContract.ParseObject(bytes, "an answer");
            },
            deadline.Token,
            cancellationToken).ConfigureAwait(false);

        if (root["error"] is JsonObject error)
        {
            throw new PumasException(PumasContract.Text(error, "message") ?? "Pumas refused the request.");
        }

        if (root["result"] is not JsonObject result)
        {
            throw new PumasException("Pumas sent an answer without a result.");
        }

        if (result["success"] is JsonValue flag && flag.TryGetValue<bool>(out var success) && !success)
        {
            throw new PumasException(PumasContract.Text(result, "error") ?? "Pumas couldn't do that.");
        }

        return result;
    }

    public void Dispose() => _http.Dispose();

    private Task<PumasOutcome> EmbedAsync(PumasEndpoint endpoint, string id, byte[] body, CancellationToken cancellationToken) =>
        OperateAsync(
            endpoint,
            body,
            async (response, token) => PumasContract.ParseVector(
                await ReadBoundedAsync(response, MaxDocumentBytes, token).ConfigureAwait(false), id),
            cancellationToken);

    /// <summary>Sends one model operation and says what became of it, whatever happens to the connection.</summary>
    private async Task<PumasOutcome> OperateAsync(
        PumasEndpoint endpoint,
        byte[] body,
        Func<HttpResponseMessage, CancellationToken, Task<PumasOutcome>> read,
        CancellationToken cancellationToken)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, new Uri(endpoint.BaseUri, "v1/model-operations"))
        {
            Content = JsonContent(body),
        };
        try
        {
            using var response = await _http
                .SendAsync(message, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);
            return response.IsSuccessStatusCode
                ? await read(response, cancellationToken).ConfigureAwait(false)
                : PumasContract.ParseFailure(
                    await ReadBoundedAsync(response, MaxDocumentBytes, cancellationToken).ConfigureAwait(false),
                    (int)response.StatusCode,
                    response.Headers.RetryAfter?.Delta);
        }
        catch (HttpRequestException error) when (error.HttpRequestError == HttpRequestError.ConnectionError
            || error.InnerException is SocketException { SocketErrorCode: SocketError.ConnectionRefused })
        {
            return new PumasFailure(FailureKind.Unreachable, "unreachable", "Pumas isn't answering.");
        }
        catch (Exception error) when (error is HttpRequestException or IOException)
        {
            return new PumasFailure(FailureKind.Unknown, "connection_lost", "The connection to Pumas was lost before it finished.");
        }
        catch (PumasException error)
        {
            return new PumasFailure(FailureKind.Unknown, "response_limit", error.Message);
        }
    }

    /// <summary>Follows a streamed job until the event that ends it.</summary>
    private static async Task<PumasOutcome> ReadEventsAsync(
        HttpResponseMessage response,
        Func<ReadOnlyMemory<byte>, (JobProgress? Progress, PumasOutcome? Outcome)> parse,
        IProgress<JobProgress> progress,
        CancellationToken cancellationToken)
    {
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        await foreach (var data in ServerEvents.ReadAsync(stream, MaxEventBytes, cancellationToken).ConfigureAwait(false))
        {
            var (step, outcome) = parse(data);
            if (step is not null)
            {
                progress.Report(step);
            }
            else if (outcome is not null)
            {
                return outcome;
            }
        }

        return new PumasFailure(FailureKind.Unknown, "connection_lost", "Pumas stopped before it was finished.");
    }

    /// <summary>
    /// Fetches what was finished, checks it, then removes Pumas's copy so a
    /// long run doesn't fill its store. Fetching again is safe, so it is retried.
    /// </summary>
    private async Task<PumasOutcome> FetchAsync(
        PumasEndpoint endpoint, Artifact artifact, Func<byte[], PumasOutcome> done, CancellationToken cancellationToken)
    {
        var address = new Uri(endpoint.BaseUri, $"v1/artifacts/{artifact.Id}");
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                using var response = await _http
                    .GetAsync(address, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                    .ConfigureAwait(false);
                if (response.StatusCode == HttpStatusCode.NotFound)
                {
                    return new PumasFailure(FailureKind.Unknown, "artifact_not_found", "Pumas no longer has what it finished.");
                }

                response.EnsureSuccessStatusCode();
                var file = await ReadBoundedAsync(response, artifact.Bytes, cancellationToken).ConfigureAwait(false);
                if (!Convert.ToHexString(SHA256.HashData(file)).Equals(artifact.Sha256, StringComparison.OrdinalIgnoreCase))
                {
                    return new PumasFailure(FailureKind.Unknown, "invalid_result", "What Pumas made arrived damaged.");
                }

                await ForgetAsync(address).ConfigureAwait(false);
                return done(file);
            }
            catch (Exception error) when (error is HttpRequestException or IOException && attempt < FetchAttempts)
            {
                await Task.Delay(TimeSpan.FromSeconds(attempt), cancellationToken).ConfigureAwait(false);
            }
            catch (Exception error) when (error is HttpRequestException or IOException or PumasException)
            {
                return new PumasFailure(FailureKind.Unknown, "connection_lost", "What Pumas finished couldn't be fetched.");
            }
        }
    }

    private async Task ForgetAsync(Uri artifact)
    {
        try
        {
            using var deadline = new CancellationTokenSource(QueryTimeout);
            using var response = await _http.DeleteAsync(artifact, deadline.Token).ConfigureAwait(false);
        }
        catch (Exception error) when (error is HttpRequestException or IOException or OperationCanceledException)
        {
            // Pumas removes old artifacts by itself; this only does it sooner.
        }
    }

    private async Task<byte[]> GetAsync(Uri uri, long limit, CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(QueryTimeout);
        return await GuardAsync(
            async token =>
            {
                using var response = await _http
                    .GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, token)
                    .ConfigureAwait(false);
                if (response.StatusCode == HttpStatusCode.NotFound)
                {
                    throw new PumasException("The program at that address isn't Pumas, or it is a version too old for Pixapillars.");
                }

                if (!response.IsSuccessStatusCode)
                {
                    throw new PumasException($"Pumas answered with HTTP {(int)response.StatusCode}.");
                }

                return await ReadBoundedAsync(response, limit, token).ConfigureAwait(false);
            },
            deadline.Token,
            cancellationToken).ConfigureAwait(false);
    }

    private static async Task<T> GuardAsync<T>(
        Func<CancellationToken, Task<T>> action,
        CancellationToken deadline,
        CancellationToken callerToken)
    {
        try
        {
            return await action(deadline).ConfigureAwait(false);
        }
        catch (OperationCanceledException error) when (!callerToken.IsCancellationRequested)
        {
            throw new PumasException("Pumas took too long to answer.", error);
        }
        catch (Exception error) when (error is HttpRequestException or IOException)
        {
            throw new PumasException("Pumas isn't answering.", error);
        }
    }

    private static async Task<byte[]> ReadBoundedAsync(HttpResponseMessage response, long limit, CancellationToken cancellationToken)
    {
        if (response.Content.Headers.ContentLength is { } length && length > limit)
        {
            throw new PumasException("Pumas sent more data than Pixapillars accepts.");
        }

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var buffer = new MemoryStream((int)Math.Min(response.Content.Headers.ContentLength ?? 0, limit));
        var chunk = new byte[81920];
        int read;
        while ((read = await stream.ReadAsync(chunk, cancellationToken).ConfigureAwait(false)) > 0)
        {
            if (buffer.Length + read > limit)
            {
                throw new PumasException("Pumas sent more data than Pixapillars accepts.");
            }

            buffer.Write(chunk, 0, read);
        }

        return buffer.ToArray();
    }

    private static ByteArrayContent JsonContent(byte[] body)
    {
        var content = new ByteArrayContent(body);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        return content;
    }
}
