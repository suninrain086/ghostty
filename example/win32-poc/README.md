# Windows PoC host for libghostty

A single-window Win32 program that runs the full libghostty (not just
libghostty-vt) on Windows. It exists to answer whether a native Windows
Ghostty is feasible. The full build and this host run: cmd.exe starts through
ConPTY, output (including CJK glyphs) renders, typed commands execute, and a
window resize reaches the shell (`mode con` reports the new size).

## How it works

- libghostty renders offscreen with OpenGL 4.3 core through WGL
  (`src/renderer/opengl/wgl.zig`), using a hidden window that only owns a DC.
- Each finished frame is read back to CPU memory (the OpenGL renderer's existing
  non-DMABUF path). The host pulls it with `ghostty_surface_take_frame` when it
  gets `GHOSTTY_ACTION_RENDER`, then blits it with `StretchDIBits`.
- Keys are sent as scancodes (`0xe0xx` for extended keys), which is what the
  Windows column of `src/input/keycodes.zig` expects. Text comes from `WM_CHAR`.

## Build and run

```powershell
zig build -Dapp-runtime=none -Dtarget=x86_64-windows-gnu
```

The gnu ABI is required unless the Windows SDK is installed, because the
default native target is MSVC. Then compile the host against the import
library from the build cache (`ghostty.lib`) and put the DLL next to the exe
as `ghostty.dll`:

```powershell
zig cc -target x86_64-windows-gnu -municode -Izig-out/include example/win32-poc/main.c <path-to>/ghostty.lib -luser32 -lgdi32 -limm32 -o ghostty-poc.exe
```

Set `GHOSTTY_POC_NO_IME=1` to detach the IME from the window. With a Chinese IME
active, keys arrive as `VK_PROCESSKEY` and get composed by the IME, because the
PoC has no TSF support.

## Core changes this needed

| Change | File |
| --- | --- |
| Skip `pwd.h` in the `posix_c` import on Windows | `src/build/SharedDeps.zig` |
| Fix misplaced parentheses in the Windows shell argv code (compile error) | `src/termio/Exec.zig` |
| Make `Dmabuf` compile on Windows (no fds there) | `src/renderer/Dmabuf.zig` |
| WGL device and contexts, CPU-only present on Windows | `src/renderer/OpenGL.zig`, `src/renderer/opengl/Device.zig`, `src/renderer/opengl/wgl.zig` |
| Link glad and opengl32/gdi32/user32 into the Windows DLL | `src/build/SharedDeps.zig` |
| `GHOSTTY_PLATFORM_WINDOWS` (HWND) and `ghostty_surface_take_frame` / `ghostty_surface_free_frame` | `include/ghostty.h`, `src/apprt/embedded.zig` |
| `ghostty_init` on Windows reads the WTF-16 command line from the PEB instead of failing | `src/global.zig` |

## Known gaps (not attempted)

- Presentation is a CPU readback plus a GDI blit every frame. That is fine for
  a PoC but wastes bandwidth at 4K. The real fix is a D3D11 backend, or
  WGL_NV_DX_interop into a DXGI swap chain.
- No IME (TSF), clipboard confirmation UI, tabs, splits, or settings.
- The one shared WGL DC is not tested with multiple surfaces.
- Not verified: the Linux/GTK and macOS builds with these changes. A Linux
  cross-build from Windows fails both with and without these changes, because
  dependency tarballs can't be unpacked on Windows. Build on Linux and macOS
  before merging anything.
