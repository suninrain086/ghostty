using Microsoft.Win32;
using Windows.UI.StartScreen;

namespace Ghostty.Helpers;

/// Windows shell entry points: the taskbar jump list (as the macOS Dock
/// menu: New Window, New Tab) and the Explorer context menu ("Open in
/// Ghostty", as the macOS Finder service "New Ghostty Window/Tab Here").
internal static class ShellIntegration
{
    private static string Exe => Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "Ghostty.exe");

    /// Set the jump list tasks. Best effort: needs the app identity that
    /// the Windows App SDK gives an unpackaged app.
    public static async Task SetJumpListAsync()
    {
        try
        {
            if (!JumpList.IsSupported()) return;
            var list = await JumpList.LoadCurrentAsync();
            list.Items.Clear();
            var w = JumpListItem.CreateWithArguments("--new-window", "New Window");
            w.Description = "Open a new Ghostty window";
            var t = JumpListItem.CreateWithArguments("--new-tab", "New Tab");
            t.Description = "Open a new tab in the current Ghostty window";
            list.Items.Add(w);
            list.Items.Add(t);
            await list.SaveAsync();
        }
        catch (Exception e)
        {
            Log.Info($"jump list: {e.Message}");
        }
    }

    // Explorer verbs under HKCU (no admin): right-clicking a folder, and
    // right-clicking the background of an open folder.
    private const string FolderKey = @"Software\Classes\Directory\shell\Ghostty";
    private const string BackgroundKey = @"Software\Classes\Directory\Background\shell\Ghostty";

    public static bool ExplorerMenuInstalled()
    {
        using var k = Registry.CurrentUser.OpenSubKey(FolderKey);
        return k is not null;
    }

    /// Add "Open in Ghostty" to the Explorer context menu for folders.
    public static void InstallExplorerMenu()
    {
        void Add(string key, string arg)
        {
            using var k = Registry.CurrentUser.CreateSubKey(key);
            k.SetValue("", "Open in Ghostty");
            k.SetValue("Icon", $"\"{Exe}\",0");
            using var c = k.CreateSubKey("command");
            c.SetValue("", $"\"{Exe}\" --new-window \"--working-directory={arg}\"");
        }
        Add(FolderKey, "%V");
        Add(BackgroundKey, "%V");
        Log.Info("explorer menu installed");
    }

    public static void UninstallExplorerMenu()
    {
        Registry.CurrentUser.DeleteSubKeyTree(FolderKey, throwOnMissingSubKey: false);
        Registry.CurrentUser.DeleteSubKeyTree(BackgroundKey, throwOnMissingSubKey: false);
        Log.Info("explorer menu removed");
    }

    /// What a launch's arguments ask for.
    public readonly record struct LaunchRequest(bool NewTab, string? WorkingDirectory);

    public static LaunchRequest Parse(string[] args)
    {
        bool tab = false;
        string? wd = null;
        foreach (var a in args)
        {
            if (a == "--new-tab") tab = true;
            else if (a == "--new-window") tab = false;
            else if (a.StartsWith("--working-directory=", StringComparison.Ordinal))
                wd = a["--working-directory=".Length..].Trim('"');
        }
        // Explorer passes a drive root as C:\ and a quote-escaped trailing
        // backslash can come through as C:" ; normalize.
        if (wd is not null && wd.EndsWith(':')) wd += '\\';
        return new LaunchRequest(tab, wd);
    }
}
