using System.Numerics;
using Pixapillars.Scenes;

namespace Pixapillars.Tests;

public static class ZoomTests
{
    private static readonly Vector2 Space = new(1000, 800);

    public static IEnumerable<(string, Func<Task>)> All =>
    [
        ("a picture first fits its space", Fits),
        ("zooming keeps what is under the pointer there", KeepsPoint),
        ("a zoomed picture can't be moved off its space", StaysInside),
        ("zooming ends at whole view and at large pixels", HasLimits),
        ("zooming out centers the picture again", CentersAgain),
        ("another size of the window keeps the middle", KeepsMiddle),
    ];

    private static PictureZoom Made()
    {
        var zoom = new PictureZoom();
        zoom.Set(new Vector2(2000, 1000), Space);
        return zoom;
    }

    private static Task Fits()
    {
        var zoom = Made();
        Near(new Vector2(0, 150), zoom.Position, "position");
        Near(new Vector2(1000, 500), zoom.Size, "size");
        Check.True(!zoom.IsEnlarged, "not enlarged");
        return Task.CompletedTask;
    }

    private static Task KeepsPoint()
    {
        var zoom = Made();
        zoom.By(4, Space / 2);
        var point = new Vector2(620, 310);
        var before = (point - zoom.Position) / zoom.Size;
        zoom.By(1.2f, point);
        Near(before * 1000, (point - zoom.Position) / zoom.Size * 1000, "place in the picture");
        return Task.CompletedTask;
    }

    private static Task StaysInside()
    {
        var zoom = Made();
        zoom.By(4, Space / 2);
        zoom.Move(new Vector2(99999, 99999));
        Near(Vector2.Zero, zoom.Position, "far to the lower right");
        zoom.Move(new Vector2(-99999, -99999));
        Near(Space - zoom.Size, zoom.Position, "far to the upper left");

        var flat = Made();
        flat.By(1.2f, Vector2.Zero);
        Near(new Vector2(0, 100), flat.Position, "centered where it is smaller than the space");
        return Task.CompletedTask;
    }

    private static Task HasLimits()
    {
        var zoom = Made();
        zoom.By(0.1f, Vector2.Zero);
        Check.Equal(1f, zoom.Zoom, "smallest");
        zoom.By(1000, Vector2.Zero);
        Check.True(Math.Abs(zoom.PixelSize - PictureZoom.LargestPixel) < 0.01f, "largest");

        var tiny = new PictureZoom();
        tiny.Set(new Vector2(10, 10), Space);
        tiny.By(2, Vector2.Zero);
        Check.Equal(1f, tiny.Zoom, "one that is shown large already");
        return Task.CompletedTask;
    }

    private static Task CentersAgain()
    {
        var zoom = Made();
        zoom.By(5, new Vector2(900, 600));
        zoom.By(0.01f, new Vector2(10, 10));
        Near(new Vector2(0, 150), zoom.Position, "position");
        return Task.CompletedTask;
    }

    private static Task KeepsMiddle()
    {
        var zoom = Made();
        zoom.By(6, new Vector2(700, 300));
        var before = ((Space / 2) - zoom.Position) / zoom.Size;
        var larger = new Vector2(1400, 900);
        zoom.Set(new Vector2(2000, 1000), larger);
        Near(before * 1000, ((larger / 2) - zoom.Position) / zoom.Size * 1000, "middle");
        return Task.CompletedTask;
    }

    private static void Near(Vector2 expected, Vector2 actual, string what) =>
        Check.True(Vector2.Distance(expected, actual) < 0.1f, $"{what}: {actual} instead of {expected}");
}
