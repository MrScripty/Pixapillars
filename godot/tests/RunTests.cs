using Pixapillars.Generation;
using Pixapillars.Pumas;

namespace Pixapillars.Tests;

public static class RunTests
{
    public static IEnumerable<(string, Func<Task>)> All =>
    [
        ("a run keeps going until it is stopped", RunsUntilStopped),
        ("a run stops at its limit and counts seeds up", StopsAtLimit),
        ("a busy Pumas is asked again with the same seed", WaitsWhenBusy),
        ("a request Pumas keeps turning away ends the run", GivesUpWhenBusy),
        ("a lost image is skipped, never asked for again", SkipsUnknown),
        ("three lost images in a row end the run", StopsAfterFailures),
        ("a refused request ends the run at once", StopsWhenRefused),
        ("a full disk ends the run", StopsWhenSaveFails),
        ("every new picture becomes a 3D model", PicturesBecomeShapes),
        ("pictures on the wall become 3D models once each", ShapesFromWall),
        ("pictures are changed one by one and keep their size", ChangesPictures),
        ("a prompt alone is sent without an image", PromptAlone),
        ("changed pictures can become 3D models in the same run", ChangesThenShapes),
        ("one difficult picture doesn't end a 3D run", DifficultPicture),
        ("a model that restarts is waited for", WaitsForRestart),
        ("real 3D progress only grows", RealProgress),
        ("random seeds stay in range", RandomSeeds),
        ("time estimates ignore a slow first image", Estimates),
    ];

    private static PictureResult Success(ImageRequest request) =>
        new(Samples.Png(request.Width, request.Height), request.Width, request.Height, request.Seed);

    private static PumasFailure Lost => new(FailureKind.Unknown, "provider_failure", "lost");

    private static PumasFailure Busy => new(FailureKind.NotAdmitted, "gateway_capacity", "busy");

    private static async Task RunsUntilStopped()
    {
        using var stop = new CancellationTokenSource();
        var sink = new Sink { OnSaved = count => { if (count == 1000) { stop.Cancel(); } } };
        var summary = await Run(request => Success(request), sink).RunAsync(Samples.Plan(), stop.Token);
        Check.Equal(new RunSummary(RunEnd.Stopped, 1000, 0, null), summary, "summary");
        Check.Equal(1000, sink.Saved.Distinct().Count(), "different seeds");
    }

    private static async Task StopsAtLimit()
    {
        var sink = new Sink();
        var summary = await Run(request => Success(request), sink).RunAsync(Samples.Plan(3), default);
        Check.Equal(RunEnd.Finished, summary.End, "end");
        Check.Equal("10,11,12", string.Join(',', sink.Saved), "seeds");
    }

    private static async Task PromptAlone()
    {
        ImageRequest? asked = null;
        await Run(
            request =>
            {
                asked = request;
                return Success(request);
            },
            new Sink()).RunAsync(Samples.Plan(1), default);
        Check.True(asked!.Reference is null, "no image, not an empty one");
    }

    private static async Task WaitsWhenBusy()
    {
        var asked = new List<uint>();
        var ids = new HashSet<string>();
        var sink = new Sink();
        var summary = await Run(
            request =>
            {
                asked.Add(request.Seed);
                ids.Add(request.RequestId);
                return asked.Count < 3 ? Busy : Success(request);
            },
            sink).RunAsync(Samples.Plan(1), default);
        Check.Equal(RunEnd.Finished, summary.End, "end");
        Check.Equal("10,10,10", string.Join(',', asked), "same seed");
        Check.Equal(3, ids.Count, "new request ids");
        Check.Equal(2, sink.Waits, "waits shown");
    }

    private static async Task GivesUpWhenBusy()
    {
        var count = 0;
        var summary = await Run(_ => { count++; return Busy; }, new Sink()).RunAsync(Samples.Plan(), default);
        Check.Equal(new RunSummary(RunEnd.Failed, 0, 0, "busy"), summary, "summary");
        Check.Equal(Patience.MaxAttempts, count, "attempts");
    }

    private static async Task SkipsUnknown()
    {
        var asked = new List<uint>();
        var sink = new Sink();
        var summary = await Run(
            request =>
            {
                asked.Add(request.Seed);
                return asked.Count % 2 == 1 ? Lost : Success(request);
            },
            sink).RunAsync(Samples.Plan(4), default);
        Check.Equal(new RunSummary(RunEnd.Finished, 4, 4, null), summary, "summary");
        Check.Equal(asked.Count, asked.Distinct().Count(), "no seed asked twice");
    }

    private static async Task StopsAfterFailures()
    {
        var count = 0;
        var summary = await Run(_ => { count++; return Lost; }, new Sink()).RunAsync(Samples.Plan(), default);
        Check.Equal(RunEnd.Failed, summary.End, "end");
        Check.Equal(GenerationRun.MaxConsecutiveFailures, count, "attempts");
    }

