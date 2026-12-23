//! The D3D11 device: an ID3D11Device and its immediate context.
//!
//! Unlike the EGL display or the Metal device, a D3D11 immediate context
//! cannot be used from several threads at once, and every surface renders
//! on its own thread. So each surface creates its own device with
//! `create` and nothing is shared between surfaces. The app-scoped
//! `Device` that `init` returns holds no GPU state for that reason.
const Device = @This();

const std = @import("std");
const Allocator = std.mem.Allocator;
const d3d = @import("api.zig");
const global = @import("../../global.zig");

const log = std.log.scoped(.d3d11);

pub const Options = struct {};

/// ID3D11Device, null for the app-scoped object.
device: ?*anyopaque,
/// ID3D11DeviceContext (the immediate context), null for the app-scoped
/// object.
context: ?*anyopaque,
/// ID3D11InfoQueue, when the device was created with the debug layer
/// (GHOSTTY_WIN_D3D_DEBUG). Drained after every frame.
info_queue: ?*anyopaque = null,

pub const Error = error{DeviceCreateFailed} || Allocator.Error;

/// The app-scoped device. See the file comment: it holds no GPU state.
pub fn init(alloc: Allocator, options: Options) Error!*Device {
    _ = options;
    const self = try alloc.create(Device);
    self.* = .{ .device = null, .context = null };
    return self;
}

pub fn deinit(self: *Device, alloc: Allocator) void {
    if (self.device != null) {
        log.warn("surface device destroyed through the app-scoped deinit", .{});
        self.release();
    }
    alloc.destroy(self);
}

/// Create a device with an immediate context, owned by one surface.
pub fn create(alloc: Allocator) Error!*Device {
    // The debug layer reports the validation errors that make a draw
    // call fail silently, which is the only practical way to debug a
    // D3D11 pipeline. It needs the "Graphics Tools" optional feature:
    // without it device creation fails outright, so fall back to a
    // device without it.
    const want_debug = global.environ().containsUnempty(alloc, "GHOSTTY_WIN_D3D_DEBUG") catch false;
    var device: ?*anyopaque = null;
    var context: ?*anyopaque = null;
    var debug = want_debug;
    while (true) {
        const flags: u32 = d3d.CREATE_DEVICE_BGRA_SUPPORT |
            (if (debug) @as(u32, d3d.CREATE_DEVICE_DEBUG) else 0);
        const hr = d3d.D3D11CreateDevice(
            null,
            d3d.DRIVER_TYPE_HARDWARE,
            null,
            flags,
            null,
            0,
            d3d.SDK_VERSION,
            &device,
            null,
            &context,
        );
        if (d3d.succeeded(hr)) break;
        if (!debug) {
            log.warn("D3D11CreateDevice failed hr=0x{x}", .{@as(u32, @bitCast(hr))});
            return error.DeviceCreateFailed;
        }
        log.warn("D3D11 debug layer unavailable (is the Graphics Tools feature installed?), continuing without it", .{});
        debug = false;
    }
    errdefer {
        d3d.release(context);
        d3d.release(device);
    }

    var info_queue: ?*anyopaque = null;
    if (debug) {
        if (d3d.succeeded(d3d.vcall(
            device.?,
            d3d.slot.query_interface,
            d3d.queryInterfaceFn,
            .{ &d3d.IID_ID3D11InfoQueue, &info_queue },
        ))) {
            log.info("D3D11 debug layer enabled", .{});
        }
    }

    const self = try alloc.create(Device);
    self.* = .{ .device = device.?, .context = context.?, .info_queue = info_queue };
    log.info("D3D11 device created", .{});
    return self;
}

/// Destroy a device created with `create`.
pub fn destroy(self: *Device, alloc: Allocator) void {
    self.release();
    alloc.destroy(self);
}

fn release(self: *Device) void {
    d3d.release(self.info_queue);
    d3d.release(self.context);
    d3d.release(self.device);
    self.device = null;
    self.context = null;
    self.info_queue = null;
}

/// Print and clear the debug layer messages collected so far.
pub fn drainDebugMessages(self: *const Device) void {
    const queue = self.info_queue orelse return;
    d3d.drainInfoQueue(queue, log);
}
