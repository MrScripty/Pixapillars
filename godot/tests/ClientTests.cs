using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Pixapillars.Pumas;

namespace Pixapillars.Tests;

public static class ClientTests
{
    public static IEnumerable<(string, Func<Task>)> All =>
    [
        ("a generation makes one request and returns the image", Generates),
        ("stopping closes the connection", StopDisconnects),
        ("a connection lost mid-image is an unknown outcome", LostConnection),
        ("nothing listening means nothing was started", Unreachable),
        ("oversized answers are refused", Oversized),
        ("the backend is found, checked and its models listed", Connects),
        ("the backend is found when Pumas can't list its libraries", FindsWithoutList),
        ("FLUX.3 is set up and loaded in one step", LoadsFlux3),
        ("a 3D model is followed, fetched, checked and cleared away", MakesShape),
        ("a damaged or lost 3D model is a failure", LosesShape),
        ("installed models are offered for the jobs they can do", ListsJobs),
    ];

    private static async Task Generates()
    {
        using var server = new FakePumas();
        server.OnGenerate = (context, body) => FakePumas.Reply(context, 200, FakePumas.ImageResult(body));
        using var client = new PumasClient();
        var outcome = await client.GenerateAsync(server.Endpoint, Samples.Request, 1 << 20, default);
        Check.True(outcome is PictureResult { Width: 1024, Height: 768, Seed: 7 }, $"outcome {outcome}");
        Check.Equal(1, server.Generations, "requests");
    }

    private static async Task StopDisconnects()
    {
        using var server = new FakePumas();
        var arrived = new TaskCompletionSource();
        var gone = new TaskCompletionSource();
        server.OnGenerate = async (context, _) =>
        {
            arrived.SetResult();
            try
            {
                // Writing to a closed connection fails, which is how a server notices.
                context.Response.SendChunked = true;
                while (true)
                {
                    await context.Response.OutputStream.WriteAsync(" "u8.ToArray());
                    await context.Response.OutputStream.FlushAsync();
                    await Task.Delay(20);
                }
            }
            catch (Exception error) when (error is HttpListenerException or IOException or ObjectDisposedException)
            {
                gone.SetResult();
            }
        };
        using var client = new PumasClient();
        using var stop = new CancellationTokenSource();
        var generation = client.GenerateAsync(server.Endpoint, Samples.Request, 1 << 20, stop.Token);
        await arrived.Task;
        stop.Cancel();
        await Check.Throws<OperationCanceledException>(() => generation, "cancelled");
        await gone.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }

    private static async Task LostConnection()
    {
        using var server = new FakePumas();
        server.OnGenerate = (context, _) =>
        {
            context.Response.Abort();
            return Task.CompletedTask;
        };
        using var client = new PumasClient();
        var outcome = await client.GenerateAsync(server.Endpoint, Samples.Request, 1 << 20, default);
        Check.True(outcome is PumasFailure { Kind: FailureKind.Unknown, IsTemporary: false }, $"outcome {outcome}");
        Check.Equal(1, server.Generations, "never sent again");
    }

    private static async Task Unreachable()
    {
        PumasEndpoint endpoint;
        using (var server = new FakePumas())
        {
            endpoint = server.Endpoint;
        }

        using var client = new PumasClient();
        var outcome = await client.GenerateAsync(endpoint, Samples.Request, 1 << 20, default);
        Check.True(outcome is PumasFailure { Kind: FailureKind.Unreachable, IsTemporary: true }, $"outcome {outcome}");
    }

    private static async Task Oversized()
    {
        using var server = new FakePumas();
        server.OnGenerate = (context, _) => FakePumas.Reply(context, 200, new string(' ', 5000));
        using var client = new PumasClient();
        var outcome = await client.GenerateAsync(server.Endpoint, Samples.Request, 1000, default);
        Check.True(outcome is PumasFailure { Kind: FailureKind.Unknown, Code: "response_limit" }, $"outcome {outcome}");
    }

