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
        ("zooming ends at a small picture and at large pixels", HasLimits),
        ("a picture smaller than its space is centered", CentersSmall),
        ("zooming stops at the size that fits on its way", StopsAtFit),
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
        zoom.By(0.001f, Vector2.Zero);
        Check.Equal(PictureZoom.Smallest, zoom.Zoom, "smallest");
        zoom.Fit();
        zoom.By(1000, Vector2.Zero);
        Check.True(Math.Abs(zoom.PixelSize - PictureZoom.LargestPixel) < 0.01f, "largest");

        var tiny = new PictureZoom();
        tiny.Set(new Vector2(10, 10), Space);
        tiny.By(2, Vector2.Zero);
        Check.Equal(1f, tiny.Zoom, "one that is shown large already");
        return Task.CompletedTask;
    }

    private static Task CentersSmall()
    {
        var zoom = Made();
        zoom.By(0.5f, new Vector2(10, 700));
        zoom.Move(new Vector2(300, -300));
        Near(new Vector2(500, 250), zoom.Size, "size");
        Near(new Vector2(250, 275), zoom.Position, "position");
        return Task.CompletedTask;
    }

    private static Task StopsAtFit()
    {
        var zoom = Made();
        zoom.By(1.1f, Vector2.Zero);
        zoom.By(1 / 1.2f, Vector2.Zero);
        Check.True(zoom.IsFitting, "on the way out");
        zoom.By(1 / 1.2f, Vector2.Zero);
        Check.True(zoom.Zoom < 0.9f, "then it goes on");
        zoom.By(1.3f, Vector2.Zero);
        Check.True(zoom.IsFitting, "on the way in");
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
