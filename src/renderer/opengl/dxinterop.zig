//! GPU presentation on Windows: OpenGL renders, D3D11 presents.
//!
//! Each surface gets a DXGI flip-model swap chain for composition. The
//! apprt attaches it to its visual tree (a WinUI SwapChainPanel) once,
//! and from then on the render thread presents frames itself: no CPU
//! readback, no copy through the UI thread.
//!
//! The bridge is WGL_NV_DX_interop2 (Intel, NVIDIA and AMD all ship it).
//! We register a D3D11 texture with GL as a renderbuffer, attach it to a
//! GL framebuffer, and each frame:
//!
//!   1. lock the shared texture for GL (wglDXLockObjectsNV),
//!   2. blit the rendered target into it, flipping Y,
//!   3. unlock it, which hands it back to D3D,
//!   4. CopyResource it into the swap chain's back buffer and Present.
//!
//! Step 4 is a GPU copy. Rendering straight into the back buffer is not
//! possible: flip-model back buffers rotate and cannot stay registered
//! with GL.
//!
//! Everything here runs on the render thread except `init`, which runs
//! wherever the renderer is created, and `deinit`.
const Self = @This();

const std = @import("std");
const gl = @import("opengl");
const global = @import("../../global.zig");

const log = std.log.scoped(.dxinterop);

// --- Minimal COM / D3D11 / DXGI declarations --------------------------

const HRESULT = c_long;
const GUID = extern struct { a: u32, b: u16, c: u16, d: [8]u8 };
const HANDLE = *anyopaque;

fn succeeded(hr: HRESULT) bool {
    return hr >= 0;
}

/// Call a COM method by vtable index. `F` is the full method type,
/// `this` pointer first, `.winapi` calling convention.
fn vcall(obj: *anyopaque, comptime index: usize, comptime F: type, args: anytype) @typeInfo(F).@"fn".return_type.? {
    const vtbl: *const [*]const *const anyopaque = @ptrCast(@alignCast(obj));
    const f: *const F = @ptrCast(vtbl.*[index]);
    return @call(.auto, f, .{obj} ++ args);
}

const This = *anyopaque;

fn release(obj: ?*anyopaque) void {
    if (obj) |o| _ = vcall(o, 2, fn (This) callconv(.winapi) u32, .{});
}

// IUnknown: 0 QueryInterface, 1 AddRef, 2 Release.
// ID3D11Device: 5 CreateTexture2D, 40 GetImmediateContext.
// ID3D11DeviceContext: 47 CopyResource, 111 Flush.
// IDXGISwapChain: 8 Present, 9 GetBuffer, 13 ResizeBuffers.
// IDXGIDevice (via QI): 7 GetAdapter. IDXGIObject: 6 GetParent.
// IDXGIFactory2: 24 CreateSwapChainForComposition.
const slot = struct {
    const query_interface = 0;
    const dev_create_texture_2d = 5;
    const dev_get_immediate_context = 40;
    const ctx_copy_resource = 47;
    const ctx_flush = 111;
    const sc_present = 8;
    const sc_get_buffer = 9;
    const sc_resize_buffers = 13;
    const dxgi_device_get_adapter = 7;
    const dxgi_object_get_parent = 6;
    const factory2_create_swap_chain_for_composition = 24;
};

const IID_IDXGIDevice: GUID = .{ .a = 0x54ec77fa, .b = 0x1377, .c = 0x44e6, .d = .{ 0x8c, 0x32, 0x88, 0xfd, 0x5f, 0x44, 0xc8, 0x4c } };
const IID_IDXGIFactory2: GUID = .{ .a = 0x50c83a1c, .b = 0xe072, .c = 0x4c48, .d = .{ 0x87, 0xb0, 0x36, 0x30, 0xfa, 0x36, 0xa6, 0xd0 } };
const IID_ID3D11Texture2D: GUID = .{ .a = 0x6f15aaf2, .b = 0xd208, .c = 0x4e89, .d = .{ 0x9a, 0xb4, 0x48, 0x95, 0x35, 0xd3, 0x4f, 0x9c } };

