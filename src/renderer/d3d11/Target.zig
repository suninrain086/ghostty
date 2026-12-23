//! Represents a render target: a texture the renderer draws the whole
//! frame into, which is then copied to the swap chain (or read back for
//! CPU presentation).
//!
//! The format is sRGB when the config uses linear blending, so the
//! rasterizer encodes after blending, as with GL_FRAMEBUFFER_SRGB and
//! Metal's `_srgb` pixel formats.
const Self = @This();

const std = @import("std");
const Allocator = std.mem.Allocator;
const d3d = @import("api.zig");

const log = std.log.scoped(.d3d11);

pub const Options = struct {
    device: *anyopaque,
    width: usize,
    height: usize,
    /// Use an sRGB format (linear alpha blending).
    srgb: bool,
};

/// ID3D11Texture2D
texture: *anyopaque,
/// ID3D11RenderTargetView
rtv: *anyopaque,
width: usize,
height: usize,
format: u32,

pub fn init(opts: Options) !Self {
    const format: u32 = if (opts.srgb) d3d.FORMAT_B8G8R8A8_UNORM_SRGB else d3d.FORMAT_B8G8R8A8_UNORM;
    const desc: d3d.TEXTURE2D_DESC = .{
        .Width = @intCast(opts.width),
        .Height = @intCast(opts.height),
        .Format = format,
        .BindFlags = d3d.BIND_RENDER_TARGET | d3d.BIND_SHADER_RESOURCE,
    };
    var texture: ?*anyopaque = null;
    if (!d3d.created(d3d.vcall(
        opts.device,
        d3d.slot.dev_create_texture_2d,
        fn (d3d.This, *const d3d.TEXTURE2D_DESC, ?*const d3d.SUBRESOURCE_DATA, *?*anyopaque) callconv(.winapi) d3d.HRESULT,
        .{ &desc, null, &texture },
    ), texture)) return error.TargetCreateFailed;
    errdefer d3d.release(texture);

    const rtv_desc: d3d.RTV_DESC = .{
        .Format = format,
        .ViewDimension = d3d.RTV_DIMENSION_TEXTURE2D,
    };
    var rtv: ?*anyopaque = null;
    if (!d3d.created(d3d.vcall(
        opts.device,
        d3d.slot.dev_create_render_target_view,
        fn (d3d.This, *anyopaque, *const d3d.RTV_DESC, *?*anyopaque) callconv(.winapi) d3d.HRESULT,
        .{ texture.?, &rtv_desc, &rtv },
    ), rtv)) return error.TargetCreateFailed;

    return .{
        .texture = texture.?,
        .rtv = rtv.?,
        .width = opts.width,
        .height = opts.height,
        .format = format,
    };
}

pub fn deinit(self: *Self) void {
    d3d.release(self.rtv);
    d3d.release(self.texture);
}

/// Read the target back as RGBA8, premultiplied, top row first.
/// Runs on the render thread.
pub fn readPixelsAlloc(self: *const Self, alloc: Allocator) ![]u8 {
    const ctx = d3d.context orelse return error.NoContext;

    // Copy into a CPU-readable staging texture. A single-row 1D copy
    // through CopyResource is not possible for 2D textures, so this is
    // the whole texture.
    const desc: d3d.TEXTURE2D_DESC = .{
        .Width = @intCast(self.width),
        .Height = @intCast(self.height),
        .Format = self.format,
        .Usage = d3d.USAGE_STAGING,
        .BindFlags = 0,
        .CPUAccessFlags = d3d.CPU_ACCESS_READ,
    };
    var staging: ?*anyopaque = null;
    if (!d3d.created(d3d.vcall(
        d3d.context_device(ctx),
        d3d.slot.dev_create_texture_2d,
        fn (d3d.This, *const d3d.TEXTURE2D_DESC, ?*const d3d.SUBRESOURCE_DATA, *?*anyopaque) callconv(.winapi) d3d.HRESULT,
        .{ &desc, null, &staging },
    ), staging)) return error.ReadbackFailed;
    defer d3d.release(staging);

    d3d.vcall(
        ctx,
        d3d.slot.ctx_copy_resource,
        fn (d3d.This, *anyopaque, *anyopaque) callconv(.winapi) void,
        .{ staging.?, self.texture },
    );

    var mapped: d3d.MAPPED_SUBRESOURCE = undefined;
    if (!d3d.succeeded(d3d.vcall(
        ctx,
        d3d.slot.ctx_map,
        fn (d3d.This, *anyopaque, u32, u32, u32, *d3d.MAPPED_SUBRESOURCE) callconv(.winapi) d3d.HRESULT,
        .{ staging.?, 0, d3d.MAP_READ, 0, &mapped },
    ))) return error.ReadbackFailed;
    defer _ = d3d.vcall(
        ctx,
        d3d.slot.ctx_unmap,
        fn (d3d.This, *anyopaque, u32) callconv(.winapi) void,
        .{ staging.?, 0 },
    );

    const w: usize = self.width;
    const h: usize = self.height;
    const pixels = try alloc.alloc(u8, w * h * 4);
    errdefer alloc.free(pixels);
    const src: [*]const u8 = @ptrCast(mapped.pData.?);
    for (0..h) |y| {
        const row = src[y * mapped.RowPitch ..][0 .. w * 4];
        // The target is BGRA; the exported frame is RGBA.
        for (0..w) |x| {
            pixels[(y * w + x) * 4 + 0] = row[x * 4 + 2];
            pixels[(y * w + x) * 4 + 1] = row[x * 4 + 1];
            pixels[(y * w + x) * 4 + 2] = row[x * 4 + 0];
            pixels[(y * w + x) * 4 + 3] = row[x * 4 + 3];
        }
    }
    return pixels;
}
