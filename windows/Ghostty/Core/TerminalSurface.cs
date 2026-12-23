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
/// Frames are presented by libghostty's render thread through a DXGI swap
/// chain attached to a SwapChainPanel. When the swap chain is unavailable
/// the host takes each finished frame and copies it into a WriteableBitmap
/// instead (the CPU path).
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

    /// The inspector while it is visible, 0 otherwise. The core draws it
    /// on top of every frame; the host opens and closes it and feeds it
    /// input, focus, size and content scale.
    private nint _inspector;

    /// Raised once the libghostty surface exists.
    public event Action? Created;

    /// Raised on the UI thread when the title changes.
    public event Action<string>? TitleChanged;

    /// Raised on the UI thread when libghostty asks to close this surface
    /// (for example the child process exited). The argument says whether
    /// the process is still alive.
    public event Action<bool>? CloseRequested;

    /// Raised on the UI thread when the terminal rang the bell (BEL).
    public event Action? BellRang;

    /// Raised on the UI thread when the child process exited while the
    /// surface stays open (wait-after-command or an abnormal exit).
    public event Action<Native.ChildExited>? ChildExited;

    /// Raised on the UI thread when the pointer enters (url) or leaves
    /// (null) a link.
    public event Action<string?>? LinkHovered;

    /// GPU presentation: libghostty's render thread presents into a DXGI
    /// swap chain attached to this panel. Null when the swap chain is not
    /// available; then frames come through the CPU path into _image.
    private SwapChainPanel? _panel;

    /// The window that hosts this surface. libghostty does not draw to it,
    /// but the surface config requires one. Updated when the surface
    /// moves to another window (the IME uses it to place candidates).
    public nint WindowHandle { get; set; }

    /// How to create the libghostty surface: which surface to inherit the
    /// working directory and font size from, and in what context. Read
    /// once, when the control first loads.
    public sealed class Options
    {
        public nint InheritFrom;
        public int Context = Native.SURFACE_CONTEXT_WINDOW;
        public string? WorkingDirectory;
    }

    private readonly Options? _options;

    /// Actions for the surface's container (tab and window actions such
    /// as goto_tab or close_tab). Called synchronously inside the tick; the
    /// return value says whether the action was performed, so the handler
    /// must decide that right away and defer any UI work.
    public Func<Native.ActionValue, bool>? HostAction { get; set; }

    /// True when frames are presented by the GPU (swap chain), false when
    /// they are copied through the CPU.
    public bool GpuPresentation => _panel is not null;

    /// The libghostty surface handle, or 0 before load and after close.
    public nint Handle => _surface;

    public TerminalSurface(Options? options = null)
    {
        _options = options;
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
        GotFocus += (_, _) =>
        {
            SetFocus(true);
            _ime?.FocusEnter();
        };
        LostFocus += (_, _) =>
        {
            _ime?.FocusLeave();
            SetFocus(false);
        };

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

    private XamlRoot? _root;

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        // Loaded fires again each time the surface is put back in a
        // window: switching windows (tab moved, undo of a close) or after
        // being held for undo. Keep the existing surface then.
        _root = XamlRoot;
        if (_root is not null) _root.Changed += OnXamlRootChanged;
        if (_surface != 0)
        {
            OnScaleMaybeChanged();
            UpdateSize();
            return;
        }
        _scale = XamlRoot?.RasterizationScale ?? 1.0;

        _self = GCHandle.Alloc(this);
        var config = _options?.InheritFrom is nint src && src != 0 && FromHandle(src) is not null
            ? Native.ghostty_surface_inherited_config(src, _options.Context)
            : Native.ghostty_surface_config_new();
        if (_options is not null) config.Context = _options.Context;
        config.PlatformTag = Native.PLATFORM_WINDOWS;
        config.PlatformHandle = WindowHandle;
        config.Userdata = GCHandle.ToIntPtr(_self);
        config.ScaleFactor = _scale;

        // libghostty copies the working directory during surface_new.
        nint wd = 0;
        if (_options?.WorkingDirectory is { Length: > 0 } dir)
        {
            wd = Marshal.StringToCoTaskMemUTF8(dir);
            config.WorkingDirectory = (byte*)wd;
        }
        try
        {
            _surface = Native.ghostty_surface_new(GhosttyApp.Instance.Handle, &config);
        }
        finally
        {
            if (wd != 0) Marshal.FreeCoTaskMem(wd);
        }
        if (_surface == 0)
        {
            _self.Free();
            Log.Info("ghostty_surface_new failed");
            return;
        }

        AttachSwapChain();
        Log.Info($"surface created scale={_scale:0.00} gpu={GpuPresentation}");
        Native.ghostty_surface_set_content_scale(_surface, _scale, _scale);
        UpdateSize();
        CreateIme();
        if (!_visible) Native.ghostty_surface_set_occlusion(_surface, false);
        else Focus(FocusState.Programmatic);
        Created?.Invoke();
    }

    /// Unloading does not free the surface: a tab moving to another window
    /// or a closed tab held for undo is unloaded but must keep running.
    /// The owner calls Close() when the terminal is really gone.
    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (_root is not null) _root.Changed -= OnXamlRootChanged;
        _root = null;
    }

    /// Whether this surface is the one shown in its window. Background
    /// tabs stay loaded (so their swap chains stay attached) but are
    /// hidden; the renderer skips drawing them.
    public void SetVisible(bool visible)
    {
        _visible = visible;
        IsTabStop = visible;
        if (_surface != 0) Native.ghostty_surface_set_occlusion(_surface, visible);
    }

    private bool _visible = true;

    /// The surface's own title, as last set by the program.
    public string Title { get; private set; } = "";

    /// The working directory last reported by the shell (OSC 7), if any.
    public string? Pwd { get; private set; }

    public bool ProcessExited => _surface != 0 && Native.ghostty_surface_process_exited(_surface);

    // ISwapChainPanelNative (microsoft.ui.xaml.media.dxinterop.h), WinUI 3.
    private static readonly Guid IID_ISwapChainPanelNative = new("63aad0b8-7c24-40ff-85a8-640d944cc325");
    // IDXGISwapChain2, for SetMatrixTransform.
    private static readonly Guid IID_IDXGISwapChain2 = new("a8be2ac4-199f-4946-b331-79599fb98de7");

    /// If libghostty presents through a swap chain, show it in a
    /// SwapChainPanel instead of the CPU image.
    private void AttachSwapChain()
    {
        nint swapChain = Native.ghostty_surface_swap_chain(_surface);
        if (swapChain == 0) return;

        var panel = new SwapChainPanel
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            IsHitTestVisible = false,
        };
        nint unk = ((WinRT.IWinRTObject)panel).NativeObject.ThisPtr;
        var iid = IID_ISwapChainPanelNative;
        if (Marshal.QueryInterface(unk, in iid, out nint native) != 0)
        {
            Log.Info("SwapChainPanel has no ISwapChainPanelNative; using CPU frames");
            return;
        }
        try
        {
            // ISwapChainPanelNative::SetSwapChain is vtable slot 3.
            var setSwapChain = (delegate* unmanaged[Stdcall]<nint, nint, int>)(*(void***)native)[3];
            int hr = setSwapChain(native, swapChain);
            if (hr < 0)
            {
                Log.Info($"SetSwapChain failed hr=0x{hr:x8}; using CPU frames");
                return;
            }
        }
        finally
        {
            Marshal.Release(native);
        }

        _panel = panel;
        _panel.CompositionScaleChanged += (_, _) => ApplySwapChainScale();
        // The panel itself takes no input (IsHitTestVisible = false), so
        // put it in a grid with a transparent background: that background
        // is what makes this control a hit-test target for mouse and wheel
        // events. Without it, pointer events over the terminal go nowhere.
        Content = new Grid
        {
            Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent),
            Children = { _panel },
        };
        ApplySwapChainScale();
    }

    /// The swap chain is in physical pixels but the panel lays it out in
    /// DIPs, so scale it down by the composition scale (per the
    /// SwapChainPanel docs) or it shows up enlarged.
    private void ApplySwapChainScale()
    {
        if (_panel is null || _surface == 0) return;
        nint swapChain = Native.ghostty_surface_swap_chain(_surface);
        if (swapChain == 0) return;
        var iid = IID_IDXGISwapChain2;
        if (Marshal.QueryInterface(swapChain, in iid, out nint sc2) != 0) return;
        try
        {
            float* m = stackalloc float[6];
            m[0] = 1f / _panel.CompositionScaleX; m[1] = 0;
            m[2] = 0; m[3] = 1f / _panel.CompositionScaleY;
            m[4] = 0; m[5] = 0;
            // IDXGISwapChain2::SetMatrixTransform is vtable slot 34.
            var setMatrix = (delegate* unmanaged[Stdcall]<nint, float*, int>)(*(void***)sc2)[34];
            int hr = setMatrix(sc2, m);
            if (hr < 0) Log.Info($"SetMatrixTransform failed hr=0x{hr:x8}");
        }
        finally
        {
            Marshal.Release(sc2);
        }
    }

    /// Free the libghostty surface. Safe to call more than once.
    public void Close()
    {
        if (_surface == 0) return;
        if (_root is not null) _root.Changed -= OnXamlRootChanged;
        _root = null;
        _ime?.Dispose();
        _ime = null;
        // The inspector is freed by the core with the surface.
        _inspector = 0;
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

    private void OnXamlRootChanged(XamlRoot sender, XamlRootChangedEventArgs args) => OnScaleMaybeChanged();

    private void OnScaleMaybeChanged()
    {
        double scale = XamlRoot?.RasterizationScale ?? _scale;
        if (scale == _scale || _surface == 0) return;
        _scale = scale;
        Native.ghostty_surface_set_content_scale(_surface, _scale, _scale);
        if (_inspector != 0) Native.ghostty_inspector_set_content_scale(_inspector, _scale, _scale);
        UpdateSize();
    }

    private void UpdateSize()
    {
        if (_surface == 0) return;
        // A hidden (background) tab lays out at 0x0. Keep its last size so
        // the terminal is not reflowed to one column; it gets the real size
        // again when shown.
        if (ActualWidth <= 0 || ActualHeight <= 0) return;
        uint w = (uint)Math.Max(1, Math.Round(ActualWidth * _scale));
        uint h = (uint)Math.Max(1, Math.Round(ActualHeight * _scale));
        Native.ghostty_surface_set_size(_surface, w, h);
        if (_inspector != 0) Native.ghostty_inspector_set_size(_inspector, w, h);
    }

    private void SetFocus(bool focused)
    {
        if (_surface != 0) Native.ghostty_surface_set_focus(_surface, focused);
        if (_inspector != 0) Native.ghostty_inspector_set_focus(_inspector, focused);
    }

    //---------------------------------------------------------------
    // Inspector

    /// Show or hide the inspector. The core draws it on top of every
    /// frame of this surface, on the render thread.
    private void SetInspectorVisible(bool visible)
    {
        if (_surface == 0) return;
        if (visible)
        {
            if (_inspector != 0) return;
            nint inspector = Native.ghostty_surface_inspector(_surface);
            if (inspector == 0) return;
            if (!Native.ghostty_inspector_d3d11_init(inspector))
            {
                Native.ghostty_inspector_free(_surface);
                return;
            }
            _inspector = inspector;
            Native.ghostty_inspector_set_content_scale(inspector, _scale, _scale);
            UpdateSize();
            Native.ghostty_inspector_set_focus(inspector, true);
            Native.ghostty_surface_refresh(_surface);
        }
        else
        {
            if (_inspector == 0) return;
            // Stop the core drawing it first, then free it.
            Native.ghostty_inspector_d3d11_shutdown(_inspector);
            Native.ghostty_inspector_free(_surface);
            _inspector = 0;
            Native.ghostty_surface_refresh(_surface);
        }
    }

    //---------------------------------------------------------------
    // Actions (called on the UI thread from inside ghostty_app_tick)

    internal bool HandleAction(Native.ActionValue action)
    {
        switch (action.Tag)
        {
            case Native.ActionTag.Render:
                OnUi(() =>
                {
                    Present();
                    // The cursor may have moved; keep the candidate
                    // window on it while composing.
                    _ime?.NotifyLayoutChanged();
                });
                return true;

            case Native.ActionTag.SetTitle:
            {
                var title = Native.Utf8(action.Payload<Native.ActionSetTitle>().Title) ?? "";
                OnUi(() =>
                {
                    Title = title;
                    TitleChanged?.Invoke(title);
                });
                return true;
            }

            case Native.ActionTag.Pwd:
            {
                var pwd = Native.Utf8(action.Payload<Native.ActionPwd>().Pwd);
                OnUi(() => Pwd = pwd);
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
            {
                var shape = (Native.MouseShape)action.Payload<int>();
                OnUi(() => SetCursorShape(shape));
                return true;
            }

            case Native.ActionTag.MouseVisibility:
            {
                bool visible = action.Payload<int>() == Native.MOUSE_VISIBLE;
                OnUi(() => SetCursorVisible(visible));
                return true;
            }

            case Native.ActionTag.MouseOverLink:
            {
                var p = action.Payload<Native.ActionMouseOverLink>();
                string? url = p.Url == null || p.Len == 0
                    ? null
                    : Encoding.UTF8.GetString(p.Url, checked((int)p.Len));
                OnUi(() => LinkHovered?.Invoke(url));
                return true;
            }

            case Native.ActionTag.RingBell:
                OnUi(() => BellRang?.Invoke());
                return true;

            case Native.ActionTag.ShowChildExited:
            {
                var info = action.Payload<Native.ChildExited>();
                // Ignore exits during startup (runtime 0); the core then
                // writes its own message into the terminal.
                if (info.RuntimeMs == 0) return false;
                OnUi(() => ChildExited?.Invoke(info));
                return true;
            }

            case Native.ActionTag.Inspector:
            {
                // ghostty_action_inspector_e: 0 toggle, 1 show, 2 hide.
                int mode = action.Payload<int>();
                OnUi(() => SetInspectorVisible(mode != 2));
                return true;
            }

            case Native.ActionTag.RenderInspector:
                // The inspector's UI wants a new frame. libghostty can be
                // calling from its render thread (it is inside a frame
                // then), so only schedule a render; never draw here.
                OnUi(() =>
                {
                    if (_inspector != 0 && _surface != 0) Native.ghostty_surface_refresh(_surface);
                });
                return true;

            default:
                return HostAction?.Invoke(action) ?? false;
        }
    }

    private void OnUi(Action fn)
    {
        if (DispatcherQueue.HasThreadAccess) fn();
        else DispatcherQueue.TryEnqueue(() => fn());
    }

    private static void OpenUrl(string url) => Shell.OpenUrl(url);

    //---------------------------------------------------------------
    // Cursor

    private InputSystemCursorShape _cursorShape = InputSystemCursorShape.IBeam;
    private bool _cursorVisible = true;

    private void SetCursorShape(Native.MouseShape shape)
    {
        _cursorShape = CursorFor(shape);
        if (_cursorVisible) ProtectedCursor = InputSystemCursor.Create(_cursorShape);
    }

    private void SetCursorVisible(bool visible)
    {
        if (_cursorVisible == visible) return;
        _cursorVisible = visible;
        // WinUI hides the pointer over an element whose cursor is null.
        ProtectedCursor = visible ? InputSystemCursor.Create(_cursorShape) : null;
    }

    /// Map ghostty (CSS-style) cursor names to the closest Windows cursor.
    private static InputSystemCursorShape CursorFor(Native.MouseShape shape) => shape switch
    {
        Native.MouseShape.Text or Native.MouseShape.VerticalText => InputSystemCursorShape.IBeam,
        Native.MouseShape.Pointer or Native.MouseShape.Alias => InputSystemCursorShape.Hand,
        Native.MouseShape.Help => InputSystemCursorShape.Help,
        Native.MouseShape.Wait => InputSystemCursorShape.Wait,
        Native.MouseShape.Progress => InputSystemCursorShape.AppStarting,
        Native.MouseShape.Crosshair or Native.MouseShape.Cell => InputSystemCursorShape.Cross,
        Native.MouseShape.Move or Native.MouseShape.AllScroll
            or Native.MouseShape.Grab or Native.MouseShape.Grabbing => InputSystemCursorShape.SizeAll,
        Native.MouseShape.NoDrop or Native.MouseShape.NotAllowed => InputSystemCursorShape.UniversalNo,
        Native.MouseShape.ColResize or Native.MouseShape.EResize or Native.MouseShape.WResize
            or Native.MouseShape.EwResize => InputSystemCursorShape.SizeWestEast,
        Native.MouseShape.RowResize or Native.MouseShape.NResize or Native.MouseShape.SResize
            or Native.MouseShape.NsResize => InputSystemCursorShape.SizeNorthSouth,
        Native.MouseShape.NeResize or Native.MouseShape.SwResize
            or Native.MouseShape.NeswResize => InputSystemCursorShape.SizeNortheastSouthwest,
        Native.MouseShape.NwResize or Native.MouseShape.SeResize
            or Native.MouseShape.NwseResize => InputSystemCursorShape.SizeNorthwestSoutheast,
        _ => InputSystemCursorShape.Arrow,
    };

    //---------------------------------------------------------------
    // Presentation (CPU path)

    private void Present()
    {
        if (FrameStats.Enabled) FrameStats.Count();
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

    private void CompleteConfirmed(nint state, Features.ClipboardConfirmation.Request request, bool remember)
    {
        if (_surface == 0) return;

        // Pin everything in native memory for the duration of the call.
        var allocations = new List<nint>();
        nint Pin(byte[] bytes, bool nulTerminate)
        {
            int n = bytes.Length + (nulTerminate ? 1 : 0);
            nint p = Marshal.AllocHGlobal(Math.Max(n, 1));
            Marshal.Copy(bytes, 0, p, bytes.Length);
            if (nulTerminate) ((byte*)p)[bytes.Length] = 0;
            allocations.Add(p);
            return p;
        }

        try
        {
            int count = request.Contents.Count;
            var contents = stackalloc Native.ClipboardContent[Math.Max(count, 1)];
            for (int i = 0; i < count; i++)
            {
                var (mime, data) = request.Contents[i];
                contents[i] = new Native.ClipboardContent
                {
                    Mime = (byte*)Pin(Encoding.UTF8.GetBytes(mime), true),
                    Data = (byte*)Pin(data, false),
                    Len = (nuint)data.Length,
                };
            }

            int availCount = request.Available.Count;
            var available = stackalloc byte*[Math.Max(availCount, 1)];
            for (int i = 0; i < availCount; i++)
                available[i] = (byte*)Pin(Encoding.UTF8.GetBytes(request.Available[i]), true);

            var complete = new Native.ClipboardComplete
            {
                Contents = contents,
                ContentsLen = (nuint)count,
                Available = availCount > 0 ? available : null,
                AvailableLen = (nuint)availCount,
                Confirmed = 1,
                Remember = remember ? (byte)1 : (byte)0,
            };
            Native.ghostty_surface_complete_clipboard_request(_surface, &complete, state);
        }
        finally
        {
            foreach (var p in allocations) Marshal.FreeHGlobal(p);
        }
    }

    /// Run a keybind action by name (for example "paste_from_clipboard").
    public bool PerformAction(string action)
    {
        if (_surface == 0) return false;
        byte[] utf8 = Encoding.UTF8.GetBytes(action);
        fixed (byte* p = utf8)
            return Native.ghostty_surface_binding_action(_surface, p, (nuint)utf8.Length);
    }

    /// Ask libghostty to close this surface. It confirms first when a
    /// program is running (per confirm-close-surface) by calling back
    /// through close_surface.
    public void RequestClose()
    {
        if (_surface != 0) Native.ghostty_surface_request_close(_surface);
    }

    public bool NeedsConfirmQuit => _surface != 0 && Native.ghostty_surface_needs_confirm_quit(_surface);

    //---------------------------------------------------------------
    // Keyboard

    /// For the global key hook, which sees keys meant for other apps.
    internal static Native.Mods CurrentModsForHook() => CurrentMods();

    /// The character a key makes with no modifiers.
    internal static string? UnshiftedText(uint vk, uint scanCode) => KeyText(vk, scanCode & 0xFF, unmodified: true);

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
    ///
    /// Unicode text injected with SendInput (touch keyboard, remote and
    /// automation tools) can also arrive as an ordinary printable virtual
    /// key with scancode 0 and without the Shift state that produced it.
    /// Computing text from the keyboard state would then turn "&" into
    /// "7", so printable keys with no scancode are text-only too.
    ///
    /// A key with Ctrl or Alt down is a command (Ctrl+C), never plain
    /// text, so it always goes through the normal key path.
    private static bool IsTextOnlyKey(KeyRoutedEventArgs e)
    {
        int vk = (int)e.Key;
        if (vk is Win32.VK_PROCESSKEY or Win32.VK_PACKET or 0xFF) return true;
        if (e.KeyStatus.ScanCode != 0 || !IsPrintableVk(vk)) return false;
        return !Win32.IsDown(Win32.VK_CONTROL) && !Win32.IsDown(Win32.VK_MENU);
    }

    /// Virtual keys that type a character: space, digits, letters, numpad
    /// digits and operators, and the OEM punctuation keys.
    private static bool IsPrintableVk(int vk) =>
        vk == 0x20 ||
        vk is >= 0x30 and <= 0x39 ||
        vk is >= 0x41 and <= 0x5A ||
        vk is >= 0x60 and <= 0x6F ||
        vk is >= 0xBA and <= 0xC0 ||
        vk is >= 0xDB and <= 0xDF ||
        vk == 0xE2;

    private void OnPreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (_surface == 0) return;
        if (IsTextOnlyKey(e))
        {
            _keyHadText = false;
            return;
        }

        if (_inspector != 0)
        {
            // The inspector covers the terminal and gets every key, so the
            // keybind that opened it would never reach the core to close it
            // again. Handle that one here.
            if (!e.KeyStatus.WasKeyDown && IsActionShortcut("inspector:toggle", e))
            {
                SetInspectorVisible(false);
                e.Handled = true;
                return;
            }
            _keyHadText = SendInspectorKey(e, e.KeyStatus.WasKeyDown ? Native.INPUT_REPEAT : Native.INPUT_PRESS);
            e.Handled = true;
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
        if (_inspector != 0)
        {
            SendInspectorKey(e, Native.INPUT_RELEASE);
            _keyHadText = false;
            e.Handled = true;
            return;
        }
        SendKey(e, Native.INPUT_RELEASE);
        e.Handled = true;
    }

    /// Whether a key event is the keybind for an action, in the host's
    /// "Ctrl+Shift+T" form (GhosttyConfig.ShortcutFor). Letters, digits
    /// and punctuation are compared with the key's unmodified character.
    private static bool IsActionShortcut(string action, KeyRoutedEventArgs e)
    {
        string? shortcut = GhosttyApp.Instance.Config.ShortcutFor(action);
        if (string.IsNullOrEmpty(shortcut)) return false;

        var parts = shortcut.Split('+');
        var mods = CurrentMods();
        bool ctrl = false, alt = false, shift = false, super = false;
        for (int i = 0; i < parts.Length - 1; i++)
        {
            switch (parts[i])
            {
                case "Ctrl": ctrl = true; break;
                case "Alt": alt = true; break;
                case "Shift": shift = true; break;
                case "Win": super = true; break;
                default: return false;
            }
        }
        if (ctrl != mods.HasFlag(Native.Mods.Ctrl) ||
            alt != mods.HasFlag(Native.Mods.Alt) ||
            shift != mods.HasFlag(Native.Mods.Shift) ||
            super != mods.HasFlag(Native.Mods.Super)) return false;

        string key = parts[^1];
        if (key.Length != 1) return false;
        string? plain = KeyText((uint)e.Key, Scancode(e) & 0xFF, unmodified: true);
        return plain is { Length: 1 } && string.Equals(plain, key, StringComparison.OrdinalIgnoreCase);
    }

    /// Send a key event to the inspector. Returns true when the key's
    /// text was sent too, so CharacterReceived does not send it again.
    private bool SendInspectorKey(KeyRoutedEventArgs e, int action)
    {
        uint vk = (uint)e.Key;
        Native.ghostty_inspector_key(_inspector, action, InspectorKey(vk), CurrentMods());
        if (action == Native.INPUT_RELEASE) return false;

        string? text = KeyText(vk, Scancode(e) & 0xFF, unmodified: false);
        if (text is null) return false;
        byte[] utf8 = Encoding.UTF8.GetBytes(text + "\0");
        fixed (byte* p = utf8) Native.ghostty_inspector_text(_inspector, p);
        return true;
    }

    /// The ghostty key for a Windows virtual key. The inspector only
    /// needs the keys imgui has names for; everything else is
    /// unidentified and arrives as text.
    private static Native.GhosttyKey InspectorKey(uint vk) => (VirtualKey)vk switch
    {
        VirtualKey.Back => Native.GhosttyKey.Backspace,
        VirtualKey.Tab => Native.GhosttyKey.Tab,
        VirtualKey.Enter => Native.GhosttyKey.Enter,
        VirtualKey.Shift => Native.GhosttyKey.ShiftLeft,
        VirtualKey.Control => Native.GhosttyKey.ControlLeft,
        VirtualKey.Menu => Native.GhosttyKey.AltLeft,
        VirtualKey.Pause => Native.GhosttyKey.Pause,
        (VirtualKey)0x14 => Native.GhosttyKey.CapsLock, // VK_CAPITAL
        VirtualKey.Escape => Native.GhosttyKey.Escape,
        VirtualKey.Space => Native.GhosttyKey.Space,
        VirtualKey.PageUp => Native.GhosttyKey.PageUp,
        VirtualKey.PageDown => Native.GhosttyKey.PageDown,
        VirtualKey.End => Native.GhosttyKey.End,
        VirtualKey.Home => Native.GhosttyKey.Home,
        VirtualKey.Left => Native.GhosttyKey.ArrowLeft,
        VirtualKey.Up => Native.GhosttyKey.ArrowUp,
        VirtualKey.Right => Native.GhosttyKey.ArrowRight,
        VirtualKey.Down => Native.GhosttyKey.ArrowDown,
        VirtualKey.Insert => Native.GhosttyKey.Insert,
        VirtualKey.Delete => Native.GhosttyKey.Delete,
        (VirtualKey)0x90 => Native.GhosttyKey.NumLock, // VK_NUMLOCK
        VirtualKey.Divide => Native.GhosttyKey.NumpadDivide,
        VirtualKey.Multiply => Native.GhosttyKey.NumpadMultiply,
        VirtualKey.Subtract => Native.GhosttyKey.NumpadSubtract,
        VirtualKey.Add => Native.GhosttyKey.NumpadAdd,
        VirtualKey.Decimal => Native.GhosttyKey.NumpadDecimal,
        VirtualKey.Separator => Native.GhosttyKey.NumpadSeparator,
        (VirtualKey)0xBA => Native.GhosttyKey.Semicolon, // VK_OEM_1
        (VirtualKey)0xBB => Native.GhosttyKey.Equal, // VK_OEM_PLUS
        (VirtualKey)0xBC => Native.GhosttyKey.Comma, // VK_OEM_COMMA
        (VirtualKey)0xBD => Native.GhosttyKey.Minus, // VK_OEM_MINUS
        (VirtualKey)0xBE => Native.GhosttyKey.Period, // VK_OEM_PERIOD
        (VirtualKey)0xBF => Native.GhosttyKey.Slash, // VK_OEM_2
        (VirtualKey)0xC0 => Native.GhosttyKey.Backquote, // VK_OEM_3
        (VirtualKey)0xDB => Native.GhosttyKey.BracketLeft, // VK_OEM_4
        (VirtualKey)0xDC => Native.GhosttyKey.Backslash, // VK_OEM_5
        (VirtualKey)0xDD => Native.GhosttyKey.BracketRight, // VK_OEM_6
        (VirtualKey)0xDE => Native.GhosttyKey.Quote, // VK_OEM_7
        // The letter, digit, numpad and function key values are each a
        // contiguous run in both enums.
        >= VirtualKey.Number0 and <= VirtualKey.Number9 =>
            (Native.GhosttyKey)((int)Native.GhosttyKey.Digit0 + (int)vk - (int)VirtualKey.Number0),
        >= VirtualKey.A and <= VirtualKey.Z =>
            (Native.GhosttyKey)((int)Native.GhosttyKey.A + (int)vk - (int)VirtualKey.A),
        >= VirtualKey.NumberPad0 and <= VirtualKey.NumberPad9 =>
            (Native.GhosttyKey)((int)Native.GhosttyKey.Numpad0 + (int)vk - (int)VirtualKey.NumberPad0),
        >= VirtualKey.F1 and <= VirtualKey.F24 =>
            (Native.GhosttyKey)((int)Native.GhosttyKey.F1 + (int)vk - (int)VirtualKey.F1),
        _ => Native.GhosttyKey.Unidentified,
    };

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

    //---------------------------------------------------------------
    // Input method

    private ImeHost? _ime;

    private void CreateIme()
    {
        try
        {
            _ime = new ImeHost(() => _surface, SurfaceScreenBounds, () => _scale, CommitImeText);
        }
        catch (Exception e)
        {
            // Without it typing still works; only IME composition is lost.
            Log.Info($"IME unavailable: {e.Message}");
        }
    }

    /// The surface's bounds on screen, in DIPs, for placing the IME
    /// candidate window.
    private Windows.Foundation.Rect SurfaceScreenBounds()
    {
        var origin = TransformToVisual(null).TransformPoint(new Windows.Foundation.Point(0, 0));
        var window = XamlRoot is null ? default : GetWindowClientOrigin();
        return new Windows.Foundation.Rect(
            window.X + origin.X,
            window.Y + origin.Y,
            ActualWidth,
            ActualHeight);
    }

    /// The window client area's top-left on screen, in DIPs.
    private Windows.Foundation.Point GetWindowClientOrigin()
    {
        var p = new Win32.POINT();
        Win32.ClientToScreen(WindowHandle, ref p);
        return new Windows.Foundation.Point(p.x / _scale, p.y / _scale);
    }

    private void CommitImeText(string text)
    {
        if (_surface == 0) return;
        if (_inspector != 0)
        {
            byte[] nul = Encoding.UTF8.GetBytes(text + "\0");
            fixed (byte* p = nul) Native.ghostty_inspector_text(_inspector, p);
            return;
        }
        byte[] utf8 = Encoding.UTF8.GetBytes(text);
        fixed (byte* p = utf8)
            Native.ghostty_surface_text(_surface, p, (nuint)utf8.Length);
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

        if (_inspector != 0)
        {
            byte[] nul = Encoding.UTF8.GetBytes(s + "\0");
            fixed (byte* p = nul) Native.ghostty_inspector_text(_inspector, p);
            return;
        }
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
        var button = ButtonOf(pt.Properties.PointerUpdateKind);
        if (_inspector != 0)
        {
            // The inspector covers the terminal, so it gets every press.
            Native.ghostty_inspector_mouse_pos(_inspector, pt.Position.X, pt.Position.Y);
            if (button != Native.MouseButton.Unknown)
                Native.ghostty_inspector_mouse_button(_inspector, Native.MOUSE_PRESS, button, CurrentMods());
            e.Handled = true;
            return;
        }
        Native.ghostty_surface_mouse_pos(_surface, pt.Position.X, pt.Position.Y, CurrentMods());
        if (button != Native.MouseButton.Unknown)
            Native.ghostty_surface_mouse_button(_surface, Native.MOUSE_PRESS, button, CurrentMods());
        e.Handled = true;
    }

    private void OnPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (_surface == 0) return;
        var pt = e.GetCurrentPoint(this);
        var button = ButtonOf(pt.Properties.PointerUpdateKind);
        if (_inspector != 0)
        {
            if (button != Native.MouseButton.Unknown)
                Native.ghostty_inspector_mouse_button(_inspector, Native.MOUSE_RELEASE, button, CurrentMods());
            ReleasePointerCapture(e.Pointer);
            e.Handled = true;
            return;
        }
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
        if (_inspector != 0)
        {
            Native.ghostty_inspector_mouse_pos(_inspector, pt.Position.X, pt.Position.Y);
            e.Handled = true;
            return;
        }
        Native.ghostty_surface_mouse_pos(_surface, pt.Position.X, pt.Position.Y, CurrentMods());
        e.Handled = true;
    }

    private void OnPointerWheelChanged(object sender, PointerRoutedEventArgs e)
    {
        if (_surface == 0) return;
        var props = e.GetCurrentPoint(this).Properties;
        int raw = props.MouseWheelDelta;

        if (_inspector != 0)
        {
            // imgui scrolls by wheel notches, positive up.
            double notches = raw / 120.0;
            if (props.IsHorizontalMouseWheel)
                Native.ghostty_inspector_mouse_scroll(_inspector, notches, 0, 0);
            else
                Native.ghostty_inspector_mouse_scroll(_inspector, 0, notches, 0);
            e.Handled = true;
            return;
        }

        // A mouse wheel moves in whole notches of 120. Precision touchpads
        // and smooth-scrolling mice report smaller steps; for those, pass
        // a pixel distance with the precision flag so scrolling is smooth
        // instead of rounding every small step up to a whole line.
        bool precision = raw % 120 != 0;
        double delta;
        int scrollMods = 0;
        if (precision)
        {
            // Precision deltas are pixels in the core, in the surface's
            // device pixels (it compares them against the cell height in
            // pixels). Windows defines one notch (120) as three lines by
            // default; convert to that many cell heights of pixels.
            delta = raw / 120.0 * 3 * LineHeightDips() * _scale;
            scrollMods = 1; // ScrollMods.precision
        }
        else
        {
            delta = raw / 120.0;
        }

        if (props.IsHorizontalMouseWheel)
            Native.ghostty_surface_mouse_scroll(_surface, delta, 0, scrollMods);
        else
            Native.ghostty_surface_mouse_scroll(_surface, 0, delta, scrollMods);
        e.Handled = true;
    }

    /// The terminal's cell height in DIPs.
    private double LineHeightDips()
    {
        if (_surface == 0) return 16;
        var size = Native.ghostty_surface_size(_surface);
        return size.CellHeightPx > 0 ? size.CellHeightPx / _scale : 16;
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
