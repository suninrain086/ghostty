//! Minimal WGL (Windows OpenGL) support for the OpenGL renderer.
//!
//! The renderer never draws to a window: it renders into a framebuffer
//! object and hands the pixels to the apprt (see `OpenGL.present`). WGL
//! still needs a device context with a pixel format to make a context
//! current, so we create one hidden window that exists only to own that
//! DC. All contexts created from a `Device` share it.
//!
//! This is proof-of-concept level: one shared DC means the contexts of
//! different surfaces must not be current on different threads at the
//! same instant on drivers that dislike it. Give each renderer its own
//! hidden window if that ever shows up in practice.
const std = @import("std");

const log = std.log.scoped(.opengl_wgl);

pub const HWND = *opaque {};
pub const HDC = *opaque {};
pub const HGLRC = *opaque {};
const HMODULE = *opaque {};
const Proc = *const fn () callconv(.winapi) void;

const PIXELFORMATDESCRIPTOR = extern struct {
    nSize: u16 = @sizeOf(PIXELFORMATDESCRIPTOR),
    nVersion: u16 = 1,
    dwFlags: u32 = 0,
    iPixelType: u8 = 0,
    cColorBits: u8 = 0,
    cRedBits: u8 = 0,
    cRedShift: u8 = 0,
    cGreenBits: u8 = 0,
    cGreenShift: u8 = 0,
    cBlueBits: u8 = 0,
    cBlueShift: u8 = 0,
    cAlphaBits: u8 = 0,
    cAlphaShift: u8 = 0,
    cAccumBits: u8 = 0,
    cAccumRedBits: u8 = 0,
    cAccumGreenBits: u8 = 0,
    cAccumBlueBits: u8 = 0,
    cAccumAlphaBits: u8 = 0,
    cDepthBits: u8 = 0,
    cStencilBits: u8 = 0,
    cAuxBuffers: u8 = 0,
    iLayerType: u8 = 0,
    bReserved: u8 = 0,
    dwLayerMask: u32 = 0,
    dwVisibleMask: u32 = 0,
    dwDamageMask: u32 = 0,
};

const PFD_DRAW_TO_WINDOW = 0x00000004;
const PFD_SUPPORT_OPENGL = 0x00000020;
const PFD_TYPE_RGBA = 0;

const WGL_CONTEXT_MAJOR_VERSION_ARB = 0x2091;
const WGL_CONTEXT_MINOR_VERSION_ARB = 0x2092;
const WGL_CONTEXT_PROFILE_MASK_ARB = 0x9126;
const WGL_CONTEXT_CORE_PROFILE_BIT_ARB = 0x00000001;

const CreateContextAttribsFn = *const fn (
    hdc: HDC,
    share: ?HGLRC,
    attribs: [*:0]const c_int,
) callconv(.winapi) ?HGLRC;

extern "user32" fn CreateWindowExW(
    ex_style: u32,
    class_name: [*:0]const u16,
    window_name: [*:0]const u16,
    style: u32,
    x: c_int,
    y: c_int,
    w: c_int,
    h: c_int,
    parent: ?HWND,
    menu: ?*anyopaque,
    instance: ?*anyopaque,
    param: ?*anyopaque,
) callconv(.winapi) ?HWND;
extern "user32" fn DestroyWindow(hwnd: HWND) callconv(.winapi) c_int;
extern "user32" fn GetDC(hwnd: ?HWND) callconv(.winapi) ?HDC;
extern "user32" fn ReleaseDC(hwnd: ?HWND, hdc: HDC) callconv(.winapi) c_int;

extern "gdi32" fn ChoosePixelFormat(hdc: HDC, pfd: *const PIXELFORMATDESCRIPTOR) callconv(.winapi) c_int;
extern "gdi32" fn SetPixelFormat(hdc: HDC, format: c_int, pfd: *const PIXELFORMATDESCRIPTOR) callconv(.winapi) c_int;

extern "opengl32" fn wglCreateContext(hdc: HDC) callconv(.winapi) ?HGLRC;
extern "opengl32" fn wglDeleteContext(ctx: HGLRC) callconv(.winapi) c_int;
extern "opengl32" fn wglMakeCurrent(hdc: ?HDC, ctx: ?HGLRC) callconv(.winapi) c_int;
extern "opengl32" fn wglGetProcAddress(name: [*:0]const u8) callconv(.winapi) ?Proc;

extern "kernel32" fn GetModuleHandleW(name: ?[*:0]const u16) callconv(.winapi) ?HMODULE;
extern "kernel32" fn LoadLibraryW(name: [*:0]const u16) callconv(.winapi) ?HMODULE;
extern "kernel32" fn GetProcAddress(module: HMODULE, name: [*:0]const u8) callconv(.winapi) ?Proc;

