using Godot;
using Pixapillars.Scenes;

namespace Pixapillars.App;

/// <summary>
/// What lies over the scene in a frame of a shot: a picture that is shown
/// instead, what is drawn on it, and how the shot begins and ends. The canvas,
/// the board and finished videos all use it, so they show the same.
/// </summary>
public sealed partial class MomentLayer : Control
{
    private const float AlmostSame = 0.05f;
    private readonly ShotFiles _files;
    private Shot? _shot;
    private int _frame;
    private int _rate = 24;
    private bool _fades;
    private Texture2D? _before;
    private Texture2D? _shown;

    public MomentLayer(ShotFiles files)
    {
        _files = files;
        MouseFilter = MouseFilterEnum.Ignore;
        ClipContents = true;
    }

    /// <summary>Whether the scene below can't be seen.</summary>
    public static bool Covers(Shot? shot) => shot is { Shows: not ShotContent.Scene };

    /// <param name="shot">The shot, or null to show only the scene.</param>
    /// <param name="frame">Its frame.</param>
    /// <param name="rate">Frames per second.</param>
    /// <param name="fades">Whether to show how it begins and ends.</param>
    /// <param name="before">The last picture of the shot before, to dissolve from.</param>
    public void Show(Shot? shot, int frame, int rate, bool fades = false, Texture2D? before = null)
    {
        var shown = shot is null ? null : _files.PictureOf(shot, frame, rate);
        var isSame = ReferenceEquals(shown, _shown) && ReferenceEquals(before, _before) && ReferenceEquals(shot?.Sketch, _shot?.Sketch) && shot?.Shows == _shot?.Shows && shot?.HidesSketch == _shot?.HidesSketch
            && Light(shot, frame, fades) == Light(_shot, _frame, _fades) && Remainder(shot, frame, fades) == Remainder(_shot, _frame, _fades);
        (_shot, _frame, _rate, _fades, _before, _shown) = (shot, frame, rate, fades, before, shown);
        if (!isSame)
        {
            QueueRedraw();
        }
    }

    public override void _Draw()
    {
        if (_shot is not { } shot)
        {
            return;
        }

        var all = new Rect2(Vector2.Zero, Size);
        if (Covers(shot))
        {
            DrawRect(all, shot.Shows == ShotContent.Paper ? Colors.White : Colors.Black);
            if (_shown is { } picture)
            {
                var (across, down) = (Size.X / picture.GetWidth(), Size.Y / picture.GetHeight());

                // Models only make some sizes, so their videos are about, but not exactly, in the shape of the frame.
                var size = Math.Abs((across / down) - 1) < AlmostSame ? Size : picture.GetSize() * Math.Min(across, down);
                DrawTextureRect(picture, new Rect2((Size - size) / 2, size), tile: false);
            }
        }

        foreach (var stroke in shot.HidesSketch ? [] : shot.Sketch)
        {
            DrawStroke(stroke);
        }

        if (_before is not null && Remainder(shot, _frame, _fades) is > 0 and var remainder)
        {
            DrawTextureRect(_before, all, tile: false, new Color(1, 1, 1, remainder));
        }

        if (Light(shot, _frame, _fades) is < 1 and var light)
        {
            DrawRect(all, new Color(0, 0, 0, 1 - light));
        }
    }

    private static float Light(Shot? shot, int frame, bool fades) => fades && shot is not null ? shot.BrightnessAt(frame) : 1;

    private static float Remainder(Shot? shot, int frame, bool fades) => fades && shot is not null ? shot.RemainderAt(frame) : 0;

    private void DrawStroke(SketchStroke stroke)
    {
        var color = new Color(stroke.Color);
        var width = Math.Max(1, stroke.Size * Size.Y);
        var points = new List<Vector2>(stroke.Path.Count);
        for (var index = 0; index < stroke.Path.Count; index++)
        {
            var point = new Vector2(stroke.Path[index].X, stroke.Path[index].Y) * Size;
            if (points.Count == 0 || point.DistanceTo(points[^1]) > 0.75f)
            {
                points.Add(point);
            }
        }

        if (points.Count > 1)
        {
            DrawPolyline([.. points], color, width, antialiased: true);
        }

        // Round ends, and round corners where a thick line turns sharply.
        for (var index = 0; index < points.Count; index++)
        {
            var isEnd = index == 0 || index == points.Count - 1;
            if (isEnd || (width > 3 && (points[index] - points[index - 1]).Normalized().Dot((points[index + 1] - points[index]).Normalized()) < 0.95f))
            {
                DrawCircle(points[index], width / 2, color, filled: true, antialiased: true);
            }
        }
    }
}
