//! Wrapper for handling render passes.
//!
//! Binding scheme (the D3D11 counterpart of the OpenGL bindings):
//!   - slot 0: the vertex buffer (per-vertex or per-instance data)
//!   - t9: the storage buffer (the cell background colors)
//!   - b1: the global uniforms
//!   - t0.., s0..: textures and samplers in the order given
const Self = @This();

const std = @import("std");
const d3d = @import("api.zig");
const D3D11 = @import("../D3D11.zig");
const Target = @import("Target.zig");
const Texture = @import("Texture.zig");
const Sampler = @import("Sampler.zig");
const Pipeline = @import("Pipeline.zig");
const bufferpkg = @import("buffer.zig");

pub const Options = struct {
    attachments: []const Attachment,
    api: *const D3D11,

    pub const Attachment = struct {
        target: union(enum) {
            texture: Texture,
            target: Target,
        },
        clear_color: ?[4]f32 = null,
    };
};

pub const Step = struct {
    pipeline: Pipeline,
    uniforms: ?bufferpkg.Handle = null,
    buffers: []const ?bufferpkg.Handle = &.{},
    textures: []const ?Texture = &.{},
    samplers: []const ?Sampler = &.{},
    draw: Draw,

    pub const Draw = struct {
        type: Primitive,
        vertex_count: usize,
        instance_count: usize = 1,
    };

    pub const Primitive = enum { triangle, triangle_strip };
};

attachments: []const Options.Attachment,
api: *const D3D11,
step_number: usize = 0,

pub fn begin(opts: Options) Self {
    return .{
        .attachments = opts.attachments,
        .api = opts.api,
    };
}

