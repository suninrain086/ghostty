// P/Invoke bindings for the libghostty C API (include/ghostty.h).
//
// Only what the host uses so far is bound. Struct layouts must match the
// C header exactly; the sizes noted on each struct were measured with
// zig cc for x86_64-windows-gnu. Change both sides together.

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Ghostty.Core;

internal static unsafe partial class Native
{
    private const string Lib = "libghostty";

    public const int GHOSTTY_SUCCESS = 0;

    // ghostty_platform_e
    public const int PLATFORM_WINDOWS = 3;

    // ghostty_clipboard_e
    public const int CLIPBOARD_STANDARD = 0;

    // ghostty_clipboard_read_result_e
    public const int CLIPBOARD_READ_STARTED = 0;
    public const int CLIPBOARD_READ_UNAVAILABLE = 1;
    public const int CLIPBOARD_READ_UNSUPPORTED = 2;

    // ghostty_target_tag_e
    public const int TARGET_APP = 0;
    public const int TARGET_SURFACE = 1;

    // ghostty_input_action_e
    public const int INPUT_RELEASE = 0;
    public const int INPUT_PRESS = 1;
    public const int INPUT_REPEAT = 2;

    // ghostty_input_mouse_state_e
    public const int MOUSE_RELEASE = 0;
    public const int MOUSE_PRESS = 1;

    // ghostty_color_scheme_e
    public const int COLOR_SCHEME_LIGHT = 0;
    public const int COLOR_SCHEME_DARK = 1;

    [Flags]
    public enum Mods : int
    {
        None = 0,
        Shift = 1 << 0,
        Ctrl = 1 << 1,
        Alt = 1 << 2,
        Super = 1 << 3,
        Caps = 1 << 4,
        Num = 1 << 5,
        ShiftRight = 1 << 6,
        CtrlRight = 1 << 7,
        AltRight = 1 << 8,
        SuperRight = 1 << 9,
    }

    public enum MouseButton : int
    {
        Unknown = 0,
        Left = 1,
        Right = 2,
        Middle = 3,
        Four = 4,
        Five = 5,
    }

    /// ghostty_input_key_e (src/input/key.zig Key). Generated from
    /// include/ghostty.h: the value of each member is its position here.
    public enum GhosttyKey : int
    {
        Unidentified,
        Backquote,
        Backslash,
        BracketLeft,
        BracketRight,
        Comma,
        Digit0,
        Digit1,
        Digit2,
        Digit3,
        Digit4,
        Digit5,
        Digit6,
        Digit7,
        Digit8,
        Digit9,
        Equal,
        IntlBackslash,
        IntlRo,
        IntlYen,
        A,
        B,
        C,
        D,
        E,
        F,
        G,
        H,
        I,
        J,
        K,
        L,
        M,
        N,
        O,
        P,
        Q,
        R,
        S,
        T,
        U,
        V,
        W,
        X,
        Y,
        Z,
        Minus,
        Period,
        Quote,
        Semicolon,
        Slash,
        AltLeft,
        AltRight,
        Backspace,
        CapsLock,
        ContextMenu,
        ControlLeft,
        ControlRight,
        Enter,
        MetaLeft,
        MetaRight,
        ShiftLeft,
        ShiftRight,
        Space,
        Tab,
        Convert,
        KanaMode,
        NonConvert,
        Delete,
        End,
        Help,
        Home,
        Insert,
        PageDown,
        PageUp,
        ArrowDown,
        ArrowLeft,
        ArrowRight,
        ArrowUp,
        NumLock,
        Numpad0,
        Numpad1,
        Numpad2,
        Numpad3,
        Numpad4,
        Numpad5,
        Numpad6,
        Numpad7,
        Numpad8,
        Numpad9,
        NumpadAdd,
        NumpadBackspace,
        NumpadClear,
        NumpadClearEntry,
        NumpadComma,
        NumpadDecimal,
        NumpadDivide,
        NumpadEnter,
        NumpadEqual,
        NumpadMemoryAdd,
        NumpadMemoryClear,
        NumpadMemoryRecall,
        NumpadMemoryStore,
        NumpadMemorySubtract,
        NumpadMultiply,
        NumpadParenLeft,
        NumpadParenRight,
        NumpadSubtract,
        NumpadSeparator,
        NumpadUp,
        NumpadDown,
        NumpadRight,
        NumpadLeft,
        NumpadBegin,
        NumpadHome,
        NumpadEnd,
        NumpadInsert,
        NumpadDelete,
        NumpadPageUp,
        NumpadPageDown,
        Escape,
        F1,
        F2,
        F3,
        F4,
        F5,
        F6,
        F7,
        F8,
        F9,
        F10,
        F11,
        F12,
        F13,
        F14,
        F15,
        F16,
        F17,
        F18,
        F19,
        F20,
        F21,
        F22,
        F23,
        F24,
        F25,
        Fn,
        FnLock,
        PrintScreen,
        ScrollLock,
        Pause,
        BrowserBack,
        BrowserFavorites,
        BrowserForward,
        BrowserHome,
        BrowserRefresh,
        BrowserSearch,
        BrowserStop,
        Eject,
        LaunchApp1,
        LaunchApp2,
        LaunchMail,
        MediaPlayPause,
        MediaSelect,
        MediaStop,
        MediaTrackNext,
        MediaTrackPrevious,
        Power,
        Sleep,
        AudioVolumeDown,
        AudioVolumeMute,
        AudioVolumeUp,
        WakeUp,
        Copy,
        Cut,
        Paste,
    }

