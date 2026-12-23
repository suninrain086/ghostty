//! Graphics API wrapper for D3D11 (Windows).
//!
//! D3D11 replaces OpenGL/WGL on Windows: the frame is rendered with
//! D3D11 into a texture-backed render target and presented through a DXGI
//! composition swap chain the host attaches to its UI, or exported through
//! the CPU when a swap chain is unavailable.
pub const D3D11 = @This();

const std = @import("std");
const Allocator = std.mem.Allocator;
const shadertoy = @import("shadertoy.zig");
const apprt = @import("../apprt.zig");
const global = @import("../global.zig");
const font = @import("../font/main.zig");
const configpkg = @import("../config.zig");
const rendererpkg = @import("../renderer.zig");
const Renderer = rendererpkg.GenericRenderer(D3D11);
const Dmabuf = @import("Dmabuf.zig");
const d3d = @import("d3d11/api.zig");

pub const Device = @import("d3d11/Device.zig");

pub const GraphicsAPI = D3D11;
pub const Target = @import("d3d11/Target.zig");
pub const Frame = @import("d3d11/Frame.zig");
pub const RenderPass = @import("d3d11/RenderPass.zig");
pub const Pipeline = @import("d3d11/Pipeline.zig");
const bufferpkg = @import("d3d11/buffer.zig");
pub const Buffer = bufferpkg.Buffer;
pub const Sampler = @import("d3d11/Sampler.zig");
pub const Texture = @import("d3d11/Texture.zig");
pub const shaders = @import("d3d11/shaders.zig");

/// This API draws the terminal inspector itself, on top of every frame,
/// with the surface's own device. The generic renderer uses this to know
/// that it has to produce a frame for every inspector wake.
pub const drawsInspector = true;

pub const custom_shader_target: shadertoy.Target = .hlsl;
// The fragCoord for D3D11 shaders is +Y = down (the origin is the top
// left, like Metal).
pub const custom_shader_y_is_down = true;

/// Triple-buffering gives the GPU room to pipeline renders without
/// having to wait on the apprt consuming previous frames.
pub const swap_chain_count = 3;

const log = std.log.scoped(.d3d11);

pub const Error = error{
    StateCreateFailed,
    SwapChainFailed,
};

alloc: std.mem.Allocator,

/// Alpha blending mode
blending: configpkg.Config.AlphaBlending,

/// The device this surface renders with. Owned by this API instance; see
/// Device.zig for why it is not shared between surfaces.
device: *Device,

/// Serializes every use of the immediate context. The render thread holds
/// it for a whole frame (from `drawFrameStart` to `drawFrameEnd`, which
/// includes the vsync wait in Present); code on other threads that has to
/// touch the context, such as creating or destroying the inspector's imgui
/// device objects, takes it with `lockContext`.
context_mutex: std.Io.Mutex = .init,

/// No depth or stencil testing: the frame is drawn in painter's order.
depth_stencil_state: *anyopaque,
rasterizer_state: *anyopaque,

/// Linear, clamped: what image textures sample with.
default_sampler: *anyopaque,

/// The DXGI flip-model swap chain the host attaches to its UI, when GPU
/// presentation is available. Null with GHOSTTY_WIN_CPU_PRESENT or when
/// creation failed, in which case frames go through the CPU export path.
swap_chain: ?*anyopaque,
swap_chain_width: u32 = 0,
swap_chain_height: u32 = 0,

viewport_width: u32 = 1,
viewport_height: u32 = 1,

frames: u32 = 0,
frames_since: ?std.Io.Timestamp = null,
log_fps: bool = false,

/// The inspector the apprt draws on top of every frame, and the function
/// that draws it. Null when no inspector is open. Guarded by
/// `inspector_mutex`: the renderer draws on its own thread while the host
/// thread opens and closes the inspector.
inspector: ?*anyopaque = null,
inspector_render: ?*const fn (*anyopaque, u32, u32) void = null,
inspector_mutex: std.Io.Mutex = .init,

