using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text;
using Ghostty.Helpers;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.System;

namespace Ghostty.Core;

/// A XAML control hosting one libghostty surface. Plays the role of
/// SurfaceView in the macOS host.
///
/// M0 presents frames through the CPU path: libghostty renders offscreen
/// with OpenGL, the host takes each finished frame and copies it into a
/// WriteableBitmap. M1 replaces this with a DXGI swap chain.
internal sealed unsafe partial class TerminalSurface : UserControl
{
    private readonly Image _image = new()
    {
        Stretch = Microsoft.UI.Xaml.Media.Stretch.Fill,
        HorizontalAlignment = HorizontalAlignment.Left,
        VerticalAlignment = VerticalAlignment.Top,
    };

    private nint _surface;
    private GCHandle _self;
    private double _scale = 1.0;
    private WriteableBitmap? _bitmap;
    private byte[] _staging = [];

    /// True after a key-down attached its own text, so the matching
    /// CharacterReceived must not send it again.
    private bool _keyHadText;

    /// Raised on the UI thread when the title changes.
    public event Action<string>? TitleChanged;

    /// Raised on the UI thread when libghostty asks to close this surface
    /// (for example the child process exited). The argument says whether
    /// the process is still alive.
    public event Action<bool>? CloseRequested;

    /// The window that hosts this surface. libghostty does not draw to it
    /// in M0, but the surface config requires one.
    public nint WindowHandle { get; set; }

    public TerminalSurface()
    {
        Content = _image;
        IsTabStop = true;
        AllowFocusOnInteraction = true;
        UseSystemFocusVisuals = false;
        ProtectedCursor = InputSystemCursor.Create(InputSystemCursorShape.IBeam);
        // An all-transparent hit-test background so pointer events reach
        // us before the first frame exists.
        Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent);

        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        SizeChanged += (_, _) => UpdateSize();
        GotFocus += (_, _) => SetFocus(true);
        LostFocus += (_, _) => SetFocus(false);

        PreviewKeyDown += OnPreviewKeyDown;
        PreviewKeyUp += OnPreviewKeyUp;
        CharacterReceived += OnCharacterReceived;

