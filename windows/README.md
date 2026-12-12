# Ghostty for Windows

The native Windows host for libghostty, a WinUI 3 app in C#. It plays the
same role as the Swift app in `macos/`: libghostty owns the terminal, and
this host owns windows, input and the UI. See [PLAN.md](PLAN.md) for the
technical plan and milestones.

## Status: M0

One window, one terminal:

- cmd.exe runs through ConPTY. Output renders, including CJK and color emoji.
- Keyboard input works, including Ctrl+C. Text with no physical key behind it
  (CJK, accented letters, emoji, touch keyboard) also works.
- Mouse selection, the wheel and resize work. The window title follows the
  shell.
- Copy and paste go through the Windows clipboard. Unsafe pastes and OSC 52
  reads are denied, because there is no confirmation dialog yet.
- Closing the window, or running `exit`, shuts down cleanly with exit code 0.

Not done yet (see PLAN.md M1): GPU presentation (frames still go through a
CPU copy), TSF/IME preedit, the clipboard confirmation dialog, mouse cursor
shapes, tabs and splits.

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

Set `GHOSTTY_WIN_LOG=<file>` to write the host log to a file. Set
`GHOSTTY_LOG=stderr` for libghostty's own log.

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