pub fn init(
    alloc: Allocator,
    app_device: *const Device,
    opts: rendererpkg.Options,
) !D3D11 {
    // The app-scoped device holds no GPU state: every surface gets its own
    // device and immediate context.
    _ = app_device;
    const device = try Device.create(alloc);
    errdefer device.destroy(alloc);

    const width = @max(opts.size.screen.width, 1);
    const height = @max(opts.size.screen.height, 1);

    const dss_desc: d3d.DEPTH_STENCIL_DESC = .{};
    var depth_stencil_state: ?*anyopaque = null;
    if (!d3d.created(d3d.vcall(
        device.device.?,
        d3d.slot.dev_create_depth_stencil_state,
        fn (d3d.This, *const d3d.DEPTH_STENCIL_DESC, *?*anyopaque) callconv(.winapi) d3d.HRESULT,
        .{ &dss_desc, &depth_stencil_state },
    ), depth_stencil_state)) return error.StateCreateFailed;
    errdefer d3d.release(depth_stencil_state);

    const rs_desc: d3d.RASTERIZER_DESC = .{};
    var rasterizer_state: ?*anyopaque = null;
    if (!d3d.created(d3d.vcall(
        device.device.?,
        d3d.slot.dev_create_rasterizer_state,
        fn (d3d.This, *const d3d.RASTERIZER_DESC, *?*anyopaque) callconv(.winapi) d3d.HRESULT,
        .{ &rs_desc, &rasterizer_state },
    ), rasterizer_state)) return error.StateCreateFailed;
    errdefer d3d.release(rasterizer_state);

    const sampler = try Sampler.init(.{
        .device = device.device.?,
        .linear = true,
        .address = d3d.ADDRESS_CLAMP,
    });
    errdefer sampler.deinit();

    // Set up GPU presentation now, on the creating thread, so the apprt
    // can attach the swap chain before the first frame.
    const swap_chain: ?*anyopaque = swap_chain: {
        if (global.environ().containsUnempty(alloc, "GHOSTTY_WIN_CPU_PRESENT") catch false) break :swap_chain null;
        break :swap_chain createSwapChain(device.device.?, width, height) catch |err| {
            log.warn("GPU presentation unavailable, using CPU frames err={}", .{err});
            break :swap_chain null;
        };
    };
    if (swap_chain != null) log.info("GPU presentation enabled (D3D11)", .{});

    return .{
        .alloc = alloc,
        .blending = opts.config.blending,
        .device = device,
        .depth_stencil_state = depth_stencil_state.?,
        .rasterizer_state = rasterizer_state.?,
        .default_sampler = sampler.sampler,
        .swap_chain = swap_chain,
        .viewport_width = width,
        .viewport_height = height,
        .log_fps = global.environ().containsUnempty(alloc, "GHOSTTY_WIN_FPS") catch false,
    };
}

pub fn deinit(self: *D3D11) void {
    self.setInspector(null, null);
    d3d.release(self.swap_chain);
    d3d.release(self.default_sampler);
    d3d.release(self.rasterizer_state);
    d3d.release(self.depth_stencil_state);
    self.device.destroy(self.alloc);
    self.* = undefined;
}

/// A DXGI flip-model swap chain for composition, which the host attaches
/// to its SwapChainPanel.
fn createSwapChain(device: *anyopaque, width: u32, height: u32) Error!*anyopaque {
    // device -> IDXGIDevice -> adapter -> IDXGIFactory2
    var dxgi_device: ?*anyopaque = null;
    if (!d3d.succeeded(d3d.vcall(device, d3d.slot.query_interface, d3d.queryInterfaceFn, .{ &d3d.IID_IDXGIDevice, &dxgi_device })))
        return error.SwapChainFailed;
    defer d3d.release(dxgi_device);
    var adapter: ?*anyopaque = null;
    if (!d3d.succeeded(d3d.vcall(dxgi_device.?, d3d.slot.dxgi_device_get_adapter, fn (d3d.This, *?*anyopaque) callconv(.winapi) d3d.HRESULT, .{&adapter})))
        return error.SwapChainFailed;
    defer d3d.release(adapter);
    var factory: ?*anyopaque = null;
    if (!d3d.succeeded(d3d.vcall(adapter.?, d3d.slot.dxgi_object_get_parent, d3d.queryInterfaceFn, .{ &d3d.IID_IDXGIFactory2, &factory })))
        return error.SwapChainFailed;
    defer d3d.release(factory);

    const desc: d3d.SWAP_CHAIN_DESC1 = .{
        .Width = width,
        .Height = height,
        .Format = d3d.FORMAT_B8G8R8A8_UNORM,
    };
    var swap_chain: ?*anyopaque = null;
    if (!d3d.succeeded(d3d.vcall(
        factory.?,
        d3d.slot.factory2_create_swap_chain_for_composition,
        fn (d3d.This, *anyopaque, *const d3d.SWAP_CHAIN_DESC1, ?*anyopaque, *?*anyopaque) callconv(.winapi) d3d.HRESULT,
        .{ device, &desc, null, &swap_chain },
    ))) return error.SwapChainFailed;
    return swap_chain.?;
}