const DXGI_FORMAT_R8G8B8A8_UNORM = 28;
const DXGI_FORMAT_B8G8R8A8_UNORM = 87;
const D3D11_BIND_RENDER_TARGET = 0x20;
const D3D11_BIND_SHADER_RESOURCE = 0x8;
const D3D11_USAGE_DEFAULT = 0;
const D3D_DRIVER_TYPE_HARDWARE = 1;
const D3D11_CREATE_DEVICE_BGRA_SUPPORT = 0x20;
const D3D11_SDK_VERSION = 7;
const DXGI_USAGE_RENDER_TARGET_OUTPUT = 0x20;
const DXGI_SCALING_STRETCH = 0;
const DXGI_SWAP_EFFECT_FLIP_SEQUENTIAL = 3;
const DXGI_ALPHA_MODE_PREMULTIPLIED = 1;

const DXGI_SAMPLE_DESC = extern struct { Count: u32 = 1, Quality: u32 = 0 };

const D3D11_TEXTURE2D_DESC = extern struct {
    Width: u32,
    Height: u32,
    MipLevels: u32 = 1,
    ArraySize: u32 = 1,
    Format: u32,
    SampleDesc: DXGI_SAMPLE_DESC = .{},
    Usage: u32 = D3D11_USAGE_DEFAULT,
    BindFlags: u32,
    CPUAccessFlags: u32 = 0,
    MiscFlags: u32 = 0,
};

const DXGI_SWAP_CHAIN_DESC1 = extern struct {
    Width: u32,
    Height: u32,
    Format: u32,
    Stereo: i32 = 0,
    SampleDesc: DXGI_SAMPLE_DESC = .{},
    BufferUsage: u32 = DXGI_USAGE_RENDER_TARGET_OUTPUT,
    BufferCount: u32 = 2,
    Scaling: u32 = DXGI_SCALING_STRETCH,
    SwapEffect: u32 = DXGI_SWAP_EFFECT_FLIP_SEQUENTIAL,
    AlphaMode: u32 = DXGI_ALPHA_MODE_PREMULTIPLIED,
    Flags: u32 = 0,
};

extern "d3d11" fn D3D11CreateDevice(
    adapter: ?*anyopaque,
    driver_type: c_int,
    software: ?*anyopaque,
    flags: u32,
    levels: ?[*]const u32,
    num_levels: u32,
    sdk_version: u32,
    device: *?*anyopaque,
    level: ?*u32,
    context: *?*anyopaque,
) callconv(.winapi) HRESULT;

// --- WGL_NV_DX_interop2 ----------------------------------------------

const WGL_ACCESS_WRITE_DISCARD_NV = 0x0002;

const Interop = struct {
    open: *const fn (dx: *anyopaque) callconv(.winapi) ?HANDLE,
    close: *const fn (h: HANDLE) callconv(.winapi) c_int,
    register: *const fn (h: HANDLE, dx: *anyopaque, name: c_uint, type: c_uint, access: c_uint) callconv(.winapi) ?HANDLE,
    unregister: *const fn (h: HANDLE, obj: HANDLE) callconv(.winapi) c_int,
    lock: *const fn (h: HANDLE, count: c_int, objs: [*]HANDLE) callconv(.winapi) c_int,
    unlock: *const fn (h: HANDLE, count: c_int, objs: [*]HANDLE) callconv(.winapi) c_int,

    fn load(getProcAddress: anytype) ?Interop {
        return .{
            .open = @ptrCast(getProcAddress("wglDXOpenDeviceNV") orelse return null),
            .close = @ptrCast(getProcAddress("wglDXCloseDeviceNV") orelse return null),
            .register = @ptrCast(getProcAddress("wglDXRegisterObjectNV") orelse return null),
            .unregister = @ptrCast(getProcAddress("wglDXUnregisterObjectNV") orelse return null),
            .lock = @ptrCast(getProcAddress("wglDXLockObjectsNV") orelse return null),
            .unlock = @ptrCast(getProcAddress("wglDXUnlockObjectsNV") orelse return null),
        };
    }
};

