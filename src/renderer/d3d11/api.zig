//! Minimal COM / D3D11 / DXGI declarations for the Windows renderer.
//!
//! D3D11 has no C API, only COM vtables. Everything here is a call
//! through a vtable slot by index. The slot numbers were read from the
//! mingw-w64 `d3d11.h` / `dxgi.h` headers and the struct sizes, field
//! offsets and enum values were checked against the same headers with a
//! compiled C probe (the sizes are asserted at comptime below). Change
//! both sides together.
const std = @import("std");

pub const HRESULT = c_long;
pub const GUID = extern struct { a: u32, b: u16, c: u16, d: [8]u8 };
pub const This = *anyopaque;
pub const BOOL = c_int;

pub fn succeeded(hr: HRESULT) bool {
    return hr >= 0;
}

/// Whether a call that creates an object succeeded: S_OK and an object.
///
/// The creation functions return S_FALSE and leave the output null when
/// an argument is wrong (calling one with the wrong number of arguments
/// shows up this way), and S_FALSE passes the usual "hr >= 0" test.
pub fn created(hr: HRESULT, out: anytype) bool {
    return hr == 0 and out != null;
}

/// Call a COM method by vtable slot. F is the function pointer type of
/// the method, which must take `This` as its first parameter.
pub fn vcall(obj: *anyopaque, comptime index: usize, comptime F: type, args: anytype) @typeInfo(F).@"fn".return_type.? {
    const vtbl: *const [*]const *const anyopaque = @ptrCast(@alignCast(obj));
    const f: *const F = @ptrCast(vtbl.*[index]);
    return @call(.auto, f, .{obj} ++ args);
}

pub fn release(obj: ?*anyopaque) void {
    if (obj) |o| _ = vcall(o, 2, fn (This) callconv(.winapi) u32, .{});
}

pub const queryInterfaceFn = fn (This, *const GUID, *?*anyopaque) callconv(.winapi) HRESULT;

// IUnknown: 0 QueryInterface, 1 AddRef, 2 Release.
// ID3D11Device: 3 CreateBuffer, 5 CreateTexture2D, 7 CreateShaderResourceView,
//   9 CreateRenderTargetView, 11 CreateInputLayout, 12 CreateVertexShader,
//   15 CreatePixelShader, 20 CreateBlendState, 21 CreateDepthStencilState,
//   22 CreateRasterizerState, 23 CreateSamplerState, 40 GetImmediateContext.
// ID3D11InfoQueue: 4 ClearStoredMessages, 5 GetMessage, 8 GetNumStoredMessages.
// ID3D11DeviceContext: 7 VSSetConstantBuffers, 8 PSSetShaderResources,
//   9 PSSetShader, 10 PSSetSamplers, 11 VSSetShader, 13 Draw, 14 Map,
//   15 Unmap, 16 PSSetConstantBuffers, 17 IASetInputLayout,
//   18 IASetVertexBuffers, 21 DrawInstanced, 24 IASetPrimitiveTopology,
//   25 VSSetShaderResources, 26 VSSetSamplers, 33 OMSetRenderTargets, 35 OMSetBlendState,
//   36 OMSetDepthStencilState, 43 RSSetState, 44 RSSetViewports,
//   47 CopyResource, 48 UpdateSubresource, 50 ClearRenderTargetView,
//   111 Flush.
// IDXGISwapChain: 8 Present, 9 GetBuffer, 13 ResizeBuffers.
// IDXGIDevice (via QI): 7 GetAdapter. IDXGIObject: 6 GetParent.
// IDXGIFactory2: 24 CreateSwapChainForComposition.
pub const slot = struct {
    pub const query_interface = 0;
    pub const dev_create_buffer = 3;
    pub const dev_create_texture_2d = 5;
    pub const dev_create_shader_resource_view = 7;
    pub const dev_create_render_target_view = 9;
    pub const dev_create_input_layout = 11;
    pub const dev_create_vertex_shader = 12;
    pub const dev_create_pixel_shader = 15;
    pub const dev_create_blend_state = 20;
    pub const dev_create_depth_stencil_state = 21;
    pub const dev_create_rasterizer_state = 22;
    pub const dev_create_sampler_state = 23;
    pub const ctx_vs_set_constant_buffers = 7;
    pub const ctx_ps_set_shader_resources = 8;
    pub const ctx_ps_set_shader = 9;
    pub const ctx_ps_set_samplers = 10;
    pub const ctx_vs_set_shader = 11;
    pub const ctx_draw = 13;
    pub const ctx_map = 14;
    pub const ctx_unmap = 15;
    pub const ctx_ps_set_constant_buffers = 16;
    pub const ctx_ia_set_input_layout = 17;
    pub const ctx_ia_set_vertex_buffers = 18;
    pub const ctx_ia_set_primitive_topology = 24;
    pub const ctx_draw_instanced = 21;
    pub const ctx_vs_set_shader_resources = 25;
    pub const ctx_vs_set_samplers = 26;
    pub const ctx_om_set_render_targets = 33;
    pub const ctx_om_set_blend_state = 35;
    pub const ctx_om_set_depth_stencil_state = 36;
    pub const ctx_rs_set_state = 43;
    pub const ctx_rs_set_viewports = 44;
    pub const ctx_copy_resource = 47;
    pub const ctx_update_subresource = 48;
    pub const ctx_clear_render_target_view = 50;
    pub const ctx_flush = 111;
    pub const sc_present = 8;
    pub const sc_get_buffer = 9;
    pub const sc_resize_buffers = 13;
    pub const dxgi_device_get_adapter = 7;
    pub const dxgi_object_get_parent = 6;
    pub const factory2_create_swap_chain_for_composition = 24;
};

