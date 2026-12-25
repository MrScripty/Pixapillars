using Pixapillars.Library;
using Pixapillars.Pumas;
using Pixapillars.Reading;

namespace Pixapillars.App;

/// <summary>What the wall is ordered by: words, or a picture to find more like.</summary>
public sealed record WallSearch(string Words, string? LikeId)
{
    /// <summary>Null until the model has turned the words or the picture into a vector.</summary>
    public float[]? Vector { get; init; }
}

/// <summary>How far reading pictures has come.</summary>
public sealed record ReadingState(ModelJob Job, int Done, int Total, string? WaitingFor);

/// <summary>
/// Decides which of the open pictures are shown and in which order, and
/// has models read the pictures for that: labels to filter by, vectors to
/// search with. Runs on the main thread like <see cref="Studio"/>, which owns it.
/// </summary>
public sealed class Sorting(Studio studio, VectorStore store) : IReadingSink
{
    private const ulong ShowEveryMilliseconds = 400;
    private readonly LinkedList<Item> _queue = new();
    private readonly HashSet<Item> _queued = [];
    private readonly Dictionary<string, string> _labels = new(StringComparer.Ordinal);
    private Dictionary<string, float[]> _vectors = new(StringComparer.Ordinal);
    private (string? Model, HashSet<string> Walls) _vectorsOf = (null, []);
    private CancellationTokenSource? _stop;
    private Task _reading = Task.CompletedTask;
    private Item? _current;
    private string? _waitingFor;
    private int _done;
    private int _skipped;
    private bool _isReading;
    private bool _stale;
    private ulong _shownAt;
    private IPictureSet? _set;

    /// <summary>The pictures to show, in the wall's order: the last one is the first one seen.</summary>
    public IReadOnlyList<GalleryImage> Shown { get; private set; } = [];

    /// <summary>Goes up whenever the user asks to see something else, so views can start at the top.</summary>
    public int View { get; private set; }

    public bool FavoritesOnly { get; private set; }

    public bool ShapesOnly { get; private set; }

    /// <summary>The chosen label for each question that filters the wall.</summary>
    public IReadOnlyDictionary<string, string> Labels => _labels;

    public WallSearch? Search { get; private set; }

    /// <summary>What models are reading now, or null.</summary>
    public ReadingState? Reading => _isReading && (_current ?? _queue.First?.Value) is { } item
        ? new ReadingState(item.Job, _done, _done + _queue.Count + (_current is null ? 0 : 1), _waitingFor)
        : null;

    /// <summary>Why reading ended early, until it is started again.</summary>
    public string? Problem { get; private set; }

    public bool IsFiltered => FavoritesOnly || ShapesOnly || _labels.Count > 0 || Search is not null;

    /// <summary>The questions that can be asked, each under the key its answers are kept under.</summary>
    public IReadOnlyList<(string Key, ChoiceQuestion Question)> Questions => studio.Preferences.Questions
        .Select(question => question.Parse())
        .OfType<ChoiceQuestion>()
        .Select(question => (LabelQuestion.KeyOf(question), question))
        .DistinctBy(item => item.Item1)
        .ToArray();

    public void ShowFavorites(bool only)
    {
        FavoritesOnly = only;
        ShowView();
    }

    public void ShowShapes(bool only)
    {
        ShapesOnly = only;
        ShowView();
    }

    /// <summary>Shows only pictures with this answer; choosing it again shows all.</summary>
    public void ToggleLabel(string question, string label)
    {
        if (_labels.TryGetValue(question, out var chosen) && chosen == label)
        {
            _labels.Remove(question);
        }
        else
        {
            _labels[question] = label;
        }

        ShowView();
    }

    public void ShowAll()
    {
        Forget();
        ShowView();
    }

    /// <summary>Works out what to show. Called whenever something else is opened or its pictures change.</summary>
    public void Rearrange()
    {
        if (_set != studio.Open)
        {
            _set = studio.Open;
            Forget();
        }

        // An answer to a question that no longer exists can't be switched off, so it doesn't filter.
        var keys = Questions.Select(item => item.Key).ToHashSet(StringComparer.Ordinal);
        foreach (var gone in _labels.Keys.Where(key => !keys.Contains(key)).ToArray())
        {
            _labels.Remove(gone);
        }

        var shown = (_set?.Images ?? []).Where(image =>
            (!FavoritesOnly || image.Favorite)
            && (!ShapesOnly || image.Shape is not null)
            && _labels.All(chosen => image.Answer(chosen.Key)?.Label == chosen.Value));
        Shown = Search?.Vector is { } vector
            ? shown.Where(image => _vectors.ContainsKey(image.Id))
                .OrderBy(image => Vectors.Similarity(vector, _vectors[image.Id]))
                .ToArray()
            : shown.ToArray();
        (_stale, _shownAt) = (false, Godot.Time.GetTicksMsec());
    }

