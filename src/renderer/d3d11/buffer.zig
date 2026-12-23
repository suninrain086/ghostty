const std = @import("std");
const d3d = @import("api.zig");

pub const Options = struct {
    usage: Usage = .vertex,

    pub const Usage = enum {
        /// Per-instance vertex data (slot 0), rewritten every frame.
        vertex,
        /// A constant buffer (register b1).
        constant,
        /// A structured buffer the shaders read (register t9).
        storage,
    };
};

/// What a step binds for a buffer: the vertex buffer itself, or the
/// shader resource view of a storage buffer.
pub const Handle = struct {
    /// ID3D11Buffer
    buffer: *anyopaque,
    /// ID3D11ShaderResourceView, for storage buffers.
    view: ?*anyopaque = null,
};

pub fn Buffer(comptime T: type) type {
    return struct {
        const Self = @This();

        buffer: Handle,
        opts: Options,
        /// Capacity in elements.
        len: usize,

        pub const Error = error{
            BufferCreateFailed,
            BufferWriteFailed,
        };

        pub fn init(opts: Options, len: usize) Error!Self {
            return create(opts, @max(len, 1), null);
        }

        pub fn initFill(opts: Options, data: []const T) Error!Self {
            const self = try create(opts, @max(data.len, 1), data);
            return self;
        }

        fn create(opts: Options, len: usize, data: ?[]const T) Error!Self {
            // A constant buffer's size must be a multiple of 16 bytes.
            const byte_width: u32 = switch (opts.usage) {
                .constant => @intCast(std.mem.alignForward(usize, len * @sizeOf(T), 16)),
                else => @intCast(len * @sizeOf(T)),
            };
            const desc: d3d.BUFFER_DESC = .{
                .ByteWidth = byte_width,
                .Usage = if (opts.usage == .storage) d3d.USAGE_DEFAULT else d3d.USAGE_DYNAMIC,
                .BindFlags = switch (opts.usage) {
                    .vertex => d3d.BIND_VERTEX_BUFFER,
                    .constant => d3d.BIND_CONSTANT_BUFFER,
                    .storage => d3d.BIND_SHADER_RESOURCE,
                },
                .CPUAccessFlags = if (opts.usage == .storage) 0 else d3d.CPU_ACCESS_WRITE,
                .MiscFlags = if (opts.usage == .storage) d3d.RESOURCE_MISC_BUFFER_STRUCTURED else 0,
                .StructureByteStride = if (opts.usage == .storage) @intCast(@sizeOf(T)) else 0,
            };
            const ctx = d3d.context orelse return error.BufferCreateFailed;
            const device = d3d.context_device(ctx);
            var buffer: ?*anyopaque = null;
            if (!d3d.created(d3d.vcall(
                device,
                d3d.slot.dev_create_buffer,
                fn (d3d.This, *const d3d.BUFFER_DESC, ?*const d3d.SUBRESOURCE_DATA, *?*anyopaque) callconv(.winapi) d3d.HRESULT,
                .{ &desc, null, &buffer },
            ), buffer)) return error.BufferCreateFailed;
            errdefer d3d.release(buffer);

            var view: ?*anyopaque = null;
            if (opts.usage == .storage) {
                // A structured buffer: the view has no pixel format.
                const srv_desc: d3d.SRV_DESC = .{
                    .Format = d3d.FORMAT_UNKNOWN,
                    .ViewDimension = d3d.SRV_DIMENSION_BUFFER,
                    .FirstElement = 0,
                    .NumElements = @intCast(len),
                };
                if (!d3d.created(d3d.vcall(
                    device,
                    d3d.slot.dev_create_shader_resource_view,
                    fn (d3d.This, *anyopaque, *const d3d.SRV_DESC, *?*anyopaque) callconv(.winapi) d3d.HRESULT,
                    .{ buffer.?, &srv_desc, &view },
                ), view)) return error.BufferCreateFailed;
            }

            var self: Self = .{
                .buffer = .{ .buffer = buffer.?, .view = view },
                .opts = opts,
                .len = len,
            };
            if (data) |d| try self.write(d);
            return self;
        }

        pub fn deinit(self: Self) void {
            d3d.release(self.buffer.view);
            d3d.release(self.buffer.buffer);
        }

        /// Write data at the start of the buffer, growing it if needed.
        pub fn sync(self: *Self, data: []const T) Error!void {
            self.ensureCapacity(data.len);
            try self.write(data);
        }

        /// Write the lists back to back into the buffer, growing it if
        /// needed, and return the total number of elements written.
        pub fn syncFromArrayLists(self: *Self, lists: []const std.ArrayList(T)) Error!usize {
            var total_len: usize = 0;
            for (lists) |list| total_len += list.items.len;
            self.ensureCapacity(total_len);
            if (total_len == 0) return 0;

            if (self.opts.usage == .storage) {
                var i: usize = 0;
                for (lists) |list| {
                    try self.updateSubresource(i, list.items);
                    i += list.items.len;
                }
                return total_len;
            }

            // One map for every list: each map discards what the buffer
            // held, so mapping per list would throw away the earlier ones.
            const dst = try self.map();
            defer self.unmap();
            var i: usize = 0;
            for (lists) |list| {
                if (list.items.len == 0) continue;
                if (i + list.items.len > self.len) return error.BufferWriteFailed;
                const byte_offset = i * @sizeOf(T);
                const byte_len = list.items.len * @sizeOf(T);
                @memcpy(dst[byte_offset..][0..byte_len], std.mem.sliceAsBytes(list.items));
                i += list.items.len;
            }
            return total_len;
        }

        /// Reallocate to hold double what we require.
        fn ensureCapacity(self: *Self, needed: usize) void {
            if (needed <= self.len) return;
            const new_len = needed * 2;
            const grown = create(self.opts, new_len, null) catch {
                // Keep the old buffer; write() reports the failure.
                return;
            };
            self.deinit();
            self.* = grown;
        }

        fn write(self: *Self, data: []const T) Error!void {
            if (data.len == 0) return;
            if (self.opts.usage == .storage) return self.updateSubresource(0, data);

            const dst = try self.map();
            defer self.unmap();
            self.copyTo(dst, 0, data);
        }

        /// Copy into a mapped buffer (DYNAMIC usage). Does not unmap.
        fn copyTo(self: *Self, dst: [*]u8, offset: usize, data: []const T) void {
            // Growing failed: never write past what the buffer holds.
            if (offset + data.len > self.len) return;
            const byte_offset = offset * @sizeOf(T);
            const byte_len = data.len * @sizeOf(T);
            @memcpy(dst[byte_offset..][0..byte_len], std.mem.sliceAsBytes(data));
        }

        /// Map the whole buffer for writing. The contents are discarded,
        /// so everything that must survive has to be written before the
        /// next unmap.
        fn map(self: *Self) Error![*]u8 {
            const ctx = d3d.context orelse return error.BufferWriteFailed;
            var mapped: d3d.MAPPED_SUBRESOURCE = undefined;
            if (!d3d.succeeded(d3d.vcall(
                ctx,
                d3d.slot.ctx_map,
                fn (d3d.This, *anyopaque, u32, u32, u32, *d3d.MAPPED_SUBRESOURCE) callconv(.winapi) d3d.HRESULT,
                .{ self.buffer.buffer, 0, d3d.MAP_WRITE_DISCARD, 0, &mapped },
            ))) return error.BufferWriteFailed;
            return @ptrCast(mapped.pData.?);
        }

        fn unmap(self: *Self) void {
            const ctx = d3d.context orelse return;
            _ = d3d.vcall(
                ctx,
                d3d.slot.ctx_unmap,
                fn (d3d.This, *anyopaque, u32) callconv(.winapi) void,
                .{ self.buffer.buffer, 0 },
            );
        }

        /// Copy into a DEFAULT usage buffer (storage).
        fn updateSubresource(self: *Self, offset: usize, data: []const T) Error!void {
            // Growing failed: never write past what the buffer holds.
            if (offset + data.len > self.len) return error.BufferWriteFailed;
            const ctx = d3d.context orelse return error.BufferWriteFailed;
            const byte_len = data.len * @sizeOf(T);
            const byte_offset = offset * @sizeOf(T);

            // The box limits the update to the part we are writing, so the
            // source is not read past its end.
            const box: d3d.BOX = .{
                .left = @intCast(byte_offset),
                .top = 0,
                .front = 0,
                .right = @intCast(byte_offset + byte_len),
                .bottom = 1,
                .back = 1,
            };
            d3d.vcall(
                ctx,
                d3d.slot.ctx_update_subresource,
                fn (d3d.This, *anyopaque, u32, ?*const d3d.BOX, ?*const anyopaque, u32, u32) callconv(.winapi) void,
                .{ self.buffer.buffer, 0, &box, data.ptr, @as(u32, @intCast(byte_len)), 0 },
            );
        }
    };
}