pub const IID_IDXGIDevice: GUID = .{ .a = 0x54ec77fa, .b = 0x1377, .c = 0x44e6, .d = .{ 0x8c, 0x32, 0x88, 0xfd, 0x5f, 0x44, 0xc8, 0x4c } };
pub const IID_IDXGIFactory2: GUID = .{ .a = 0x50c83a1c, .b = 0xe072, .c = 0x4c48, .d = .{ 0x87, 0xb0, 0x36, 0x30, 0xfa, 0x36, 0xa6, 0xd0 } };
pub const IID_ID3D11InfoQueue: GUID = .{ .a = 0x6dc6f8dd, .b = 0x3e63, .c = 0x4c10, .d = .{ 0xb3, 0xa7, 0x77, 0xb7, 0xa1, 0xc8, 0x5c, 0x9c } };
pub const IID_ID3D11Texture2D: GUID = .{ .a = 0x6f15aaf2, .b = 0xd208, .c = 0x4e89, .d = .{ 0x9a, 0xb4, 0x48, 0x95, 0x35, 0xd3, 0x4f, 0x9c } };

// DXGI_FORMAT
pub const FORMAT_UNKNOWN = 0;
pub const FORMAT_R32G32B32A32_FLOAT = 2;
pub const FORMAT_R32G32_FLOAT = 16;
pub const FORMAT_R32G32_UINT = 17;
pub const FORMAT_R16G16_UINT = 36;
pub const FORMAT_R16G16_SINT = 38;
pub const FORMAT_R8G8B8A8_UNORM = 28;
pub const FORMAT_R8G8B8A8_UNORM_SRGB = 29;
pub const FORMAT_R8G8B8A8_UINT = 30;
pub const FORMAT_R8_UNORM = 61;
pub const FORMAT_R8_UINT = 62;
pub const FORMAT_R8_UNORM_SRGB = 65;
pub const FORMAT_R32_UINT = 42;
pub const FORMAT_R32_FLOAT = 41;
pub const FORMAT_B8G8R8A8_UNORM = 87;
pub const FORMAT_B8G8R8A8_UNORM_SRGB = 91;

// D3D11_USAGE
pub const USAGE_DEFAULT = 0;
pub const USAGE_DYNAMIC = 2;
pub const USAGE_STAGING = 3;

