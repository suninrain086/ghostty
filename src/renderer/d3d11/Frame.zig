//! Wrapper for handling render passes.
const Self = @This();

const std = @import("std");
const d3d = @import("api.zig");
const Renderer = @import("../generic.zig").Renderer(D3D11);
const D3D11 = @import("../D3D11.zig");
const Target = @import("Target.zig");
const RenderPass = @import("RenderPass.zig");
const Health = @import("../../renderer.zig").Health;

const log = std.log.scoped(.d3d11);

pub const Options = struct {};

renderer: *Renderer,
target: *Target,

pub fn begin(
    opts: Options,
    renderer: *Renderer,
    target: *Target,
) !Self {
    _ = opts;
    return .{
        .renderer = renderer,
        .target = target,
    };
}

pub inline fn renderPass(
    self: *const Self,
    attachments: []const RenderPass.Options.Attachment,
) RenderPass {
    return RenderPass.begin(.{
        .attachments = attachments,
        .api = &self.renderer.api,
    });
}

pub fn complete(self: *const Self, sync: bool) void {
    _ = sync;
    const api = &self.renderer.api;
    api.device.drainDebugMessages();
    if (d3d.context) |ctx| {
        d3d.vcall(ctx, d3d.slot.ctx_flush, fn (d3d.This) callconv(.winapi) void, .{});
    }

    // The inspector is UI on top of the terminal, so it goes over
    // everything the frame drew, custom shaders included.
    if (d3d.context != null) api.drawInspector(self.target.*);

    // If the device was removed, consider the frame unhealthy.
    const removed = d3d.vcall(
        api.device.device.?,
        39, // ID3D11Device::GetDeviceRemovedReason
        fn (d3d.This) callconv(.winapi) d3d.HRESULT,
        .{},
    );
    const health: Health = if (d3d.succeeded(removed)) .healthy else .unhealthy;

    // With GPU presentation: copy into the swap chain the apprt attached.
    // Nothing to export or redraw.
    if (health == .healthy and api.presentDirect(self.target.*)) {
        self.renderer.frameCompleted(health);
        return;
    }

    // Otherwise export the frame through the CPU and push it to the
    // present queue, like the OpenGL backend.
    const presented_frame: ?D3D11.ExportedFrame = if (health == .healthy) frame: {
        const frame = api.present(
            self.target.*,
            self.renderer.presentationHealth(),
        ) catch |err| {
            log.warn("failed to present render target: err={}", .{err});
            break :frame null;
        };
        break :frame frame;
    } else null;

    if (presented_frame) |frame| {
        self.renderer.pushFrame(frame);
        // Notify the surface that it should redraw
        _ = self.renderer.surface_mailbox.push(.redraw, .{ .forever = {} });
    }

    self.renderer.frameCompleted(health);
}