        PointerPressed += OnPointerPressed;
        PointerReleased += OnPointerReleased;
        PointerMoved += OnPointerMoved;
        PointerWheelChanged += OnPointerWheelChanged;
    }

    //---------------------------------------------------------------
    // Lifetime

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_surface != 0) return;
        _scale = XamlRoot?.RasterizationScale ?? 1.0;
        if (XamlRoot is not null) XamlRoot.Changed += OnXamlRootChanged;

        _self = GCHandle.Alloc(this);
        var config = Native.ghostty_surface_config_new();
        config.PlatformTag = Native.PLATFORM_WINDOWS;
        config.PlatformHandle = WindowHandle;
        config.Userdata = GCHandle.ToIntPtr(_self);
        config.ScaleFactor = _scale;

        _surface = Native.ghostty_surface_new(GhosttyApp.Instance.Handle, &config);
        if (_surface == 0)
        {
            _self.Free();
            Log.Info("ghostty_surface_new failed");
            return;
        }

        Log.Info($"surface created scale={_scale:0.00}");
        Native.ghostty_surface_set_content_scale(_surface, _scale, _scale);
        UpdateSize();
        Focus(FocusState.Programmatic);
    }

    private void OnUnloaded(object sender, RoutedEventArgs e) => Close();

    /// Free the libghostty surface. Safe to call more than once.
    public void Close()
    {
        if (_surface == 0) return;
        if (XamlRoot is not null) XamlRoot.Changed -= OnXamlRootChanged;
        Native.ghostty_surface_free(_surface);
        _surface = 0;
        if (_self.IsAllocated) _self.Free();
        Log.Info("surface freed");
    }

    public static TerminalSurface? FromUserdata(nint userdata)
    {
        if (userdata == 0) return null;
        return GCHandle.FromIntPtr(userdata).Target as TerminalSurface;
    }

    public static TerminalSurface? FromHandle(nint surface)
    {
        if (surface == 0) return null;
        return FromUserdata(Native.ghostty_surface_userdata(surface));
    }

    internal void RaiseCloseRequested(bool processAlive) => CloseRequested?.Invoke(processAlive);

    private void OnXamlRootChanged(XamlRoot sender, XamlRootChangedEventArgs args)
    {
        double scale = sender.RasterizationScale;
        if (scale == _scale || _surface == 0) return;
        _scale = scale;
        Native.ghostty_surface_set_content_scale(_surface, _scale, _scale);
        UpdateSize();
    }

    private void UpdateSize()
    {
        if (_surface == 0) return;
        uint w = (uint)Math.Max(1, Math.Round(ActualWidth * _scale));
        uint h = (uint)Math.Max(1, Math.Round(ActualHeight * _scale));
        Native.ghostty_surface_set_size(_surface, w, h);
    }

    private void SetFocus(bool focused)
    {
        if (_surface != 0) Native.ghostty_surface_set_focus(_surface, focused);
    }

    //---------------------------------------------------------------
    // Actions (called on the UI thread from inside ghostty_app_tick)

    internal bool HandleAction(Native.ActionValue action)
    {
        switch (action.Tag)
        {
            case Native.ActionTag.Render:
                OnUi(Present);
                return true;

            case Native.ActionTag.SetTitle:
            {
                var title = Native.Utf8(action.Payload<Native.ActionSetTitle>().Title) ?? "";
                OnUi(() => TitleChanged?.Invoke(title));
                return true;
            }

            case Native.ActionTag.OpenUrl:
            {
                var p = action.Payload<Native.ActionOpenUrl>();
                var url = Encoding.UTF8.GetString(p.Url, checked((int)p.Len));
                OpenUrl(url);
                return true;
            }

            case Native.ActionTag.MouseShape:
                // M1 maps all ghostty cursor shapes; M0 keeps the I-beam.
                return false;

            case Native.ActionTag.CloseWindow:
            case Native.ActionTag.CloseTab:
                OnUi(() => CloseRequested?.Invoke(false));
                return true;

            default:
                return false;
        }
    }

    private void OnUi(Action fn)
    {
        if (DispatcherQueue.HasThreadAccess) fn();
        else DispatcherQueue.TryEnqueue(() => fn());
    }

    private static void OpenUrl(string url)
    {
        // Only hand real URLs and existing paths to the shell, never
        // arbitrary command strings.
        bool ok = Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
                  (uri.Scheme is "http" or "https" or "mailto" or "file" || Path.Exists(url));
        if (!ok)
        {
            Log.Info($"refusing to open {url}");
            return;
        }
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception e)
        {
            Log.Info($"open url failed: {e.Message}");
        }
    }

    //---------------------------------------------------------------
    // Presentation (CPU path)

    private void Present()
    {
        if (_surface == 0) return;
        Native.Frame f;
        if (!Native.ghostty_surface_take_frame(_surface, &f)) return;
        try
        {
            int w = (int)f.Width, h = (int)f.Height;
            if (w == 0 || h == 0 || f.Pixels == null) return;

            if (_bitmap is null || _bitmap.PixelWidth != w || _bitmap.PixelHeight != h)
            {
                _bitmap = new WriteableBitmap(w, h);
                _image.Source = _bitmap;
                _staging = new byte[w * h * 4];
            }

            // RGBA (premultiplied) to BGRA (premultiplied): swap R and B.
            var src = new ReadOnlySpan<uint>(f.Pixels, w * h);
            var dst = MemoryMarshal.Cast<byte, uint>(_staging.AsSpan());
            for (int i = 0; i < src.Length; i++)
            {
                uint v = src[i];
                dst[i] = (v & 0xFF00FF00u) | ((v & 0xFFu) << 16) | ((v >> 16) & 0xFFu);
            }

            using (var stream = _bitmap.PixelBuffer.AsStream())
            {
                stream.Write(_staging, 0, _staging.Length);
            }
            _bitmap.Invalidate();

            // The frame is in device pixels; show it 1:1.
            _image.Width = w / _scale;
            _image.Height = h / _scale;
        }
        finally
        {
            Native.ghostty_surface_free_frame(_surface, &f);
        }
    }

    //---------------------------------------------------------------
    // Clipboard

    internal void CompleteClipboardRead(nint state, string text)
    {
        if (_surface == 0) return;
        byte[] data = Encoding.UTF8.GetBytes(text);
        byte[] mime = "text/plain\0"u8.ToArray();
        fixed (byte* pData = data)
        fixed (byte* pMime = mime)
        {
            var content = new Native.ClipboardContent { Mime = pMime, Data = pData, Len = (nuint)data.Length };
            var complete = new Native.ClipboardComplete { Contents = &content, ContentsLen = 1 };
            Native.ghostty_surface_complete_clipboard_request(_surface, &complete, state);
        }
    }

    internal void DenyClipboardRequest(nint state)
    {
        if (_surface != 0) Native.ghostty_surface_deny_clipboard_request(_surface, state);
    }

    //---------------------------------------------------------------
    // Keyboard

    private static Native.Mods CurrentMods()
    {
        var m = Native.Mods.None;
        if (Win32.IsDown(Win32.VK_SHIFT)) m |= Native.Mods.Shift;
        if (Win32.IsDown(Win32.VK_CONTROL)) m |= Native.Mods.Ctrl;
        if (Win32.IsDown(Win32.VK_MENU)) m |= Native.Mods.Alt;
        if (Win32.IsDown(Win32.VK_LWIN) || Win32.IsDown(Win32.VK_RWIN)) m |= Native.Mods.Super;
        if (Win32.IsToggled(Win32.VK_CAPITAL)) m |= Native.Mods.Caps;
        if (Win32.IsToggled(Win32.VK_NUMLOCK)) m |= Native.Mods.Num;
        if (Win32.IsDown(Win32.VK_RSHIFT)) m |= Native.Mods.ShiftRight;
        if (Win32.IsDown(Win32.VK_RCONTROL)) m |= Native.Mods.CtrlRight;
        if (Win32.IsDown(Win32.VK_RMENU)) m |= Native.Mods.AltRight;
        if (Win32.IsDown(Win32.VK_RWIN)) m |= Native.Mods.SuperRight;
        return m;
    }

    /// Ghostty's Windows keycodes are scancodes, with 0xe0 in the high
    /// byte for extended keys (see src/input/keycodes.zig).
    private static uint Scancode(KeyRoutedEventArgs e)
    {
        uint sc = e.KeyStatus.ScanCode & 0xFF;
        if (e.KeyStatus.IsExtendedKey) sc |= 0xE000;
        if (sc == 0)
        {
            // Injected input can arrive without a scancode.
            uint v = Win32.MapVirtualKey((uint)e.Key, Win32.MAPVK_VK_TO_VSC_EX);
            sc = (v & 0xFF) | ((v & 0xFF00) != 0 ? 0xE000u : 0);
        }
        return sc;
    }

    /// The text a key produces under the current keyboard state, without
    /// disturbing dead-key state (flag 0x4). Null for dead keys, control
    /// characters and keys that produce nothing.
    private static string? KeyText(uint vk, uint sc, bool unmodified)
    {
        byte* state = stackalloc byte[256];
        if (unmodified) new Span<byte>(state, 256).Clear();
        else if (!Win32.GetKeyboardState(state)) return null;

        char* buf = stackalloc char[8];
        int n = Win32.ToUnicodeEx(vk, sc, state, buf, 8, 0x4, Win32.GetKeyboardLayout(0));
        if (n <= 0) return null;
        var s = new string(buf, 0, n);
        foreach (var c in s)
            if (c < 0x20 || c == 0x7F) return null;
        return s;
    }

    /// Keys with no physical key behind them. VK_PROCESSKEY: the IME owns
    /// the key. VK_PACKET, or 0xFF as WinUI reports it for non-ASCII
    /// characters: Unicode text injected by SendInput, the touch keyboard
    /// or some IMEs. Their text arrives through CharacterReceived, so they
    /// must not be marked handled (that suppresses CharacterReceived).
    private static bool IsTextOnlyKey(KeyRoutedEventArgs e) =>
        (int)e.Key is Win32.VK_PROCESSKEY or Win32.VK_PACKET or 0xFF;

    private void OnPreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (_surface == 0) return;
        if (IsTextOnlyKey(e))
        {
            _keyHadText = false;
            return;
        }

        _keyHadText = false;
        var action = e.KeyStatus.WasKeyDown ? Native.INPUT_REPEAT : Native.INPUT_PRESS;
        SendKey(e, action);
        // Swallow everything so XAML does not use Tab, arrows, etc. for
        // focus navigation. Text still arrives through CharacterReceived.
        e.Handled = true;
    }

    private void OnPreviewKeyUp(object sender, KeyRoutedEventArgs e)
    {
        if (_surface == 0) return;
        if (IsTextOnlyKey(e)) return;
        SendKey(e, Native.INPUT_RELEASE);
        e.Handled = true;
    }

    private void SendKey(KeyRoutedEventArgs e, int action)
    {
        uint vk = (uint)e.Key;
        uint sc = Scancode(e);
        var mods = CurrentMods();

        var ev = new Native.InputKey
        {
            Action = action,
            Mods = mods,
            ConsumedMods = Native.Mods.None,
            Keycode = sc,
        };

        string? unshifted = KeyText(vk, sc & 0xFF, unmodified: true);
        if (unshifted is { Length: 1 }) ev.UnshiftedCodepoint = unshifted[0];

        string? text = action == Native.INPUT_RELEASE ? null : KeyText(vk, sc & 0xFF, unmodified: false);
        if (text is not null)
        {
            // Modifiers that produced the text are consumed: shift, and
            // ctrl+alt when it is AltGr.
            if (mods.HasFlag(Native.Mods.Shift)) ev.ConsumedMods |= Native.Mods.Shift;
            if (mods.HasFlag(Native.Mods.Ctrl) && mods.HasFlag(Native.Mods.Alt))
                ev.ConsumedMods |= Native.Mods.Ctrl | Native.Mods.Alt;
        }

        if (text is null)
        {
            Native.ghostty_surface_key(_surface, ev);
            return;
        }

        byte[] utf8 = Encoding.UTF8.GetBytes(text + "\0");
        fixed (byte* p = utf8)
        {
            ev.Text = p;
            Native.ghostty_surface_key(_surface, ev);
        }
        _keyHadText = true;
    }

    private void OnCharacterReceived(UIElement sender, CharacterReceivedRoutedEventArgs e)
    {
        e.Handled = true;
        if (_keyHadText)
        {
            // The key-down already sent this character.
            _keyHadText = false;
            return;
        }
        if (_surface == 0) return;
        char c = e.Character;
        if (c < 0x20 || c == 0x7F) return;

        // IME commits and dead-key compositions only show up here. Surrogate
        // pairs arrive as two events; send each half once it is complete.
        if (char.IsHighSurrogate(c))
        {
            _pendingHigh = c;
            return;
        }
        string s = char.IsLowSurrogate(c) && _pendingHigh != 0 ? new string([_pendingHigh, c]) : c.ToString();
        _pendingHigh = '\0';

        byte[] utf8 = Encoding.UTF8.GetBytes(s);
        fixed (byte* p = utf8)
            Native.ghostty_surface_text(_surface, p, (nuint)utf8.Length);
    }

    private char _pendingHigh;

    //---------------------------------------------------------------
    // Mouse

    private void OnPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        Focus(FocusState.Pointer);
        if (_surface == 0) return;
        CapturePointer(e.Pointer);
        var pt = e.GetCurrentPoint(this);
        Native.ghostty_surface_mouse_pos(_surface, pt.Position.X, pt.Position.Y, CurrentMods());
        var button = ButtonOf(pt.Properties.PointerUpdateKind);
        if (button != Native.MouseButton.Unknown)
            Native.ghostty_surface_mouse_button(_surface, Native.MOUSE_PRESS, button, CurrentMods());
        e.Handled = true;
    }

    private void OnPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (_surface == 0) return;
        var pt = e.GetCurrentPoint(this);
        var button = ButtonOf(pt.Properties.PointerUpdateKind);
        if (button != Native.MouseButton.Unknown)
            Native.ghostty_surface_mouse_button(_surface, Native.MOUSE_RELEASE, button, CurrentMods());
        ReleasePointerCapture(e.Pointer);
        e.Handled = true;
    }

    private void OnPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (_surface == 0) return;
        // Positions are in DIPs; libghostty scales them by the content scale.
        var pt = e.GetCurrentPoint(this);
        Native.ghostty_surface_mouse_pos(_surface, pt.Position.X, pt.Position.Y, CurrentMods());
        e.Handled = true;
    }

    private void OnPointerWheelChanged(object sender, PointerRoutedEventArgs e)
    {
        if (_surface == 0) return;
        var props = e.GetCurrentPoint(this).Properties;
        double delta = props.MouseWheelDelta / 120.0;
        if (props.IsHorizontalMouseWheel)
            Native.ghostty_surface_mouse_scroll(_surface, delta, 0, 0);
        else
            Native.ghostty_surface_mouse_scroll(_surface, 0, delta, 0);
        e.Handled = true;
    }

    private static Native.MouseButton ButtonOf(PointerUpdateKind kind) => kind switch
    {
        PointerUpdateKind.LeftButtonPressed or PointerUpdateKind.LeftButtonReleased => Native.MouseButton.Left,
        PointerUpdateKind.RightButtonPressed or PointerUpdateKind.RightButtonReleased => Native.MouseButton.Right,
        PointerUpdateKind.MiddleButtonPressed or PointerUpdateKind.MiddleButtonReleased => Native.MouseButton.Middle,
        PointerUpdateKind.XButton1Pressed or PointerUpdateKind.XButton1Released => Native.MouseButton.Four,
        PointerUpdateKind.XButton2Pressed or PointerUpdateKind.XButton2Released => Native.MouseButton.Five,
        _ => Native.MouseButton.Unknown,
    };
}