// --- State --------------------------------------------------------------

pub const Error = error{
    DeviceCreateFailed,
    InteropUnavailable,
    SwapChainFailed,
    TextureFailed,
    RegisterFailed,
    LockFailed,
};

device: *anyopaque,
context: *anyopaque,
swap_chain: *anyopaque,
interop: Interop,
interop_device: HANDLE,

/// The D3D texture GL renders into, and its GL view.
shared: ?Shared = null,

width: u32 = 0,
height: u32 = 0,

/// Present-rate accounting for the debug log.
frames: u32 = 0,
frames_since: ?std.Io.Timestamp = null,

/// GHOSTTY_WIN_FPS=1 logs the present rate (info level, so Release builds
/// show it too).
log_fps: bool = false,

const Shared = struct {
    texture: *anyopaque,
    handle: HANDLE,
    renderbuffer: c_uint,
    framebuffer: c_uint,
};

/// Create the D3D11 device and swap chain and open the interop device.
/// Must be called with this surface's GL context current.
pub fn init(width: u32, height: u32, getProcAddress: anytype, log_fps: bool) Error!Self {
    const interop = Interop.load(getProcAddress) orelse return error.InteropUnavailable;

    var device: ?*anyopaque = null;
    var context: ?*anyopaque = null;
    if (!succeeded(D3D11CreateDevice(
        null,
        D3D_DRIVER_TYPE_HARDWARE,
        null,
        D3D11_CREATE_DEVICE_BGRA_SUPPORT,
        null,
        0,
        D3D11_SDK_VERSION,
        &device,
        null,
        &context,
    ))) return error.DeviceCreateFailed;
    errdefer release(device);
    errdefer release(context);

    const swap_chain = try createSwapChain(device.?, @max(width, 1), @max(height, 1));
    errdefer release(swap_chain);

    const interop_device = interop.open(device.?) orelse return error.InteropUnavailable;

    var self: Self = .{
        .device = device.?,
        .context = context.?,
        .swap_chain = swap_chain,
        .interop = interop,
        .interop_device = interop_device,
        .log_fps = log_fps,
    };
    try self.resize(@max(width, 1), @max(height, 1));
    return self;
}

fn createSwapChain(device: *anyopaque, width: u32, height: u32) Error!*anyopaque {
    // device -> IDXGIDevice -> adapter -> IDXGIFactory2
    var dxgi_device: ?*anyopaque = null;
    if (!succeeded(vcall(device, slot.query_interface, fn (This, *const GUID, *?*anyopaque) callconv(.winapi) HRESULT, .{ &IID_IDXGIDevice, &dxgi_device })))
        return error.SwapChainFailed;
    defer release(dxgi_device);

    var adapter: ?*anyopaque = null;
    if (!succeeded(vcall(dxgi_device.?, slot.dxgi_device_get_adapter, fn (This, *?*anyopaque) callconv(.winapi) HRESULT, .{&adapter})))
        return error.SwapChainFailed;
    defer release(adapter);

    var factory: ?*anyopaque = null;
    if (!succeeded(vcall(adapter.?, slot.dxgi_object_get_parent, fn (This, *const GUID, *?*anyopaque) callconv(.winapi) HRESULT, .{ &IID_IDXGIFactory2, &factory })))
        return error.SwapChainFailed;
    defer release(factory);

    const desc: DXGI_SWAP_CHAIN_DESC1 = .{
        .Width = width,
        .Height = height,
        .Format = DXGI_FORMAT_B8G8R8A8_UNORM,
    };
    var swap_chain: ?*anyopaque = null;
    if (!succeeded(vcall(
        factory.?,
        slot.factory2_create_swap_chain_for_composition,
        fn (This, *anyopaque, *const DXGI_SWAP_CHAIN_DESC1, ?*anyopaque, *?*anyopaque) callconv(.winapi) HRESULT,
        .{ device, &desc, null, &swap_chain },
    ))) return error.SwapChainFailed;
    return swap_chain.?;
}