/// Called by renderer.Thread when it begins, on the render thread.
/// This surface's draws use its own immediate context from here on.
pub fn threadEnter(self: *D3D11, surface: *apprt.Surface) !void {
    _ = surface;
    d3d.context = self.device.context.?;
}

pub fn threadExit(self: *D3D11) void {
    _ = self;
    d3d.context = null;
}

/// Register the function that draws the inspector on top of each frame.
/// The function is called on the render thread with the registered
/// pointer, the size of the frame in pixels, and the frame's render
/// target already bound. Pass null for both to unregister; this waits for
/// a frame that is drawing the inspector to finish. Safe to call from any
/// thread.
pub fn setInspector(
    self: *D3D11,
    inspector: ?*anyopaque,
    render: ?*const fn (*anyopaque, u32, u32) void,
) void {
    self.inspector_mutex.lockUncancelable(global.io());
    defer self.inspector_mutex.unlock(global.io());
    self.inspector = inspector;
    self.inspector_render = render;
}

/// Draw the registered inspector on top of a finished frame. Runs on the
/// render thread.
pub fn drawInspector(self: *D3D11, target: Target) void {
    self.inspector_mutex.lockUncancelable(global.io());
    defer self.inspector_mutex.unlock(global.io());
    const render = self.inspector_render orelse return;
    const inspector = self.inspector orelse return;
    const ctx = d3d.context orelse return;

    // The last pass of the frame may have left another target bound (a
    // custom shader renders into an intermediate texture first).
    var rtvs = [_]?*anyopaque{target.rtv};
    d3d.vcall(
        ctx,
        d3d.slot.ctx_om_set_render_targets,
        fn (d3d.This, u32, [*]const ?*anyopaque, ?*anyopaque) callconv(.winapi) void,
        .{ 1, &rtvs, null },
    );
    const viewport: d3d.VIEWPORT = .{
        .TopLeftX = 0,
        .TopLeftY = 0,
        .Width = @floatFromInt(target.width),
        .Height = @floatFromInt(target.height),
        .MinDepth = 0,
        .MaxDepth = 1,
    };
    var viewports = [_]d3d.VIEWPORT{viewport};
    d3d.vcall(
        ctx,
        d3d.slot.ctx_rs_set_viewports,
        fn (d3d.This, u32, [*]const d3d.VIEWPORT) callconv(.winapi) void,
        .{ 1, &viewports },
    );

    render(inspector, @intCast(target.width), @intCast(target.height));
}

/// Get the current size of the runtime surface.
pub fn surfaceSize(self: *const D3D11) !struct { width: u32, height: u32 } {
    return .{
        .width = self.viewport_width,
        .height = self.viewport_height,
    };
}

/// Set the viewport to cover the given size in device pixels.
pub fn setViewport(self: *D3D11, width: u32, height: u32) void {
    self.viewport_width = @max(width, 1);
    self.viewport_height = @max(height, 1);
}

/// Actions taken before doing anything in `drawFrame`.
pub fn drawFrameStart(self: *D3D11) void {
    self.lockContext();
}

/// Actions taken after `drawFrame` is done.
pub fn drawFrameEnd(self: *D3D11) void {
    self.unlockContext();
}

/// Take exclusive use of the immediate context. Blocks until a frame
/// that is being drawn is finished, so the caller must not hold a lock
/// the render thread needs while it draws (see `inspector_mutex`).
pub fn lockContext(self: *D3D11) void {
    self.context_mutex.lockUncancelable(global.io());
}

pub fn unlockContext(self: *D3D11) void {
    self.context_mutex.unlock(global.io());
}

pub fn initShaders(
    self: *const D3D11,
    alloc: Allocator,
    custom_shaders: []const [:0]const u8,
) !shaders.Shaders {
    _ = alloc;
    return try shaders.Shaders.init(
        self.alloc,
        self.device.device.?,
        custom_shaders,
    );
}