    private static async Task FindsWithoutList()
    {
        // A shell script plays Pumas's command.
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        using var server = new FakePumas();
        var folder = Samples.TemporaryDirectory();
        try
        {
            // The chosen library has a space in its path, and only that one is running.
            var library = Directory.CreateDirectory(Path.Combine(folder, "my library")).FullName;
            await File.WriteAllTextAsync(Path.Combine(folder, "launcher-root.json"), new JsonObject { ["launcherRoot"] = library }.ToJsonString());
            var command = Path.Combine(folder, "pumas-rpc");
            await File.WriteAllTextAsync(command, $$"""
                #!/bin/sh
                if [ "$1" = --describe-local-http ] && [ "$3" = "{{library}}" ]; then
                    echo '{"advertisement_schema_version":1,"endpoint":"{{server.Address.TrimEnd('/')}}"}'
                    exit 0
                fi
                echo '{"registry_state":"unavailable","libraries":[]}'
                exit 1
                """);
            File.SetUnixFileMode(command, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            using var client = new PumasClient();
            var found = await new PumasLocator(client, command, folder).FindAsync(null, default);
            Check.Equal(new Uri(server.Address), found?.BaseUri, "address");

            File.Delete(Path.Combine(folder, "launcher-root.json"));
            Check.True(await new PumasLocator(client, command, folder).FindAsync(null, default) is null, "nothing is running");
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private static async Task Connects()
    {
        using var server = new FakePumas();
        using var connection = new PumasConnection();
        var connected = new TaskCompletionSource();
        connection.Changed += () =>
        {
            if (connection.State == ConnectionState.Connected)
            {
                connected.TrySetResult();
            }
        };
        using var stop = new CancellationTokenSource();
        var running = connection.RunAsync(server.Address, stop.Token);
        await connected.Task;
        Check.Equal("0.9.0", connection.Endpoint!.Version, "version");
        Check.Equal("FLUX.3 Image Klein", connection.Models.Single().DisplayName, "model");
        stop.Cancel();
        await running;
    }

    private static async Task LoadsFlux3()
    {
        var library = Samples.TemporaryDirectory();
        try
        {
            string Folder(string name, string file)
            {
                var folder = Path.Combine(library, name);
                Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(folder, file))!);
                File.WriteAllText(Path.Combine(folder, file), string.Empty);
                return folder;
            }

            JsonObject Model(string id, string type, string folder) => new()
            {
                ["id"] = id,
                ["modelType"] = type,
                ["modelDir"] = folder,
                ["adapter"] = false,
                ["sizeBytes"] = 1,
                ["artifact"] = new JsonObject { ["state"] = "complete" },
                ["inputModalities"] = new JsonArray(),
                ["outputModalities"] = new JsonArray(),
            };
            var flux = Model("diffusion/flux/x--flux-3-image-klein-gguf__files_1", "diffusion", Folder("flux", "flux-3-image-klein-Q8_0.gguf"));
            var encoder = Model("vlm/qwen", "vlm", Folder("qwen", "Qwen3VL-4B-Instruct-Q8_0.gguf"));
            var vae = Model("diffusion/flux2", "diffusion", Folder("vae", "split_files/vae/flux2-vae.safetensors"));

            using var server = new FakePumas();
            var calls = new Dictionary<string, JsonNode>();
            server.OnCall = (method, parameters) =>
            {
                calls[method] = parameters;
                return method switch
                {
                    "get_models" => new JsonObject
                    {
                        ["success"] = true,
                        ["models"] = new JsonObject { ["1"] = flux.DeepClone(), ["2"] = encoder.DeepClone(), ["3"] = vae.DeepClone() },
                    },
                    "get_model_components" => new JsonObject { ["success"] = true },
                    "get_active_version" => new JsonObject { ["success"] = true, ["version"] = string.Empty },
                    "get_installed_versions" => new JsonObject { ["success"] = true, ["versions"] = new JsonArray("master-2", "master-1") },
                    "get_runtime_profiles_snapshot" => new JsonObject { ["success"] = true, ["snapshot"] = new JsonObject { ["profiles"] = new JsonArray() } },
                    "serve_model" => new JsonObject { ["success"] = true, ["loaded"] = true },
                    _ => new JsonObject { ["success"] = true },
                };
            };
            using var client = new PumasClient();
            var loader = new ModelLoader(client);
            var installed = (await loader.ListAsync(server.Endpoint, [], default)).Where(model => model.Job == ModelJob.Pictures).ToArray();
            Check.Equal(1, installed.Length, "only FLUX.3 can be loaded, not its VAE");
            await loader.LoadAsync(server.Endpoint, installed[0], new Progress<string>(), default);
            Check.Equal("master-2", (string?)calls["switch_version"]["tag"], "runtime activated");
            Check.Equal("sd_cpp", (string?)calls["upsert_runtime_profile"]["profile"]!["provider"], "profile created");
            var slots = calls["set_model_components"]["components"]!["slots"]!.AsArray();
            Check.Equal("vlm/qwen", (string?)slots[1]!["model_id"], "encoder");
            Check.Equal("split_files/vae/flux2-vae.safetensors", (string?)slots[2]!["file"], "vae path");
            Check.Equal("flux.3-image-klein", (string?)calls["serve_model"]["request"]!["config"]!["model_alias"], "alias");

            foreach (var (declared, needsSetup) in new[] { ("""[{"slot":"diffusion_model"}]""", true), ("""[{"slot":"llm"},{"slot":"vae"}]""", false) })
            {
                server.OnCall = (method, _) => method == "get_models"
                    ? new JsonObject { ["success"] = true, ["models"] = new JsonObject { ["1"] = flux.DeepClone() } }
                    : new JsonObject
                    {
                        ["success"] = true,
                        ["components"] = new JsonObject { ["runtime"] = "sd-cpp", ["recipe"] = "flux3-klein", ["slots"] = JsonNode.Parse(declared) },
                    };
                Check.Equal(needsSetup, (await loader.ListAsync(server.Endpoint, [], default)).Single().NeedsFlux3Setup, $"setup for {declared}");
            }

            server.OnCall = (method, _) => method == "serve_model"
                ? new JsonObject { ["success"] = true, ["loaded"] = false, ["load_error"] = new JsonObject { ["message"] = "not enough GPU memory" } }
                : new JsonObject { ["success"] = true, ["version"] = "v", ["snapshot"] = new JsonObject() };
            var refused = await Check.Throws<PumasException>(
                () => loader.LoadAsync(server.Endpoint, installed[0] with { NeedsFlux3Setup = false }, new Progress<string>(), default), "load refused");
            Check.Equal("not enough GPU memory", refused.Message, "Pumas's own reason");
        }
        finally
        {
            Directory.Delete(library, recursive: true);
        }
    }

    private static async Task MakesShape()
    {
        using var server = new FakePumas();
        var glb = Samples.Glb();
        server.Artifact = glb;
        server.OnGenerate = (context, body) => FakePumas.Stream(context, FakePumas.ShapeEvents(body, glb));
        using var client = new PumasClient();
        var steps = new Steps();
        var outcome = await client.GenerateAsync(
            server.Endpoint, new ShapeRequest("s1", Samples.Trellis, Samples.Png(8, 8), 7, 512, null, null, null), steps, default);
        Check.True(outcome is ShapeResult { Vertices: 3, Faces: 1, Seed: 7 } shape && shape.Glb.SequenceEqual(glb), $"outcome {outcome}");
        Check.Equal("preprocess 1/6,write 7/7", string.Join(',', steps.Seen), "progress");
        Check.True(server.Artifact is null, "Pumas's copy is removed");
        Check.Equal(1, server.Generations, "requests");
    }

    private static async Task LosesShape()
    {
        using var server = new FakePumas();
        var glb = Samples.Glb();
        using var client = new PumasClient();
        var request = new ShapeRequest("s1", Samples.Trellis, Samples.Png(8, 8), 7, 512, null, null, null);

        server.OnGenerate = (context, body) => FakePumas.Stream(context, FakePumas.ShapeEvents(body, glb));
        server.Artifact = [.. glb[..^1], (byte)(glb[^1] + 1)];
        Check.True(await client.GenerateAsync(server.Endpoint, request, new Steps(), default) is PumasFailure { Code: "invalid_result" }, "damaged");
        Check.True(server.Artifact is not null, "a copy that failed the check is left in Pumas");

        server.Artifact = null;
        Check.True(await client.GenerateAsync(server.Endpoint, request, new Steps(), default) is PumasFailure { Code: "artifact_not_found" }, "gone");

        server.OnGenerate = (context, body) => FakePumas.Stream(context, FakePumas.ShapeEvents(body, glb).Split("event: completed")[0]);
        Check.True(
            await client.GenerateAsync(server.Endpoint, request, new Steps(), default) is PumasFailure { Kind: FailureKind.Unknown, Code: "connection_lost" },
            "the stream ended early");

        server.OnGenerate = (context, _) => FakePumas.Stream(context, "data: " + new string('x', 300_000));
        Check.True(
            await client.GenerateAsync(server.Endpoint, request, new Steps(), default) is PumasFailure { Code: "response_limit" }, "an endless event");
    }

    private static async Task ListsJobs()
    {
        var library = Samples.TemporaryDirectory();
        try
        {
            JsonObject Model(string id, string type, string input, string output, params string[] files)
            {
                var folder = Path.Combine(library, id.Replace('/', '-'));
                Directory.CreateDirectory(folder);
                foreach (var file in files)
                {
                    File.WriteAllText(Path.Combine(folder, file), string.Empty);
                }

                return new JsonObject
                {
                    ["id"] = id,
                    ["modelType"] = type,
                    ["modelDir"] = folder,
                    ["sizeBytes"] = 1000,
                    ["artifact"] = new JsonObject { ["state"] = "complete" },
                    ["inputModalities"] = new JsonArray(input),
                    ["outputModalities"] = new JsonArray(output),
                };
            }

            var models = new JsonObject
            {
                ["1"] = Model("llm/x--laya-gguf", "decision", "text", "decision", "laya.gguf"),
                ["2"] = Model("vlm/x--d1-2b-gguf", "decision", "text", "decision", "d1.gguf", "mmproj-d1.gguf"),
                ["3"] = Model("embedding/x--embeddinggemma-2-gguf", "embedding", "text", "embedding", "e.gguf", "mmproj-Q8_0.gguf"),
                ["4"] = Model("diffusion/x--trellis2-gguf", "diffusion", "image", "3d", "t.gguf"),
            };
            using var server = new FakePumas();
            var calls = new Dictionary<string, JsonNode>();
            server.OnCall = (method, parameters) =>
            {
                calls[method] = parameters;
                return method switch
                {
                    "get_models" => new JsonObject { ["success"] = true, ["models"] = models.DeepClone() },
                    "get_model_run_options" => new JsonObject
                    {
                        ["success"] = true,
                        ["options"] = JsonNode.Parse("""{"providers":[{"provider":"trellis_cpp","runnable":true}]}"""),
                    },
                    "get_active_version" => new JsonObject { ["success"] = true, ["version"] = "v1" },
                    "get_runtime_profiles_snapshot" => new JsonObject { ["success"] = true, ["snapshot"] = new JsonObject() },
                    "serve_model" => new JsonObject { ["success"] = true, ["loaded"] = true },
                    _ => new JsonObject { ["success"] = true },
                };
            };
            using var client = new PumasClient();
            var loader = new ModelLoader(client);
            var installed = await loader.ListAsync(server.Endpoint, [], default);
            Check.Equal(
                "Labels d1 2B,Search EmbeddingGemma 2,Shapes TRELLIS.2,Labels Laya (no pictures)",
                string.Join(',', installed.Select(model => $"{model.Job} {model.DisplayName}{(model.Unsuitable is null ? string.Empty : " (no pictures)")}")),
                "jobs, preferred models first");
            await loader.LoadAsync(server.Endpoint, installed[0], new Progress<string>(), default);
            Check.Equal("llama-cpp", (string?)calls["get_active_version"]["app_id"], "runtime");
            Check.Equal("auto", (string?)calls["serve_model"]["request"]!["config"]!["device_mode"], "llama.cpp places its models itself");
            Check.Equal("llama_cpp_router", (string?)calls["upsert_runtime_profile"]["profile"]!["provider_mode"], "profile");
        }
        finally
        {
            Directory.Delete(library, recursive: true);
        }
    }

    private sealed class Steps : IProgress<JobProgress>
    {
        public List<string> Seen { get; } = [];

        public void Report(JobProgress value) => Seen.Add($"{value.Phase} {value.Step}/{value.TotalSteps}");
    }
}

/// <summary>A local HTTP server that speaks the parts of Pumas the app uses.</summary>
public sealed class FakePumas : IDisposable
{
    private readonly HttpListener _listener = new();
    private int _generations;