    /// ghostty_action_tag_e. Keep in the same order as the header.
    public enum ActionTag : int
    {
        Quit,
        NewWindow,
        NewTab,
        CloseTab,
        NewSplit,
        CloseAllWindows,
        ToggleMaximize,
        ToggleFullscreen,
        ToggleTabOverview,
        ToggleWindowDecorations,
        ToggleQuickTerminal,
        ToggleCommandPalette,
        ToggleVisibility,
        ToggleBackgroundOpacity,
        MoveTab,
        GotoTab,
        GotoSplit,
        GotoWindow,
        ResizeSplit,
        EqualizeSplits,
        ToggleSplitZoom,
        PresentTerminal,
        SizeLimit,
        ResetWindowSize,
        InitialSize,
        CellSize,
        Scrollbar,
        Render,
        Inspector,
        ShowGtkInspector,
        RenderInspector,
        ExportTerminalIo,
        DesktopNotification,
        SetTitle,
        SetTabTitle,
        SetWindowTitle,
        PromptTitle,
        Pwd,
        MouseShape,
        MouseVisibility,
        MouseOverLink,
        RendererHealth,
        OpenConfig,
        QuitTimer,
        FloatWindow,
        SecureInput,
        KeySequence,
        KeyTable,
        ColorChange,
        ReloadConfig,
        ConfigChange,
        CloseWindow,
        RingBell,
        SelectionChanged,
        Undo,
        Redo,
        CheckForUpdates,
        OpenUrl,
        ShowChildExited,
        ProgressReport,
        ShowOnScreenKeyboard,
        CommandFinished,
        StartSearch,
        EndSearch,
        SearchTotal,
        SearchSelected,
        Readonly,
        CopyTitleToClipboard,
        MoveTabToNewWindow,
        ResizeWindow,
        SetWindowTheme,
    }

    /// ghostty_input_key_s (32 bytes).
    [StructLayout(LayoutKind.Sequential)]
    public struct InputKey
    {
        public int Action;
        public Mods Mods;
        public Mods ConsumedMods;
        public uint Keycode;
        public byte* Text;
        public uint UnshiftedCodepoint;
        public byte Composing;
    }

    /// ghostty_runtime_config_s (64 bytes).
    [StructLayout(LayoutKind.Sequential)]
    public struct RuntimeConfig
    {
        public nint Userdata;
        public byte SupportsSelectionClipboard;
        public delegate* unmanaged<nint, void> WakeupCb;
        public delegate* unmanaged<nint, Target, ActionValue, byte> ActionCb;
        public delegate* unmanaged<nint, int, nint, byte**, nuint, byte, int> ReadClipboardCb;
        public delegate* unmanaged<nint, ClipboardConfirm*, nint, int, void> ConfirmReadClipboardCb;
        public delegate* unmanaged<nint, int, ClipboardContent*, nuint, byte, void> WriteClipboardCb;
        public delegate* unmanaged<nint, byte, void> CloseSurfaceCb;
    }

