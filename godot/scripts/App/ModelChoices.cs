using Pixapillars.Pumas;

namespace Pixapillars.App;

/// <summary>
/// Which model does each job, and loading it when it is needed. A model the
/// user chose is kept even while it isn't loaded; without a choice, a loaded
/// model is preferred over one that would have to be loaded.
/// </summary>
public sealed class ModelChoices(Studio studio)
{
    private readonly SemaphoreSlim _oneAtATime = new(1, 1);
    private readonly Dictionary<ModelJob, string> _problems = [];
    private Task _load = Task.CompletedTask;

    /// <summary>What Pumas is doing to load a model, or null.</summary>
    public string? Loading { get; private set; }

    public ModelJob? LoadingFor { get; private set; }

    private PumasConnection Pumas => studio.Pumas;

    /// <summary>Why the last attempt to load a model for this job failed, until the next one.</summary>
    public string? Problem(ModelJob job) => _problems.GetValueOrDefault(job);

    /// <summary>Loaded models that can do the job, each once even when several profiles serve it.</summary>
    public IEnumerable<ServedModel> Served(ModelJob job) => Pumas.Models
        .Where(model => model.Job == job && model.UnavailableReason != PumasContract.TextOnly)
        .GroupBy(model => model.ModelId, StringComparer.Ordinal)
        .Select(same => same.FirstOrDefault(model => model.Available) ?? same.First());

    /// <summary>Installed models that can do the job but aren't loaded.</summary>
    public IEnumerable<InstalledModel> Installed(ModelJob job) =>
        Pumas.Installed.Where(model => model.Job == job && model.Unsuitable is null);

    /// <summary>How many models of the right kind can't do the job because they only read text.</summary>
    public int TextOnly(ModelJob job) =>
        Pumas.Models.Where(model => model.Job == job && model.UnavailableReason == PumasContract.TextOnly).Select(model => model.ModelId)
            .Concat(Pumas.Installed.Where(model => model.Job == job && model.Unsuitable is not null).Select(model => model.ModelId))
            .Distinct(StringComparer.Ordinal)
            .Count();

    /// <summary>The chosen model when it is loaded.</summary>
    public ServedModel? Current(ModelJob job)
    {
        var served = Served(job).ToArray();
        var chosen = studio.Preferences.ModelIdFor(job);
        return served.FirstOrDefault(model => model.ModelId == chosen)
            ?? (Installed(job).Any(model => model.ModelId == chosen)
                ? null
                : served.OrderByDescending(model => model.Available)
                    .ThenByDescending(model => ModelNames.IsPreferred(model.DisplayName))
                    .FirstOrDefault());
    }

    /// <summary>The chosen model when it still has to be loaded.</summary>
    public InstalledModel? ToLoad(ModelJob job)
    {
        if (Current(job) is not null)
        {
            return null;
        }

        var chosen = studio.Preferences.ModelIdFor(job);
        return Installed(job).FirstOrDefault(model => model.ModelId == chosen) ?? Installed(job).FirstOrDefault();
    }

    /// <summary>Why no model can do the job at the moment, or null when one can, perhaps after loading.</summary>
    public string? Missing(ModelJob job) => Pumas.State switch
    {
        ConnectionState.Searching => "Looking for Pumas Library",
        ConnectionState.NotFound => "Pumas Library isn't running",
        _ => Current(job) is { } model
            ? model.Available ? null : $"{model.DisplayName} isn't ready: {model.UnavailableReason}"
            : ToLoad(job) is not null
                ? null
                : job switch
                {
                    ModelJob.Pictures => "Pumas has no model that makes images from text",
                    ModelJob.Shapes => "Pumas has no model that turns images into 3D models",
                    ModelJob.Videos => "Pumas has no model that makes videos",
                    ModelJob.Labels => "Pumas has no decision model that sees images",
                    _ => "Pumas has no embedding model that sees images",
                },
    };

    public void Choose(ServedModel model) =>
        studio.ChangePreferences(preferences => preferences.WithModel(model.Job, model.ModelId));

    /// <summary>Chooses an installed model and loads it, telling the user how that went.</summary>
    public async Task LoadAsync(InstalledModel model)
    {
        studio.ChangePreferences(preferences => preferences.WithModel(model.Job, model.ModelId));
        try
        {
            await EnsureAsync<ServedModel>(model.Job, CancellationToken.None);
            studio.Say($"{model.DisplayName} is loaded.");
        }
        catch (PumasException error)
        {
            studio.Say(error.Message);
        }
        catch (OperationCanceledException)
        {
            // The app is closing.
        }
    }

    /// <summary>Returns the chosen model for a job, loading it first when needed.</summary>
    /// <exception cref="PumasException">No model can do the job, or it couldn't be loaded.</exception>
    public async Task<T> EnsureAsync<T>(ModelJob job, CancellationToken cancellationToken)
        where T : ServedModel
    {
        if (Current(job) is T { Available: true } ready)
        {
            return ready;
        }

        await _oneAtATime.WaitAsync(cancellationToken);
        try
        {
            // Pumas goes on loading when someone stops waiting, so a load may still be under way.
            await Task.WhenAny(_load).WaitAsync(cancellationToken);
            if (Current(job) is null && ToLoad(job) is { } waiting)
            {
                _load = LoadNowAsync(waiting);
                await _load.WaitAsync(cancellationToken);
            }

            return Current(job) is T { Available: true } loaded
                ? loaded
                : throw new PumasException($"{Missing(job) ?? "The model isn't ready yet"}.");
        }
        finally
        {
            _oneAtATime.Release();
        }
    }

    private async Task LoadNowAsync(InstalledModel model)
    {
        _problems.Remove(model.Job);
        Show(model.Job, $"Loading {model.DisplayName}");
        try
        {
            var steps = new Progress<string>(step =>
            {
                if (LoadingFor == model.Job)
                {
                    Show(model.Job, step);
                }
            });
            await Pumas.LoadModelAsync(model, steps, studio.Closing);
        }
        catch (PumasException error)
        {
            _problems[model.Job] = error.Message;
            throw;
        }
        finally
        {
            Show(null, null);
        }
    }

    private void Show(ModelJob? job, string? step)
    {
        (LoadingFor, Loading) = (job, step);
        studio.Announce();
    }
}