/// Initialize a new render target which can be presented by this API.
pub fn initTarget(self: *const D3D11, width: usize, height: usize) !Target {
    return Target.init(.{
        .device = self.device.device.?,
        .width = width,
        .height = height,
        // An sRGB target makes the rasterizer encode after blending, which
        // gives linear alpha blending.
        .srgb = self.blending.isLinear(),
    });
}

/// Present the target straight to the screen when the platform supports
/// it. Returns false when the caller must fall back to exporting the
/// frame. Runs on the render thread.
pub fn presentDirect(self: *D3D11, target: Target) bool {
    const swap_chain = self.swap_chain orelse return false;
    self.presentSwapChain(swap_chain, target) catch |err| {
        // Do not retry every frame: drop to the CPU path for good.
        log.warn("GPU present failed, falling back to CPU frames err={}", .{err});
        d3d.release(self.swap_chain);
        self.swap_chain = null;
        return false;
    };
    return true;
}

fn presentSwapChain(self: *D3D11, swap_chain: *anyopaque, target: Target) !void {
    const ctx = d3d.context orelse return error.NoContext;
    const width: u32 = @intCast(target.width);
    const height: u32 = @intCast(target.height);

    if (width != self.swap_chain_width or height != self.swap_chain_height) {
        if (self.swap_chain_width != 0) {
            // Nothing holds the back buffer at this point: the previous
            // frame's reference was released before presenting.
            if (!d3d.succeeded(d3d.vcall(
                swap_chain,
                d3d.slot.sc_resize_buffers,
                fn (d3d.This, u32, u32, u32, u32, u32) callconv(.winapi) d3d.HRESULT,
                .{ 0, width, height, 0, 0 },
            ))) return error.SwapChainFailed;
        }
        self.swap_chain_width = width;
        self.swap_chain_height = height;
    }

    var back: ?*anyopaque = null;
    if (!d3d.succeeded(d3d.vcall(
        swap_chain,
        d3d.slot.sc_get_buffer,
        fn (d3d.This, u32, *const d3d.GUID, *?*anyopaque) callconv(.winapi) d3d.HRESULT,
        .{ 0, &d3d.IID_ID3D11Texture2D, &back },
    ))) return error.SwapChainFailed;
    defer d3d.release(back);

    // A GPU copy. Rendering straight into the back buffer is not possible:
    // flip-model back buffers rotate.
    d3d.vcall(
        ctx,
        d3d.slot.ctx_copy_resource,
        fn (d3d.This, *anyopaque, *anyopaque) callconv(.winapi) void,
        .{ back.?, target.texture },
    );
    // vsync 1: pace with the compositor instead of spinning.
    _ = d3d.vcall(
        swap_chain,
        d3d.slot.sc_present,
        fn (d3d.This, u32, u32) callconv(.winapi) d3d.HRESULT,
        .{ 1, 0 },
    );
    self.countFrame();
}

fn countFrame(self: *D3D11) void {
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
    log.info("presented {d} frames ({d:.1} fps) at {d}x{d}", .{ self.frames, fps, self.swap_chain_width, self.swap_chain_height });
    self.frames = 0;
    self.frames_since = now;
}

/// The swap chain the apprt should attach to its UI, if GPU presentation
/// is active. Borrowed; valid until the renderer is deinited.
pub fn swapChain(self: *const D3D11) ?*anyopaque {
    return self.swap_chain;
}

/// Export a rendered target. Caller takes ownership of the frame and is
/// responsible for freeing it. Runs on the render thread.
pub fn present(
    self: *D3D11,
    target: Target,
    presentation_health: rendererpkg.Health,
) !ExportedFrame {
    _ = presentation_health;
    return .{ .memory = .{
        .width = @intCast(target.width),
        .height = @intCast(target.height),
        .pixels = try target.readPixelsAlloc(self.alloc),
        .alloc = self.alloc,
    } };
}

/// A finished frame exported for presentation by the apprt.
pub const ExportedFrame = union(enum) {
    dmabuf: Dmabuf,
    memory: Memory,

    /// RGBA8 pixel data with premultiplied alpha, tightly packed
    /// (`width * 4` bytes per row), in CPU memory.
    pub const Memory = struct {
        width: u32,
        height: u32,
        pixels: []u8,
        alloc: Allocator,

        pub fn deinit(self: Memory) void {
            self.alloc.free(self.pixels);
        }
    };

    pub fn deinit(self: ExportedFrame) void {
        switch (self) {
            .dmabuf => |v| v.deinit(),
            .memory => |v| v.deinit(),
        }
    }
};

