using System.Runtime.InteropServices;
using Ghostty.Helpers;

namespace Ghostty.Core;

/// An owned libghostty config handle plus typed accessors for the values
/// the host reads. Plays the role of Ghostty.Config in the macOS host.
internal sealed unsafe class GhosttyConfig : IDisposable
{
    public nint Handle { get; private set; }

    /// Diagnostics from loading (bad keys, bad values, missing files).
    public IReadOnlyList<string> Diagnostics { get; }

    private GhosttyConfig(nint handle)
    {
        Handle = handle;
        var list = new List<string>();
        uint n = Native.ghostty_config_diagnostics_count(handle);
        for (uint i = 0; i < n; i++)
        {
            var d = Native.ghostty_config_get_diagnostic(handle, i);
            var msg = Native.Utf8(d.Message);
            if (!string.IsNullOrEmpty(msg)) list.Add(msg);
        }
        Diagnostics = list;
    }

    /// Load the default config files (and their config-file includes).
    public static GhosttyConfig Load()
    {
        nint config = Native.ghostty_config_new();
        if (config == 0) throw new InvalidOperationException("ghostty_config_new failed");
        Native.ghostty_config_load_default_files(config);
        Native.ghostty_config_load_recursive_files(config);
        Native.ghostty_config_finalize(config);
        var result = new GhosttyConfig(config);
        foreach (var d in result.Diagnostics) Log.Info($"config: {d}");
        return result;
    }

    /// The default config plus extra lines on top (for host overrides
    /// such as toggle_background_opacity). The caller disposes it.
    public static GhosttyConfig LoadWithOverrides(string lines)
    {
        nint config = Native.ghostty_config_new();
        if (config == 0) throw new InvalidOperationException("ghostty_config_new failed");
        Native.ghostty_config_load_default_files(config);
        Native.ghostty_config_load_recursive_files(config);
        var path = Path.Combine(Path.GetTempPath(), $"ghostty-override-{Environment.ProcessId}.conf");
        try
        {
            File.WriteAllText(path, lines);
            Native.ghostty_config_load_file(config, path);
        }
        finally
        {
            try { File.Delete(path); } catch { }
        }
        Native.ghostty_config_finalize(config);
        return new GhosttyConfig(config);
    }

    /// Take ownership of a clone of a config libghostty owns (from a
    /// config_change action, which is only valid during the callback).
    public static GhosttyConfig CloneOf(nint config)
    {
        nint clone = Native.ghostty_config_clone(config);
        if (clone == 0) throw new InvalidOperationException("ghostty_config_clone failed");
        return new GhosttyConfig(clone);
    }

    /// Path of the main config file, creating it from the template if it
    /// does not exist (what "Open Config" opens).
    public static string? OpenPath()
    {
        var s = Native.ghostty_config_open_path();
        try
        {
            if (s.Ptr == null || s.Len == 0) return null;
            return System.Text.Encoding.UTF8.GetString(s.Ptr, checked((int)s.Len));
        }
        finally
        {
            Native.ghostty_string_free(s);
        }
    }

    public bool GetBool(string key, bool fallback)
    {
        byte v = 0;
        return Get(key, &v) ? v != 0 : fallback;
    }

    public uint GetUInt(string key, uint fallback)
    {
        uint v = 0;
        return Get(key, &v) ? v : fallback;
    }

    public ulong GetULong(string key, ulong fallback)
    {
        ulong v = 0;
        return Get(key, &v) ? v : fallback;
    }

    /// Strings and enums (returned by their tag name).
    public string? GetString(string key)
    {
        byte* v = null;
        return Get(key, &v) ? Native.Utf8(v) : null;
    }

    private bool Get(string key, void* ptr)
    {
        if (Handle == 0) return false;
        int len = System.Text.Encoding.UTF8.GetByteCount(key);
        byte* buf = stackalloc byte[len + 1];
        System.Text.Encoding.UTF8.GetBytes(key, new Span<byte>(buf, len));
        buf[len] = 0;
        return Native.ghostty_config_get(Handle, ptr, buf, (nuint)len);
    }

    // Typed views of the values the host uses. Keys match the config
    // reference; packed-struct flags are returned as bits in field order.

    [Flags]
    public enum BellFeatures : uint
    {
        System = 1 << 0,
        Audio = 1 << 1,
        Attention = 1 << 2,
        Title = 1 << 3,
        Border = 1 << 4,
    }

