namespace Pixapillars.Pumas;

public enum ConnectionState
{
    Searching,
    Connected,
    NotFound,
}

/// <summary>
/// Owns the link to Pumas: finds it, keeps the list of loaded models current
/// and looks for it again after a restart. Events arrive on the context that
/// called <see cref="RunAsync"/>.
/// </summary>
public sealed class PumasConnection : IGenerator, IPictureReader, IDisposable
{
    private static readonly TimeSpan ConnectedInterval = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan SearchInterval = TimeSpan.FromSeconds(5);
    private const int MissesBeforeSearching = 2;
    private readonly PumasClient _client = new();
    private readonly PumasLocator _locator;
    private readonly ModelLoader _loader;
    private TaskCompletionSource _wake = new();
    private (PumasEndpoint?, string) _listedFor;
    private int _misses;
    private long _maxResponseBytes;

    public PumasConnection()
    {
        _locator = new PumasLocator(_client);
        _loader = new ModelLoader(_client);
    }

    public event Action? Changed;

    public ConnectionState State { get; private set; } = ConnectionState.Searching;

    public PumasEndpoint? Endpoint { get; private set; }

    public IReadOnlyList<ServedModel> Models { get; private set; } = [];

    public IReadOnlyList<InstalledModel> Installed { get; private set; } = [];

    /// <summary>Why Pumas can't be used, in words for the user.</summary>
    public string? Problem { get; private set; }

    /// <summary>An address the user typed; null means find Pumas automatically.</summary>
    public string? ChosenAddress { get; private set; }

    public async Task RunAsync(string? chosenAddress, CancellationToken cancellationToken)
    {
        ChosenAddress = chosenAddress;
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                _wake = new TaskCompletionSource();
                await RefreshAsync(cancellationToken);
                var wait = State == ConnectionState.Connected ? ConnectedInterval : SearchInterval;
                await Task.WhenAny(Task.Delay(wait, cancellationToken), _wake.Task);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The app is closing.
        }
    }

    /// <summary>Checks again now, optionally at a different address.</summary>
    public void Retry(string? address)
    {
        ChosenAddress = string.IsNullOrWhiteSpace(address) ? null : address.Trim();
        Endpoint = null;
        Installed = [];
        SetState(ConnectionState.Searching, null, []);
        _wake.TrySetResult();
    }

    public async Task LoadModelAsync(InstalledModel model, IProgress<string> progress, CancellationToken cancellationToken)
    {
        var endpoint = Endpoint ?? throw new PumasException("Pumas isn't connected.");
        await _loader.LoadAsync(endpoint, model, progress, cancellationToken);
        Installed = Installed.Where(item => item.ModelId != model.ModelId).ToArray();
        var served = await _client.GetServedModelsAsync(endpoint, cancellationToken);
        _maxResponseBytes = served.MaxResponseBytes;
        SetState(ConnectionState.Connected, null, served.Models);
    }

    public Task<PumasOutcome> GenerateAsync(ImageRequest request, CancellationToken cancellationToken) =>
        WithEndpoint(endpoint => _client.GenerateAsync(endpoint, request, _maxResponseBytes, cancellationToken));

    public Task<PumasOutcome> GenerateAsync(ShapeRequest request, IProgress<JobProgress> progress, CancellationToken cancellationToken) =>
        WithEndpoint(endpoint => _client.GenerateAsync(endpoint, request, progress, cancellationToken));

    public Task<PumasOutcome> GenerateAsync(VideoRequest request, IProgress<JobProgress> progress, CancellationToken cancellationToken) =>
        WithEndpoint(endpoint => _client.GenerateAsync(endpoint, request, progress, cancellationToken));

    public Task<PumasOutcome> AskAsync(
        ReadingModel model, ReadOnlyMemory<byte> png, IReadOnlyList<ChoiceQuestion> questions, CancellationToken cancellationToken) =>
        WithEndpoint(endpoint => _client.AskAsync(endpoint, model, png, questions, cancellationToken));

    public Task<PumasOutcome> EmbedAsync(ReadingModel model, ReadOnlyMemory<byte> png, CancellationToken cancellationToken) =>
        WithEndpoint(endpoint => _client.EmbedAsync(endpoint, model, png, cancellationToken));

    public Task<PumasOutcome> EmbedAsync(ReadingModel model, string text, CancellationToken cancellationToken) =>
        WithEndpoint(endpoint => _client.EmbedAsync(endpoint, model, text, cancellationToken));

    public void Dispose() => _client.Dispose();

    private Task<PumasOutcome> WithEndpoint(Func<PumasEndpoint, Task<PumasOutcome>> operation) => Endpoint is { } endpoint
        ? operation(endpoint)
        : Task.FromResult<PumasOutcome>(new PumasFailure(FailureKind.Unreachable, "unreachable", "Pumas isn't running."));

    private async Task RefreshAsync(CancellationToken cancellationToken)
    {
        var address = ChosenAddress;
        try
        {
            var endpoint = Endpoint;
            endpoint ??= await _locator.FindAsync(address, cancellationToken);
            if (address != ChosenAddress)
            {
                return;
            }

            if (endpoint is null)
            {
                SetState(ConnectionState.NotFound, "Pumas Library isn't running.", []);
                return;
            }

            var served = await _client.GetServedModelsAsync(endpoint, cancellationToken);
            if (address != ChosenAddress)
            {
                return;
            }

            Endpoint = endpoint;
            _misses = 0;
            _maxResponseBytes = served.MaxResponseBytes;
            SetState(ConnectionState.Connected, null, served.Models);

            // Loading or unloading in Pumas itself changes what is left to load here.
            var key = string.Join('\n', served.Models.Select(model => model.ModelId).Order(StringComparer.Ordinal));
            if (_listedFor != (endpoint, key))
            {
                _listedFor = (endpoint, key);
                await RefreshInstalledAsync(endpoint, cancellationToken);
            }
        }
        catch (PumasException error)
        {
            // One slow answer isn't a lost server, especially while the GPU is busy.
            if (address != ChosenAddress || (Endpoint is not null && ++_misses < MissesBeforeSearching))
            {
                return;
            }

            _misses = 0;
            Endpoint = null;
            SetState(ConnectionState.NotFound, error.Message, []);
        }
    }

    private async Task RefreshInstalledAsync(PumasEndpoint endpoint, CancellationToken cancellationToken)
    {
        try
        {
            var served = Models.Select(model => model.ModelId).ToHashSet(StringComparer.Ordinal);
            var installed = await _loader.ListAsync(endpoint, served, cancellationToken);
            if (Endpoint == endpoint)
            {
                Installed = installed;
                Changed?.Invoke();
            }
        }
        catch (PumasException)
        {
            // Loaded models still work; only the "load a model" list stays empty.
        }
    }

    private void SetState(ConnectionState state, string? problem, IReadOnlyList<ServedModel> models)
    {
        if (State == state && Problem == problem && Models.SequenceEqual(models))
        {
            return;
        }

        (State, Problem, Models) = (state, problem, models);
        Changed?.Invoke();
    }
}