    /// ghostty_surface_config_s (88 bytes). The platform union is a single
    /// pointer for every platform, so it is flattened to PlatformHandle.
    [StructLayout(LayoutKind.Sequential)]
    public struct SurfaceConfig
    {
        public int PlatformTag;
        public nint PlatformHandle;
        public nint Userdata;
        public double ScaleFactor;
        public float FontSize;
        public byte* WorkingDirectory;
        public byte* Command;
        public nint EnvVars;
        public nuint EnvVarCount;
        public byte* InitialInput;
        public byte WaitAfterCommand;
        public int Context;
    }

    /// ghostty_target_s (16 bytes).
    [StructLayout(LayoutKind.Sequential)]
    public struct Target
    {
        public int Tag;
        public nint Surface;
    }

    /// ghostty_action_s (32 bytes). Payload is the 24-byte union; read it
    /// with <see cref="Payload{T}"/>.
    [StructLayout(LayoutKind.Sequential)]
    public struct ActionValue
    {
        public ActionTag Tag;
        public ActionUnion Union;

        public readonly T Payload<T>() where T : unmanaged
        {
            var u = Union;
            return Unsafe.As<ActionUnion, T>(ref u);
        }
    }

    [StructLayout(LayoutKind.Sequential, Size = 24)]
    public struct ActionUnion
    {
        private long _a, _b, _c;
    }

    /// ghostty_action_set_title_s.
    [StructLayout(LayoutKind.Sequential)]
    public struct ActionSetTitle
    {
        public byte* Title;
    }

    /// ghostty_action_open_url_s.
    [StructLayout(LayoutKind.Sequential)]
    public struct ActionOpenUrl
    {
        public int Kind;
        public byte* Url;
        public nuint Len;
    }

    /// ghostty_frame_s (24 bytes). RGBA8, premultiplied, top row first.
    [StructLayout(LayoutKind.Sequential)]
    public struct Frame
    {
        public uint Width;
        public uint Height;
        public byte* Pixels;
        public nint Handle;
    }

    /// ghostty_clipboard_content_s (24 bytes).
    [StructLayout(LayoutKind.Sequential)]
    public struct ClipboardContent
    {
        public byte* Mime;
        public byte* Data;
        public nuint Len;
    }

    /// ghostty_clipboard_complete_s (40 bytes).
    [StructLayout(LayoutKind.Sequential)]
    public struct ClipboardComplete
    {
        public ClipboardContent* Contents;
        public nuint ContentsLen;
        public byte** Available;
        public nuint AvailableLen;
        public byte Confirmed;
        public byte Remember;
    }

    /// ghostty_clipboard_confirm_s (48 bytes).
    [StructLayout(LayoutKind.Sequential)]
    public struct ClipboardConfirm
    {
        public ClipboardContent* Contents;
        public nuint ContentsLen;
        public byte** Available;
        public nuint AvailableLen;
        public byte* Name;
        public byte CanRemember;
    }

    /// ghostty_diagnostic_s.
    [StructLayout(LayoutKind.Sequential)]
    public struct Diagnostic
    {
        public byte* Message;
    }

    /// ghostty_surface_size_s (20 bytes).
    [StructLayout(LayoutKind.Sequential)]
    public struct SurfaceSize
    {
        public ushort Columns;
        public ushort Rows;
        public uint WidthPx;
        public uint HeightPx;
        public uint CellWidthPx;
        public uint CellHeightPx;
    }

    [LibraryImport(Lib)]
    public static partial SurfaceSize ghostty_surface_size(nint surface);

    /// ghostty_string_s (24 bytes). Free with ghostty_string_free.
    [StructLayout(LayoutKind.Sequential)]
    public struct GhosttyString
    {
        public byte* Ptr;
        public nuint Len;
        public byte Sentinel;
    }

    /// ghostty_action_reload_config_s.
    [StructLayout(LayoutKind.Sequential)]
    public struct ActionReloadConfig
    {
        public byte Soft;
    }