    /// <summary>Drops the search, whose vectors only fit the model they came from.</summary>
    public void ForgetSearch() => Search = null;

    /// <summary>Labels every open picture that lacks an answer, or all of them again.</summary>
    public void LabelAll(bool again)
    {
        if (studio.Open is { } set)
        {
            foreach (var image in set.Images.Reverse().Where(image => again || LacksAnswer(image)))
            {
                Enqueue(new Item(image.Wall, image.Id, ModelJob.Labels, again));
            }

            Problem = null;
            Read();
        }
    }

    public bool LacksAnswer(GalleryImage image) => Questions.Any(item => image.Answer(item.Key) is null);

    /// <summary>A new picture joined a wall.</summary>
    public void Added(GalleryImage image)
    {
        if (studio.Preferences.LabelsNewPictures && Questions.Count > 0)
        {
            Enqueue(new Item(image.Wall, image.Id, ModelJob.Labels, false));
        }

        if (studio.Preferences.IndexesNewPictures || (Search is not null && _set?.Find(image.Id) is not null))
        {
            Enqueue(new Item(image.Wall, image.Id, ModelJob.Search, false));
        }

        // A problem that ended reading would end it again, so new pictures don't restart it by themselves.
        if (Problem is null)
        {
            Read();
        }
    }

    public Task SearchAsync(string words) => string.IsNullOrWhiteSpace(words)
        ? ClearSearchAsync()
        : SearchAsync(
            new WallSearch(words.Trim(), null),
            model => studio.Pumas.EmbedAsync(model, Vectors.SearchText(model.ModelId, words.Trim()), studio.Closing));

    /// <summary>Orders the open pictures by how much each resembles this one.</summary>
    public Task SearchLikeAsync(GalleryImage image) => SearchAsync(
        new WallSearch($"Similar to image {image.Number}", image.Id),
        async model => _vectors.TryGetValue(image.Id, out var known)
            ? new VectorResult(known)
            : await Pictures.ReadAsync(studio.Store.ImagePath(image.Wall, image), Pictures.ReadingEdge, model.Limits, studio.Closing) is { } png
                ? await studio.Pumas.EmbedAsync(model, png, studio.Closing)
                : throw new PumasException("The image is gone."));

    public void StopReading()
    {
        _queue.Clear();
        _queued.Clear();
        _stop?.Cancel();
        studio.Announce();
    }

    /// <summary>Runs once per frame: shows newly read pictures, at most a few times a second.</summary>
    public void Advance()
    {
        if (_stale && Godot.Time.GetTicksMsec() - _shownAt > ShowEveryMilliseconds)
        {
            studio.AnnounceWall();
        }
    }

    public Task CloseAsync()
    {
        StopReading();
        return _reading;
    }

    async Task<ReadingJob?> IReadingSink.NextAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            _current = null;
            if (_queue.First is not { Value: var item })
            {
                return null;
            }

            _queue.RemoveFirst();
            _queued.Remove(item);
            _current = item;
            var model = await studio.Models.EnsureAsync<ReadingModel>(item.Job, cancellationToken);
            if (item.Wall.Find(item.PictureId) is not { } image)
            {
                continue;
            }

            if (item.Job == ModelJob.Search)
            {
                if (!Holds(item.Wall, model) || !_vectors.ContainsKey(image.Id))
                {
                    return new ReadingJob(item.Wall.Id, image.Id, model, null);
                }

                continue;
            }