pub const Error = error{
    WindowCreateFailed,
    DeviceContextFailed,
    PixelFormatFailed,
    ContextCreateFailed,
    MakeCurrentFailed,
    MissingCreateContextAttribs,
};

/// A WGL context.
pub const Context = *opaque {};

/// The device context shared by every GL context of an app.
pub const Device = struct {
    hwnd: HWND,
    hdc: HDC,
    create_context_attribs: CreateContextAttribsFn,

    pub fn init() Error!Device {
        const class = std.unicode.utf8ToUtf16LeStringLiteral("STATIC");
        const name = std.unicode.utf8ToUtf16LeStringLiteral("ghostty-gl");
        const hwnd = CreateWindowExW(
            0,
            class,
            name,
            0,
            0,
            0,
            1,
            1,
            null,
            null,
            GetModuleHandleW(null),
            null,
        ) orelse return error.WindowCreateFailed;
        errdefer _ = DestroyWindow(hwnd);

        const hdc = GetDC(hwnd) orelse return error.DeviceContextFailed;
        errdefer _ = ReleaseDC(hwnd, hdc);

        const pfd: PIXELFORMATDESCRIPTOR = .{
            .dwFlags = PFD_DRAW_TO_WINDOW | PFD_SUPPORT_OPENGL,
            .iPixelType = PFD_TYPE_RGBA,
            .cColorBits = 32,
            .cAlphaBits = 8,
        };
        const format = ChoosePixelFormat(hdc, &pfd);
        if (format == 0) return error.PixelFormatFailed;
        if (SetPixelFormat(hdc, format, &pfd) == 0) return error.PixelFormatFailed;

        // wglCreateContextAttribsARB can only be looked up while some
        // context is current, so make a throwaway legacy one.
        const legacy = wglCreateContext(hdc) orelse return error.ContextCreateFailed;
        defer _ = wglDeleteContext(legacy);
        if (wglMakeCurrent(hdc, legacy) == 0) return error.MakeCurrentFailed;
        defer _ = wglMakeCurrent(null, null);

        const proc = wglGetProcAddress("wglCreateContextAttribsARB") orelse
            return error.MissingCreateContextAttribs;

        return .{
            .hwnd = hwnd,
            .hdc = hdc,
            .create_context_attribs = @ptrCast(proc),
        };
    }

    pub fn deinit(self: *Device) void {
        _ = ReleaseDC(self.hwnd, self.hdc);
        _ = DestroyWindow(self.hwnd);
    }

    /// Create an OpenGL core profile context of at least major.minor.
    pub fn createContext(self: *const Device, major: c_int, minor: c_int) Error!Context {
        const attribs = [_:0]c_int{
            WGL_CONTEXT_MAJOR_VERSION_ARB, major,
            WGL_CONTEXT_MINOR_VERSION_ARB, minor,
            WGL_CONTEXT_PROFILE_MASK_ARB,  WGL_CONTEXT_CORE_PROFILE_BIT_ARB,
        };
        const ctx = self.create_context_attribs(self.hdc, null, &attribs) orelse {
            log.warn("wglCreateContextAttribsARB failed for GL {d}.{d}", .{ major, minor });
            return error.ContextCreateFailed;
        };
        return @ptrCast(ctx);
    }

    pub fn destroyContext(self: *const Device, ctx: Context) void {
        _ = self;
        _ = wglDeleteContext(@ptrCast(ctx));
    }

    pub fn makeCurrent(self: *const Device, ctx: Context) Error!void {
        if (wglMakeCurrent(self.hdc, @ptrCast(ctx)) == 0) return error.MakeCurrentFailed;
    }

    pub fn releaseCurrent(self: *const Device) void {
        _ = self;
        _ = wglMakeCurrent(null, null);
    }
};

/// Function loader for glad. wglGetProcAddress only knows OpenGL 1.2+
/// and extension functions; the 1.0/1.1 core entry points have to come
/// straight from opengl32.dll, and some drivers signal "not found" with
/// small integers instead of null.
pub fn getProcAddress(name: [*:0]const u8) callconv(.c) ?*const fn () callconv(.c) void {
    if (wglGetProcAddress(name)) |p| {
        const addr = @intFromPtr(p);
        if (addr > 3 and addr != std.math.maxInt(usize)) return @ptrCast(p);
    }

    const lib = std.unicode.utf8ToUtf16LeStringLiteral("opengl32.dll");
    const module = GetModuleHandleW(lib) orelse LoadLibraryW(lib) orelse return null;
    return @ptrCast(GetProcAddress(module, name));
}