/// Returns the options to use when constructing buffers. The generic
/// renderer calls these with no arguments (method call syntax).
pub inline fn instanceBufferOptions(self: D3D11) bufferpkg.Options {
    _ = self;
    return .{ .usage = .vertex };
}

pub inline fn uniformBufferOptions(self: D3D11) bufferpkg.Options {
    _ = self;
    return .{ .usage = .constant };
}

pub inline fn fgBufferOptions(self: D3D11) bufferpkg.Options {
    _ = self;
    return .{ .usage = .vertex };
}

pub inline fn bgBufferOptions(self: D3D11) bufferpkg.Options {
    _ = self;
    return .{ .usage = .storage };
}

pub inline fn imageBufferOptions(self: D3D11) bufferpkg.Options {
    _ = self;
    return .{ .usage = .vertex };
}

pub inline fn bgImageBufferOptions(self: D3D11) bufferpkg.Options {
    _ = self;
    return .{ .usage = .vertex };
}

/// Returns the options to use when constructing textures.
pub inline fn textureOptions(self: D3D11) Texture.Options {
    // Only used for custom shaders, which read the texture (when chained)
    // and render into it (the final output).
    return .{
        .device = self.device.device.?,
        .format = if (self.blending.isLinear())
            d3d.FORMAT_B8G8R8A8_UNORM_SRGB
        else
            d3d.FORMAT_B8G8R8A8_UNORM,
        .bind_flags = d3d.BIND_SHADER_RESOURCE | d3d.BIND_RENDER_TARGET,
    };
}

/// Returns the options to use when constructing samplers.
pub inline fn samplerOptions(self: D3D11) Sampler.Options {
    return .{
        .device = self.device.device.?,
        .linear = true,
        .address = d3d.ADDRESS_CLAMP,
    };
}

/// Pixel format for image texture options.
pub const ImageTextureFormat = enum {
    /// 1 byte per pixel grayscale.
    gray,
    /// 4 bytes per pixel RGBA.
    rgba,
    /// 4 bytes per pixel BGRA.
    bgra,

    fn toFormat(self: ImageTextureFormat, srgb: bool) u32 {
        return switch (self) {
            .gray => if (srgb) d3d.FORMAT_R8_UNORM_SRGB else d3d.FORMAT_R8_UNORM,
            .rgba => if (srgb) d3d.FORMAT_R8G8B8A8_UNORM_SRGB else d3d.FORMAT_R8G8B8A8_UNORM,
            .bgra => if (srgb) d3d.FORMAT_B8G8R8A8_UNORM_SRGB else d3d.FORMAT_B8G8R8A8_UNORM,
        };
    }
};

/// Returns the options to use when constructing textures for images.
pub inline fn imageTextureOptions(
    self: D3D11,
    format: ImageTextureFormat,
    srgb: bool,
) Texture.Options {
    return .{
        .device = self.device.device.?,
        .format = format.toFormat(srgb),
        .bind_flags = d3d.BIND_SHADER_RESOURCE,
    };
}

/// Initializes a Texture suitable for the provided font atlas.
pub fn initAtlasTexture(
    self: *const D3D11,
    atlas: *const font.Atlas,
) Texture.Error!Texture {
    const format: u32 = switch (atlas.format) {
        .grayscale => d3d.FORMAT_R8_UNORM,
        // `src/font/face/freetype.zig` uses FT_PIXEL_MODE_BGRA
        // https://freetype.org/freetype2/docs/reference/ft2-basic_types.html#ft_pixel_mode
        // This is a premultiplied-alpha sRGB format that cannot use the
        // graphics API sRGB decoding, which expects straight alpha.
        .bgra => d3d.FORMAT_B8G8R8A8_UNORM,
        else => @panic("unsupported atlas format for D3D11 texture"),
    };

    return try Texture.init(
        .{
            .device = self.device.device.?,
            .format = format,
            .bind_flags = d3d.BIND_SHADER_RESOURCE,
        },
        atlas.size,
        atlas.size,
        null,
    );
}

/// Begin a frame.
pub inline fn beginFrame(
    self: *const D3D11,
    /// Once the frame has been completed, the `frameCompleted` method
    /// on the renderer is called with the health status of the frame.
    renderer: *Renderer,
    /// The target is presented via the provided renderer's API when completed.
    target: *Target,
) !Frame {
    _ = self;
    return try Frame.begin(.{}, renderer, target);
}
