namespace Pixapillars.Tests;

/// <summary>A small console runner: each test is a named action, and any failure sets the exit code.</summary>
public static class TestRunner
{
    public static async Task<int> Main()
    {
        var tests = ContractTests.All
            .Concat(ClientTests.All)
            .Concat(RunTests.All)
            .Concat(LibraryTests.All)
            .Concat(ProjectTests.All)
            .Concat(SceneTests.All)
            .Concat(ShotTests.All)
            .Concat(TrackTests.All)
            .Concat(AgentTests.All)
            .Concat(FinishTests.All)
            .Concat(ZoomTests.All)
            .Concat(BrushTests.All)
            .Concat(MotionTests.All)
            .Concat(FilmTests.All)
            .Concat(SceneWorkTests.All)
            .Concat(GuideTests.All)
            .Concat(ModelFileTests.All)
            .Concat(UsdTests.All)
            .Concat(UsdHelperTests.All)
            .Concat(UsdArrivalTests.All)
            .Concat(UsdEditsTests.All)
            .Concat(PassTests.All)
            .Concat(ShadingTests.All)
            .Concat(MaterialFileTests.All)
            .Concat(GradingTests.All)
            .Concat(ReadingTests.All)
            .Concat(LayoutTests.All)
            .Concat(WandererTests.All);
        var failed = 0;
        var count = 0;
        foreach (var (name, body) in tests)
        {
            count++;
            try
            {
                await body().WaitAsync(TimeSpan.FromSeconds(30));
                Console.WriteLine($"[pass] {name}");
            }
            catch (Exception error)
            {
                failed++;
                Console.WriteLine($"[FAIL] {name}\n       {error}");
            }
        }

        Console.WriteLine($"{count - failed} passed, {failed} failed");
        return failed == 0 ? 0 : 1;
    }
}

public static class Check
{
    public static void Equal<T>(T expected, T actual, string what)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
        {
            throw new InvalidOperationException($"{what}: expected <{expected}>, got <{actual}>");
        }
    }

    public static void True(bool condition, string what)
    {
        if (!condition)
        {
            throw new InvalidOperationException(what);
        }
    }

    public static async Task<T> Throws<T>(Func<Task> action, string what)
        where T : Exception
    {
        try
        {
            await action();
        }
        catch (T expected)
        {
            return expected;
        }

        throw new InvalidOperationException($"{what}: expected {typeof(T).Name}");
    }
}
