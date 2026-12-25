using Pixapillars.Generation;
using Pixapillars.Pumas;
using Pixapillars.Scenes;

namespace Pixapillars.Tests;

public static class FinishTests
{
    public static IEnumerable<(string, Func<Task>)> All =>
    [
        ("the words of the user end the instruction", Words),
        ("each closeness says something else", ClosenessDiffers),
        ("a finish with too many words isn't accepted", TooLong),
        ("a finished picture has the size of its render", KeepsSize),
        ("something that isn't a picture is never sent", NotAPicture),
        ("a lost answer isn't asked for again", LostOnce),
        ("only pictures twice as wide as high are panoramas", IsPanorama),
        ("the brightest spot of a panorama gives the direction of its sun", FindsSun),
        ("a sun at the seam of a panorama points there", FindsSunAtSeam),
        ("turns stay within half a turn", Wraps),
    ];

    private static Task Words()
    {
        var finish = new Finish { Words = "  wet clay at dawn ", Closeness = Closeness.Close };
        Check.True(finish.Prompt.EndsWith(". wet clay at dawn", StringComparison.Ordinal), "trimmed, at the end");
        Check.True(!new Finish().Prompt.EndsWith(' '), "nothing hangs over without words");
        return Task.CompletedTask;
    }

    private static Task ClosenessDiffers()
    {
        Check.Equal(3, Enum.GetValues<Closeness>().Select(closeness => new Finish { Closeness = closeness }.Prompt).Distinct().Count(), "instructions");
        return Task.CompletedTask;
    }

    private static Task TooLong()
    {
        Check.True(new Finish { Words = new string('a', Finish.LongestWords) }.IsValid, "the longest");
        Check.True(!new Finish { Words = new string('a', Finish.LongestWords + 1) }.IsValid, "longer");
        Check.True(!new Finish { Closeness = (Closeness)9 }.IsValid, "unknown closeness");
        return Task.CompletedTask;
    }

    private static async Task KeepsSize()
    {
        ImageRequest? asked = null;
        var made = await Maker(request =>
        {
            asked = request;
            return new PictureResult(Samples.Png(request.Width, request.Height), request.Width, request.Height, request.Seed);
        }).MakeAsync(Samples.Plan(1).Pictures!, 7, new PictureSource(Samples.Png(768, 512)), _ => { }, default);
        Check.Equal((768, 512, 7u), (asked!.Width, asked.Height, asked.Seed), "asked for");
        Check.True(asked.Reference is { Length: > 0 }, "with the render");
        Check.True(made?.Outcome is PictureResult, "made");
    }

    private static async Task NotAPicture()
    {
        var asked = 0;
        var made = await Maker(_ => { asked++; return new PumasFailure(FailureKind.Unknown, "x", "x"); })
            .MakeAsync(Samples.Plan(1).Pictures!, 1, new PictureSource([1, 2, 3]), _ => { }, default);
        Check.True(made is null && asked == 0, "nothing sent");
    }

    private static async Task LostOnce()
    {
        var asked = 0;
        var made = await Maker(_ => { asked++; return new PumasFailure(FailureKind.Unknown, "provider_failure", "lost"); })
            .MakeAsync(Samples.Plan(1).Pictures!, 1, new PictureSource(Samples.Png(512, 512)), _ => { }, default);
        Check.Equal(1, asked, "requests");
        Check.True(made?.Outcome is PumasFailure { Message: "lost" }, "the reason");
    }

    private static Task IsPanorama()
    {
        Check.True(Panorama.IsOne(4096, 2048), "2:1");
        Check.True(!Panorama.IsOne(1920, 1080) && !Panorama.IsOne(1024, 1024) && !Panorama.IsOne(0, 0), "others");
        return Task.CompletedTask;
    }

    private static Task FindsSun()
    {
        var (_, height) = Panorama.Brightest(Sky(64, 32, (48, 8)), 64);
        Check.True(Math.Abs(height - 45) < 6, $"height {height}");
        var (first, _) = Panorama.Brightest(Sky(64, 32, (16, 8)), 64);
        var (second, _) = Panorama.Brightest(Sky(64, 32, (32, 8)), 64);
        Check.True(Math.Abs(Math.Abs(Panorama.Wrap(first - second)) - 90) < 6, $"a quarter apart: {first}, {second}");
        return Task.CompletedTask;
    }

    private static Task FindsSunAtSeam()
    {
        var sky = Sky(64, 32, (0, 10));
        sky[(10 * 64) + 63] = 1000;
        var (seam, _) = Panorama.Brightest(sky, 64);
        var (middle, _) = Panorama.Brightest(Sky(64, 32, (32, 10)), 64);
        Check.True(Math.Abs(Math.Abs(Panorama.Wrap(seam - middle)) - 180) < 8, $"opposite the middle: {seam}, {middle}");
        return Task.CompletedTask;
    }

    private static Task Wraps()
    {
        Check.True(Math.Abs(Panorama.Wrap(270) + 90) < 0.001 && Math.Abs(Panorama.Wrap(-190) - 170) < 0.001, "wrapped");
        return Task.CompletedTask;
    }

    private static float[] Sky(int width, int height, (int X, int Y) sun)
    {
        var sky = new float[width * height];
        Array.Fill(sky, 0.2f);
        sky[(sun.Y * width) + sun.X] = 1000;
        return sky;
    }

    private static PictureMaker Maker(Func<ImageRequest, PumasOutcome> answer) =>
        new(new RunTests.Generator(answer), new Patience((_, _) => { }, (_, _) => Task.CompletedTask));
}