    public FakePumas()
    {
        using (var probe = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0))
        {
            probe.Start();
            Address = $"http://127.0.0.1:{((IPEndPoint)probe.LocalEndpoint).Port}/";
        }

        _listener.Prefixes.Add(Address);
        _listener.Start();
        _ = ServeAsync();
    }

    public string Address { get; }

    public PumasEndpoint Endpoint => new(new Uri(Address), "0.9.0", "/library", "g1");

    public int Generations => _generations;

    public Func<HttpListenerContext, JsonNode, Task> OnGenerate { get; set; } = (context, _) => Reply(context, 500, "{}");

    public Func<string, JsonNode, JsonObject> OnCall { get; set; } =
        (_, _) => new JsonObject { ["success"] = true, ["models"] = new JsonObject() };

    public static string ImageResult(JsonNode request)
    {
        var options = request["options"]!;
        var png = Convert.ToBase64String(Samples.Png((int)options["width"]!, (int)options["height"]!));
        return $$$"""{"contract_version":1,"request_id":"{{{request["request_id"]}}}","result":{"kind":"image","png_base64":"{{{png}}}","seed":{{{options["seed"]}}}}}""";
    }

    /// <summary>What Pumas holds ready to fetch; null once it was deleted.</summary>
    public byte[]? Artifact { get; set; }

