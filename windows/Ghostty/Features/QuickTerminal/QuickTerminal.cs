using Ghostty.Core;
using Ghostty.Features.Terminal;
using Ghostty.Helpers;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;

namespace Ghostty.Features.QuickTerminal;

/// The quick terminal (toggle_quick_terminal), as the macOS host's
/// QuickTerminalController: a borderless, always-on-top window docked to
/// an edge of a screen that slides in and out. It keeps its terminal
/// while hidden. Not a regular window: it is not in the taskbar, not
/// saved with the window layout, and quitting does not count it.
internal sealed class QuickTerminal
{
    private static QuickTerminal? _instance;
    public static QuickTerminal Instance => _instance ??= new QuickTerminal();

    private TerminalWindow? _window;
    private bool _visible;
    private bool _animating;
    private DispatcherQueueTimer? _timer;

    public bool IsVisible => _visible;

    public void Toggle()
    {
        if (_animating) return;
        if (_visible) Hide();
        else Show();
    }

    private TerminalWindow EnsureWindow()
    {
        if (_window is { IsClosed: false }) return _window;
        var w = TerminalManager.Instance.CreateWindow(quick: true);
        var tab = new TerminalTab(new TerminalSurface.Options { Context = Native.SURFACE_CONTEXT_WINDOW });
        w.AddTab(tab, 0, select: true);
        w.MakeQuick();
        w.Deactivated += OnFocusLost;
        ForegroundWatcher.Start(hwnd =>
        {
            // Another window came to the front. WinUI does not always send
            // the quick window a deactivation (it is topmost and stays on
            // top), so watch the foreground window directly.
            if (_window is { IsClosed: false } q && hwnd != q.Hwnd && !IsOwnedBy(hwnd, q.Hwnd)) OnFocusLost();
        });
        w.Closed += (_, _) =>
        {
            // The terminal exited (or close_window): start fresh next time.
            if (_window == w) _window = null;
            _visible = false;
        };
        _window = w;
        return w;
    }

    private void OnFocusLost()
    {
        if (_visible && !_animating && (GhosttyApp.Current?.Config.QuickTerminalAutohide ?? false)) Hide();
    }

    /// Dialogs and flyouts of the quick window are separate top-level
    /// windows owned by it; focusing them is not leaving it.
    private static bool IsOwnedBy(nint hwnd, nint owner)
    {
        for (int i = 0; i < 8 && hwnd != 0; i++)
        {
            if (hwnd == owner) return true;
            hwnd = Win32.GetWindow(hwnd, 4 /* GW_OWNER */);
        }
        return false;
    }

    public void Show()
    {
        var w = EnsureWindow();
        var config = GhosttyApp.Current?.Config;
        string position = config?.QuickTerminalPosition ?? "top";
        var area = TargetArea(config?.QuickTerminalScreen ?? "main").WorkArea;
        var frame = Frame(position, area, config?.QuickTerminalSize ?? (null, null));
        var hidden = Offscreen(position, frame, area);

        _visible = true;
        w.AppWindow.MoveAndResize(hidden);
        w.AppWindow.Show();
        Win32.ForceForeground(w.Hwnd);
        w.Activate();
        Animate(w, hidden, frame, config?.QuickTerminalAnimationDuration ?? 0.2, () =>
        {
            w.SelectedTab?.FocusCurrent();
        });
    }

