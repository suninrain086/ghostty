using Microsoft.UI.Xaml;
using WinRT.Interop;

namespace Ghostty.Helpers;

internal static class WindowExtensions
{
    /// Resize to a size in logical pixels (DIPs). AppWindow.Resize takes
    /// physical pixels, so at 250% scale a "1100x700" window would come
    /// out at 440x280 logical pixels.
    public static void ResizeDips(this Window window, double width, double height)
    {
        double scale = Win32.ScaleFor(WindowNative.GetWindowHandle(window));
        window.AppWindow.Resize(new Windows.Graphics.SizeInt32(
            (int)Math.Round(width * scale),
            (int)Math.Round(height * scale)));
    }
}