// D3D11_BIND_FLAG
pub const BIND_VERTEX_BUFFER = 0x1;
pub const BIND_CONSTANT_BUFFER = 0x4;
pub const BIND_SHADER_RESOURCE = 0x8;
pub const BIND_RENDER_TARGET = 0x20;

// D3D11_CPU_ACCESS_FLAG
pub const CPU_ACCESS_READ = 0x20000;
pub const CPU_ACCESS_WRITE = 0x10000;

// D3D11_RESOURCE_MISC_FLAG
pub const RESOURCE_MISC_BUFFER_STRUCTURED = 0x40;

// D3D11_MAP
pub const MAP_READ = 1;
pub const MAP_WRITE_DISCARD = 4;

// D3D11_INPUT_CLASSIFICATION
pub const INPUT_PER_VERTEX_DATA = 0;
pub const INPUT_PER_INSTANCE_DATA = 1;

// D3D11_PRIMITIVE_TOPOLOGY
pub const TOPOLOGY_TRIANGLELIST = 4;
pub const TOPOLOGY_TRIANGLESTRIP = 5;

// D3D11_FILTER
pub const FILTER_MIN_MAG_MIP_POINT = 0;
pub const FILTER_MIN_MAG_MIP_LINEAR = 21;

// D3D11_TEXTURE_ADDRESS_MODE
pub const ADDRESS_WRAP = 1;
pub const ADDRESS_CLAMP = 3;

// D3D11_BLEND / D3D11_BLEND_OP
pub const BLEND_ONE = 2;
pub const BLEND_INV_SRC_ALPHA = 6;
pub const BLEND_OP_ADD = 1;
pub const COLOR_WRITE_ENABLE_ALL = 0xF;

// D3D11_FILL_MODE / D3D11_CULL_MODE / D3D11_DEPTH_WRITE_MASK / D3D11_COMPARISON_FUNC
pub const FILL_SOLID = 3;
pub const CULL_NONE = 1;
pub const DEPTH_WRITE_MASK_ZERO = 0;
pub const COMPARISON_LESS_EQUAL = 4;

// D3D11_SRV_DIMENSION / D3D11_RTV_DIMENSION
pub const SRV_DIMENSION_BUFFER = 1;
pub const SRV_DIMENSION_TEXTURE2D = 4;
pub const RTV_DIMENSION_TEXTURE2D = 4;

// D3D11_CREATE_DEVICE_FLAG
pub const CREATE_DEVICE_BGRA_SUPPORT = 0x20;
pub const CREATE_DEVICE_DEBUG = 0x2;
pub const SDK_VERSION = 7;

// D3D_DRIVER_TYPE
pub const DRIVER_TYPE_HARDWARE = 1;

// D3DCOMPILE
pub const COMPILE_ENABLE_STRICTNESS = 0x800;
pub const COMPILE_OPTIMIZATION_LEVEL3 = 0x2000;

// DXGI
pub const DXGI_USAGE_RENDER_TARGET_OUTPUT = 0x20;
pub const DXGI_SCALING_STRETCH = 0;
pub const DXGI_SWAP_EFFECT_FLIP_SEQUENTIAL = 3;
pub const DXGI_ALPHA_MODE_PREMULTIPLIED = 1;

//----------------------------------------------------------------------------//
// Structs
//----------------------------------------------------------------------------//

pub const SAMPLE_DESC = extern struct { Count: u32 = 1, Quality: u32 = 0 };

pub const BUFFER_DESC = extern struct {
    ByteWidth: u32,
    Usage: u32,
    BindFlags: u32,
    CPUAccessFlags: u32 = 0,
    MiscFlags: u32 = 0,
    StructureByteStride: u32 = 0,
};

pub const TEXTURE2D_DESC = extern struct {
    Width: u32,
    Height: u32,
    MipLevels: u32 = 1,
    ArraySize: u32 = 1,
    Format: u32,
    SampleDesc: SAMPLE_DESC = .{},
    Usage: u32 = USAGE_DEFAULT,
    BindFlags: u32,
    CPUAccessFlags: u32 = 0,
    MiscFlags: u32 = 0,
};

