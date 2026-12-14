using System.Text.Json;
using Ghostty.Core;
using Ghostty.Features.Splits;
using Ghostty.Helpers;
using Microsoft.UI.Windowing;

namespace Ghostty.Features.Terminal;

/// Saves the window layout on quit and restores it on the next launch,
/// as TerminalRestorable does in the macOS host: window frames, tabs,
/// their working directories, title overrides and colors. Terminal
/// contents are not saved.
///
/// window-save-state: "never" saves nothing; "default" saves when the
/// app quits (quit action) with windows open; "always" also saves when
/// the last window is closed.
internal static class SessionStore
{
    public sealed class TabState
    {
        /// Version 1 (no splits): the tab's one terminal directory.
        public string? Pwd { get; set; }
        public string? TitleOverride { get; set; }
        public int Color { get; set; }

        /// The split layout; null in version 1 files.
        public PaneNode? Root { get; set; }

        /// The focused pane's index in leaf order.
        public int Focused { get; set; }
    }

    /// A split tree node: a pane (Split null) or a split with two children.
    public sealed class PaneNode
    {
        public string? Pwd { get; set; }
        public string? TitleOverride { get; set; }

        /// "horizontal" or "vertical" for a split, null for a pane.
        public string? Split { get; set; }
        public double Ratio { get; set; }
        public PaneNode? Left { get; set; }
        public PaneNode? Right { get; set; }
    }

    public sealed class WindowState
    {
        public int X { get; set; }
        public int Y { get; set; }
        public int Width { get; set; }
        public int Height { get; set; }
        public bool Maximized { get; set; }
        public int Selected { get; set; }
        public string? TitleOverride { get; set; }
        public List<TabState> Tabs { get; set; } = [];
    }

    public sealed class State
    {
        /// 1: one terminal per tab. 2: tabs carry a split layout (Root).
        /// Version 1 files still load.
        public int Version { get; set; } = 2;
        public List<WindowState> Windows { get; set; } = [];
    }

