//! Wrapper for render pipelines: a vertex shader, a pixel shader, the
//! input layout that feeds the vertex shader from a vertex buffer, and
//! the blend state.
const Self = @This();

const std = @import("std");
const d3d = @import("api.zig");

const log = std.log.scoped(.d3d11);

pub const Options = struct {
    device: *anyopaque,
    vertex_fn: [:0]const u8,
    fragment_fn: [:0]const u8,
    step_fn: StepFunction = .per_vertex,
    blending_enabled: bool = true,

    pub const StepFunction = enum {
        constant,
        per_vertex,
        per_instance,
    };
};

pub const Error = error{
    ShaderCompileFailed,
    PipelineCreateFailed,
};

vertex_shader: *anyopaque,
pixel_shader: *anyopaque,
input_layout: ?*anyopaque,
blend_state: *anyopaque,
stride: usize,
blending_enabled: bool,
/// Whether the input layout reads per-instance data, in which case every
/// draw is an instanced draw (even with a single instance).
instanced: bool,

pub fn init(comptime VertexAttributes: ?type, opts: Options) Error!Self {
    const vs = switch (d3d.compile(opts.vertex_fn, "vertex.hlsl", "vs_5_0")) {
        .blob => |b| b,
        .failed => |msg| {
            log.err("vertex shader failed to compile: {s}", .{msg});
            return error.ShaderCompileFailed;
        },
    };
    defer d3d.release(vs);
    const fs = switch (d3d.compile(opts.fragment_fn, "fragment.hlsl", "ps_5_0")) {
        .blob => |b| b,
        .failed => |msg| {
            log.err("fragment shader failed to compile: {s}", .{msg});
            return error.ShaderCompileFailed;
        },
    };
    defer d3d.release(fs);

    const vs_bytes = d3d.blobBytes(vs);
    const fs_bytes = d3d.blobBytes(fs);

    var vertex_shader: ?*anyopaque = null;
    if (!d3d.created(d3d.vcall(
        opts.device,
        d3d.slot.dev_create_vertex_shader,
        fn (d3d.This, [*]const u8, usize, ?*const anyopaque, *?*anyopaque) callconv(.winapi) d3d.HRESULT,
        .{ vs_bytes.ptr, vs_bytes.len, null, &vertex_shader },
    ), vertex_shader)) return error.PipelineCreateFailed;
    errdefer d3d.release(vertex_shader);

    var pixel_shader: ?*anyopaque = null;
    if (!d3d.created(d3d.vcall(
        opts.device,
        d3d.slot.dev_create_pixel_shader,
        fn (d3d.This, [*]const u8, usize, ?*const anyopaque, *?*anyopaque) callconv(.winapi) d3d.HRESULT,
        .{ fs_bytes.ptr, fs_bytes.len, null, &pixel_shader },
    ), pixel_shader)) return error.PipelineCreateFailed;
    errdefer d3d.release(pixel_shader);

    var input_layout: ?*anyopaque = null;
    if (VertexAttributes) |VA| {
        // The per-instance or per-vertex rate depends on the options, so
        // the layout is built at comptime and finished here.
        var elements = comptime baseElements(VA);
        const per_instance = opts.step_fn == .per_instance;
        for (&elements) |*e| {
            e.InputSlotClass = if (per_instance) d3d.INPUT_PER_INSTANCE_DATA else d3d.INPUT_PER_VERTEX_DATA;
            e.InstanceDataStepRate = if (per_instance) 1 else 0;
        }
        // NOTE: CreateInputLayout has no class linkage parameter, unlike
        // CreateVertexShader and CreatePixelShader: the output pointer is
        // the fifth argument.
        if (!d3d.created(d3d.vcall(
            opts.device,
            d3d.slot.dev_create_input_layout,
            fn (d3d.This, [*]const d3d.INPUT_ELEMENT_DESC, u32, [*]const u8, usize, *?*anyopaque) callconv(.winapi) d3d.HRESULT,
            .{ &elements, elements.len, vs_bytes.ptr, vs_bytes.len, &input_layout },
        ), input_layout)) {
            log.err("input layout creation failed", .{});
            return error.PipelineCreateFailed;
        }
    }
    errdefer d3d.release(input_layout);

    // Premultiplied alpha: src + dst * (1 - src.a).
    var target: d3d.RENDER_TARGET_BLEND_DESC = .{
        .BlendEnable = 0,
        .SrcBlend = d3d.BLEND_ONE,
        .DestBlend = d3d.BLEND_INV_SRC_ALPHA,
        .BlendOp = d3d.BLEND_OP_ADD,
        .SrcBlendAlpha = d3d.BLEND_ONE,
        .DestBlendAlpha = d3d.BLEND_INV_SRC_ALPHA,
        .BlendOpAlpha = d3d.BLEND_OP_ADD,
        .RenderTargetWriteMask = d3d.COLOR_WRITE_ENABLE_ALL,
    };
    if (opts.blending_enabled) target.BlendEnable = 1;
    const blend_desc: d3d.BLEND_DESC = .{ .RenderTarget = @splat(target) };
    var blend_state: ?*anyopaque = null;
    if (!d3d.created(d3d.vcall(
        opts.device,
        d3d.slot.dev_create_blend_state,
        fn (d3d.This, *const d3d.BLEND_DESC, *?*anyopaque) callconv(.winapi) d3d.HRESULT,
        .{ &blend_desc, &blend_state },
    ), blend_state)) return error.PipelineCreateFailed;

    return .{
        .vertex_shader = vertex_shader.?,
        .pixel_shader = pixel_shader.?,
        .input_layout = input_layout,
        .blend_state = blend_state.?,
        .stride = if (VertexAttributes) |VA| @sizeOf(VA) else 0,
        .blending_enabled = opts.blending_enabled,
        .instanced = opts.step_fn == .per_instance,
    };
}