pub const SRV_DESC = extern struct {
    Format: u32,
    ViewDimension: u32,
    /// The buffer view (FirstElement, NumElements) or the Texture2D view
    /// (MostDetailedMip, MipLevels); both are two u32 at the same offset.
    FirstElement: u32,
    NumElements: u32,
    /// The union's largest member (the 2D array view, four u32). Nothing
    /// we use touches these.
    _reserved: [2]u32 = .{ 0, 0 },
};

pub const RTV_DESC = extern struct {
    Format: u32,
    ViewDimension: u32,
    MipSlice: u32 = 0,
    /// The union's largest member (the 2D array view). Nothing we use
    /// touches these.
    _reserved: [2]u32 = .{ 0, 0 },
};

pub const SAMPLER_DESC = extern struct {
    Filter: u32,
    AddressU: u32,
    AddressV: u32,
    AddressW: u32,
    MipLODBias: f32 = 0,
    MaxAnisotropy: u32 = 1,
    ComparisonFunc: u32 = COMPARISON_LESS_EQUAL,
    BorderColor: [4]f32 = .{ 0, 0, 0, 0 },
    MinLOD: f32 = 0,
    MaxLOD: f32 = 3.402823466e38,
};

pub const RENDER_TARGET_BLEND_DESC = extern struct {
    BlendEnable: BOOL,
    SrcBlend: u32,
    DestBlend: u32,
    BlendOp: u32,
    SrcBlendAlpha: u32,
    DestBlendAlpha: u32,
    BlendOpAlpha: u32,
    RenderTargetWriteMask: u32,
};

pub const BLEND_DESC = extern struct {
    AlphaToCoverageEnable: BOOL = 0,
    IndependentBlendEnable: BOOL = 0,
    RenderTarget: [8]RENDER_TARGET_BLEND_DESC,
};

pub const RASTERIZER_DESC = extern struct {
    FillMode: u32 = FILL_SOLID,
    CullMode: u32 = CULL_NONE,
    FrontCounterClockwise: BOOL = 0,
    DepthBias: i32 = 0,
    DepthBiasClamp: f32 = 0,
    SlopeScaledDepthBias: f32 = 0,
    DepthClipEnable: BOOL = 1,
    ScissorEnable: BOOL = 0,
    MultisampleEnable: BOOL = 0,
    AntialiasedLineEnable: BOOL = 0,
};

pub const DEPTH_STENCILOP_DESC = extern struct {
    StencilFailOp: u32 = 1, // D3D11_STENCIL_OP_KEEP
    StencilDepthFailOp: u32 = 1,
    StencilPassOp: u32 = 1,
    StencilFunc: u32 = COMPARISON_LESS_EQUAL,
};

pub const DEPTH_STENCIL_DESC = extern struct {
    DepthEnable: BOOL = 0,
    DepthWriteMask: u32 = DEPTH_WRITE_MASK_ZERO,
    DepthFunc: u32 = COMPARISON_LESS_EQUAL,
    StencilEnable: BOOL = 0,
    // The masks are bytes; two bytes of padding follow before FrontFace.
    StencilReadMask: u8 = 0xFF,
    StencilWriteMask: u8 = 0xFF,
    FrontFace: DEPTH_STENCILOP_DESC = .{},
    BackFace: DEPTH_STENCILOP_DESC = .{},
};

pub const INPUT_ELEMENT_DESC = extern struct {
    SemanticName: [*:0]const u8,
    SemanticIndex: u32,
    Format: u32,
    InputSlot: u32,
    AlignedByteOffset: u32,
    InputSlotClass: u32,
    InstanceDataStepRate: u32,
};

pub const VIEWPORT = extern struct {
    TopLeftX: f32,
    TopLeftY: f32,
    Width: f32,
    Height: f32,
    MinDepth: f32,
    MaxDepth: f32,
};

pub const MAPPED_SUBRESOURCE = extern struct {
    pData: ?*anyopaque,
    RowPitch: u32,
    DepthPitch: u32,
};

pub const SUBRESOURCE_DATA = extern struct {
    pSysMem: ?*const anyopaque,
    SysMemPitch: u32,
    SysMemSlicePitch: u32,
};