    public void Hide()
    {
        if (_window is not { IsClosed: false } w) return;
        var config = GhosttyApp.Current?.Config;
        string position = config?.QuickTerminalPosition ?? "top";
        var p = w.AppWindow.Position;
        var s = w.AppWindow.Size;
        var from = new Windows.Graphics.RectInt32(p.X, p.Y, s.Width, s.Height);
        var area = DisplayArea.GetFromWindowId(w.AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        var to = Offscreen(position, from, area);
        _visible = false;
        Animate(w, from, to, config?.QuickTerminalAnimationDuration ?? 0.2, () => w.AppWindow.Hide());
    }

    /// The display to use: the one with the pointer, or the one the
    /// system considers primary.
    private static DisplayArea TargetArea(string screen)
    {
        if (screen == "mouse" && Win32.GetCursorPos(out var pt))
            return DisplayArea.GetFromPoint(new Windows.Graphics.PointInt32(pt.x, pt.y), DisplayAreaFallback.Primary);
        return DisplayArea.Primary;
    }

    /// The window rectangle on screen, from quick-terminal-position and
    /// -size, with the macOS defaults (400 px deep, 800x400 centered).
    /// Sizes are in physical pixels, as the work area is.
    private static Windows.Graphics.RectInt32 Frame(string position, Windows.Graphics.RectInt32 a,
        (GhosttyConfig.QuickSize? Primary, GhosttyConfig.QuickSize? Secondary) size)
    {
        double scale = Win32.ScaleForPoint(a.X + a.Width / 2, a.Y + a.Height / 2);
        double Px(GhosttyConfig.QuickSize? s, double parent, double fallbackDips) =>
            s is { } v ? (v.Percent ? v.Of(parent) : v.Value * scale) : fallbackDips * scale;

        double w, h;
        switch (position)
        {
            case "left":
            case "right":
                w = Px(size.Primary, a.Width, 400);
                h = size.Secondary is { } sh ? Px(sh, a.Height, 0) : a.Height;
                break;
            case "center":
                bool landscape = a.Width >= a.Height;
                w = landscape ? Px(size.Primary, a.Width, 800) : Px(size.Secondary, a.Width, 400);
                h = landscape ? Px(size.Secondary, a.Height, 400) : Px(size.Primary, a.Height, 800);
                break;
            default: // top, bottom
                w = size.Secondary is { } sw ? Px(sw, a.Width, 0) : a.Width;
                h = Px(size.Primary, a.Height, 400);
                break;
        }
        int iw = (int)Math.Round(Math.Min(w, a.Width)), ih = (int)Math.Round(Math.Min(h, a.Height));
        int x = a.X + (a.Width - iw) / 2, y = a.Y + (a.Height - ih) / 2;
        switch (position)
        {
            case "top": y = a.Y; break;
            case "bottom": y = a.Y + a.Height - ih; break;
            case "left": x = a.X; break;
            case "right": x = a.X + a.Width - iw; break;
        }
        return new Windows.Graphics.RectInt32(x, y, iw, ih);
    }

    /// Where the window slides from and to: just past its edge. Centered
    /// terminals do not slide.
    private static Windows.Graphics.RectInt32 Offscreen(string position, Windows.Graphics.RectInt32 f, Windows.Graphics.RectInt32 a) => position switch
    {
        "top" => f with { Y = a.Y - f.Height },
        "bottom" => f with { Y = a.Y + a.Height },
        "left" => f with { X = a.X - f.Width },
        "right" => f with { X = a.X + a.Width },
        _ => f,
    };

    private void Animate(TerminalWindow w, Windows.Graphics.RectInt32 from, Windows.Graphics.RectInt32 to, double seconds, Action done)
    {
        _timer?.Stop();
        if (seconds <= 0 || from == to)
        {
            w.AppWindow.MoveAndResize(to);
            done();
            return;
        }
        _animating = true;
        var start = DateTime.UtcNow;
        _timer = w.DispatcherQueue.CreateTimer();
        _timer.Interval = TimeSpan.FromMilliseconds(8);
        _timer.Tick += (t, _) =>
        {
            double k = Math.Min(1, (DateTime.UtcNow - start).TotalSeconds / seconds);
            double e = 1 - Math.Pow(1 - k, 3); // ease out
            int Lerp(int a, int b) => (int)Math.Round(a + (b - a) * e);
            if (!w.IsClosed)
                w.AppWindow.Move(new Windows.Graphics.PointInt32(Lerp(from.X, to.X), Lerp(from.Y, to.Y)));
            if (k < 1) return;
            t.Stop();
            _animating = false;
            if (!w.IsClosed)
            {
                w.AppWindow.MoveAndResize(to);
                done();
            }
        };
        _timer.Start();
    }
}