    /// ghostty_action_config_change_s.
    [StructLayout(LayoutKind.Sequential)]
    public struct ActionConfigChange
    {
        public nint Config;
    }

    /// ghostty_surface_message_childexited_s (16 bytes).
    [StructLayout(LayoutKind.Sequential)]
    public struct ChildExited
    {
        public uint ExitCode;
        public ulong RuntimeMs;
    }

    /// ghostty_action_mouse_over_link_s.
    [StructLayout(LayoutKind.Sequential)]
    public struct ActionMouseOverLink
    {
        public byte* Url;
        public nuint Len;
    }

    // ghostty_action_mouse_visibility_e
    public const int MOUSE_VISIBLE = 0;
    public const int MOUSE_HIDDEN = 1;

    // ghostty_surface_context_e
    public const int SURFACE_CONTEXT_WINDOW = 0;
    public const int SURFACE_CONTEXT_TAB = 1;
    public const int SURFACE_CONTEXT_SPLIT = 2;

    // ghostty_action_goto_tab_e. Positive values are 1-based tab numbers.
    public const int GOTO_TAB_PREVIOUS = -1;
    public const int GOTO_TAB_NEXT = -2;
    public const int GOTO_TAB_LAST = -3;

    // ghostty_action_goto_window_e
    public const int GOTO_WINDOW_PREVIOUS = 0;
    public const int GOTO_WINDOW_NEXT = 1;

    // ghostty_action_close_tab_mode_e
    public const int CLOSE_TAB_THIS = 0;
    public const int CLOSE_TAB_OTHER = 1;
    public const int CLOSE_TAB_RIGHT = 2;

    // ghostty_action_prompt_title_e
    public const int PROMPT_TITLE_SURFACE = 0;
    public const int PROMPT_TITLE_TAB = 1;
    public const int PROMPT_TITLE_WINDOW = 2;

    /// ghostty_action_move_tab_s.
    [StructLayout(LayoutKind.Sequential)]
    public struct ActionMoveTab
    {
        public nint Amount;
    }

    // ghostty_action_split_direction_e
    public const int SPLIT_RIGHT = 0;
    public const int SPLIT_DOWN = 1;
    public const int SPLIT_LEFT = 2;
    public const int SPLIT_UP = 3;

    // ghostty_action_goto_split_e
    public const int GOTO_SPLIT_PREVIOUS = 0;
    public const int GOTO_SPLIT_NEXT = 1;
    public const int GOTO_SPLIT_UP = 2;
    public const int GOTO_SPLIT_LEFT = 3;
    public const int GOTO_SPLIT_DOWN = 4;
    public const int GOTO_SPLIT_RIGHT = 5;

    // ghostty_action_resize_split_direction_e
    public const int RESIZE_SPLIT_UP = 0;
    public const int RESIZE_SPLIT_DOWN = 1;
    public const int RESIZE_SPLIT_LEFT = 2;
    public const int RESIZE_SPLIT_RIGHT = 3;

    /// ghostty_action_resize_split_s.
    [StructLayout(LayoutKind.Sequential)]
    public struct ActionResizeSplit
    {
        public ushort Amount;
        public int Direction;
    }

    /// ghostty_action_start_search_s.
    [StructLayout(LayoutKind.Sequential)]
    public struct ActionStartSearch
    {
        public byte* Needle;
    }

    /// ghostty_action_search_total_s / _selected_s.
    [StructLayout(LayoutKind.Sequential)]
    public struct ActionSearchCount
    {
        public nint Value;
    }

    // ghostty_action_progress_report_state_e
    public const int PROGRESS_REMOVE = 0;
    public const int PROGRESS_SET = 1;
    public const int PROGRESS_ERROR = 2;
    public const int PROGRESS_INDETERMINATE = 3;
    public const int PROGRESS_PAUSE = 4;

    /// ghostty_action_progress_report_s.
    [StructLayout(LayoutKind.Sequential)]
    public struct ActionProgressReport
    {
        public int State;
        public sbyte Progress;
    }

    /// ghostty_action_desktop_notification_s.
    [StructLayout(LayoutKind.Sequential)]
    public struct ActionDesktopNotification
    {
        public byte* Title;
        public byte* Body;
    }