/// The IDXGISwapChain1 the apprt attaches to its UI. Borrowed.
pub fn swapChain(self: *const Self) *anyopaque {
    return self.swap_chain;
}

/// Match the swap chain and shared texture to the render target size.
/// Must be called on the render thread with the GL context current.
pub fn resize(self: *Self, width: u32, height: u32) Error!void {
    if (width == self.width and height == self.height and self.shared != null) return;
    self.releaseShared();

    if (self.width != 0 and !succeeded(vcall(
        self.swap_chain,
        slot.sc_resize_buffers,
        fn (This, u32, u32, u32, u32, u32) callconv(.winapi) HRESULT,
        .{ 0, width, height, 0, 0 },
    ))) return error.SwapChainFailed;

    const desc: D3D11_TEXTURE2D_DESC = .{
        .Width = width,
        .Height = height,
        // BGRA so CopyResource into the BGRA back buffer is a plain copy.
        .Format = DXGI_FORMAT_B8G8R8A8_UNORM,
        .BindFlags = D3D11_BIND_RENDER_TARGET | D3D11_BIND_SHADER_RESOURCE,
    };
    var texture: ?*anyopaque = null;
    if (!succeeded(vcall(self.device, slot.dev_create_texture_2d, fn (This, *const D3D11_TEXTURE2D_DESC, ?*const anyopaque, *?*anyopaque) callconv(.winapi) HRESULT, .{ &desc, null, &texture })))
        return error.TextureFailed;
    errdefer release(texture);

    var rb: c_uint = 0;
    gl.glad.context.GenRenderbuffers.?(1, &rb);
    errdefer gl.glad.context.DeleteRenderbuffers.?(1, &rb);

    const handle = self.interop.register(
        self.interop_device,
        texture.?,
        rb,
        gl.c.GL_RENDERBUFFER,
        WGL_ACCESS_WRITE_DISCARD_NV,
    ) orelse return error.RegisterFailed;
    errdefer _ = self.interop.unregister(self.interop_device, handle);

    var fbo: c_uint = 0;
    gl.glad.context.GenFramebuffers.?(1, &fbo);
    // The attachment is only valid while the object is locked for GL.
    var h = handle;
    if (self.interop.lock(self.interop_device, 1, @ptrCast(&h)) == 0) return error.LockFailed;
    gl.glad.context.BindFramebuffer.?(gl.c.GL_DRAW_FRAMEBUFFER, fbo);
    gl.glad.context.FramebufferRenderbuffer.?(gl.c.GL_DRAW_FRAMEBUFFER, gl.c.GL_COLOR_ATTACHMENT0, gl.c.GL_RENDERBUFFER, rb);
    const status = gl.glad.context.CheckFramebufferStatus.?(gl.c.GL_DRAW_FRAMEBUFFER);
    gl.glad.context.BindFramebuffer.?(gl.c.GL_DRAW_FRAMEBUFFER, 0);
    _ = self.interop.unlock(self.interop_device, 1, @ptrCast(&h));
    if (status != gl.c.GL_FRAMEBUFFER_COMPLETE) {
        log.warn("interop framebuffer incomplete status=0x{x}", .{status});
        gl.glad.context.DeleteFramebuffers.?(1, &fbo);
        return error.RegisterFailed;
    }

    self.shared = .{ .texture = texture.?, .handle = handle, .renderbuffer = rb, .framebuffer = fbo };
    self.width = width;
    self.height = height;
}