    private static async Task StopsWhenRefused()
    {
        var count = 0;
        var summary = await Run(
            _ => { count++; return new PumasFailure(FailureKind.NotAdmitted, "invalid_request", "bad size"); },
            new Sink()).RunAsync(Samples.Plan(), default);
        Check.Equal(new RunSummary(RunEnd.Failed, 0, 0, "bad size"), summary, "summary");
        Check.Equal(1, count, "attempts");
    }

    private static async Task StopsWhenSaveFails()
    {
        var sink = new Sink { OnSaved = _ => throw new IOException("The disk is almost full.") };
        var summary = await Run(request => Success(request), sink).RunAsync(Samples.Plan(), default);
        Check.True(summary is { End: RunEnd.Failed, Made: 0 } && summary.Problem!.Contains("almost full"), $"summary {summary}");
    }

    private static async Task PicturesBecomeShapes()
    {
        var sink = new Sink();
        var generator = new Generator(request => Success(request));
        var summary = await new GenerationRun(generator, sink, NoDelay).RunAsync(new RunPlan(Samples.Pictures, Samples.Shapes) { Limit = 3 }, default);
        Check.Equal(new RunSummary(RunEnd.Finished, 3, 0, null), summary, "summary counts 3D models");
        Check.Equal("p10,p11,p12", string.Join(',', sink.Shapes), "each with its picture");
        Check.Equal("10,11,12", string.Join(',', generator.Shapes.Select(shape => shape.Seed)), "seeds follow the pictures");
        Check.Equal(1024, generator.Shapes[0].Resolution, "resolution");
    }

    private static async Task ShapesFromWall()
    {
        var sink = new Sink { Gone = "b" };
        var generator = new Generator(_ => throw new InvalidOperationException("no pictures are made"));
        var summary = await new GenerationRun(generator, sink, NoDelay)
            .RunAsync(Samples.Through(null, Samples.Shapes, "a", "b", "c"), default);
        Check.Equal(new RunSummary(RunEnd.Finished, 2, 0, null), summary, "summary");
        Check.Equal("a,c", string.Join(',', sink.Shapes), "a removed picture is passed over");
    }

    private static async Task ChangesPictures()
    {
        var sink = new Sink { Gone = "b", Size = (96, 48) };
        var requests = new List<ImageRequest>();
        var summary = await Run(
            request =>
            {
                requests.Add(request);
                return requests.Count == 1 ? new PumasFailure(FailureKind.NotAdmitted, "invalid_request", "bad picture") : Success(request);
            },
            sink).RunAsync(Samples.Through(Samples.Pictures, null, "a", "b", "c", "d"), default);
        Check.Equal(new RunSummary(RunEnd.Finished, 2, 1, null), summary, "a refused picture is skipped, a removed one passed over");
        Check.Equal("c,d", string.Join(',', sink.Sources), "each version knows its source");
        Check.True(requests.All(request => request is { Width: 96, Height: 64, Reference: not null }), "the source's size, fitted to the model");
    }

    private static async Task ChangesThenShapes()
    {
        var sink = new Sink();
        var generator = new Generator(request => Success(request));
        var summary = await new GenerationRun(generator, sink, NoDelay)
            .RunAsync(Samples.Through(Samples.Pictures, Samples.Shapes, "a", "b"), default);
        Check.Equal(new RunSummary(RunEnd.Finished, 2, 0, null), summary, "summary");
        Check.Equal("p10,p11", string.Join(',', sink.Shapes), "the new versions, not the sources");
    }

    private static async Task DifficultPicture()
    {
        var refused = new PumasFailure(FailureKind.NotAdmitted, "invalid_request", "nothing in the foreground");
        var count = 0;
        var sink = new Sink();
        var generator = new Generator(_ => Lost) { OnShape = _ => ++count == 2 ? refused : null };
        var summary = await new GenerationRun(generator, sink, NoDelay)
            .RunAsync(Samples.Through(null, Samples.Shapes, "a", "b", "c"), default);
        Check.Equal(new RunSummary(RunEnd.Finished, 2, 1, null), summary, "summary");

        generator = new Generator(_ => Lost) { OnShape = _ => refused };
        summary = await new GenerationRun(generator, new Sink(), NoDelay)
            .RunAsync(Samples.Through(null, Samples.Shapes, "a", "b", "c", "d"), default);
        Check.Equal(new RunSummary(RunEnd.Failed, 0, 2, "nothing in the foreground"), summary, "three in a row end it");
    }

    private static async Task WaitsForRestart()
    {
        var gone = new PumasFailure(FailureKind.NotAdmitted, "model_not_found", "not loaded");
        var count = 0;
        var sink = new Sink();
        var generator = new Generator(_ => Lost) { OnShape = _ => ++count < 3 ? gone : null };
        var summary = await new GenerationRun(generator, sink, NoDelay).RunAsync(Samples.Through(null, Samples.Shapes, "a"), default);
        Check.Equal(new RunSummary(RunEnd.Finished, 1, 0, null), summary, "back after a restart");

        generator = new Generator(_ => Lost) { OnShape = _ => gone };
        summary = await new GenerationRun(generator, sink, NoDelay).RunAsync(Samples.Through(null, Samples.Shapes, "a", "b"), default);
        Check.Equal(RunEnd.Failed, summary.End, "an unloaded model ends the run");
    }