    public static string ShapeEvents(JsonNode request, byte[] glb)
    {
        var sha256 = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(glb)).ToLowerInvariant();
        return $$$"""
            event: started
            data: {"kind":"started","request_id":"{{{request["request_id"]}}}"}

            event: progress
            data: {"kind":"progress","phase":"preprocess","step":1,"total_steps":6}

            event: progress
            data: {"kind":"progress","phase":"write","step":7,"total_steps":7}

            event: completed
            data: {"kind":"completed","request_id":"{{{request["request_id"]}}}","result":{"kind":"mesh","artifact":{"id":"abc123","media_type":"model/gltf-binary","bytes":{{{glb.Length}}},"sha256":"{{{sha256}}}"},"vertices":3,"faces":1,"seed":{{{request["options"]!["seed"]}}}}}


            """;
    }

    public static async Task Stream(HttpListenerContext context, string events)
    {
        context.Response.ContentType = "text/event-stream";
        context.Response.SendChunked = true;

        // In small pieces, because events rarely arrive whole.
        foreach (var piece in Encoding.UTF8.GetBytes(events).Chunk(events.Length > 100_000 ? 16_384 : 37))
        {
            await context.Response.OutputStream.WriteAsync(piece);
        }

        context.Response.Close();
    }

    public static async Task Reply(HttpListenerContext context, int status, string body)
    {
        context.Response.StatusCode = status;
        context.Response.ContentType = "application/json";
        var bytes = Encoding.UTF8.GetBytes(body);
        context.Response.ContentLength64 = bytes.Length;
        await context.Response.OutputStream.WriteAsync(bytes);
        context.Response.Close();
    }

    public void Dispose() => _listener.Close();

    private async Task ServeAsync()
    {
        try
        {
            while (_listener.IsListening)
            {
                var context = await _listener.GetContextAsync();
                _ = HandleAsync(context);
            }
        }
        catch (Exception error) when (error is HttpListenerException or ObjectDisposedException)
        {
            // Disposed.
        }
    }

    private async Task HandleAsync(HttpListenerContext context)
    {
        try
        {
            using var reader = new StreamReader(context.Request.InputStream);
            var text = await reader.ReadToEndAsync();
            switch (context.Request.Url!.AbsolutePath)
            {
                case "/.well-known/pumas":
                    await Reply(context, 200, $$"""{"advertisement_schema_version":1,"service_generation":"g1","instance":{"pumas_version":"0.9.0","library_root":"/library"},"endpoint":"{{Address.TrimEnd('/')}}"}""");
                    break;
                case "/v1/served-models":
                    await Reply(context, 200, Encoding.UTF8.GetString(Samples.ServedModels));
                    break;
                case "/v1/model-operations":
                    Interlocked.Increment(ref _generations);
                    await OnGenerate(context, JsonNode.Parse(text)!);
                    break;
                case "/rpc":
                    var call = JsonNode.Parse(text)!;
                    var result = OnCall((string)call["method"]!, call["params"]!.DeepClone());
                    await Reply(context, 200, new JsonObject { ["jsonrpc"] = "2.0", ["id"] = 1, ["result"] = result }.ToJsonString());
                    break;
                case "/v1/artifacts/abc123" when Artifact is { } artifact:
                    if (context.Request.HttpMethod == "DELETE")
                    {
                        Artifact = null;
                        context.Response.StatusCode = 204;
                    }
                    else
                    {
                        await context.Response.OutputStream.WriteAsync(artifact);
                    }

                    context.Response.Close();
                    break;
                default:
                    await Reply(context, 404, "{}");
                    break;
            }
        }
        catch (Exception error) when (error is HttpListenerException or IOException or ObjectDisposedException)
        {
            // The client left.
        }
    }
}