pub fn step(self: *Self, s: Step) void {
    if (s.draw.instance_count == 0) return;
    const api = self.api;
    const ctx = d3d.context orelse return;

    // Set up the render target and clear it on the first step.
    if (self.step_number == 0) {
        const attachment = self.attachments[0];
        const rtv: *anyopaque = switch (attachment.target) {
            .target => |t| t.rtv,
            .texture => |t| t.rtv orelse return,
        };
        var rtvs = [_]?*anyopaque{rtv};
        d3d.vcall(
            ctx,
            d3d.slot.ctx_om_set_render_targets,
            fn (d3d.This, u32, [*]const ?*anyopaque, ?*anyopaque) callconv(.winapi) void,
            .{ 1, &rtvs, null },
        );
        if (attachment.clear_color) |c| {
            d3d.vcall(
                ctx,
                d3d.slot.ctx_clear_render_target_view,
                fn (d3d.This, *anyopaque, *const [4]f32) callconv(.winapi) void,
                .{ rtv, &c },
            );
        }
        const viewport: d3d.VIEWPORT = .{
            .TopLeftX = 0,
            .TopLeftY = 0,
            .Width = @floatFromInt(api.viewport_width),
            .Height = @floatFromInt(api.viewport_height),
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
    }
    defer self.step_number += 1;

    // Pipeline state.
    const p = s.pipeline;
    d3d.vcall(ctx, d3d.slot.ctx_vs_set_shader, fn (d3d.This, ?*anyopaque, ?[*]const ?*anyopaque, u32) callconv(.winapi) void, .{ p.vertex_shader, null, 0 });
    d3d.vcall(ctx, d3d.slot.ctx_ps_set_shader, fn (d3d.This, ?*anyopaque, ?[*]const ?*anyopaque, u32) callconv(.winapi) void, .{ p.pixel_shader, null, 0 });
    d3d.vcall(ctx, d3d.slot.ctx_ia_set_input_layout, fn (d3d.This, ?*anyopaque) callconv(.winapi) void, .{p.input_layout});
    const topology: u32 = switch (s.draw.type) {
        .triangle => d3d.TOPOLOGY_TRIANGLELIST,
        .triangle_strip => d3d.TOPOLOGY_TRIANGLESTRIP,
    };
    d3d.vcall(
        ctx,
        d3d.slot.ctx_ia_set_primitive_topology,
        fn (d3d.This, u32) callconv(.winapi) void,
        .{topology},
    );
    const blend_factor: [4]f32 = .{ 0, 0, 0, 0 };
    d3d.vcall(
        ctx,
        d3d.slot.ctx_om_set_blend_state,
        fn (d3d.This, ?*anyopaque, *const [4]f32, u32) callconv(.winapi) void,
        .{ p.blend_state, &blend_factor, 0xFFFFFFFF },
    );
    d3d.vcall(ctx, d3d.slot.ctx_om_set_depth_stencil_state, fn (d3d.This, ?*anyopaque, u32) callconv(.winapi) void, .{ api.depth_stencil_state, 0 });
    d3d.vcall(ctx, d3d.slot.ctx_rs_set_state, fn (d3d.This, ?*anyopaque) callconv(.winapi) void, .{api.rasterizer_state});

    // The uniform buffer at register b1. Custom shaders translated from
    // GLSL declare their uniform block there too.
    if (s.uniforms) |ubo| {
        var cbs = [_]?*anyopaque{ubo.buffer};
        d3d.vcall(ctx, d3d.slot.ctx_vs_set_constant_buffers, fn (d3d.This, u32, u32, [*]const ?*anyopaque) callconv(.winapi) void, .{ 1, 1, &cbs });
        d3d.vcall(ctx, d3d.slot.ctx_ps_set_constant_buffers, fn (d3d.This, u32, u32, [*]const ?*anyopaque) callconv(.winapi) void, .{ 1, 1, &cbs });
    }

    // The vertex buffer at slot 0, with the pipeline's stride.
    if (s.buffers.len > 0 and s.buffers[0] != null) {
        var vb = [_]?*anyopaque{s.buffers[0].?.buffer};
        var stride = [_]u32{@intCast(p.stride)};
        var offset = [_]u32{0};
        d3d.vcall(
            ctx,
            d3d.slot.ctx_ia_set_vertex_buffers,
            fn (d3d.This, u32, u32, [*]const ?*anyopaque, [*]const u32, [*]const u32) callconv(.winapi) void,
            .{ 0, 1, &vb, &stride, &offset },
        );
    } else {
        d3d.vcall(
            ctx,
            d3d.slot.ctx_ia_set_vertex_buffers,
            fn (d3d.This, u32, u32, ?[*]const ?*anyopaque, ?[*]const u32, ?[*]const u32) callconv(.winapi) void,
            .{ 0, 0, null, null, null },
        );
    }

    // The storage buffer at t9. A step without one unbinds it, so a
    // shader that declares it but does not use it does not read whatever
    // an earlier step left bound.
    var storage = [_]?*anyopaque{null};
    if (s.buffers.len > 1) {
        if (s.buffers[1]) |b| storage[0] = b.view;
    }
    d3d.vcall(ctx, d3d.slot.ctx_vs_set_shader_resources, fn (d3d.This, u32, u32, [*]const ?*anyopaque) callconv(.winapi) void, .{ 9, 1, &storage });
    d3d.vcall(ctx, d3d.slot.ctx_ps_set_shader_resources, fn (d3d.This, u32, u32, [*]const ?*anyopaque) callconv(.winapi) void, .{ 9, 1, &storage });

    // Textures and samplers in order. A texture without a sampler of
    // its own (images) uses the default sampler; the font atlases are
    // read with integer coordinates and ignore samplers.
    var textures: [2]?*anyopaque = .{ null, null };
    var samplers: [2]?*anyopaque = .{ null, null };
    for (s.textures, 0..) |t, i| {
        if (i >= textures.len) break;
        const tex = t orelse continue;
        textures[i] = tex.srv;
        samplers[i] = if (i < s.samplers.len and s.samplers[i] != null)
            s.samplers[i].?.sampler
        else
            api.default_sampler;
    }
    const count: u32 = @intCast(@min(s.textures.len, textures.len));
    if (count > 0) {
        d3d.vcall(ctx, d3d.slot.ctx_vs_set_shader_resources, fn (d3d.This, u32, u32, [*]const ?*anyopaque) callconv(.winapi) void, .{ 0, count, &textures });
        d3d.vcall(ctx, d3d.slot.ctx_ps_set_shader_resources, fn (d3d.This, u32, u32, [*]const ?*anyopaque) callconv(.winapi) void, .{ 0, count, &textures });
        d3d.vcall(ctx, d3d.slot.ctx_vs_set_samplers, fn (d3d.This, u32, u32, [*]const ?*anyopaque) callconv(.winapi) void, .{ 0, count, &samplers });
        d3d.vcall(ctx, d3d.slot.ctx_ps_set_samplers, fn (d3d.This, u32, u32, [*]const ?*anyopaque) callconv(.winapi) void, .{ 0, count, &samplers });
    }

    // Draw. A pipeline whose input layout reads per-instance data always
    // draws instanced, even for a single instance.
    const vertex_count: u32 = @intCast(s.draw.vertex_count);
    const instance_count: u32 = @intCast(s.draw.instance_count);
    if (instance_count == 1 and !p.instanced) {
        d3d.vcall(ctx, d3d.slot.ctx_draw, fn (d3d.This, u32, u32) callconv(.winapi) void, .{ vertex_count, 0 });
    } else {
        d3d.vcall(
            ctx,
            d3d.slot.ctx_draw_instanced,
            fn (d3d.This, u32, u32, u32, u32) callconv(.winapi) void,
            .{ vertex_count, instance_count, 0, 0 },
        );
    }
}

pub fn complete(self: *const Self) void {
    _ = self;
    // Nothing to do: the frame's Flush in Frame.complete submits the
    // commands, and steps never span passes.
}
