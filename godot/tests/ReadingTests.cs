using Pixapillars.Pumas;
using Pixapillars.Reading;

namespace Pixapillars.Tests;

public static class ReadingTests
{
    public static IEnumerable<(string, Func<Task>)> All =>
    [
        ("labels can be typed as lines or with commas", ParsesLabels),
        ("answers belong to one exact wording", QuestionKeys),
        ("vectors survive a restart and a torn record", VectorsRoundTrip),
        ("vectors of another model or size are kept apart", VectorsApart),
        ("the most similar vector wins", Similarity),
        ("every picture is read, and a gone one is passed over", ReadsAll),
        ("one failed picture is skipped, three in a row end it", SkipsFailures),
        ("a problem while loading a model is reported", LoadProblem),
    ];

    private static Task ParsesLabels()
    {
        string Show(string text, string labels) => new LabelQuestion("q", text, labels).Parse() is { } question
            ? string.Join('|', question.Labels.Select(item => item.Description is null ? item.Label : $"{item.Label}={item.Description}"))
            : "none";
        Check.Equal("cat|dog|a bird", Show("What?", "cat, dog,, a bird , Cat"), "commas, without repeats");
        Check.Equal("cat=small, furry|dog", Show("What?", "cat: small, furry\n\n dog \n"), "lines with a description");
        Check.Equal("none", Show("What?", "cat"), "one label is no choice");
        Check.Equal("none", Show("  ", "cat, dog"), "no question");
        Check.Equal(LabelQuestion.MaxLabels, new LabelQuestion("q", "What?", string.Join(',', Enumerable.Range(0, 99))).Parse()!.Labels.Count, "limit");
        return Task.CompletedTask;
    }

    private static Task QuestionKeys()
    {
        string Key(string text, string labels) => LabelQuestion.KeyOf(new LabelQuestion("q", text, labels).Parse()!);
        Check.Equal(Key("What?", "cat, dog"), Key(" What? ", "cat\ndog"), "the same question typed differently");
        Check.True(Key("What?", "cat, dog") != Key("What?", "dog, cat, fox"), "other labels");
        Check.True(Key("What?", "cat: a\ndog") != Key("What?", "cat\ndog"), "another description");
        return Task.CompletedTask;
    }

