# Ghostty for Windows

The native Windows host for libghostty, a WinUI 3 app in C#. It plays the
same role as the Swift app in `macos/`: libghostty owns the terminal, and
this host owns windows, input and the UI. See [PLAN.md](PLAN.md) for the
technical plan and milestones.

## Status: M1 in progress

Windows, each with one terminal:

- The default shell is PowerShell (pwsh, then Windows PowerShell, then
  cmd.exe). Output renders, including CJK and color emoji.
- Frames go straight to the screen on the GPU (WGL_NV_DX_interop2 into a
  DXGI swap chain in a SwapChainPanel). If interop is not available they go
  through a CPU copy instead.
- Keyboard input works, including Ctrl+C, and text with no physical key
  behind it (CJK, emoji, touch keyboard, SendInput).
- Mouse selection, the wheel, cursor shapes and link hover work.
- Unsafe pastes and program clipboard access ask first. Closing a window
  with a running program asks first. Closing a terminal kills its whole
  process tree.
- Config errors show in a window. The config can be reloaded live.
- Bell (taskbar flash, title marker) and a child-exited banner.

Not done yet (see PLAN.md): TSF/IME preedit, tabs, splits.

## Build

Requirements:

- Zig 0.17. `build.ps1` finds it on PATH or under `D:\dev\tools\zig-*`.
- .NET SDK 10. It is found on PATH or at `D:\dev\tools\dotnet`.

No Visual Studio or Windows SDK is needed.

```powershell
.\windows\scripts\build.ps1
```

This builds libghostty with `zig build -Dapp-runtime=none
-Dtarget=x86_64-windows-gnu` and then builds the host. The result is
`windows\Ghostty\bin\x64\Debug\net10.0-windows10.0.19041.0\win-x64\Ghostty.exe`.

Options:

- `-SkipZig` reuses the last libghostty build.
- `-Configuration Release -Publish` makes a self-contained folder under `publish\`.

Use Release for daily use: Debug libghostty is much slower.

Environment variables for debugging:

| Variable | Effect |
| --- | --- |
| `GHOSTTY_WIN_LOG=<file>` | Write the host log to a file |
| `GHOSTTY_LOG=stderr` | libghostty's own log on stderr |
| `GHOSTTY_WIN_FPS=1` | Log the presented frame rate |
| `GHOSTTY_WIN_CPU_PRESENT=1` | Force the CPU presentation path |

## Layout

| Path | What it is | macOS counterpart |
| --- | --- | --- |
| `Ghostty/App.xaml.cs` | Entry point, window list | `AppDelegate` |
| `Ghostty/Core/Native.cs` | P/Invoke bindings for `include/ghostty.h` | `ghostty-bridging-header.h` |
| `Ghostty/Core/GhosttyApp.cs` | libghostty app and runtime callbacks | `Ghostty.App` |
| `Ghostty/Core/TerminalSurface.cs` | Terminal control: input, presentation | `SurfaceView` |
| `Ghostty/Features/Terminal/` | Terminal window | `Features/Terminal` |
| `scripts/build.ps1` | Builds everything | |
| `scripts/set-stack-size.ps1` | Raises the exe's stack reserve to 16 MiB (post-build) | |

## Things that are easy to trip over

- **The native DLL is named `libghostty.dll`.** The name `ghostty.dll` would
  collide with the managed `Ghostty.dll` on a case-insensitive file system.
- **The stack size.** The .NET apphost reserves a 1.5 MiB main-thread stack,
  and libghostty overflows it inside `ghostty_init`. The build patches the
  exe header to 16 MiB, which is Zig's default for executables.
- **The struct layouts in `Native.cs`** must match `ghostty.h` exactly. The
  sizes noted there were measured with `zig cc` for `x86_64-windows-gnu`.
  When you change the header, change the bindings too.
- **NuGet behind a proxy.** If restore fails with an SSL error while a local
  proxy is set, run it with `$env:NO_PROXY='*'`.