    public static (string? Title, string? Body) NotificationOf(ActionValue action)
    {
        var n = action.Payload<ActionDesktopNotification>();
        return (Utf8(n.Title), Utf8(n.Body));
    }

    /// ghostty_action_command_finished_s.
    [StructLayout(LayoutKind.Sequential)]
    public struct ActionCommandFinished
    {
        public short ExitCode;
        public ulong DurationNs;
    }

    /// ghostty_info_s.
    [StructLayout(LayoutKind.Sequential)]
    public struct Info
    {
        public int BuildMode;
        public byte* Version;
        public nuint VersionLen;
    }

    [LibraryImport(Lib)]
    public static partial Info ghostty_info();

    /// ghostty_command_s.
    [StructLayout(LayoutKind.Sequential)]
    public struct Command
    {
        public byte* ActionKey;
        public byte* Action;
        public byte* Title;
        public byte* Description;
    }

    /// ghostty_config_command_list_s.
    [StructLayout(LayoutKind.Sequential)]
    public struct CommandList
    {
        public Command* Commands;
        public nuint Len;
    }

    // ghostty_input_trigger_tag_e
    public const int TRIGGER_PHYSICAL = 0;
    public const int TRIGGER_UNICODE = 1;
    public const int TRIGGER_CATCH_ALL = 2;

    /// ghostty_input_trigger_s (12 bytes): tag, key union (u32), mods.
    [StructLayout(LayoutKind.Sequential)]
    public struct Trigger
    {
        public int Tag;
        public uint Key;
        public Mods Mods;
    }

    [LibraryImport(Lib)]
    public static partial Trigger ghostty_config_trigger(nint config, byte* action, nuint len);

    /// ghostty_action_pwd_s.
    [StructLayout(LayoutKind.Sequential)]
    public struct ActionPwd
    {
        public byte* Pwd;
    }

    /// ghostty_action_mouse_shape_e. Keep in the same order as the header.
    public enum MouseShape : int
    {
        Default,
        ContextMenu,
        Help,
        Pointer,
        Progress,
        Wait,
        Cell,
        Crosshair,
        Text,
        VerticalText,
        Alias,
        Copy,
        Move,
        NoDrop,
        NotAllowed,
        Grab,
        Grabbing,
        AllScroll,
        ColResize,
        RowResize,
        NResize,
        EResize,
        SResize,
        WResize,
        NeResize,
        NwResize,
        SeResize,
        SwResize,
        EwResize,
        NsResize,
        NeswResize,
        NwseResize,
        ZoomIn,
        ZoomOut,
    }

    // ghostty_clipboard_request_e
    public const int CLIPBOARD_REQUEST_PASTE = 0;
    public const int CLIPBOARD_REQUEST_OSC_52_READ = 1;
    public const int CLIPBOARD_REQUEST_OSC_52_WRITE = 2;
    public const int CLIPBOARD_REQUEST_KITTY_READ = 3;
    public const int CLIPBOARD_REQUEST_KITTY_WRITE = 4;

    // Global

    [LibraryImport(Lib)]
    public static partial int ghostty_init(nuint argc, byte** argv);

    // Config

    [LibraryImport(Lib)]
    public static partial nint ghostty_config_new();

    [LibraryImport(Lib)]
    public static partial void ghostty_config_free(nint config);

    [LibraryImport(Lib)]
    public static partial void ghostty_config_load_default_files(nint config);

    [LibraryImport(Lib)]
    public static partial void ghostty_config_load_recursive_files(nint config);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    public static partial void ghostty_config_load_file(nint config, string path);

    [LibraryImport(Lib)]
    public static partial void ghostty_config_finalize(nint config);

    [LibraryImport(Lib)]
    public static partial uint ghostty_config_diagnostics_count(nint config);

    [LibraryImport(Lib)]
    public static partial Diagnostic ghostty_config_get_diagnostic(nint config, uint index);

    [LibraryImport(Lib)]
    public static partial nint ghostty_config_clone(nint config);

    [LibraryImport(Lib)]
    [return: MarshalAs(UnmanagedType.U1)]
    public static partial bool ghostty_config_get(nint config, void* result, byte* key, nuint keyLen);

