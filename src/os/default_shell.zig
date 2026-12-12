const std = @import("std");
const builtin = @import("builtin");
const Allocator = std.mem.Allocator;
const path = @import("path.zig");

/// Shells tried in order when the user has not configured `command`.
/// PowerShell 7 (pwsh) is preferred, then Windows PowerShell, which ships
/// with every supported Windows version. cmd.exe is the final fallback and
/// is resolved separately through %COMSPEC%.
const windows_candidates = [_][]const u8{ "pwsh.exe", "powershell.exe" };

/// Pick the default shell program for Windows: the first of pwsh.exe and
/// powershell.exe that exists on PATH, else %COMSPEC% (or "cmd.exe").
///
/// The result is a bare name or an absolute path, suitable for
/// `Command.shell`. The caller owns it.
pub fn windows(
    io: std.Io,
    alloc: Allocator,
    environ_map: *const std.process.Environ.Map,
) Allocator.Error![:0]u8 {
    for (windows_candidates) |name| {
        const found = path.expand(io, alloc, environ_map, name) catch continue;
        if (found) |full| {
            // Return the bare name rather than the full path: CreateProcessW
            // does its own search and argv[0] stays what the user would type.
            alloc.free(full);
            return try alloc.dupeSentinel(u8, name, 0);
        }
    }

    if (environ_map.get("COMSPEC")) |comspec| {
        if (comspec.len > 0) return try alloc.dupeSentinel(u8, comspec, 0);
    }
    return try alloc.dupeSentinel(u8, "cmd.exe", 0);
}

test "windows: falls back to cmd.exe on an empty environment" {
    if (builtin.target.os.tag != .windows) return error.SkipZigTest;

    const testing = std.testing;
    var environ_map: std.process.Environ.Map = .init(testing.allocator);
    defer environ_map.deinit();

    const shell = try windows(testing.io, testing.allocator, &environ_map);
    defer testing.allocator.free(shell);
    try testing.expectEqualStrings("cmd.exe", shell);
}

test "windows: COMSPEC is the fallback when no PowerShell is on PATH" {
    if (builtin.target.os.tag != .windows) return error.SkipZigTest;

    const testing = std.testing;
    var environ_map: std.process.Environ.Map = .init(testing.allocator);
    defer environ_map.deinit();
    try environ_map.put("COMSPEC", "C:\\Windows\\System32\\cmd.exe");

    const shell = try windows(testing.io, testing.allocator, &environ_map);
    defer testing.allocator.free(shell);
    try testing.expectEqualStrings("C:\\Windows\\System32\\cmd.exe", shell);
}

test "windows: picks powershell.exe when it is on PATH" {
    if (builtin.target.os.tag != .windows) return error.SkipZigTest;

    const testing = std.testing;
    var environ_map = try testing.environ.createMap(testing.allocator);
    defer environ_map.deinit();

    // Only meaningful where Windows PowerShell exists, which is every
    // supported Windows install. pwsh.exe may or may not be there, so
    // accept either.
    const shell = try windows(testing.io, testing.allocator, &environ_map);
    defer testing.allocator.free(shell);
    try testing.expect(std.mem.eql(u8, shell, "pwsh.exe") or
        std.mem.eql(u8, shell, "powershell.exe"));
}
