using Godot;

namespace Pixapillars.App;

/// <summary>Asks the engine for frames, and tells those of the app from those that are only drawn to finish a picture faster.</summary>
public static class Frames
{
    private static bool _isForced;

    /// <summary>
    /// Draws at once, in the middle of a frame of the app. Only what was told to the engine directly is new in it: what a node wants to
    /// draw, and where nodes were moved to, comes with the next ordinary frame.
    /// </summary>
    public static void Force()
    {
        var before = _isForced;
        _isForced = true;
        try
        {
            RenderingServer.ForceDraw(swapBuffers: false);
        }
        finally
        {
            _isForced = before;
        }
    }

    /// <summary>
    /// Waits until an ordinary frame was drawn. The engine reports those that are forced in the same way, and what
    /// is waited for isn't in them yet.
    /// </summary>
    /// <param name="ask">Asks for a frame, since none is drawn while nothing changes. A forced frame can use up a picture that is to be drawn once, so this is called again after each.</param>
    public static async Task DrawnAsync(Action ask)
    {
        do
        {
            ask();
            await RenderingServer.Singleton.ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
        }
        while (_isForced);
    }

    /// <param name="screen">Something on screen, to ask for a frame with.</param>
    public static Task DrawnAsync(CanvasItem screen) => DrawnAsync(screen.QueueRedraw);
}
