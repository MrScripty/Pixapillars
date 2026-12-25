using Pixapillars.Library;

namespace Pixapillars.Tests;

public static class LayoutTests
{
    private const float Gap = 8;

    public static IEnumerable<(string, Func<Task>)> All =>
    [
        ("the newest image is at the top left", NewestFirst),
        ("full rows span the width at the images' own shape", FullRows),
        ("a new image never moves finished rows apart", StableRows),
        ("only visible rows are returned", VisibleRange),
        ("arrow keys move to the nearest image", ArrowKeys),
    ];

    private static Task NewestFirst()
    {
        var layout = Arrange(Enumerable.Repeat(1d, 10));
        Check.Equal((0f, 0f), (layout[9].X, layout[9].Y), "newest");
        Check.True(layout[0].Y > 0, "oldest is further down");
        return Task.CompletedTask;
    }

    private static Task FullRows()
    {
        double[] aspects = [1, 1.5, 0.66, 1.78, 1, 0.56, 1.33, 1, 1, 1.5, 0.75, 1];
        var layout = Arrange(aspects);
        foreach (var row in Enumerable.Range(0, aspects.Length).GroupBy(index => layout[index].Y).Where(row => row.Key > 0))
        {
            var right = row.Max(index => layout[index].X + layout[index].Width);
            Check.True(Math.Abs(right - 1000) < 0.1, $"row at {row.Key} ends at {right}");
        }

        for (var index = 0; index < aspects.Length; index++)
        {
            Check.True(Math.Abs((layout[index].Width / layout[index].Height) - aspects[index]) < 0.001, "shape");
        }

        return Task.CompletedTask;
    }

    private static Task StableRows()
    {
        var before = Arrange(Enumerable.Repeat(1.5, 40));
        var after = Arrange(Enumerable.Repeat(1.5, 41));
        for (var index = 0; index < 30; index++)
        {
            Check.Equal(before[index].X, after[index].X, "same column");
            Check.True(Math.Abs(before.Height - before[index].Y - (after.Height - after[index].Y)) < 0.1, "same distance from the bottom");
        }

        return Task.CompletedTask;
    }

    private static Task VisibleRange()
    {
        var layout = Arrange(Enumerable.Repeat(1d, 5000));
        var (first, last) = layout.Between(10000, 10800);
        Check.True(last - first is > 5 and < 40, $"{first}..{last}");
        for (var index = first; index <= last; index++)
        {
            Check.True(layout[index].Bottom >= 10000 && layout[index].Y <= 10800, "in view");
        }

        Check.Equal((0, -1), layout.Between(layout.Height + 100, layout.Height + 200), "past the end");
        Check.Equal((0, -1), Arrange([]).Between(0, 100), "empty");
        return Task.CompletedTask;
    }

    private static Task ArrowKeys()
    {
        var layout = Arrange(Enumerable.Repeat(1d, 20));
        var below = layout.Vertical(19, 1);
        Check.True(layout[below].Y > 0 && layout[below].X == 0, "moves down in the same column");
        Check.Equal(19, layout.Vertical(19, -1), "stays at the top");
        return Task.CompletedTask;
    }

    private static WallLayout Arrange(IEnumerable<double> aspects)
    {
        var layout = new WallLayout();
        layout.Arrange(aspects.ToArray(), 1000, 200, Gap);
        return layout;
    }
}
