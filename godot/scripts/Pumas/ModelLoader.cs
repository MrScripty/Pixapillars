using System.Text.Json.Nodes;

namespace Pixapillars.Pumas;

/// <summary>
/// Lists installed models that can do one of the app's jobs and loads one when
/// the user asks. Pumas owns the outcome: its refusals are passed on in its own words.
/// </summary>
public sealed class ModelLoader(PumasClient client)
{
    private const string SdProvider = "sd_cpp";
    private const string TorchProvider = "torch";
    private const string TrellisProvider = "trellis_cpp";
    private const string LlamaProvider = "llama_cpp";
    private static readonly Runtime SdCpp = new("sd-cpp", "stable-diffusion.cpp", "sd_serve", "gpu");
    private static readonly Runtime TrellisCpp = new("trellis-cpp", "trellis.cpp", "trellis_serve", "gpu");
    private static readonly Runtime LlamaCpp = new("llama-cpp", "llama.cpp", "llama_cpp_router", "auto");
    private static readonly Runtime Torch = new(null, "PyTorch", "torch_serve", "gpu");
    private static readonly TimeSpan QueryTimeout = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan LoadTimeout = TimeSpan.FromMinutes(15);

    public async Task<IReadOnlyList<InstalledModel>> ListAsync(
        PumasEndpoint endpoint,
        IReadOnlyCollection<string> servedModelIds,
        CancellationToken cancellationToken)
    {
        var catalog = await CatalogAsync(endpoint, cancellationToken).ConfigureAwait(false);
        var found = new List<InstalledModel>();
        foreach (var model in catalog.Where(item => !item.Adapter && !servedModelIds.Contains(item.Id)))
        {
            switch (model.Type)
            {
                case "diffusion" when model.Makes("3d"):
                    if (model.Takes("image") && await CanRunAsync(endpoint, model.Id, TrellisProvider, cancellationToken).ConfigureAwait(false))
                    {
                        found.Add(ToInstalled(ModelJob.Shapes, model, TrellisProvider));
                    }

                    break;
                case "diffusion":
                    if (await DiffusionModelAsync(endpoint, model, cancellationToken).ConfigureAwait(false) is { } known)
                    {
                        found.Add(known);
                    }

                    break;
                case "decision":
                    found.Add(ToReader(ModelJob.Labels, model));
                    break;
                case "embedding":
                    found.Add(ToReader(ModelJob.Search, model));
                    break;
            }
        }

        return found
            .OrderBy(model => model.Unsuitable is not null)
            .ThenByDescending(model => ModelNames.IsPreferred(model.DisplayName))
            .ThenBy(model => model.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    /// <summary>Loads a model, first declaring FLUX.3's companion files if Pumas doesn't have them yet.</summary>
    public async Task LoadAsync(
        PumasEndpoint endpoint,
        InstalledModel model,
        IProgress<string> progress,
        CancellationToken cancellationToken)
    {
        var runtime = RuntimeOf(model.Provider);
        if (runtime.AppId is not null)
        {
            progress.Report($"Checking {runtime.Name}");
            await EnsureRuntimeAsync(endpoint, model, runtime, cancellationToken).ConfigureAwait(false);
        }

        if (model.NeedsFlux3Setup)
        {
            progress.Report("Finding the text encoder and VAE");
            await DeclareFlux3Async(endpoint, model, cancellationToken).ConfigureAwait(false);
        }

        var profile = await EnsureProfileAsync(endpoint, model.Provider, runtime, cancellationToken).ConfigureAwait(false);
        progress.Report($"Loading {model.DisplayName}");
        var request = new JsonObject
        {
            ["request"] = new JsonObject
            {
                ["model_id"] = model.ModelId,
                ["config"] = new JsonObject
                {
                    ["provider"] = model.Provider,
                    ["profile_id"] = profile,
                    ["device_mode"] = runtime.DeviceMode,
                    ["keep_loaded"] = true,
                    ["model_alias"] = Alias(model),
                },
            },
        };
        var result = await client.CallAsync(endpoint, "serve_model", request, LoadTimeout, cancellationToken).ConfigureAwait(false);
        if (!PumasContract.Flag(result, "loaded"))
        {
            throw new PumasException(
                PumasContract.Text(result["load_error"] as JsonObject, "message") ?? "Pumas couldn't load this model.");
        }
    }

    private static bool MakesImages(string recipe) =>
        !recipe.Contains("video", StringComparison.OrdinalIgnoreCase)
        && !recipe.StartsWith("wan", StringComparison.OrdinalIgnoreCase)
        && !recipe.StartsWith("ltx", StringComparison.OrdinalIgnoreCase);

    private static string Alias(InstalledModel model)
    {
        var alias = new string(model.DisplayName.ToLowerInvariant()
            .Select(character => char.IsAsciiLetterOrDigit(character) || character == '.' ? character : '-')
            .ToArray()).Trim('-');
        return alias.Length == 0 ? "model" : alias;
    }

    private static InstalledModel ToInstalled(ModelJob job, CatalogModel model, string provider, bool needsSetup = false) =>
        new(job, model.Id, ModelNames.Friendly(model.Id), provider, model.SizeBytes, needsSetup);

    /// <summary>
    /// Library records of Pumas 0.9.0 call these models text-only even when they
    /// see pictures. llama.cpp needs a projector file for that, so its presence decides.
    /// </summary>
    private static InstalledModel ToReader(ModelJob job, CatalogModel model)
    {
        var sees = FindFile(model.Directory, name => name.StartsWith("mmproj", StringComparison.OrdinalIgnoreCase)
            && name.EndsWith(".gguf", StringComparison.OrdinalIgnoreCase)) is not null;
        return ToInstalled(job, model, LlamaProvider) with { Unsuitable = sees ? null : PumasContract.TextOnly };
    }

    private async Task<InstalledModel?> DiffusionModelAsync(PumasEndpoint endpoint, CatalogModel model, CancellationToken cancellationToken)
    {
        var setUp = await SetUpAsync(endpoint, model.Id, cancellationToken).ConfigureAwait(false);
        if (Flux3File(model) is not null)
        {
            // Someone's complete choice of companion files is kept; a missing or partial one is filled in.
            return ToInstalled(ModelJob.Pictures, model, SdProvider, needsSetup: setUp is null || !setUp.Value.Slots.IsSupersetOf(["llm", "vae"]));
        }

        if (setUp is { } known)
        {
            return ToInstalled(MakesImages(known.Recipe) ? ModelJob.Pictures : ModelJob.Videos, model, SdProvider);
        }

        if (model.Makes("video"))
        {
            return model.Takes("text") && await CanRunAsync(endpoint, model.Id, TorchProvider, cancellationToken).ConfigureAwait(false)
                ? ToInstalled(ModelJob.Videos, model, TorchProvider)
                : null;
        }

        return model.Makes("image") && model.Takes("text") && !model.Takes("image")
            && await CanRunAsync(endpoint, model.Id, TorchProvider, cancellationToken).ConfigureAwait(false)
                ? ToInstalled(ModelJob.Pictures, model, TorchProvider)
                : null;
    }

    private static string? Flux3File(CatalogModel model) =>
        model.Id.Contains("flux-3-image-klein", StringComparison.OrdinalIgnoreCase)
            ? FindFile(model.Directory, name => name.StartsWith("flux-3-image-klein", StringComparison.OrdinalIgnoreCase)
                && name.EndsWith(".gguf", StringComparison.OrdinalIgnoreCase))
            : null;

    private async Task<(string Recipe, HashSet<string> Slots)?> SetUpAsync(
        PumasEndpoint endpoint,
        string modelId,
        CancellationToken cancellationToken)
    {
        var result = await client
            .CallAsync(endpoint, "get_model_components", new JsonObject { ["model_id"] = modelId }, QueryTimeout, cancellationToken)
            .ConfigureAwait(false);
        if (result["components"] is not JsonObject components
            || PumasContract.Text(components, "runtime") != SdCpp.AppId
            || PumasContract.Text(components, "recipe") is not { } recipe)
        {
            return null;
        }

        var slots = (components["slots"] as JsonArray ?? [])
            .OfType<JsonObject>()
            .Select(slot => PumasContract.Text(slot, "slot"))
            .OfType<string>()
            .ToHashSet(StringComparer.Ordinal);
        return (recipe, slots);
    }

    private async Task<bool> CanRunAsync(PumasEndpoint endpoint, string modelId, string provider, CancellationToken cancellationToken)
    {
        var result = await client
            .CallAsync(endpoint, "get_model_run_options", new JsonObject { ["model_id"] = modelId }, QueryTimeout, cancellationToken)
            .ConfigureAwait(false);
        return ((result["options"] as JsonObject)?["providers"] as JsonArray ?? [])
            .OfType<JsonObject>()
            .Any(option => PumasContract.Text(option, "provider") == provider && PumasContract.Flag(option, "runnable"));
    }

    private static Runtime RuntimeOf(string provider) => provider switch
    {
        SdProvider => SdCpp,
        TrellisProvider => TrellisCpp,
        LlamaProvider => LlamaCpp,
        TorchProvider => Torch,
        _ => throw new PumasException($"Pixapillars doesn't know how to load a model with {provider}."),
    };

    /// <summary>Uses the runtime version chosen in Pumas, or picks the newest installed one when none is.</summary>
    private async Task EnsureRuntimeAsync(PumasEndpoint endpoint, InstalledModel model, Runtime runtime, CancellationToken cancellationToken)
    {
        var active = await client
            .CallAsync(endpoint, "get_active_version", new JsonObject { ["app_id"] = runtime.AppId }, QueryTimeout, cancellationToken)
            .ConfigureAwait(false);
        if (!string.IsNullOrEmpty(PumasContract.Text(active, "version")))
        {
            return;
        }

        var installed = await client
            .CallAsync(endpoint, "get_installed_versions", new JsonObject { ["app_id"] = runtime.AppId }, QueryTimeout, cancellationToken)
            .ConfigureAwait(false);
        var newest = PumasContract.Texts(installed["versions"]).OrderDescending(StringComparer.Ordinal).FirstOrDefault()
            ?? throw new PumasException($"{model.DisplayName} runs on {runtime.Name}, which isn't installed. Install it in Pumas, then try again.");
        await client.CallAsync(
            endpoint,
            "switch_version",
            new JsonObject { ["app_id"] = runtime.AppId, ["tag"] = newest },
            QueryTimeout,
            cancellationToken).ConfigureAwait(false);
    }

    private async Task DeclareFlux3Async(PumasEndpoint endpoint, InstalledModel model, CancellationToken cancellationToken)
    {
        var catalog = await CatalogAsync(endpoint, cancellationToken).ConfigureAwait(false);
        var diffusion = catalog.Where(item => item.Id == model.ModelId).Select(Flux3File).FirstOrDefault()
            ?? throw new PumasException("The FLUX.3 model file is missing from the Pumas library.");
        var encoder = FindCompanion(catalog, name => name.StartsWith("Qwen3VL-4B", StringComparison.OrdinalIgnoreCase)
                && name.EndsWith(".gguf", StringComparison.OrdinalIgnoreCase))
            ?? throw new PumasException("FLUX.3 needs the Qwen3-VL 4B text encoder (GGUF). Download it in Pumas, then try again.");
        var vae = FindCompanion(catalog, name => name.Equals("flux2-vae.safetensors", StringComparison.OrdinalIgnoreCase))
            ?? throw new PumasException("FLUX.3 needs the FLUX.2 VAE (flux2-vae.safetensors). Download it in Pumas, then try again.");

        var components = new JsonObject
        {
            ["runtime"] = SdCpp.AppId,
            ["recipe"] = "flux3-klein",
            ["slots"] = new JsonArray(
                new JsonObject { ["slot"] = "diffusion_model", ["file"] = diffusion },
                new JsonObject { ["slot"] = "llm", ["model_id"] = encoder.ModelId, ["file"] = encoder.File },
                new JsonObject { ["slot"] = "vae", ["model_id"] = vae.ModelId, ["file"] = vae.File }),
        };
        await client.CallAsync(
            endpoint,
            "set_model_components",
            new JsonObject { ["model_id"] = model.ModelId, ["components"] = components },
            QueryTimeout,
            cancellationToken).ConfigureAwait(false);
    }

    private async Task<string> EnsureProfileAsync(
        PumasEndpoint endpoint, string provider, Runtime runtime, CancellationToken cancellationToken)
    {
        var result = await client
            .CallAsync(endpoint, "get_runtime_profiles_snapshot", new JsonObject(), QueryTimeout, cancellationToken)
            .ConfigureAwait(false);
        var existing = ((result["snapshot"] as JsonObject)?["profiles"] as JsonArray ?? [])
            .OfType<JsonObject>()
            .Where(profile => PumasContract.Text(profile, "provider") == provider && PumasContract.Flag(profile, "enabled"))
            .Select(profile => PumasContract.Text(profile, "profile_id"))
            .FirstOrDefault(id => id is not null);
        if (existing is not null)
        {
            return existing;
        }

        var created = $"pixapillars-{provider.Replace('_', '-')}";
        var profileInput = new JsonObject
        {
            ["profile_id"] = created,
            ["provider"] = provider,
            ["provider_mode"] = runtime.Mode,
            ["management_mode"] = "managed",
            ["name"] = "Pixapillars",
            ["device"] = new JsonObject { ["mode"] = runtime.DeviceMode },
        };
        if (provider == SdProvider)
        {
            profileInput["options"] = new JsonObject { ["attention"] = "flash" };
        }

        await client.CallAsync(
            endpoint,
            "upsert_runtime_profile",
            new JsonObject { ["profile"] = profileInput },
            QueryTimeout,
            cancellationToken).ConfigureAwait(false);
        return created;
    }

    private async Task<IReadOnlyList<CatalogModel>> CatalogAsync(PumasEndpoint endpoint, CancellationToken cancellationToken)
    {
        var result = await client
            .CallAsync(endpoint, "get_models", new JsonObject(), QueryTimeout, cancellationToken)
            .ConfigureAwait(false);
        return (result["models"] as JsonObject ?? [])
            .Select(entry => entry.Value)
            .OfType<JsonObject>()
            .Where(model => PumasContract.Text(model["artifact"] as JsonObject, "state") == "complete")
            .Select(model => new CatalogModel(
                PumasContract.Text(model, "id") ?? string.Empty,
                PumasContract.Text(model, "modelType") ?? string.Empty,
                PumasContract.Text(model, "modelDir") ?? string.Empty,
                (long)(PumasContract.Number(model, "sizeBytes") ?? 0),
                PumasContract.Flag(model, "adapter"),
                PumasContract.Texts(model["inputModalities"]).ToHashSet(StringComparer.Ordinal),
                PumasContract.Texts(model["outputModalities"]).ToHashSet(StringComparer.Ordinal)))
            .Where(model => model.Id.Length > 0)
            .ToArray();
    }

    private static (string ModelId, string File)? FindCompanion(IEnumerable<CatalogModel> catalog, Func<string, bool> matches)
    {
        foreach (var model in catalog)
        {
            if (FindFile(model.Directory, matches) is { } file)
            {
                return (model.Id, file);
            }
        }

        return null;
    }

    /// <summary>Finds a file under a model's folder and returns its path relative to that folder.</summary>
    private static string? FindFile(string directory, Func<string, bool> matches)
    {
        if (!Directory.Exists(directory))
        {
            return null;
        }

        var options = new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 4, IgnoreInaccessible = true };
        return Directory.EnumerateFiles(directory, "*", options)
            .Where(path => matches(Path.GetFileName(path)))
            .Order(StringComparer.Ordinal)
            .Select(path => Path.GetRelativePath(directory, path).Replace('\\', '/'))
            .FirstOrDefault();
    }

    /// <summary>
    /// How Pumas runs one kind of model. llama.cpp serves several models from
    /// one process and refuses a device chosen per model, so Pumas places those.
    /// </summary>
    private sealed record Runtime(string? AppId, string Name, string Mode, string DeviceMode);

    private sealed record CatalogModel(
        string Id,
        string Type,
        string Directory,
        long SizeBytes,
        bool Adapter,
        IReadOnlySet<string> Inputs,
        IReadOnlySet<string> Outputs)
    {
        public bool Makes(string modality) => Outputs.Contains(modality);

        public bool Takes(string modality) => Inputs.Contains(modality);
    }
}