    private static async Task VectorsRoundTrip()
    {
        var root = Samples.TemporaryDirectory();
        try
        {
            var store = new VectorStore(root);
            await store.AddAsync("w", "m", "one", [1, 2, 3], default);
            var file = Directory.GetFiles(root, "*.vec", SearchOption.AllDirectories).Single();
            await using (var stream = File.Open(file, FileMode.Append))
            {
                stream.Write(new byte[20]);
            }

            await store.AddAsync("w", "m", "two", [4, 5, 6], default);
            var loaded = await new VectorStore(root).LoadAsync("w", "m", default);
            Check.Equal("one,two", string.Join(',', loaded.Keys.Order()), "pictures");
            Check.Equal("4,5,6", string.Join(',', loaded["two"]), "vector after the torn record");

            await File.WriteAllTextAsync(file, "something else entirely");
            Check.Equal(0, (await store.LoadAsync("w", "m", default)).Count, "an unreadable file is started over");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static async Task VectorsApart()
    {
        var root = Samples.TemporaryDirectory();
        try
        {
            var store = new VectorStore(root);
            await store.AddAsync("w", "m", "one", [1, 2, 3], default);
            await store.AddAsync("w", "other", "one", [9, 9], default);
            Check.Equal(3, (await store.LoadAsync("w", "m", default))["one"].Length, "another model has its own file");
            await store.AddAsync("w", "m", "two", [1, 2], default);
            Check.Equal("two", string.Join(',', (await store.LoadAsync("w", "m", default)).Keys), "a new size starts over");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static Task Similarity()
    {
        var query = Vectors.Normalize([1, 1, 0]);
        Check.True(Math.Abs(Vectors.Similarity(query, query) - 1) < 1e-5, "itself");
        Check.True(Vectors.Similarity(query, Vectors.Normalize([5, 4, 0])) > Vectors.Similarity(query, Vectors.Normalize([1, 0, 9])), "order");
        Check.Equal(-1f, Vectors.Similarity(query, [1]), "different models");
        Check.Equal("task: search result | query: cat", Vectors.SearchText("embedding/x--embeddinggemma-2", "cat"), "EmbeddingGemma's wording");
        Check.Equal("cat", Vectors.SearchText("embedding/other", "cat"), "others");
        return Task.CompletedTask;
    }

    private static async Task ReadsAll()
    {
        var sink = new Sink("a", "gone", "b");
        var reader = new Reader();
        Check.Equal(null, await new ReadingRun(reader, sink, NoDelay).RunAsync(default), "finished");
        Check.Equal("a VectorResult,b VectorResult", string.Join(',', sink.Saved), "saved");
        Check.Equal("gone", string.Join(',', sink.SkippedIds), "passed over");

        sink = new Sink("a") { Questions = [new("What?", [("x", null), ("y", null)])] };
        await new ReadingRun(reader, sink, NoDelay).RunAsync(default);
        Check.Equal("a AnswersResult", string.Join(',', sink.Saved), "questions are asked instead");
    }

    private static async Task SkipsFailures()
    {
        var lost = new PumasFailure(FailureKind.Unknown, "provider_failure", "lost");
        var count = 0;
        var sink = new Sink("a", "b", "c");
        Check.Equal(null, await new ReadingRun(new Reader { OnRead = () => ++count == 2 ? lost : null }, sink, NoDelay).RunAsync(default), "goes on");
        Check.Equal("b", string.Join(',', sink.SkippedIds), "skipped");
        Check.Equal("lost", await new ReadingRun(new Reader { OnRead = () => lost }, new Sink("a", "b", "c", "d"), NoDelay).RunAsync(default), "gives up");
        var gone = new PumasFailure(FailureKind.NotAdmitted, "model_not_found", "not loaded");
        Check.Equal("not loaded", await new ReadingRun(new Reader { OnRead = () => gone }, new Sink("a", "b"), NoDelay).RunAsync(default), "unloaded model");
    }

    private static async Task LoadProblem()
    {
        var sink = new Sink("a") { Problem = "not enough memory" };
        Check.Equal("not enough memory", await new ReadingRun(new Reader(), sink, NoDelay).RunAsync(default), "problem");
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        Check.Equal(null, await new ReadingRun(new Reader(), new Sink("a"), NoDelay).RunAsync(stop.Token), "stopping isn't a problem");
    }

    private static Task NoDelay(TimeSpan time, CancellationToken cancellationToken) => Task.CompletedTask;

    private sealed class Reader : IPictureReader
    {
        public Func<PumasFailure?> OnRead { get; init; } = () => null;

        public Task<PumasOutcome> AskAsync(
            ReadingModel model, ReadOnlyMemory<byte> png, IReadOnlyList<ChoiceQuestion> questions, CancellationToken cancellationToken) =>
            Task.FromResult<PumasOutcome>(OnRead() is { } failure ? failure : new AnswersResult([new ChoiceAnswer("x", 1)]));

        public Task<PumasOutcome> EmbedAsync(ReadingModel model, ReadOnlyMemory<byte> png, CancellationToken cancellationToken) =>
            Task.FromResult<PumasOutcome>(OnRead() is { } failure ? failure : new VectorResult([1]));
    }

    private sealed class Sink(params string[] pictures) : IReadingSink
    {
        private readonly Queue<string> _left = new(pictures);

        public IReadOnlyList<ChoiceQuestion>? Questions { get; init; }

        public string? Problem { get; init; }

        public List<string> Saved { get; } = [];

        public List<string> SkippedIds { get; } = [];

        public Task<ReadingJob?> NextAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (Problem is not null)
            {
                throw new PumasException(Problem);
            }

            return Task.FromResult(_left.TryDequeue(out var id) ? new ReadingJob("w", id, Samples.Reader(ModelJob.Search), Questions) : null);
        }

        public Task<byte[]?> ReadPictureAsync(ReadingJob job, CancellationToken cancellationToken) =>
            Task.FromResult(job.PictureId == "gone" ? null : Samples.Png(8, 8));

        public Task SaveAsync(ReadingJob job, PumasOutcome result, CancellationToken cancellationToken)
        {
            Saved.Add($"{job.PictureId} {result.GetType().Name}");
            return Task.CompletedTask;
        }

        public void Skipped(ReadingJob job, string problem) => SkippedIds.Add(job.PictureId);

        public void Waiting(PumasFailure failure, TimeSpan delay)
        {
        }
    }
}
