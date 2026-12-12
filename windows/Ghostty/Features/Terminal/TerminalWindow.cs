using Ghostty.Core;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using WinRT.Interop;

namespace Ghostty.Features.Terminal;

/// One top-level window with one terminal surface. M2 turns this into
/// the tabbed TerminalController equivalent.
internal sealed class TerminalWindow : Window
{
    private readonly TerminalSurface _surface;

    public TerminalWindow()
    {
        Title = "Ghostty";
        SystemBackdrop = new MicaBackdrop();

        var hwnd = WindowNative.GetWindowHandle(this);
        AppWindow.Resize(new Windows.Graphics.SizeInt32(1100, 700));
        var icon = Path.Combine(AppContext.BaseDirectory, "Assets", "Ghostty.ico");
        if (File.Exists(icon)) AppWindow.SetIcon(icon);

        _surface = new TerminalSurface { WindowHandle = hwnd };
        _surface.TitleChanged += t => Title = string.IsNullOrEmpty(t) ? "Ghostty" : t;
        _surface.CloseRequested += _ => Close();

        Content = new Grid
        {
            Background = new SolidColorBrush(Colors.Black),
            Children = { _surface },
        };

        Activated += (_, e) =>
            GhosttyApp.Current?.SetFocus(e.WindowActivationState != WindowActivationState.Deactivated);
        Closed += (_, _) =>
        {
            Helpers.Log.Info("window closed");
            _surface.Close();
        };
    }
}