pub fn deinit(self: *const Self) void {
    d3d.release(self.blend_state);
    d3d.release(self.input_layout);
    d3d.release(self.pixel_shader);
    d3d.release(self.vertex_shader);
}

/// The input layout for a vertex attribute struct: one element per field,
/// in declaration order, with semantic TEXCOORDn (the vertex shaders name
/// their inputs that way).
fn baseElements(comptime T: type) [@typeInfo(T).@"struct".field_names.len]d3d.INPUT_ELEMENT_DESC {
    const info = @typeInfo(T).@"struct";
    var elements: [info.field_names.len]d3d.INPUT_ELEMENT_DESC = undefined;
    inline for (info.field_names, info.field_types, 0..) |field_name, field_type, i| {
        elements[i] = .{
            .SemanticName = "TEXCOORD",
            .SemanticIndex = @intCast(i),
            .Format = formatOf(field_type),
            .InputSlot = 0,
            .AlignedByteOffset = @offsetOf(T, field_name),
            .InputSlotClass = d3d.INPUT_PER_VERTEX_DATA,
            .InstanceDataStepRate = 0,
        };
    }
    return elements;
}

/// The vertex buffer format for a field: packed structs and enums use
/// their backing integer.
fn formatOf(comptime FT: type) u32 {
    const Base = switch (@typeInfo(FT)) {
        .@"struct" => |s| s.backing_integer.?,
        .@"enum" => |e| e.tag_type,
        else => FT,
    };
    const info = @typeInfo(Base);
    if (info == .array) {
        const child = info.array.child;
        const len = info.array.len;
        return switch (child) {
            u8 => switch (len) {
                1 => d3d.FORMAT_R8_UINT,
                4 => d3d.FORMAT_R8G8B8A8_UINT,
                else => @compileError("unsupported u8 vertex attribute length"),
            },
            u16 => switch (len) {
                2 => d3d.FORMAT_R16G16_UINT,
                else => @compileError("unsupported u16 vertex attribute length"),
            },
            i16 => switch (len) {
                2 => d3d.FORMAT_R16G16_SINT,
                else => @compileError("unsupported i16 vertex attribute length"),
            },
            u32 => switch (len) {
                2 => d3d.FORMAT_R32G32_UINT,
                else => @compileError("unsupported u32 vertex attribute length"),
            },
            f32 => switch (len) {
                2 => d3d.FORMAT_R32G32_FLOAT,
                4 => d3d.FORMAT_R32G32B32A32_FLOAT,
                else => @compileError("unsupported f32 vertex attribute length"),
            },
            else => @compileError("unsupported vertex attribute type"),
        };
    }
    return switch (Base) {
        u8 => d3d.FORMAT_R8_UINT,
        u32 => d3d.FORMAT_R32_UINT,
        f32 => d3d.FORMAT_R32_FLOAT,
        else => @compileError("unsupported vertex attribute type"),
    };
}
