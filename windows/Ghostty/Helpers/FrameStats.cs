using System.Diagnostics;

namespace Ghostty.Helpers;

/// Frames-per-second logging for the CPU presentation path, enabled with
/// GHOSTTY_WIN_FPS=1. The GPU path presents on libghostty's render thread
/// and logs its own rate ("dxinterop: presented N frames").
internal static class FrameStats
{
    public static readonly bool Enabled = !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("GHOSTTY_WIN_FPS"));

    private static readonly Stopwatch Clock = Stopwatch.StartNew();
    private static int _frames;

    public static void Count()
    {
        _frames++;
        double s = Clock.Elapsed.TotalSeconds;
        if (s < 0.5) return;
        Log.Info($"cpu present: {_frames / s:0.0} fps");
        _frames = 0;
        Clock.Restart();
    }
}