    public BellFeatures Bell =>
        (BellFeatures)GetUInt("bell-features", (uint)(BellFeatures.Attention | BellFeatures.Title));

    /// Exits faster than this count as abnormal (shown as an error).
    public TimeSpan AbnormalExitRuntime =>
        TimeSpan.FromMilliseconds(GetUInt("abnormal-command-exit-runtime", 250));

    public bool MouseHideWhileTyping => GetBool("mouse-hide-while-typing", false);

    /// "true", "false", "never" or "always"; see confirm-close-surface.
    public string ConfirmCloseSurface => GetString("confirm-close-surface") ?? "true";

    /// "always", "auto" (only with two or more tabs) or "never".
    public string WindowShowTabBar => GetString("window-show-tab-bar") ?? "auto";

    /// True to open new tabs at the end instead of after the current one.
    public bool NewTabAtEnd => GetString("window-new-tab-position") == "end";

    /// True to focus the tab on the left after closing the current one.
    public bool CloseTabFocusLeft => GetString("window-close-tab-focus") == "left";

    /// How long a closed tab or window can be brought back. Duration
    /// values come back in milliseconds.
    public TimeSpan UndoTimeout => TimeSpan.FromMilliseconds(GetULong("undo-timeout", 5000));

    /// A color option, or null when unset.
    public Windows.UI.Color? GetColor(string key)
    {
        byte* rgb = stackalloc byte[3];
        if (!Get(key, rgb)) return null;
        return Windows.UI.Color.FromArgb(0xFF, rgb[0], rgb[1], rgb[2]);
    }

    public double GetDouble(string key, double fallback)
    {
        double v = 0;
        return Get(key, &v) ? v : fallback;
    }

    public Windows.UI.Color Background => GetColor("background") ?? Windows.UI.Color.FromArgb(0xFF, 0x28, 0x2C, 0x34);

    /// unfocused-split-opacity, already clamped to 0.15..1 by libghostty.
    public double UnfocusedSplitOpacity => GetDouble("unfocused-split-opacity", 0.7);

    public Windows.UI.Color UnfocusedSplitFill => GetColor("unfocused-split-fill") ?? Background;

    public Windows.UI.Color? SplitDividerColor => GetColor("split-divider-color");

    /// split-preserve-zoom = navigation: goto_split keeps the zoom, moving
    /// it to the newly focused split.
    public bool SplitPreserveZoomOnNavigation => (GetUInt("split-preserve-zoom", 0) & 1) != 0;

    public bool FocusFollowsMouse => GetBool("focus-follows-mouse", false);

    public double BackgroundOpacity => Math.Clamp(GetDouble("background-opacity", 1), 0, 1);

    /// background-blur: any value but false (true, a radius, the macOS
    /// glass names) means blur on Windows.
    public bool BackgroundBlur
    {
        get
        {
            // The C value is a blur radius (an i16): 0 is off, the macOS
            // glass values are negative sentinels, which still mean blur.
            short v = 0;
            return Get("background-blur", &v) && v != 0;
        }
    }

    /// fullscreen: any value but false starts in (Windows) fullscreen.
    public bool Fullscreen => (GetString("fullscreen") ?? "false") != "false";

    public bool Maximize => GetBool("maximize", false);

    /// "auto", "client", "server" or "none".
    public string WindowDecoration => GetString("window-decoration") ?? "auto";

    public readonly record struct PaletteCommand(string ActionKey, string Action, string Title, string? Description);

    /// command-palette-entry, which the core fills with defaults.
    public List<PaletteCommand> CommandPaletteEntries()
    {
        var result = new List<PaletteCommand>();
        Native.CommandList list = default;
        if (!Get("command-palette-entry", &list)) return result;
        for (nuint i = 0; i < list.Len; i++)
        {
            var c = list.Commands[i];
            result.Add(new PaletteCommand(
                Native.Utf8(c.ActionKey) ?? "",
                Native.Utf8(c.Action) ?? "",
                Native.Utf8(c.Title) ?? "",
                Native.Utf8(c.Description) is { Length: > 0 } d ? d : null));
        }
        return result;
    }

