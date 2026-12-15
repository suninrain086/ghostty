using Ghostty.Core;
using Ghostty.Helpers;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml.Controls;

namespace Ghostty.Features.Terminal;

/// Owns every terminal window: creating them, the order they were last
/// used in, undo of closed tabs and windows, quitting, and saving and
/// restoring the window layout. The AppDelegate and the window
/// controllers' shared state in the macOS host.
internal sealed class TerminalManager
{
    private static TerminalManager? _instance;
    public static TerminalManager Instance =>
        _instance ?? throw new InvalidOperationException("TerminalManager not initialized");

    private readonly DispatcherQueue _dispatcher;
    private readonly ExpiringUndoManager _undo;

    /// Windows, most recently active first.
    private readonly List<TerminalWindow> _windows = [];

    /// Raised when the last window closed and nothing can bring one back.
    public event Action? AllWindowsClosed;

    /// Set while quitting: closing windows then is not undoable.
    public bool Quitting { get; private set; }

    public TerminalManager(DispatcherQueue dispatcher)
    {
        _dispatcher = dispatcher;
        _undo = new ExpiringUndoManager(dispatcher);
        _instance = this;
        if (GhosttyApp.Current is { } app)
            app.ConfigChanged += () =>
            {
                foreach (var w in _windows.Where(w => !w.IsClosed))
                {
                    w.ApplyBackground();
                    w.UpdateTitleBar();
                }
            };
    }

    public IReadOnlyList<TerminalWindow> Windows => _windows;

    public TerminalWindow? MainWindow => _windows.FirstOrDefault(w => !w.IsClosed);

    //---------------------------------------------------------------
    // Windows

    /// An empty window, not yet shown.
    public TerminalWindow CreateWindow(bool quick = false)
    {
        var window = new TerminalWindow();
        if (quick)
        {
            // The quick terminal is not a regular window: it is not in the
            // window list (layout save, quit counting, goto_window), so
            // closing the last regular window still exits.
            _quick = window;
            window.Closed += (_, _) =>
            {
                if (_quick == window) _quick = null;
            };
            return window;
        }
        _windows.Add(window);
        window.Closed += (_, _) => OnWindowClosed(window);
        return window;
    }

    private TerminalWindow? _quick;

    /// Regular windows plus the quick terminal, for things that act on
    /// any terminal (drag and drop, the palette's Focus entries, toasts).
    public IEnumerable<TerminalWindow> AllWindows =>
        _quick is { IsClosed: false } q ? _windows.Append(q) : _windows;

    /// A new window with one tab, cascaded from the main window.
    public TerminalWindow NewWindow(TerminalTab? inheritFrom = null, string? workingDirectory = null)
    {
        var from = MainWindow;
        var window = CreateWindow();
        var tab = new TerminalTab(new TerminalSurface.Options
        {
            InheritFrom = workingDirectory is null ? inheritFrom?.Surface.Handle ?? 0 : 0,
            Context = Native.SURFACE_CONTEXT_WINDOW,
            WorkingDirectory = workingDirectory,
        });
        AttachTab(window, tab, 0);
        if (from is not null) Cascade(window, from);
        window.Activate();
        window.ApplyInitialState();
        return window;
    }

    public void AttachTab(TerminalWindow window, TerminalTab tab, int index, bool select = true) =>
        window.AddTab(tab, index, select);

    public TerminalWindow? FindWindow(WindowId id) =>
        _windows.FirstOrDefault(w => !w.IsClosed && w.AppWindow.Id == id);

    public void OnWindowActivated(TerminalWindow window)
    {
        _windows.Remove(window);
        _windows.Insert(0, window);
    }

    private void OnWindowClosed(TerminalWindow window)
    {
        _windows.Remove(window);
        MaybeExit();
    }

    public bool IsLastOpenWindow(TerminalWindow window) =>
        _windows.All(w => w == window || w.IsClosed);

    /// Exit once no window is open. Closed tabs held for undo cannot come
    /// back then (there is no window to run the undo keybind in), so they
    /// are released.
    private void MaybeExit()
    {
        if (_windows.Count > 0) return;
        _dispatcher.TryEnqueue(() =>
        {
            if (_windows.Count > 0) return;
            Log.Info("last window closed, exiting");
            _quick?.CloseNow();
            _undo.ExpireAll();
            AllWindowsClosed?.Invoke();
        });
    }

    /// goto_window: activate the next or previous window.
    public bool GotoWindow(TerminalWindow from, int step)
    {
        var open = _windows.Where(w => !w.IsClosed).OrderBy(w => w.AppWindow.Id.Value).ToList();
        if (open.Count <= 1) return false;
        int i = open.IndexOf(from);
        var target = open[((i + step) % open.Count + open.Count) % open.Count];
        _dispatcher.TryEnqueue(target.Activate);
        return true;
    }

    /// move_tab_to_new_window, the tab menu item, or a tab dragged out of
    /// the strip (at gives the new window's top-left on screen).
    public void MoveTabToNewWindow(TerminalTab tab, Windows.Graphics.PointInt32? at = null)
    {
        var source = tab.Window;
        if (source is null || source.Tabs.Count <= 1) return;
        source.RemoveTab(tab);
        var window = CreateWindow();
        AttachTab(window, tab, 0);
        if (at is { } p)
        {
            var size = source.AppWindow.Size;
            window.AppWindow.MoveAndResize(new Windows.Graphics.RectInt32(p.X, p.Y, size.Width, size.Height));
        }
        else
        {
            Cascade(window, source);
        }
        window.Activate();
    }