    [LibraryImport(Lib)]
    public static partial GhosttyString ghostty_config_open_path();

    [LibraryImport(Lib)]
    public static partial void ghostty_string_free(GhosttyString s);

    // App

    [LibraryImport(Lib)]
    public static partial nint ghostty_app_new(RuntimeConfig* runtime, nint config);

    [LibraryImport(Lib)]
    public static partial void ghostty_app_free(nint app);

    [LibraryImport(Lib)]
    public static partial void ghostty_app_tick(nint app);

    [LibraryImport(Lib)]
    public static partial void ghostty_app_set_focus(nint app, [MarshalAs(UnmanagedType.U1)] bool focused);

    [LibraryImport(Lib)]
    public static partial void ghostty_app_set_color_scheme(nint app, int scheme);

    [LibraryImport(Lib)]
    public static partial void ghostty_app_update_config(nint app, nint config);

    [LibraryImport(Lib)]
    [return: MarshalAs(UnmanagedType.U1)]
    public static partial bool ghostty_app_needs_confirm_quit(nint app);

    /// A key event outside any surface (global keybinds).
    [LibraryImport(Lib)]
    [return: MarshalAs(UnmanagedType.U1)]
    public static partial bool ghostty_app_key(nint app, InputKey key);

    [LibraryImport(Lib)]
    [return: MarshalAs(UnmanagedType.U1)]
    public static partial bool ghostty_app_has_global_keybinds(nint app);

    // Surface

    [LibraryImport(Lib)]
    public static partial SurfaceConfig ghostty_surface_config_new();

    [LibraryImport(Lib)]
    public static partial nint ghostty_surface_new(nint app, SurfaceConfig* config);

    [LibraryImport(Lib)]
    public static partial void ghostty_surface_free(nint surface);

    [LibraryImport(Lib)]
    public static partial nint ghostty_surface_userdata(nint surface);

    /// Options for a new surface created from this one (working directory
    /// and font size, per the window/tab/split-inherit-* config).
    [LibraryImport(Lib)]
    public static partial SurfaceConfig ghostty_surface_inherited_config(nint surface, int context);

    /// Tell the renderer whether the surface can be seen (false for
    /// background tabs, so it stops drawing).
    [LibraryImport(Lib)]
    public static partial void ghostty_surface_set_occlusion(nint surface, [MarshalAs(UnmanagedType.U1)] bool visible);

    [LibraryImport(Lib)]
    public static partial void ghostty_surface_update_config(nint surface, nint config);

    [LibraryImport(Lib)]
    [return: MarshalAs(UnmanagedType.U1)]
    public static partial bool ghostty_surface_needs_confirm_quit(nint surface);

    [LibraryImport(Lib)]
    [return: MarshalAs(UnmanagedType.U1)]
    public static partial bool ghostty_surface_process_exited(nint surface);

    [LibraryImport(Lib)]
    public static partial void ghostty_surface_request_close(nint surface);

    [LibraryImport(Lib)]
    [return: MarshalAs(UnmanagedType.U1)]
    public static partial bool ghostty_surface_binding_action(nint surface, byte* action, nuint len);

    [LibraryImport(Lib)]
    public static partial void ghostty_surface_set_content_scale(nint surface, double x, double y);

    [LibraryImport(Lib)]
    public static partial void ghostty_surface_set_focus(nint surface, [MarshalAs(UnmanagedType.U1)] bool focused);

    [LibraryImport(Lib)]
    public static partial void ghostty_surface_set_size(nint surface, uint width, uint height);

    [LibraryImport(Lib)]
    public static partial void ghostty_surface_set_color_scheme(nint surface, int scheme);

    [LibraryImport(Lib)]
    [return: MarshalAs(UnmanagedType.U1)]
    public static partial bool ghostty_surface_take_frame(nint surface, Frame* frame);

    [LibraryImport(Lib)]
    public static partial void ghostty_surface_free_frame(nint surface, Frame* frame);

    /// IDXGISwapChain1* (borrowed) or 0 when GPU presentation is off.
    [LibraryImport(Lib)]
    public static partial nint ghostty_surface_swap_chain(nint surface);