    private static string FilePath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "ghostty", "window-state.json");

    private static string Mode => GhosttyApp.Current?.Config.WindowSaveState ?? "default";

    public static bool ShouldSave() => Mode != "never";

    /// Saving when the user closed the last window themselves.
    public static bool ShouldSaveOnLastWindowClose() => Mode == "always";

    public static void Save(IEnumerable<TerminalWindow> windows)
    {
        var state = new State();
        foreach (var w in windows)
        {
            if (w.IsClosed || w.Tabs.Count == 0) continue;
            var bounds = TerminalManager.CaptureBounds(w);
            bool maximized = w.AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Maximized };
            state.Windows.Add(new WindowState
            {
                X = bounds.X,
                Y = bounds.Y,
                Width = bounds.Width,
                Height = bounds.Height,
                Maximized = maximized,
                Selected = Math.Max(0, w.SelectedIndex),
                TitleOverride = w.TitleOverride,
                Tabs = w.Tabs.Select(t => new TabState
                {
                    Pwd = t.Surface.Pwd,
                    TitleOverride = t.TitleOverride,
                    Color = (int)t.Color,
                    Root = t.Tree.Root is { } root ? SaveNode(root) : null,
                    Focused = Math.Max(0, t.Panes.ToList().IndexOf(t.FocusedPane)),
                }).ToList(),
            });
        }

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(state, new JsonSerializerOptions { WriteIndented = true }));
            Log.Info($"saved {state.Windows.Count} windows");
        }
        catch (Exception e)
        {
            Log.Info($"saving window state failed: {e.Message}");
        }
    }

    private static PaneNode SaveNode(SplitTree<TerminalPane>.Node node) => node switch
    {
        SplitTree<TerminalPane>.Leaf l => new PaneNode
        {
            Pwd = l.View.Surface.Pwd,
            TitleOverride = l.View.TitleOverride,
        },
        SplitTree<TerminalPane>.Split s => new PaneNode
        {
            Split = s.Direction == SplitTree<TerminalPane>.Direction.Horizontal ? "horizontal" : "vertical",
            Ratio = s.Ratio,
            Left = SaveNode(s.Left),
            Right = SaveNode(s.Right),
        },
        _ => new PaneNode(),
    };

    public static void Clear()
    {
        try
        {
            if (File.Exists(FilePath)) File.Delete(FilePath);
        }
        catch (Exception e)
        {
            Log.Info($"clearing window state failed: {e.Message}");
        }
    }

    /// Read and delete the saved state, so a crash during restore does
    /// not restore the same state again.
    public static State? Take()
    {
        if (!ShouldSave() || !File.Exists(FilePath)) return null;
        try
        {
            var state = JsonSerializer.Deserialize<State>(File.ReadAllText(FilePath));
            Clear();
            return state is { Windows.Count: > 0 } ? state : null;
        }
        catch (Exception e)
        {
            Log.Info($"reading window state failed: {e.Message}");
            Clear();
            return null;
        }
    }

    /// Open the saved windows. Returns false if there was nothing to restore.
    public static bool Restore(TerminalManager manager)
    {
        var state = Take();
        if (state is null) return false;

        int opened = 0;
        foreach (var ws in state.Windows)
        {
            if (ws.Tabs.Count == 0) continue;
            var window = manager.CreateWindow();
            for (int i = 0; i < ws.Tabs.Count; i++)
            {
                var ts = ws.Tabs[i];
                int context = i == 0 ? Native.SURFACE_CONTEXT_WINDOW : Native.SURFACE_CONTEXT_TAB;
                var tab = ts.Root is { } root
                    ? TerminalTab.FromLayout(root, context)
                    : new TerminalTab(new TerminalSurface.Options
                    {
                        Context = context,
                        WorkingDirectory = PathFromPwd(ts.Pwd),
                    });
                tab.TitleOverride = ts.TitleOverride;
                tab.Color = Enum.IsDefined(typeof(TerminalTabColor), ts.Color) ? (TerminalTabColor)ts.Color : TerminalTabColor.None;
                tab.FocusPaneAt(ts.Focused);
                manager.AttachTab(window, tab, i, select: i == Math.Clamp(ws.Selected, 0, ws.Tabs.Count - 1));
            }
            window.TitleOverride = ws.TitleOverride;
            if (ws.Width > 0 && ws.Height > 0 && OnSomeScreen(ws))
                window.AppWindow.MoveAndResize(new Windows.Graphics.RectInt32(ws.X, ws.Y, ws.Width, ws.Height));
            window.Activate();
            if (ws.Maximized && window.AppWindow.Presenter is OverlappedPresenter p) p.Maximize();
            opened++;
        }
        Log.Info($"restored {opened} windows");
        return opened > 0;
    }

    /// Skip saved positions that are no longer on any monitor (the
    /// display was unplugged); the window then opens at the default spot.
    private static bool OnSomeScreen(WindowState ws)
    {
        var area = DisplayArea.GetFromRect(
            new Windows.Graphics.RectInt32(ws.X, ws.Y, ws.Width, ws.Height),
            DisplayAreaFallback.None);
        return area is not null;
    }

    /// OSC 7 reports a file:// URL (file://host/C:/path); the shell's
    /// working directory option wants a plain path.
    public static string? PathFromPwd(string? pwd)
    {
        if (string.IsNullOrEmpty(pwd)) return null;
        if (!pwd.StartsWith("file://", StringComparison.OrdinalIgnoreCase)) return NormalizePath(pwd);
        if (!Uri.TryCreate(pwd, UriKind.Absolute, out var uri)) return null;
        return NormalizePath(Uri.UnescapeDataString(uri.AbsolutePath));
    }

    /// The core reports the URL's path part, which for Windows is /C:/x.
    private static string NormalizePath(string path)
    {
        if (path.Length >= 3 && path[0] == '/' && path[2] == ':') path = path[1..];
        return path.Replace('/', Path.DirectorySeparatorChar);
    }
}
