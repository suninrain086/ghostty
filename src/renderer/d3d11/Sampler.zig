//! Wrapper for samplers.
const Self = @This();

const std = @import("std");
const d3d = @import("api.zig");

pub const Options = struct {
    device: *anyopaque,
    linear: bool,
    /// A D3D11_TEXTURE_ADDRESS_MODE value.
    address: u32,
};

pub const Error = error{SamplerCreateFailed};

/// ID3D11SamplerState
sampler: *anyopaque,

pub fn init(opts: Options) Error!Self {
    const desc: d3d.SAMPLER_DESC = .{
        .Filter = if (opts.linear) d3d.FILTER_MIN_MAG_MIP_LINEAR else d3d.FILTER_MIN_MAG_MIP_POINT,
        .AddressU = opts.address,
        .AddressV = opts.address,
        .AddressW = opts.address,
    };
    var sampler: ?*anyopaque = null;
    if (!d3d.created(d3d.vcall(
        opts.device,
        d3d.slot.dev_create_sampler_state,
        fn (d3d.This, *const d3d.SAMPLER_DESC, *?*anyopaque) callconv(.winapi) d3d.HRESULT,
        .{ &desc, &sampler },
    ), sampler)) return error.SamplerCreateFailed;
    return .{ .sampler = sampler.? };
}

pub fn deinit(self: Self) void {
    d3d.release(self.sampler);
}