    [LibraryImport(Lib)]
    [return: MarshalAs(UnmanagedType.U1)]
    public static partial bool ghostty_surface_key(nint surface, InputKey key);

    [LibraryImport(Lib)]
    public static partial void ghostty_surface_text(nint surface, byte* text, nuint len);

    /// Show (or with null, clear) the IME composition at the cursor.
    [LibraryImport(Lib)]
    public static partial void ghostty_surface_preedit(nint surface, byte* text, nuint len);

    /// Where the IME candidate window should go, in DIPs relative to the
    /// surface: x is the cursor cell midpoint, y its bottom.
    [LibraryImport(Lib)]
    public static partial void ghostty_surface_ime_point(nint surface, double* x, double* y, double* width, double* height);

    [LibraryImport(Lib)]
    [return: MarshalAs(UnmanagedType.U1)]
    public static partial bool ghostty_surface_mouse_button(nint surface, int state, MouseButton button, Mods mods);

    [LibraryImport(Lib)]
    public static partial void ghostty_surface_mouse_pos(nint surface, double x, double y, Mods mods);

    [LibraryImport(Lib)]
    public static partial void ghostty_surface_mouse_scroll(nint surface, double x, double y, int scrollMods);

    [LibraryImport(Lib)]
    public static partial void ghostty_surface_complete_clipboard_request(nint surface, ClipboardComplete* complete, nint state);

    [LibraryImport(Lib)]
    public static partial void ghostty_surface_deny_clipboard_request(nint surface, nint state);

    /// Schedule a render. Unlike ghostty_surface_take_frame this only
    /// asks the render thread for a new frame and returns.
    [LibraryImport(Lib)]
    public static partial void ghostty_surface_refresh(nint surface);

    //---------------------------------------------------------------
    // Inspector
    //
    // With the D3D11 renderer the core draws the inspector on top of every
    // frame, using the surface's own device. The host opens and closes it
    // and sends it input, focus, size and content scale.

    /// The surface's inspector, created on first use. 0 on failure.
    [LibraryImport(Lib)]
    public static partial nint ghostty_surface_inspector(nint surface);

    [LibraryImport(Lib)]
    public static partial void ghostty_inspector_free(nint surface);

    [LibraryImport(Lib)]
    public static partial void ghostty_inspector_set_focus(nint inspector, [MarshalAs(UnmanagedType.U1)] bool focused);

    [LibraryImport(Lib)]
    public static partial void ghostty_inspector_set_content_scale(nint inspector, double x, double y);

    [LibraryImport(Lib)]
    public static partial void ghostty_inspector_set_size(nint inspector, uint width, uint height);

    [LibraryImport(Lib)]
    public static partial void ghostty_inspector_mouse_button(nint inspector, int state, MouseButton button, Mods mods);

    [LibraryImport(Lib)]
    public static partial void ghostty_inspector_mouse_pos(nint inspector, double x, double y);

    [LibraryImport(Lib)]
    public static partial void ghostty_inspector_mouse_scroll(nint inspector, double x, double y, int scrollMods);

    [LibraryImport(Lib)]
    public static partial void ghostty_inspector_key(nint inspector, int action, GhosttyKey key, Mods mods);

    /// NUL-terminated UTF-8.
    [LibraryImport(Lib)]
    public static partial void ghostty_inspector_text(nint inspector, byte* text);

    [LibraryImport(Lib)]
    [return: MarshalAs(UnmanagedType.U1)]
    public static partial bool ghostty_inspector_d3d11_init(nint inspector);

    [LibraryImport(Lib)]
    public static partial void ghostty_inspector_d3d11_shutdown(nint inspector);

    /// The title of a set_title, set_tab_title or set_window_title action.
    public static string? TitleOf(ActionValue action) => Utf8(action.Payload<ActionSetTitle>().Title);

    public static string? SearchNeedleOf(ActionValue action) => Utf8(action.Payload<ActionStartSearch>().Needle);

    /// Decode a NUL-terminated UTF-8 string from libghostty.
    public static string? Utf8(byte* p) => p == null ? null : Marshal.PtrToStringUTF8((nint)p);
}
