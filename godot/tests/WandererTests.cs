using System.Numerics;
using Pixapillars.Crawl;
using Pixapillars.Library;

namespace Pixapillars.Tests;

public static class WandererTests
{
    private const float Frame = 1 / 60f;
    private static readonly Vector2 Home = new(28, 35);
    private static readonly TileRect Area = new(372, 74, 1068, 886);

    public static IEnumerable<(string, Func<Task>)> All =>
    [
        ("the caterpillar stays in the logo without a run", StaysHome),
        ("it walks into the wall and rides an image", Rides),
        ("it moves with the image it rides", MovesAlong),
        ("it falls to the bottom when its image scrolls away", FallsWhenScrolledAway),
        ("it falls when its image is removed", FallsWhenRemoved),
        ("it waits while the run waits", Waits),
        ("it returns to the logo after a run", ReturnsHome),
        ("it keeps its body together while the wall moves", StaysWhole),
    ];

    private static Task StaysHome()
    {
        var wanderer = new Wanderer(new Random(1));
        Run(wanderer, Grid(0), 60, active: false);
        Check.Equal(WandererState.Home, wanderer.State, "state");
        return Task.CompletedTask;
    }

    private static Task Rides()
    {
        for (var seed = 0; seed < 20; seed++)
        {
            Riding(seed, out _);
        }

        return Task.CompletedTask;
    }

    private static Task MovesAlong()
    {
        var wanderer = Riding(3, out _);
        var before = wanderer.Segments[^1].Position;
        wanderer.Advance(0.0001f, true, true, Grid(25));
        var moved = wanderer.Segments[^1].Position - before;
        Check.True(Vector2.Distance(moved, new Vector2(0, -25)) < 1, $"moved by {moved}");
        return Task.CompletedTask;
    }

    private static Task FallsWhenScrolledAway()
    {
        for (var seed = 0; seed < 20; seed++)
        {
            var wanderer = Riding(seed, out var scroll);
            var fell = false;
            for (var frame = 0; frame < 60 * 8 && !fell; frame++)
            {
                scroll += 8;
                wanderer.Advance(Frame, true, false, Grid(scroll));
                fell = wanderer.State == WandererState.Falling;
            }

            Check.True(fell, $"fell with seed {seed}");
            Landed(wanderer, Grid(scroll));
        }

        return Task.CompletedTask;
    }

    private static Task FallsWhenRemoved()
    {
        var wanderer = Riding(5, out _);
        var empty = Grid(0) with { Tiles = new Dictionary<string, TileRect>() };
        wanderer.Advance(Frame, true, false, empty);
        Check.Equal(WandererState.Falling, wanderer.State, "state");
        Landed(wanderer, empty);
        return Task.CompletedTask;
    }

    private static Task Waits()
    {
        var wanderer = new Wanderer(new Random(1));
        Run(wanderer, Grid(0), 3);
        Run(wanderer, Grid(0), 1, waiting: true);
        var before = wanderer.Segments[^1].Position;
        Run(wanderer, Grid(0), 5, waiting: true);
        Check.True(Vector2.Distance(before, wanderer.Segments[^1].Position) < 0.5f, "stands still");
        return Task.CompletedTask;
    }

    private static Task ReturnsHome()
    {
        foreach (var seconds in new[] { 0.5f, 4, 11, 40 })
        {
            var wanderer = new Wanderer(new Random(2));
            Run(wanderer, Grid(0), seconds);
            Run(wanderer, Grid(0), 6, active: false);
            Check.Equal(WandererState.Home, wanderer.State, $"state after {seconds} s");
            Check.True(Vector2.Distance(wanderer.Segments[0].Position, Home) < 1.5f, $"tail at {wanderer.Segments[0].Position}");
        }

        return Task.CompletedTask;
    }

    private static Task StaysWhole()
    {
        var random = new Random(7);
        var visited = new HashSet<string>();
        var falls = 0;
        for (var seed = 0; seed < 6; seed++)
        {
            var wanderer = new Wanderer(new Random(seed));
            var (scroll, target) = (0f, 0f);
            var last = wanderer.State;
            for (var frame = 0; frame < 60 * 240; frame++)
            {
                target = random.Next(600) == 0 ? random.Next(0, 3000) : target;
                scroll += (target - scroll) * 0.15f;
                wanderer.Advance(Frame, true, false, Grid(scroll));
                falls += wanderer.State == WandererState.Falling && last != WandererState.Falling ? 1 : 0;
                last = wanderer.State;
                visited.Add(wanderer.Riding ?? "frame");
                for (var index = 1; index < Wanderer.Count; index++)
                {
                    var gap = Vector2.Distance(wanderer.Segments[index].Position, wanderer.Segments[index - 1].Position);
                    Check.True(gap < 60, $"gap of {gap} at frame {frame}, {wanderer.State}");
                }

                var head = wanderer.Segments[^1].Position;
                Check.True(head.X is > 0 and < 1441 && head.Y is > -100 and < 1000, $"head at {head}, {wanderer.State}");
            }
        }

        Check.True(falls > 5, $"{falls} falls");
        Check.True(visited.Count > 10, $"{visited.Count} places");
        return Task.CompletedTask;
    }

    private static Wanderer Riding(int seed, out float scroll)
    {
        scroll = 0;
        var wanderer = new Wanderer(new Random(seed));
        for (var frame = 0; frame < 60 * 90; frame++)
        {
            wanderer.Advance(Frame, true, false, Grid(0));
            if (wanderer.Riding is not null && wanderer.Ripple < 0.05f)
            {
                Check.True(wanderer.Segments.All(segment => segment.Up.Y < -0.9f), "lies on top");
                return wanderer;
            }
        }

        throw new InvalidOperationException($"It never rested on an image with seed {seed}.");
    }

    private static void Landed(Wanderer wanderer, Scene scene)
    {
        for (var frame = 0; frame < 60 * 5 && wanderer.State == WandererState.Falling; frame++)
        {
            wanderer.Advance(Frame, true, false, scene);
        }

        Run(wanderer, scene, 0.7f);
        Check.Equal(WandererState.Walking, wanderer.State, "on its feet");
        Check.True(wanderer.Segments.Average(segment => segment.Position.Y) > Area.Bottom - 30, "at the bottom");
    }

    private static void Run(Wanderer wanderer, Scene scene, float seconds, bool active = true, bool waiting = false)
    {
        for (var time = 0f; time < seconds; time += Frame)
        {
            wanderer.Advance(Frame, active, waiting, scene);
        }
    }

    private static Scene Grid(float scroll)
    {
        var layout = new WallLayout();
        layout.Arrange(Enumerable.Repeat(1d, 60).ToList(), Area.Width - 40, 260, 8);
        var tiles = new Dictionary<string, TileRect>();
        for (var index = 0; index < 60; index++)
        {
            var tile = layout[index];
            var y = Area.Y + 20 + tile.Y - scroll;
            if (y + tile.Height > Area.Y - 440 && y < Area.Bottom + 440)
            {
                tiles[$"{index}"] = new TileRect(Area.X + 20 + tile.X, y, tile.Width, tile.Height);
            }
        }

        return new Scene(Home, 372, Area, tiles, 960);
    }
}