    /// The topmost other window whose tab strip is under the screen point.
    /// _windows is in most-recently-active order, a fair stand-in for z-order.
    public TerminalWindow? WindowWithStripAt(int x, int y, TerminalWindow except) =>
        AllWindows.FirstOrDefault(w => w != except && !w.IsClosed && w.StripContains(x, y));

    private static void Cascade(TerminalWindow window, TerminalWindow from)
    {
        var p = from.AppWindow.Position;
        var s = from.AppWindow.Size;
        int offset = (int)Math.Round(28 * Win32.ScaleFor(from.Hwnd));
        window.AppWindow.MoveAndResize(new Windows.Graphics.RectInt32(p.X + offset, p.Y + offset, s.Width, s.Height));
    }

    //---------------------------------------------------------------
    // Undo

    public bool CanUndo => _undo.CanUndo;
    public string? UndoName => _undo.UndoName;

    private TimeSpan UndoTimeout => GhosttyApp.Current?.Config.UndoTimeout ?? TimeSpan.FromSeconds(5);

    /// Called inside the tick (undo keybind): answer now, act later.
    public bool Undo()
    {
        if (!_undo.CanUndo) return false;
        _dispatcher.TryEnqueue(_undo.Undo);
        return true;
    }

    public bool Redo()
    {
        if (!_undo.CanRedo) return false;
        _dispatcher.TryEnqueue(_undo.Redo);
        return true;
    }

    //---------------------------------------------------------------
    // Notification targets

    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<Splits.TerminalPane, string> _ids = new();
    private readonly Dictionary<string, WeakReference<Splits.TerminalPane>> _byId = [];

    /// A stable id for a pane, for toast click-through.
    public string IdOf(Splits.TerminalPane pane)
    {
        if (_ids.TryGetValue(pane, out var id)) return id;
        id = Guid.NewGuid().ToString("N");
        _ids.Add(pane, id);
        _byId[id] = new WeakReference<Splits.TerminalPane>(pane);
        return id;
    }

    /// A toast was clicked: bring its terminal to the front.
    public void FocusPaneById(string id)
    {
        if (!_byId.TryGetValue(id, out var weak) || !weak.TryGetTarget(out var pane)) return;
        foreach (var w in AllWindows.Where(w => !w.IsClosed))
        {
            var tab = w.Tabs.FirstOrDefault(t => t.Panes.Contains(pane));
            if (tab is null) continue;
            w.SelectTab(tab);
            tab.FocusPane(pane);
            Win32.ForceForeground(w.Hwnd);
            w.Activate();
            return;
        }
    }

    /// Any other undoable operation (split changes).
    public void RegisterUndo(string name, Func<Action?> undo, Action expire) =>
        _undo.Register(name, UndoTimeout, undo, expire);

    public void RegisterUndoTabClose(TerminalWindow window, TerminalTab tab, int index) =>
        RegisterUndoTabsClose(window, [tab], [index], "Close Tab");

    public void RegisterUndoTabsClose(TerminalWindow window, List<TerminalTab> tabs, List<int> indexes, string name)
    {
        _undo.Register(name, UndoTimeout,
            undo: () =>
            {
                // Back into the same window if it is still open, else into
                // the most recent one, else a new one.
                var target = !window.IsClosed ? window : MainWindow ?? CreateWindow();
                for (int i = 0; i < tabs.Count; i++)
                    AttachTab(target, tabs[i], indexes[i], select: i == tabs.Count - 1);
                target.Activate();
                return () =>
                {
                    foreach (var t in tabs) t.Window?.CloseTab(t, undoable: false);
                };
            },
            expire: () =>
            {
                foreach (var t in tabs) t.Close();
            });
    }

    public void RegisterUndoWindowClose(List<TerminalTab> tabs, int selected, Windows.Graphics.RectInt32 bounds, string? titleOverride)
    {
        _undo.Register("Close Window", UndoTimeout,
            undo: () =>
            {
                var window = CreateWindow();
                for (int i = 0; i < tabs.Count; i++) AttachTab(window, tabs[i], i, select: i == selected);
                window.TitleOverride = titleOverride;
                window.AppWindow.MoveAndResize(bounds);
                window.Activate();
                return window.CloseNow;
            },
            expire: () =>
            {
                foreach (var t in tabs) t.Close();
            });
    }

    public static Windows.Graphics.RectInt32 CaptureBounds(TerminalWindow window)
    {
        var p = window.AppWindow.Position;
        var s = window.AppWindow.Size;
        return new Windows.Graphics.RectInt32(p.X, p.Y, s.Width, s.Height);
    }

    //---------------------------------------------------------------
    // Quit

    /// quit, or close_all_windows: confirm once if any terminal is busy,
    /// then close everything. Quitting also saves the window layout.
    public async void Quit(bool closeAllOnly = false)
    {
        var open = _windows.Where(w => !w.IsClosed).ToList();
        var busy = open.Where(w => w.NeedsConfirmQuit).ToList();
        if (busy.Count > 0)
        {
            var host = busy[0];
            host.Activate();
            bool ok = closeAllOnly
                ? await host.ConfirmAsync("Close All Windows?",
                    "All terminal sessions will be terminated.", "Close All Windows")
                : await host.ConfirmAsync("Quit Ghostty?",
                    "The terminal still has a running process. If you quit, the process will be killed.", "Terminate");
            if (!ok) return;
        }

        if (!closeAllOnly)
        {
            Quitting = true;
            if (SessionStore.ShouldSave()) SessionStore.Save(open);
        }
        foreach (var w in open) w.CloseNow();
    }
}