pub const BOX = extern struct {
    left: u32,
    top: u32,
    front: u32,
    right: u32,
    bottom: u32,
    back: u32,
};

pub const SWAP_CHAIN_DESC1 = extern struct {
    Width: u32,
    Height: u32,
    Format: u32,
    Stereo: i32 = 0,
    SampleDesc: SAMPLE_DESC = .{},
    BufferUsage: u32 = DXGI_USAGE_RENDER_TARGET_OUTPUT,
    BufferCount: u32 = 2,
    Scaling: u32 = DXGI_SCALING_STRETCH,
    SwapEffect: u32 = DXGI_SWAP_EFFECT_FLIP_SEQUENTIAL,
    AlphaMode: u32 = DXGI_ALPHA_MODE_PREMULTIPLIED,
    Flags: u32 = 0,
};

// Sizes and offsets as reported by the C probe (mingw-w64 headers).
comptime {
    std.debug.assert(@sizeOf(BUFFER_DESC) == 24);
    std.debug.assert(@sizeOf(TEXTURE2D_DESC) == 44);
    std.debug.assert(@sizeOf(SRV_DESC) == 24);
    std.debug.assert(@sizeOf(RTV_DESC) == 20);
    std.debug.assert(@sizeOf(SAMPLER_DESC) == 52);
    std.debug.assert(@sizeOf(BLEND_DESC) == 264);
    std.debug.assert(@sizeOf(RENDER_TARGET_BLEND_DESC) == 32);
    std.debug.assert(@sizeOf(RASTERIZER_DESC) == 40);
    std.debug.assert(@sizeOf(DEPTH_STENCIL_DESC) == 52);
    std.debug.assert(@sizeOf(DEPTH_STENCILOP_DESC) == 16);
    std.debug.assert(@sizeOf(INPUT_ELEMENT_DESC) == 32);
    std.debug.assert(@sizeOf(VIEWPORT) == 24);
    std.debug.assert(@sizeOf(MAPPED_SUBRESOURCE) == 16);
    std.debug.assert(@sizeOf(SUBRESOURCE_DATA) == 16);
    std.debug.assert(@sizeOf(SWAP_CHAIN_DESC1) == 48);
    std.debug.assert(@offsetOf(TEXTURE2D_DESC, "Format") == 16);
    std.debug.assert(@offsetOf(TEXTURE2D_DESC, "Usage") == 28);
    std.debug.assert(@offsetOf(SRV_DESC, "ViewDimension") == 4);
    std.debug.assert(@offsetOf(BLEND_DESC, "RenderTarget") == 8);
    std.debug.assert(@offsetOf(INPUT_ELEMENT_DESC, "Format") == 12);
    std.debug.assert(@offsetOf(INPUT_ELEMENT_DESC, "InputSlotClass") == 24);
    std.debug.assert(@offsetOf(SAMPLER_DESC, "AddressU") == 4);
    std.debug.assert(@offsetOf(SAMPLER_DESC, "BorderColor") == 28);
    std.debug.assert(@offsetOf(RASTERIZER_DESC, "DepthClipEnable") == 24);
    std.debug.assert(@offsetOf(DEPTH_STENCIL_DESC, "FrontFace") == 20);
    std.debug.assert(@offsetOf(RENDER_TARGET_BLEND_DESC, "RenderTargetWriteMask") == 28);
}

//----------------------------------------------------------------------------//
// Imports
//----------------------------------------------------------------------------//