/// Copy a rendered GL framebuffer into the swap chain and present it.
/// `src` must be width x height. Runs on the render thread.
pub fn present(self: *Self, src_framebuffer: c_uint, width: u32, height: u32) Error!void {
    try self.resize(width, height);
    const shared = self.shared orelse return error.TextureFailed;

    var h = shared.handle;
    if (self.interop.lock(self.interop_device, 1, @ptrCast(&h)) == 0) return error.LockFailed;
    {
        // The target is already sRGB-encoded; copy the values as-is.
        gl.glad.context.Disable.?(gl.c.GL_FRAMEBUFFER_SRGB);
        defer gl.glad.context.Enable.?(gl.c.GL_FRAMEBUFFER_SRGB);
        gl.glad.context.BindFramebuffer.?(gl.c.GL_READ_FRAMEBUFFER, src_framebuffer);
        gl.glad.context.BindFramebuffer.?(gl.c.GL_DRAW_FRAMEBUFFER, shared.framebuffer);
        // GL is bottom-up, D3D top-down: flip while copying.
        gl.glad.context.BlitFramebuffer.?(
            0,
            0,
            @intCast(width),
            @intCast(height),
            0,
            @intCast(height),
            @intCast(width),
            0,
            gl.c.GL_COLOR_BUFFER_BIT,
            gl.c.GL_NEAREST,
        );
        gl.glad.context.BindFramebuffer.?(gl.c.GL_READ_FRAMEBUFFER, 0);
        gl.glad.context.BindFramebuffer.?(gl.c.GL_DRAW_FRAMEBUFFER, 0);
    }
    _ = self.interop.unlock(self.interop_device, 1, @ptrCast(&h));

    var back: ?*anyopaque = null;
    if (!succeeded(vcall(self.swap_chain, slot.sc_get_buffer, fn (This, u32, *const GUID, *?*anyopaque) callconv(.winapi) HRESULT, .{ 0, &IID_ID3D11Texture2D, &back })))
        return error.SwapChainFailed;
    defer release(back);
    vcall(self.context, slot.ctx_copy_resource, fn (This, *anyopaque, *anyopaque) callconv(.winapi) void, .{ back.?, shared.texture });

    // vsync 1: pace with the compositor instead of spinning.
    _ = vcall(self.swap_chain, slot.sc_present, fn (This, u32, u32) callconv(.winapi) HRESULT, .{ 1, 0 });

    self.countFrame();
}

/// Log the present rate every couple of seconds (debug log level).
fn countFrame(self: *Self) void {
    if (!self.log_fps) return;
    self.frames += 1;
    const now = std.Io.Timestamp.now(global.io(), .awake);
    const start = self.frames_since orelse {
        self.frames_since = now;
        return;
    };
    const ns = start.durationTo(now).toNanoseconds();
    if (ns < std.time.ns_per_s / 2) return;
    const fps = @as(f64, @floatFromInt(self.frames)) * std.time.ns_per_s / @as(f64, @floatFromInt(ns));
    log.info("presented {d} frames ({d:.1} fps) at {d}x{d}", .{ self.frames, fps, self.width, self.height });
    self.frames = 0;
    self.frames_since = now;
}

fn releaseShared(self: *Self) void {
    const shared = self.shared orelse return;
    var fbo = shared.framebuffer;
    var rb = shared.renderbuffer;
    gl.glad.context.DeleteFramebuffers.?(1, &fbo);
    _ = self.interop.unregister(self.interop_device, shared.handle);
    gl.glad.context.DeleteRenderbuffers.?(1, &rb);
    release(shared.texture);
    self.shared = null;
}

/// Free everything. Must be called with the GL context current (on the
/// render thread, before the context goes away).
pub fn deinit(self: *Self) void {
    self.releaseShared();
    _ = self.interop.close(self.interop_device);
    release(self.swap_chain);
    vcall(self.context, slot.ctx_flush, fn (This) callconv(.winapi) void, .{});
    release(self.context);
    release(self.device);
    self.* = undefined;
}
