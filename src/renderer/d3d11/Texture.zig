//! Wrapper for textures.
const Self = @This();

const std = @import("std");
const d3d = @import("api.zig");

pub const Options = struct {
    device: *anyopaque,
    /// A DXGI_FORMAT_* value.
    format: u32,
    bind_flags: u32 = d3d.BIND_SHADER_RESOURCE,
};

pub const Error = error{
    TextureCreateFailed,
    TextureUpdateFailed,
};

/// ID3D11Texture2D
texture: *anyopaque,
/// ID3D11ShaderResourceView
srv: *anyopaque,
/// ID3D11RenderTargetView, only when bind_flags has BIND_RENDER_TARGET.
rtv: ?*anyopaque,
width: usize,
height: usize,
format: u32,

pub fn bytesPerPixel(format: u32) u32 {
    return switch (format) {
        d3d.FORMAT_R8_UNORM, d3d.FORMAT_R8_UINT, d3d.FORMAT_R8_UNORM_SRGB => 1,
        else => 4,
    };
}

pub fn init(
    opts: Options,
    width: usize,
    height: usize,
    data: ?[]const u8,
) Error!Self {
    const bpp = bytesPerPixel(opts.format);
    const desc: d3d.TEXTURE2D_DESC = .{
        .Width = @intCast(width),
        .Height = @intCast(height),
        .Format = opts.format,
        .BindFlags = opts.bind_flags,
    };
    const initial: d3d.SUBRESOURCE_DATA = .{
        .pSysMem = if (data) |d| d.ptr else null,
        .SysMemPitch = @intCast(width * bpp),
        .SysMemSlicePitch = 0,
    };
    var texture: ?*anyopaque = null;
    if (!d3d.created(d3d.vcall(
        opts.device,
        d3d.slot.dev_create_texture_2d,
        fn (d3d.This, *const d3d.TEXTURE2D_DESC, ?*const d3d.SUBRESOURCE_DATA, *?*anyopaque) callconv(.winapi) d3d.HRESULT,
        .{ &desc, if (data != null) &initial else null, &texture },
    ), texture)) return error.TextureCreateFailed;
    errdefer d3d.release(texture);

    const srv_desc: d3d.SRV_DESC = .{
        .Format = opts.format,
        .ViewDimension = d3d.SRV_DIMENSION_TEXTURE2D,
        .FirstElement = 0, // MostDetailedMip
        .NumElements = 1, // MipLevels
    };
    var srv: ?*anyopaque = null;
    if (!d3d.created(d3d.vcall(
        opts.device,
        d3d.slot.dev_create_shader_resource_view,
        fn (d3d.This, *anyopaque, *const d3d.SRV_DESC, *?*anyopaque) callconv(.winapi) d3d.HRESULT,
        .{ texture.?, &srv_desc, &srv },
    ), srv)) return error.TextureCreateFailed;
    errdefer d3d.release(srv);

    var rtv: ?*anyopaque = null;
    if (opts.bind_flags & d3d.BIND_RENDER_TARGET != 0) {
        const rtv_desc: d3d.RTV_DESC = .{
            .Format = opts.format,
            .ViewDimension = d3d.RTV_DIMENSION_TEXTURE2D,
        };
        if (!d3d.created(d3d.vcall(
            opts.device,
            d3d.slot.dev_create_render_target_view,
            fn (d3d.This, *anyopaque, *const d3d.RTV_DESC, *?*anyopaque) callconv(.winapi) d3d.HRESULT,
            .{ texture.?, &rtv_desc, &rtv },
        ), rtv)) return error.TextureCreateFailed;
    }

    return .{
        .texture = texture.?,
        .srv = srv.?,
        .rtv = rtv,
        .width = width,
        .height = height,
        .format = opts.format,
    };
}

pub fn deinit(self: Self) void {
    d3d.release(self.rtv);
    d3d.release(self.srv);
    d3d.release(self.texture);
}

/// Upload a rectangle of pixels. Runs on the render thread.
pub fn replaceRegion(
    self: Self,
    x: usize,
    y: usize,
    width: usize,
    height: usize,
    data: []const u8,
) Error!void {
    const ctx = d3d.context orelse return error.TextureUpdateFailed;
    const box: d3d.BOX = .{
        .left = @intCast(x),
        .top = @intCast(y),
        .front = 0,
        .right = @intCast(x + width),
        .bottom = @intCast(y + height),
        .back = 1,
    };
    d3d.vcall(
        ctx,
        d3d.slot.ctx_update_subresource,
        fn (d3d.This, *anyopaque, u32, ?*const d3d.BOX, ?*const anyopaque, u32, u32) callconv(.winapi) void,
        .{ self.texture, 0, &box, data.ptr, @as(u32, @intCast(width * bytesPerPixel(self.format))), 0 },
    );
}
