using Ghostty.Core;
using Ghostty.Features.CommandPalette;
using Microsoft.UI.Xaml;

namespace Ghostty.Features.Terminal;

/// The command palette (toggle_command_palette).
internal sealed partial class TerminalWindow
{
    private CommandPalette.CommandPalette? _palette;

    /// Actions the palette does not offer on Windows: no tab overview, no
    /// GTK inspector, and the macOS-only ones.
    private static readonly HashSet<string> UnsupportedActions =
    [
        "toggle_tab_overview",
        "show_gtk_inspector",
        "toggle_secure_input",
        "toggle_visibility",
        "check_for_updates",
    ];

    public void ToggleCommandPalette(TerminalTab tab)
    {
        _palette ??= CreatePalette();
        if (_palette.IsOpen)
        {
            _palette.Close();
            return;
        }
        _palette.Open(PaletteOptions(tab));
    }

    private CommandPalette.CommandPalette CreatePalette()
    {
        var p = new CommandPalette.CommandPalette();
        Microsoft.UI.Xaml.Controls.Grid.SetRowSpan(p, 2);
        ((Microsoft.UI.Xaml.Controls.Grid)Content).Children.Add(p);
        p.Closed += FocusSelected;
        return p;
    }

    private List<CommandOption> PaletteOptions(TerminalTab tab)
    {
        var options = new List<CommandOption>();
        var config = GhosttyApp.Current?.Config;
        var surface = tab.Surface;

        // Configured entries (the core fills in the defaults).
        if (config is not null)
        {
            foreach (var c in config.CommandPaletteEntries())
            {
                if (UnsupportedActions.Contains(c.ActionKey)) continue;
                string action = c.Action;
                options.Add(new CommandOption
                {
                    Title = c.Title,
                    Description = c.Description,
                    Shortcut = config.ShortcutFor(action),
                    Run = () => surface.PerformAction(action),
                });
            }
        }

        // Host commands the core does not list.
        options.Add(new CommandOption
        {
            Title = "About Ghostty",
            Description = "Show the version and links to the docs.",
            Run = About.AboutWindow.Show,
        });
        bool menu = Helpers.ShellIntegration.ExplorerMenuInstalled();
        options.Add(new CommandOption
        {
            Title = menu ? "Remove \"Open in Ghostty\" from Explorer" : "Add \"Open in Ghostty\" to Explorer",
            Description = "The folder right-click menu in File Explorer.",
            Run = menu ? Helpers.ShellIntegration.UninstallExplorerMenu : Helpers.ShellIntegration.InstallExplorerMenu,
        });

        // Jump to any terminal in any window.
        foreach (var window in TerminalManager.Instance.AllWindows.Where(w => !w.IsClosed))
        {
            foreach (var t in window.Tabs)
            {
                foreach (var pane in t.Panes)
                {
                    string title = t.TitleOverride ?? (string.IsNullOrEmpty(pane.Title) ? t.Title : pane.Title);
                    var pwd = SessionStore.PathFromPwd(pane.Surface.Pwd);
                    var w = window;
                    var target = t;
                    var p = pane;
                    options.Add(new CommandOption
                    {
                        Title = "Focus: " + (string.IsNullOrEmpty(title) ? "Untitled" : title),
                        Subtitle = pwd is not null && !title.Contains(pwd) ? pwd : null,
                        Color = t.Color.DisplayColor(),
                        Run = () =>
                        {
                            w.SelectTab(target);
                            target.FocusPane(p);
                            w.Activate();
                        },
                    });
                }
            }
        }

        // Sort as macOS does: ":" sorts before space, so "Foo:" comes
        // before "Foo Bar".
        static string Key(string s) => s.Replace(':', '\t');
        return options.OrderBy(o => Key(o.Title), StringComparer.OrdinalIgnoreCase).ToList();
    }
}