    private static Task RealProgress()
    {
        var progress = ShapeProgress.None;
        var stages = new List<string>();
        foreach (var line in Samples.ShapeEvents.Split('\n').Where(line => line.StartsWith("data:", StringComparison.Ordinal)))
        {
            if (PumasContract.ParseShapeEvent(System.Text.Encoding.UTF8.GetBytes(line[5..]), "m:1").Progress is { } report)
            {
                var next = progress.Advance(report);
                Check.True(next.Fraction >= progress.Fraction && next.Fraction < 1, $"{progress} then {next}");
                progress = next;
                if (stages.LastOrDefault() != next.Stage)
                {
                    stages.Add(next.Stage);
                }
            }
        }

        Check.Equal(
            "Reading the image,Blocking out the form,Sculpting,Building the surface,Painting,Finishing the file",
            string.Join(',', stages),
            "stages in words");
        Check.Equal("rigging", progress.Advance(new JobProgress("rigging", 8, 8)).Stage, "an unknown stage keeps its name");
        return Task.CompletedTask;
    }

    private static Task RandomSeeds()
    {
        var plan = new SeedPlan(SeedMode.Random, 0, new NumericOption(5, 8, null, null));
        var seeds = Enumerable.Range(0, 200).Select(_ => plan.Next()).ToHashSet();
        Check.True(seeds.SetEquals([5u, 6u, 7u, 8u]), string.Join(',', seeds));
        var top = new SeedPlan(SeedMode.Sequence, uint.MaxValue, null);
        Check.Equal(uint.MaxValue, top.Next(), "last seed");
        Check.Equal(0u, top.Next(), "wraps");
        return Task.CompletedTask;
    }

    private static Task Estimates()
    {
        var estimator = new DurationEstimator();
        var settings = new GenerationSettings(512, 512, 10, null, null, null);
        Check.Equal(null, estimator.Estimate("m", settings), "nothing known");
        estimator.Record("m", settings, 90);
        estimator.Record("m", settings, 10);
        Check.Equal(10d, estimator.Estimate("m", settings), "lower median");
        Check.Equal(80d, Math.Round(estimator.Estimate("m", settings with { Width = 1024, Height = 1024, Steps = 20 })!.Value, 6), "scales with work");
        return Task.CompletedTask;
    }

    private static Task NoDelay(TimeSpan time, CancellationToken cancellationToken) => Task.CompletedTask;

    private static GenerationRun Run(Func<ImageRequest, PumasOutcome> answer, Sink sink) => new(new Generator(answer), sink, NoDelay);

    public sealed class Generator(Func<ImageRequest, PumasOutcome> answer) : IGenerator
    {
        public List<ShapeRequest> Shapes { get; } = [];

        /// <summary>Returns a failure, or null for a finished 3D model.</summary>
        public Func<ShapeRequest, PumasFailure?> OnShape { get; init; } = _ => null;

        public Task<PumasOutcome> GenerateAsync(ImageRequest request, CancellationToken cancellationToken) =>
            Task.FromResult(answer(request));

        public Task<PumasOutcome> GenerateAsync(ShapeRequest request, IProgress<JobProgress> progress, CancellationToken cancellationToken)
        {
            Shapes.Add(request);
            return Task.FromResult<PumasOutcome>(OnShape(request) is { } failure ? failure : new ShapeResult(Samples.Glb(), 3, 1, request.Seed));
        }
    }

    private sealed class Sink : IRunSink
    {
        public List<uint> Saved { get; } = [];

        public List<string> Shapes { get; } = [];

        /// <summary>The pictures the saved ones were made from.</summary>
        public List<string?> Sources { get; } = [];

        public string? Gone { get; init; }

        public (int Width, int Height) Size { get; init; } = (64, 64);

        public int Waits { get; private set; }

        public Action<int>? OnSaved { get; init; }

        public void PictureStarted(uint seed, GenerationSettings settings, string? source)
        {
        }

        public Task<string> SavePictureAsync(
            PictureResult picture, GenerationSettings settings, string? source, TimeSpan duration, CancellationToken cancellationToken)
        {
            Saved.Add(picture.Seed);
            Sources.Add(source);
            OnSaved?.Invoke(Saved.Count);
            return Task.FromResult($"p{picture.Seed}");
        }

        public Task<byte[]?> ReadPictureAsync(string pictureId, PictureLimits limits, CancellationToken cancellationToken) =>
            Task.FromResult(pictureId == Gone ? null : Samples.Png(Size.Width, Size.Height));

        public void ShapeStarted(string pictureId)
        {
        }

        public void ShapeAdvanced(JobProgress progress)
        {
        }

        public Task SaveShapeAsync(string pictureId, ShapeResult shape, TimeSpan duration, CancellationToken cancellationToken)
        {
            Shapes.Add(pictureId);
            return Task.CompletedTask;
        }

        public void Skipped(string problem)
        {
        }

        public void Waiting(PumasFailure failure, TimeSpan delay) => Waits++;
    }
}