pub extern "d3d11" fn D3D11CreateDevice(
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

pub extern "d3dcompiler_47" fn D3DCompile(
    src: [*]const u8,
    len: usize,
    name: [*:0]const u8,
    defines: ?*const anyopaque,
    include: ?*const anyopaque,
    entry: [*:0]const u8,
    target: [*:0]const u8,
    flags: u32,
    effect_flags: u32,
    code: *?*anyopaque,
    errors: *?*anyopaque,
) callconv(.winapi) HRESULT;

/// The immediate context of the render thread. D3D11 contexts are not
/// thread-safe to share, so every draw uses the one bound here (set in
/// D3D11.threadEnter).
pub threadlocal var context: ?*anyopaque = null;

/// The ID3D11Device that owns a context (ID3D11DeviceContext::GetDevice,
/// slot 3).
pub fn context_device(ctx: *anyopaque) *anyopaque {
    var device: ?*anyopaque = null;
    _ = vcall(ctx, 3, fn (This, *?*anyopaque) callconv(.winapi) HRESULT, .{&device});
    return device.?;
}

/// The bytes of an ID3DBlob: slot 3 GetBufferPointer, slot 4 GetBufferSize.
pub fn blobBytes(blob: *anyopaque) []const u8 {
    const vtbl: *const [*]const *const anyopaque = @ptrCast(@alignCast(blob));
    const get_ptr: *const fn (This) callconv(.winapi) ?*const anyopaque = @ptrCast(vtbl.*[3]);
    const get_size: *const fn (This) callconv(.winapi) usize = @ptrCast(vtbl.*[4]);
    const ptr = get_ptr(blob) orelse return &.{};
    return @as([*]const u8, @ptrCast(ptr))[0..get_size(blob)];
}

/// Compile HLSL to a shader blob (ID3DBlob). The caller releases it.
/// Returns the error log on failure.
pub fn compile(source: [:0]const u8, name: [*:0]const u8, target: [*:0]const u8) union(enum) {
    blob: *anyopaque,
    failed: []const u8,
} {
    var code: ?*anyopaque = null;
    var errors: ?*anyopaque = null;
    const hr = D3DCompile(
        source.ptr,
        source.len,
        name,
        null,
        null,
        "main",
        target,
        COMPILE_ENABLE_STRICTNESS | COMPILE_OPTIMIZATION_LEVEL3,
        0,
        &code,
        &errors,
    );
    if (!succeeded(hr)) {
        var msg: []const u8 = "unknown error";
        if (errors) |e| {
            if (blobBytes(e).len > 0) msg = blobBytes(e);
            release(e);
        }
        return .{ .failed = msg };
    }
    if (errors) |e| release(e);
    return .{ .blob = code.? };
}

/// D3D11_MESSAGE: the category, severity and id of a debug message and
/// its description, which is not null terminated.
pub const MESSAGE = extern struct {
    category: u32,
    severity: u32,
    id: u32,
    description: ?[*]const u8,
    description_len: usize,
};

/// Print and clear the messages the debug layer collected on a device
/// (ID3D11InfoQueue). Nothing happens when the device was not created
/// with the debug layer.
pub fn drainInfoQueue(device: *anyopaque, log: anytype) void {
    var queue: ?*anyopaque = null;
    if (!succeeded(vcall(device, slot.query_interface, queryInterfaceFn, .{ &IID_ID3D11InfoQueue, &queue }))) return;
    defer release(queue);

    const count = vcall(queue.?, 8, fn (This) callconv(.winapi) u64, .{});
    var i: u64 = 0;
    while (i < count) : (i += 1) {
        var len: usize = 0;
        if (!succeeded(vcall(
            queue.?,
            5,
            fn (This, u64, ?*MESSAGE, *usize) callconv(.winapi) HRESULT,
            .{ i, null, &len },
        ))) break;
        const buf = std.heap.page_allocator.alloc(u8, len + 1) catch break;
        defer std.heap.page_allocator.free(buf);
        const msg: *MESSAGE = @ptrCast(@alignCast(buf.ptr));
        if (!succeeded(vcall(
            queue.?,
            5,
            fn (This, u64, *MESSAGE, *usize) callconv(.winapi) HRESULT,
            .{ i, msg, &len },
        ))) break;
        const text: []const u8 = if (msg.description) |d| d[0..msg.description_len] else "";
        switch (msg.severity) {
            0, 1 => log.err("debug layer: {s}", .{text}),
            2 => log.warn("debug layer: {s}", .{text}),
            else => log.debug("debug layer: {s}", .{text}),
        }
    }

    _ = vcall(queue.?, 4, fn (This) callconv(.winapi) void, .{});
}