    /// The keybind for an action, as "Ctrl+Shift+T", or null.
    public string? ShortcutFor(string action)
    {
        if (Handle == 0 || string.IsNullOrEmpty(action)) return null;
        int len = System.Text.Encoding.UTF8.GetByteCount(action);
        byte* buf = stackalloc byte[len + 1];
        System.Text.Encoding.UTF8.GetBytes(action, new Span<byte>(buf, len));
        buf[len] = 0;
        var t = Native.ghostty_config_trigger(Handle, buf, (nuint)len);
        string? key = t.Tag switch
        {
            Native.TRIGGER_UNICODE when t.Key != 0 => char.ConvertFromUtf32((int)t.Key).ToUpperInvariant(),
            Native.TRIGGER_PHYSICAL when t.Key != 0 => PhysicalKeyName((int)t.Key),
            _ => null,
        };
        if (key is null) return null;
        var parts = new List<string>();
        if (t.Mods.HasFlag(Native.Mods.Ctrl)) parts.Add("Ctrl");
        if (t.Mods.HasFlag(Native.Mods.Alt)) parts.Add("Alt");
        if (t.Mods.HasFlag(Native.Mods.Shift)) parts.Add("Shift");
        if (t.Mods.HasFlag(Native.Mods.Super)) parts.Add("Win");
        parts.Add(key);
        return string.Join("+", parts);
    }

    /// Names for ghostty_input_key_e values (include/ghostty.h order).
    private static string? PhysicalKeyName(int k) => k switch
    {
        1 => "`", 2 => "\\", 3 => "[", 4 => "]", 5 => ",",
        >= 6 and <= 15 => ((char)('0' + k - 6)).ToString(),
        16 => "=",
        >= 20 and <= 45 => ((char)('A' + k - 20)).ToString(),
        46 => "-", 47 => ".", 48 => "'", 49 => ";", 50 => "/",
        53 => "Backspace", 58 => "Enter", 63 => "Space", 64 => "Tab",
        68 => "Delete", 69 => "End", 71 => "Home", 72 => "Insert",
        73 => "PageDown", 74 => "PageUp",
        75 => "Down", 76 => "Left", 77 => "Right", 78 => "Up",
        120 => "Esc",
        >= 121 and <= 145 => "F" + (k - 120),
        _ => null,
    };

    public bool DesktopNotifications => GetBool("desktop-notifications", true);

    public bool ProgressStyle => GetBool("progress-style", true);

    /// "never", "unfocused" or "always".
    public string NotifyOnCommandFinish => GetString("notify-on-command-finish") ?? "never";

    /// notify-on-command-finish-action bits: 1 bell, 2 notify.
    public uint NotifyOnCommandFinishAction => GetUInt("notify-on-command-finish-action", 1);

    public TimeSpan NotifyOnCommandFinishAfter =>
        TimeSpan.FromMilliseconds(GetULong("notify-on-command-finish-after", 5000));

    /// "top", "bottom", "left", "right" or "center".
    public string QuickTerminalPosition => GetString("quick-terminal-position") ?? "top";

    /// "main", "mouse" or "macos-menu-bar" (treated as main).
    public string QuickTerminalScreen => GetString("quick-terminal-screen") ?? "main";

    public double QuickTerminalAnimationDuration => GetDouble("quick-terminal-animation-duration", 0.2);

    /// Hide the quick terminal when it loses focus (off by default outside
    /// macOS, as in the core).
    public bool QuickTerminalAutohide => GetBool("quick-terminal-autohide", false);

    /// One axis of quick-terminal-size: a share of the screen (0-100) or
    /// pixels; null when unset.
    public readonly record struct QuickSize(bool Percent, double Value)
    {
        public double Of(double parent) => Percent ? parent * Value / 100.0 : Value;
    }

    public (QuickSize? Primary, QuickSize? Secondary) QuickTerminalSize
    {
        get
        {
            // ghostty_config_quick_terminal_size_s: two {tag, f32|u32} pairs.
            int* v = stackalloc int[4];
            if (!Get("quick-terminal-size", v)) return (null, null);
            static QuickSize? One(int tag, int raw) => tag switch
            {
                1 => new QuickSize(true, BitConverter.Int32BitsToSingle(raw)),
                2 => new QuickSize(false, (uint)raw),
                _ => null,
            };
            return (One(v[0], v[1]), One(v[2], v[3]));
        }
    }

    /// "always", "auto" or "never"; see drag-handle.
    public string DragHandle => GetString("drag-handle") ?? "auto";

    /// "default", "never" or "always"; see window-save-state.
    public string WindowSaveState => GetString("window-save-state") ?? "default";

    public void Dispose()
    {
        if (Handle == 0) return;
        Native.ghostty_config_free(Handle);
        Handle = 0;
    }
}