            var questions = Questions
                .Where(question => item.Again || image.Answer(question.Key) is null)
                .Select(question => question.Question)
                .ToArray();
            if (questions.Length > 0)
            {
                return new ReadingJob(item.Wall.Id, image.Id, model, questions);
            }
        }
    }

    Task<byte[]?> IReadingSink.ReadPictureAsync(ReadingJob job, CancellationToken cancellationToken) =>
        _current?.Wall is { } wall && wall.Find(job.PictureId) is { } image
            ? Pictures.ReadAsync(studio.Store.ImagePath(wall, image), Pictures.ReadingEdge, job.Model.Limits, cancellationToken)
            : Task.FromResult<byte[]?>(null);

    async Task IReadingSink.SaveAsync(ReadingJob job, PumasOutcome result, CancellationToken cancellationToken)
    {
        var wall = _current!.Wall;
        switch (result)
        {
            case AnswersResult { Answers: var answers }:
                var labels = job.Questions!
                    .Select((question, index) => new PictureLabel(
                        LabelQuestion.KeyOf(question), answers[index].Label, Math.Round(answers[index].Confidence, 4)))
                    .ToArray();
                await studio.Store.SetLabelsAsync(wall, job.PictureId, labels, cancellationToken);
                wall.Change(job.PictureId, image => image.With(labels));
                break;
            case VectorResult { Vector: var vector }:
                var normalized = Vectors.Normalize(vector);
                await store.AddAsync(wall.Id, job.Model.ModelId, job.PictureId, normalized, cancellationToken);
                if (Holds(wall, job.Model))
                {
                    _vectors[job.PictureId] = normalized;
                }

                break;
        }

        _done++;
        _waitingFor = null;
        _stale = true;
    }

    void IReadingSink.Skipped(ReadingJob job, string problem) => (_done, _skipped) = (_done + 1, _skipped + 1);

    void IReadingSink.Waiting(PumasFailure failure, TimeSpan delay)
    {
        _waitingFor = failure.Kind == FailureKind.Unreachable ? "Pumas isn't answering" : "Pumas is busy";
        studio.Announce();
    }

    private Task ClearSearchAsync()
    {
        if (Search is not null)
        {
            Search = null;
            ShowView();
        }

        return Task.CompletedTask;
    }

    private async Task SearchAsync(WallSearch search, Func<ReadingModel, Task<PumasOutcome>> embed)
    {
        if (studio.Open is not { } set)
        {
            return;
        }

        Search = search;
        studio.Announce();
        try
        {
            var model = await studio.Models.EnsureAsync<ReadingModel>(ModelJob.Search, studio.Closing);
            await RecallVectorsAsync(set, model);
            var outcome = await embed(model);
            if (Search != search || studio.Open != set)
            {
                // Something else was searched for in the meantime.
                return;
            }

            if (outcome is not VectorResult { Vector: var vector })
            {
                throw new PumasException(((PumasFailure)outcome).Message);
            }

            Search = search with { Vector = Vectors.Normalize(vector) };
            foreach (var image in set.Images.Where(image => !_vectors.ContainsKey(image.Id)))
            {
                Enqueue(new Item(image.Wall, image.Id, ModelJob.Search, false), first: true);
            }

            Problem = null;
            ShowView();
            Read();
        }
        catch (Exception error) when (error is PumasException or IOException or UnauthorizedAccessException)
        {
            if (Search == search)
            {
                Search = null;
                studio.Say($"The search didn't work. {error.Message}");
                studio.AnnounceWall();
            }
        }
        catch (OperationCanceledException)
        {
            // The app is closing.
        }
    }

    private bool Holds(Wall wall, ReadingModel model) => _vectorsOf.Model == model.ModelId && _vectorsOf.Walls.Contains(wall.Id);

    /// <summary>Has the saved vectors of every wall these pictures are on in memory, and only those.</summary>
    private async Task RecallVectorsAsync(IPictureSet set, ReadingModel model)
    {
        var walls = set.Images.Select(image => image.Wall).Distinct().ToArray();
        if (walls.All(wall => Holds(wall, model)))
        {
            return;
        }

        var vectors = new Dictionary<string, float[]>(StringComparer.Ordinal);
        foreach (var wall in walls)
        {
            foreach (var (id, vector) in await store.LoadAsync(wall.Id, model.ModelId, studio.Closing))
            {
                vectors[id] = vector;
            }
        }

        (_vectors, _vectorsOf) = (vectors, (model.ModelId, walls.Select(wall => wall.Id).ToHashSet(StringComparer.Ordinal)));
    }

    private void Enqueue(Item item, bool first = false)
    {
        if (item != _current && _queued.Add(item))
        {
            _ = first ? _queue.AddFirst(item) : _queue.AddLast(item);
        }
    }

    private void Read()
    {
        if (_queue.Count > 0 && !_isReading)
        {
            _reading = ReadAsync();
        }

        studio.Announce();
    }

    private async Task ReadAsync()
    {
        _isReading = true;
        try
        {
            // Pictures that are queued while a stopped round winds down start the next one.
            while (_queue.Count > 0 && Problem is null && !studio.Closing.IsCancellationRequested)
            {
                using var stop = CancellationTokenSource.CreateLinkedTokenSource(studio.Closing);
                (_stop, _done, _skipped) = (stop, 0, 0);
                Problem = await new ReadingRun(studio.Pumas, this).RunAsync(stop.Token);
                (_stop, _current, _waitingFor) = (null, null, null);
                if (_skipped > 0)
                {
                    studio.Say($"{Ui.Words.Count(_skipped, "image", "images")} couldn't be read by the model.");
                }
            }
        }
        finally
        {
            _isReading = false;
        }

        if (Problem is { } problem)
        {
            _queue.Clear();
            _queued.Clear();
            studio.Say(problem);
        }

        if (!studio.Closing.IsCancellationRequested)
        {
            studio.AnnounceWall();
        }
    }

    private void ShowView()
    {
        View++;
        studio.AnnounceWall();
    }

    private void Forget()
    {
        (FavoritesOnly, ShapesOnly, Search) = (false, false, null);
        _labels.Clear();
    }

    private sealed record Item(Wall Wall, string PictureId, ModelJob Job, bool Again);
}
