# Ghostty for Windows：技术方案与实施计划

目标：在 `windows-poc` 分支 PoC 的基础上，做出一个 UI 和交互对标 macOS 版的完整 Windows 版 Ghostty。范围只到本机可安装使用，不涉及签名、商店和自动更新。

## 1. 现状

PoC（提交 `481c572f4`，见 `example/win32-poc/README.md`）已经证明：

- 完整 libghostty 能以 `x86_64-windows-gnu` 构建成 `ghostty.dll`。
- ConPTY、字体渲染（含 CJK）、键盘输入、resize 都能跑通。
- 渲染走 OpenGL 4.3 + WGL 离屏，每帧 CPU 回读后由宿主 `StretchDIBits` 贴图。
- 嵌入式 apprt 新增了 `GHOSTTY_PLATFORM_WINDOWS` 和 `ghostty_surface_take_frame`。

已知缺口：没有 GPU 直出（4K 下带宽浪费明显）、没有 TSF/IME、没有标签页、分屏和设置，多 surface 共享一个 WGL DC 未验证，Linux/macOS 构建未验证。

macOS 版的结构值得照搬：核心逻辑全在 libghostty，Swift 宿主（约 2.4 万行）负责窗口、标签页、分屏树（`macos/Sources/Features/Splits/SplitTree.swift`）、Quick Terminal、命令面板等全部 UI，二者通过 `include/ghostty.h` 的 C API 和约 90 个 `GHOSTTY_ACTION_*` 回调交互。Windows 版沿用同一分层：**libghostty 不感知 UI，Windows 宿主对标 macOS 宿主**。

## 2. 关键技术决策

### 2.1 宿主 UI 框架：C# + WinUI 3（推荐）

| 方案 | 优点 | 缺点 |
| --- | --- | --- |
| **C# + WinUI 3（Windows App SDK）** | 原生 Fluent 外观：Mica/Acrylic、标题栏内 `TabView`、圆角、暗色模式，最接近 macOS 版的"原生感"；`SwapChainPanel` 直接承载 DXGI 交换链；C# 写 UI 的效率接近 Swift | 需要 .NET SDK 和 Windows App SDK；自定义控件的 IME 要自己接 TSF；TabView 拖出成新窗口要自己实现 |
| C++/WinRT + WinUI 3 | 同上的 UI 能力，无托管运行时 | 开发效率低，编译慢，样板代码多 |
| 纯 Win32（C/C++/Zig） | 完全可控，依赖最少 | 现代控件（标签栏、命令面板、动画、Mica）全部手写，工作量最大，难以对标 macOS |
| GTK4 on Windows（复用 `src/apprt/gtk`） | 复用现有代码最多 | 在 Windows 上观感和输入法体验差，打包依赖重，与"对标 macOS"目标相反 |
| WPF | 成熟 | D3D 内容存在 airspace 问题，外观偏旧 |

选择 WinUI 3 的核心理由：macOS 版的体验来自"核心库 + 平台原生 UI 框架"，WinUI 3 是 Windows 上对应 AppKit/SwiftUI 的那一层。C# 通过 `LibraryImport` 调用 `ghostty.dll` 的 C API，与 Swift 调用方式一一对应，macOS 宿主的代码结构可以逐文件参照移植。

以非打包（unpackaged）+ `WindowsAppSDKSelfContained=true` 方式发布，不依赖 MSIX 和系统安装的 Windows App Runtime。

### 2.2 渲染与呈现：分两步走

1. **短期（M1）：WGL_NV_DX_interop2。** OpenGL 继续渲染，但目标纹理通过 interop 共享给 D3D11，再呈现到 `SwapChainPanel` 的组合交换链（`CreateSwapChainForComposition`）。改动集中在 `src/renderer/opengl/wgl.zig` 和 `OpenGL.zig` 的 `present`，不用重写 shader。保留现有 CPU 回读路径作为 interop 不可用时的回退。
2. **长期（M5）：原生 D3D11 后端。** 按 `GraphicsAPI` 接口（与 `Metal.zig` / `OpenGL.zig` 同级）新增 `src/renderer/D3D11.zig` 和 `src/renderer/d3d11/`，shader 从 `src/renderer/shaders/glsl` 移植为 HLSL；自定义 shader 复用 `shadertoy.zig` 已有的 glslang → SPIR-V → spirv-cross 管线，加一个 HLSL 输出目标。完成后可去掉 WGL 和隐藏窗口，多 surface 问题随之消失。

不直接一步做 D3D11 的原因：D3D11 后端约 3–4 周工作量，会把"能日常用"推迟太久；interop 路径一周内可以拿到 GPU 直出。

M5 已完成：interop 路径和 WGL 已删除，Windows 现在只有 D3D11 后端（见第 5 节 M5）。

C API 需要相应演进：`ghostty_surface_take_frame` 之外，新增让宿主把 `IDXGISwapChain`（或共享纹理句柄）交给 libghostty 的接口，由渲染线程直接 Present，避免每帧回到 UI 线程。

### 2.3 输入

- **键盘**：`WM_KEYDOWN`/`WM_SYSKEYDOWN` 取扫描码（已与 `src/input/keycodes.zig` 的 Windows 列对齐），用 `ToUnicodeEx` 计算 text 和 unshifted codepoint，处理死键和 AltGr（右 Alt = Ctrl+Alt 的歧义要单独判断）。
- **IME**：自定义终端控件实现 TSF（`ITextStoreACP` 或 WinUI 的 `CoreTextEditContext`），对接已有的 `ghostty_surface_preedit` 和 `ghostty_surface_ime_point`。这是 M1 的首个技术验证点（见风险）。回退方案是在顶层 HWND 上子类化处理 `WM_IME_*`（IMM32）。
- **鼠标**：WinUI `PointerPressed/Moved/WheelChanged`，精确触摸板滚动映射到 `ghostty_surface_mouse_scroll` 的 precision 标志。

### 2.4 代码布局

```
windows/                     # 与 macos/ 平级
  Ghostty.sln
  Ghostty/                   # WinUI 3 应用
    App/                     # 入口、AppController（对应 AppDelegate）
    Ghostty/                 # C API 绑定与封装：App、Surface、Config、Input、Action
    Features/
      Terminal/              # 窗口、TerminalController
      Tabs/
      Splits/                # SplitTree 移植
      QuickTerminal/
      CommandPalette/
      ClipboardConfirmation/
      Search/
      Settings/              # 配置错误窗口、打开配置
      About/
    Helpers/
  Ghostty.Tests/             # SplitTree、配置映射等纯逻辑单测
  scripts/
    build.ps1                # zig build → 拷贝 ghostty.dll → dotnet publish
    install.ps1              # 安装到 %LOCALAPPDATA%\Programs\Ghostty，建开始菜单快捷方式
```

`example/win32-poc` 保留作为最小回归样例。

## 3. 功能对标矩阵

| macOS 功能 | Windows 实现 | 里程碑 |
| --- | --- | --- |
| 终端 surface（Metal） | `SwapChainPanel` + interop，后续 D3D11 | M1 / M5 |
| 键盘、鼠标、IME | `ToUnicodeEx` + TSF | M1 |
| 剪贴板与粘贴确认（ClipboardConfirmation） | Win32 剪贴板 + `ContentDialog` | M1 |
| 配置加载、热重载、配置错误窗口 | `ghostty_config_*`；`FileSystemWatcher` 可选 | M1 |
| 子进程退出提示条、标题、响铃 | InfoBar；`FlashWindowEx` | M1 |
| 多 DPI、暗色模式跟随 | Per-Monitor V2、`WM_DPICHANGED`；`UISettings.ColorValuesChanged` → `ghostty_app_set_color_scheme` | M1 |
| 原生标签页 / 标题栏标签 | 标题栏内 `TabView`（`ExtendsContentIntoTitleBar`） | M2 |
| 标签重命名、标签颜色、拖拽排序、拖出成新窗口 | TabView 事件 + 自定义拖放 | M2 |
| 关闭撤销（ExpiringUndoManager） | 同等实现 | M2 |
| 窗口状态恢复（TerminalRestorable） | 退出时序列化窗口/标签/分屏布局到 `%LOCALAPPDATA%` | M2 |
| 分屏（SplitTree）、拖动分隔条、缩放、均分、拖放分屏 | 移植 `SplitTree.swift` | M3 |
| Quick Terminal（下拉终端） | 无边框置顶窗口 + 滑入动画，按屏幕边缘定位 | M4 |
| 全局快捷键（Global Keybinds） | `RegisterHotKey`；需要更复杂组合时用低级键盘钩子 | M4 |
| 命令面板 | `AutoSuggestBox` 风格浮层，数据来自 `ghostty_config_trigger` 等 | M4 |
| 搜索（start_search 等 action） | 浮层搜索框 | M4 |
| 链接悬停提示（URLHoverBanner） | 底部浮层 | M4 |
| 进度条（OSC 9;4） | surface 顶部进度条 + `ITaskbarList3` 任务栏进度 | M4 |
| 桌面通知 | Toast（快捷方式上设置 AUMID 即可在非打包应用中使用） | M4 |
| 背景透明与模糊 | `DesktopAcrylicController` / Mica，`ghostty_set_window_background_blur` | M4 |
| 全屏、隐藏装饰、最大化 | `AppWindow.SetPresenter`、`OverlappedPresenter` | M4 |
| About、Settings（打开配置文件） | 简单窗口；Settings 按 macOS 现状只做"打开配置" | M4 |
| Inspector（imgui） | imgui 的 D3D11 或 OpenGL3 后端，新增 `ghostty_inspector_d3d11_*` | M4 |
| Services（Finder "New Ghostty Tab Here"） | 资源管理器右键"在 Ghostty 中打开"（HKCU 注册） | M4 |
| Dock 菜单 | 任务栏跳转列表（新窗口、新标签） | M4 |
| AppleScript、App Intents | 不做（可后续用 IPC/CLI 替代） | — |
| Sparkle 自动更新 | 不做（不考虑分发） | — |
| Secure Input | Windows 无对应机制，不做 | — |
| 自定义 Dock 图标 | 不做 | — |

## 4. libghostty 核心侧需要的改动

尽量少改核心，并保持 Linux/macOS 构建不受影响：

1. **默认 shell**：`src/termio/Exec.zig` 目前固定 `cmd.exe`，改为依次探测 `pwsh.exe`、`powershell.exe`、`cmd.exe`。
2. **PowerShell shell integration**：`src/shell-integration` 目前没有 pwsh，新增脚本实现 OSC 133（提示符标记，支撑跳转提示符、命令完成通知）和 OSC 7（工作目录，支撑新标签继承目录）。
3. **子进程生命周期**：用 Job Object 绑定子进程树，窗口关闭时不留孤儿进程；补齐 `ghostty_surface_foreground_pid`、`needs_confirm_quit` 在 Windows 上的语义。
4. **字体**：确认 `font/discovery.zig` 的 Windows 目录扫描对 CJK 和 emoji 的回退效果；必要时加 DirectWrite 回退查询（`IDWriteFontFallback::MapCharacters`）。Segoe UI Emoji 是 COLR 彩色字体，需要验证 FreeType 路径下的显示。
5. **渲染**：interop 呈现路径（M1）、D3D11 后端（M5）、多 surface 下 WGL 上下文管理（M1 必须修，否则多标签不可用）。
6. **C API**：交换链/共享纹理呈现接口、Windows inspector 接口。
7. **默认快捷键**：非 Darwin 平台已用 `ctrl+shift` 系列，Windows 沿用，单独检查与系统快捷键冲突（如 `ctrl+shift+esc`）。

每项核心改动都需要在 Linux 和 macOS 上各构建并跑一次相关测试再合并。

## 5. 实施计划

工期按一名开发者配合 AI 估算，仅供排期参考。

### M0 工具链与工程骨架（约 1 周）

- 安装 .NET 8 SDK、Windows App SDK 模板；固定 zig 版本并加入 PATH（当前 shell 里找不到 `zig`）。
- 建 `windows/` 工程，`build.ps1` 串起 zig 构建 DLL 与 dotnet 构建。
- 从 `ghostty.h` 生成或手写 C# 绑定（`Ghostty/Native.cs`），封装 `GhosttyApp`、`GhosttySurface`、`GhosttyConfig`。
- 在 Linux、macOS 上验证 PoC 的核心改动不破坏构建。

**完成标准**：WinUI 窗口里能用 CPU 帧路径显示一个可交互的终端。

**M0 实际结果**：除 Linux/macOS 构建验证外已完成，详见 `windows/README.md`。

- 工具链：zig 0.17 位于 `D:\dev\tools`，.NET SDK 10.0.405 装到 `D:\dev\tools\dotnet`，Windows App SDK 1.8，不需要 Visual Studio 或 Windows SDK。
- 修了一个核心 bug：Windows 上 IO 线程退出时，把 Win32 HANDLE 交给了 CRT 的 `write()` / `close()`，UCRT 直接 fail-fast（0xC0000409），关窗口必崩。改为 `WriteFile` / `CloseHandle`，涉及 `src/termio/Exec.zig`、`src/os/pipe.zig`、`src/os/windows.zig`。
- 宿主侧需要处理的点：DLL 命名为 `libghostty.dll`；主线程栈改为 16 MiB；vk=0xFF/VK_PACKET 键不能标记为 handled；启动时清除继承来的"忽略 Ctrl+C"标志。
- 尚未完成：在 Linux 和 macOS 上验证核心改动的构建，这一项移到 M1 开头。

### M1 单窗口达到日常可用（约 3 周）

- 首周做两个技术验证：TSF/IME 方案、interop GPU 直出。
- 完成 2.3 节的全部输入处理、剪贴板与确认、DPI、光标形状、链接打开、响铃、标题、子进程退出提示。
- 配置加载/重载与配置错误窗口；默认 shell 探测；Job Object；多 surface WGL 修复。

**完成标准**：用它替代 Windows Terminal 日常工作一天，中文输入、vim、tmux over ssh 无明显问题；4K 下滚动不掉帧。

**M1 状态：已完成**（除 Linux/macOS 构建验证外）。

- 已完成并在本机实测：默认 shell 探测（pwsh → powershell → `%COMSPEC%`）；Job Object 关闭时清理整个子进程树；配置错误窗口与实时重载；粘贴/OSC 52 确认对话框（默认按钮为取消）；关闭确认；光标形状与鼠标隐藏；链接悬停显示 URL；响铃（任务栏闪烁、标题 🔔、提示音）；子进程退出提示条；跟随系统浅色/深色；多窗口；每个渲染上下文各用一个 WGL DC。
- GPU 直接显示：OpenGL 渲染后经 `WGL_NV_DX_interop2` 交给 DXGI 交换链，挂在 `SwapChainPanel` 上；interop 不可用时回退 CPU 路径（`GHOSTTY_WIN_CPU_PRESENT=1` 可强制）。最大化窗口大量输出时约 50 fps（CPU 路径约 13 fps）。
- 输入法：基于 TSF（`CoreTextEditContext`）。微软拼音实测通过，组字拼音显示在终端光标处、候选窗跟随光标、空格上屏、Esc 取消；搜狗拼音同样可用，但它把拼音留在自己的候选窗里，不交给应用显示，这是该输入法的设计。
- 鼠标：选择、点击、滚轮；触摸板/平滑滚动按像素精确滚动。
- 测试中修复：Release 构建（Windows 必须保留 unwind tables）；渲染唤醒被按值复制导致大量输出时只有 1.7 fps；SendInput 注入的带 Shift 字符变成数字；GPU 路径下鼠标事件无命中目标；surface 目标的 `new_window` 打不开新窗口；高 DPI 下窗口尺寸按物理像素算错。
- **决定：日文、韩文输入法放到项目最后统一验证**（本机只装了中文输入法，届时需要安装对应语言）。
- 待验证：核心改动在 Linux/macOS 上的构建与功能（已推到 fork，待在两台机器上验证）。
- 待观察：曾有一次在锁屏/解锁前后点击关闭确认后，UI 线程卡在 `ghostty_surface_set_focus`，之后 6 次实测未复现。

### M2 标签页与多窗口（约 2 周）

标题栏 TabView、新建/关闭/移动/跳转标签、重命名、颜色、拖拽排序和拖出、多窗口、撤销关闭、退出确认、窗口状态恢复。

**M2 状态：功能已完成**（标题栏外观细节、后台标签停渲染的效果待日用中观察）。

- 本机实测通过：标题栏 TabView（`window-show-tab-bar` 的 auto/always）；新建标签（继承工作目录，`window-new-tab-position` 的 current/end）；Alt+数字、Ctrl+Tab 跳转（goto_tab 含 last 与循环）；Ctrl+Shift+PageUp/PageDown 移动标签（到边界停住）；goto_window；关闭确认与 `window-close-tab-focus`；右键菜单（关闭/关闭其他/关闭右侧、移到新窗口、改标题、标签颜色，颜色以圆点显示）；改标签标题；关闭标签/窗口可撤销（`undo-timeout`，期间终端保持运行）；退出确认并保存窗口布局，下次启动恢复（`window-save-state`）。
- 拖拽：标签栏内拖动排序；拖到其他 Ghostty 窗口的标签栏上并入该窗口；拖到别处成为新窗口。TabView 自带的 tear-out（`CanTearOutTabs`）在这个非打包应用里不会启动拖拽，所以改用 `TabDroppedOutside` 自己处理。
- 测试中修复：右键菜单要在 RightTapped 里现建现开（标题栏区域没有 ContextRequested；空菜单打不开；菜单绑定首次打开的窗口，标签换窗口后复用会崩溃）；Alt+F4 等关闭窗口现在也会进撤销栈。
- 未做：后台标签停渲染（occlusion）已接上，但没有量化验证。
- 实测发现：本机 Ctrl+Shift+W 被其他程序注册为全局热键，Ghostty 收不到；Ctrl+Shift+Z 被搜狗输入法占用（符号大全）。
- 默认快捷键下 undo 在非 macOS 平台没有绑定，需要用户自行配置（例如 `keybind = ctrl+shift+z=undo` 会与搜狗冲突）。

### M3 分屏（约 1.5 周）

移植 SplitTree 与对应单测，分隔条拖拽、方向导航、缩放、均分、拖放分屏。

**M3 状态：已完成。**

- SplitTree 已移植为 C#（`Features/Splits/SplitTree*.cs`，不依赖 UI），单测在 `windows/Ghostty.Tests`（xUnit，22 项，`dotnet test`）。
- 本机实测通过：new_split（右、下，嵌套）；Ctrl+Alt+方向键 goto_split；未聚焦分屏变暗（`unfocused-split-opacity`/`unfocused-split-fill`）；Ctrl+Shift+Enter 缩放与还原，`split-preserve-zoom = navigation` 时缩放跟随导航；拖动分隔条调整大小，双击分隔条均分；resize_split、equalize_splits；`split-divider-color`；close_surface 关闭分屏（有运行进程时确认，可撤销，撤销后终端仍在运行）；shell 退出时直接关闭该分屏；`focus-follows-mouse`。
- 拖放分屏：拖动分屏顶部中间的把手（`drag-handle`），放到任意 Ghostty 窗口的分屏上，按离指针最近的一侧分出新分屏；同一标签内可撤销；源标签空了会关闭，源窗口空了也关闭。用指针捕获按屏幕位置找目标，不依赖 XAML 拖放。
- 窗口状态保存分屏布局（版本 2，含每个分屏的工作目录和聚焦分屏），版本 1 文件仍可读。
- 测试中修复：分隔条双击被拖动的按下事件吃掉，改为在按下时自己判断双击；恢复布局时首个分屏被重复插入导致崩溃；单分屏标签不显示把手。
- 实测发现：本机 Ctrl+Shift+E（默认 new_split:down）收不到按键，W 和 E 键在 Ctrl+Shift 下都被系统里其他程序拦截。

### M4 macOS 特色功能（约 3 周）

Quick Terminal + 全局快捷键、命令面板、搜索、链接悬停、进度条与任务栏进度、Toast 通知、透明与 Mica/Acrylic、全屏与装饰切换、About、打开配置、Inspector、资源管理器右键菜单、跳转列表。

**M4 状态：除 Inspector 外已完成。**

- 本机实测通过：全屏（Ctrl+Enter）、隐藏窗口装饰、最大化；`background-opacity` + `background-blur`（亚克力），全屏下仍透明（与 Linux 一致）；toggle_background_opacity；搜索浮层（右上角，计数、上下一个、Esc）；命令面板（Ctrl+Shift+P，命令带快捷键、按词过滤、运行命令、"Focus:" 跳到任意终端，另有 About 和资源管理器菜单开关）；OSC 9;4 进度条（分屏顶部细线）与任务栏按钮进度（含错误状态）；OSC 9 桌面通知（Windows App SDK Toast，正在看该终端时不弹）。
- Quick Terminal：`global:` 快捷键（低级键盘钩子 → `ghostty_app_key`）在其他程序前台时唤出，按 position/size/screen 停靠、滑入滑出、获得焦点可输入，再按一次收起；`quick-terminal-autohide = true` 时点别处自动收起（非 macOS 默认关，与核心一致）；隐藏期间终端保留。
- About 窗口（版本链接到 release notes 或 commit、构建模式、文档和 GitHub 链接）；应用图标（`Assets/Ghostty.ico`）。
- 单实例：第二次启动把参数转给正在运行的进程（`AppInstance` 重定向）后退出；支持 `--new-window`、`--new-tab`、`--working-directory=`。
- 任务栏跳转列表：New Window、New Tab（对应 macOS Dock 菜单）。
- 资源管理器右键"Open in Ghostty"（文件夹和文件夹空白处，HKCU，无需管理员），从命令面板安装/移除，默认不安装。
- 待用户验证：点击 Toast 回到对应终端、`notify-on-command-finish`——本机开着"请勿打扰"，Toast 只进通知中心，无法点击测试。
- **Inspector 推迟到 M5**：核心已在 Windows 上编译 imgui 的 OpenGL3 后端，但嵌入式 API 只有 Metal 入口。做法是新增 `ghostty_inspector_opengl_*`（或 D3D11）导出，宿主为 inspector 建一个渲染目标并走与终端相同的 DXGI 呈现。M5 会把终端换成 D3D11，所以 Inspector 直接按 D3D11 做（imgui 自带 `imgui_impl_dx11`），避免做两遍。
- 实测发现：Ctrl+Shift+F（默认 start_search）收不到，与 Ctrl+Shift+W/E 一样被本机其他程序拦截。

### M5 原生 D3D11 渲染后端（约 3–4 周，M1 之后可并行）

D3D11 `GraphicsAPI` 实现、HLSL shader、自定义 shader 的 HLSL 输出、移除 WGL。按 interop 路径的截图做像素对比回归。

**M5 状态：已完成。**

- **后端**：`src/renderer/D3D11.zig` + `src/renderer/d3d11/`（Device、Pipeline、RenderPass、buffer、Texture、Sampler、Target、Frame、shaders），通过 COM vtable 槽位调用；内置 shader 是 `src/renderer/shaders/hlsl/`，运行时用 `D3DCompile` 编译。每个 surface 有自己的 `ID3D11Device` 和立即上下文（立即上下文不能跨线程共用）。
- **呈现**：DXGI composition 交换链，由渲染线程直接 Present，宿主用 `ISwapChainPanelNative` 挂到 `SwapChainPanel`；`GHOSTTY_WIN_CPU_PRESENT=1` 或交换链创建失败时走 CPU 回读。
- **自定义 shader**：`shadertoy.zig` 加 HLSL 输出目标（SPIR-V → spirv-cross，shader model 5.0）；`pkg/spirv-cross` 打开 `SPIRV_CROSS_C_API_HLSL` 并编译 `spirv_hlsl.cpp`。
- **像素对比**（150% 缩放，固定配置和内容脚本，对比 WGL interop 的截图，终端区域 1,185,448 像素；脚本在 `%TEMP%\gsz`，未入库）：
  - 属性、16 色、256 色、真彩色、彩色下划线：1 个像素差 1 个色阶。
  - CJK、制表符、粗体/斜体、URL：0 差异。
  - 背景图片：0 差异。
  - CPU 呈现路径：1 个像素差 1 个色阶。
  - 分屏（两个 surface 同时渲染）：2 个像素差 1 个色阶。
  - 半透明背景：不透明色块的取样点一致；其余差异与 interop 自身两次运行之间的差异同量级（背后透出的桌面每次不同）。
  - 自定义 shader：画面结构一致；D3D11 下 `fragCoord` 是 +Y 向下（与 macOS 一致），OpenGL 是 +Y 向上，带扫描线的图案因此整体差一行。
  - kitty 图片协议：两个后端都没画出来，APC 在这条路径上被丢弃，原因未查明，未覆盖。
- **Inspector**（M4 推迟项）：新增 `ghostty_inspector_d3d11_init` / `ghostty_inspector_d3d11_shutdown` 导出；imgui 用 `imgui_impl_dx11`（`pkg/dcimgui` 加 `backend-dx11`），核心在渲染线程把 Inspector 画在每帧之上，宿主只管开关、尺寸、焦点、缩放和输入转发。本机实测：开关、点击切换标签页、关闭后回到终端。打开期间渲染器按显示器刷新率持续重绘（核心 Inspector 每帧唤醒渲染线程），这是核心的既有行为。D3D11 下鼠标按下和抬起若落在两帧之间 imgui 会看不到，所以按键事件先暂存，在下一帧按"悬停 → 按下 → 抬起"几个 pass 回放。
- **线程安全**：Inspector 打开时宿主线程调用输入回调，渲染线程同时在画 UI，imgui 上下文由一把锁保护。imgui 的设备对象（着色器、字体纹理、状态对象）只在持有渲染上下文锁时创建和销毁；渲染线程从 `drawFrameStart` 到 `drawFrameEnd` 持有这把锁，所以宿主线程的创建/销毁会等一帧画完。
- **移除 WGL**：删除 `src/renderer/opengl/wgl.zig`、`dxinterop.zig`，`OpenGL.zig` 和 `opengl/Device.zig` 去掉 Windows 分支；`-Drenderer=opengl` 在 Windows 上直接报错。Linux/GTK 的 OpenGL 路径未动。
- **调试中修掉的问题**（同一类：D3D11 创建失败时返回 `S_FALSE` 而不是错误码，原来的成功判定 `hr >= 0` 把它当成功）：
  - `CreateInputLayout` 和存储缓冲的 `CreateShaderResourceView` 多传了一个参数，返回空对象：输入布局为空时顶点属性全为 0，文字画不出来。
  - 顶点缓冲多列表写入时逐个 `Map`，每次都丢弃原内容，只剩最后一个列表。
  - 现在所有创建调用都要求 `S_OK` 且输出非空。
- **环境变量**：`GHOSTTY_WIN_D3D_DEBUG=1` 打开 D3D11 调试层并把校验信息打到日志（需要系统安装"图形工具"可选功能；本机没有，已验证未安装时会告警并继续）。
- **待用户验证**：Linux 和 macOS 上构建并跑测试（本机交叉编译 Linux 时依赖包下载返回 400，没能构建）。
- **最终构建复测**（250% 缩放，终端区域 3,372,032 像素，对比同一套 WGL 参考构建）：属性/颜色、CJK/文字、背景图片、CPU 呈现路径均 0 差异；半透明背景 2 个像素差 1 个色阶；分屏 44,746 个像素差不超过 3 个色阶（右侧分屏需要等它出完首帧再截图）；Inspector 开关、点击切换标签页、关闭后回到终端均正常，日志无错误。

### M6 shell 集成与打磨（约 1.5 周）

PowerShell integration（完成）、cmd 下的 clink 兼容检查（完成）、WSL 启动配置示例、性能剖析（输入延迟、大量输出吞吐）、`install.ps1`/卸载脚本。

**M6 状态：进行中。**

- **PowerShell shell integration**（已实现并提交，`PSConsoleHostReadLine` 版脚本在 5.1 和 7 上应用内实测通过）：
  - `src/shell-integration/powershell/ghostty.ps1` 通过 `pwsh|powershell -NoExit -EncodedCommand <base64>` 内联注入。选内联而不是文件，是因为 Windows 上可执行文件旁边没有 resources 目录，而且用户的执行策略会拦截 `.ps1` 文件。
  - 脚本包装用户的 `prompt`（发 OSC 133 `A/B/D` 和 OSC 7 工作目录）和 `PSConsoleHostReadLine`（PSReadLine 读取每行命令的函数，返回时发 `C`）；用户原有的 `prompt` 和 Enter 绑定照常生效，命令输出和 `$Error` 不受影响。曾试过替换 Enter 绑定来发 `C`：PSReadLine 2.4.5（PowerShell 7）的 `Get-PSReadLineKeyHandler` 不再返回自定义处理函数的脚本块，无法调用用户原来的 Enter 绑定，所以改为包装 `PSConsoleHostReadLine`，两个 PSReadLine 版本都适用。PSReadLine 的历史回调、`CommandValidationHandler`（只在 `ValidateAndAcceptLine` 里调用）和 `$PS0`（5.1 上不触发）也都试过，不适合。
  - 核心：`shell_integration.zig` 新增 `powershell`，`setup` 的 resources 目录改为可选；`-Drenderer` 无关，`shell-integration = powershell` 可强制指定。带 `-Command`/`-File` 等参数的命令不注入。
  - OSC 7：去掉核心里 Windows 的"未实现"限制，URI 路径 `/C:/Users/me` 转成原生路径 `C:\Users\me`（`CreateProcessW` 不接受前者）。宿主不用改。
  - 验证：
    - 单测：shell integration 115 项、OSC 7 相关 80 项、powershell 80 项、detectShell 77 项通过（跳过的都是非 Windows 平台的用例）。
    - ConPTY 探针在真实控制台里跑核心实际拼出的命令行，逐字节核对：4 条命令 4 个 `C`、3 个 `D`，失败命令报 `D;3`，`cd` 后上报新目录，空行和多行输入不多发 `C`。
    - 应用内（`PSConsoleHostReadLine` 版脚本，Windows PowerShell 5.1 + PSReadLine 2.0.0 和 PowerShell 7.7.1 + PSReadLine 2.4.5 各跑一遍）：`cd C:\Windows` 后核心记录 `terminal pwd: C:\Windows`，标题随之更新；每条命令都有 `command took …` 和 `command_finished`；新建标签页和向右分屏都在 `C:\Windows` 启动。日志无错误和警告。
  - PowerShell 7：用 `winget install Microsoft.PowerShell --scope user` 装 7.7.1（MSIX，`pwsh.exe` 是 WindowsApps 下的 0 字节应用执行别名）。发现 `src/os/path.zig` 的 `expand` 用 `openFile` 探测候选文件，对别名返回 `error.Unexpected`，导致核心选不到 `pwsh.exe`；Windows 上改用 `GetFileAttributesW` 探测（跟随重解析点，并排除目录）。
  - ConPTY 探针验证了 PowerShell 7.7.1（PSReadLine 2.4.5）和 5.1（2.0.0）：带自定义 Enter 绑定的 profile 下两者都是 4 条命令 4 个 `C`、3 个 `D`，失败命令 `D;3`，`cd` 后上报新目录，Ctrl+C 取消输入不误发 `C`，用户的 Enter 绑定照常触发。应用启动日志确认选了 `pwsh.exe` 并注入集成、收到 OSC 7。
  - 测试手段：搜狗输入法会把注入的 ASCII 变成汉字，Unicode SendInput 到不了宿主，所以用剪贴板加 `ctrl+shift+v` 粘贴命令（`%TEMP%\gsz\paste.ps1`）。
- **cmd 下的 clink**（clink 1.9.38 便携版，`command = cmd.exe /k <clink>\clink.bat inject --quiet`）：
  - 默认设置下补全、历史、提示符都正常。`terminal.shell_integration` 默认是 `auto`，只在识别出 Windows Terminal 时发集成序列；Ghostty 的 ConPTY 被识别为普通控制台，所以不发。cmd 本身没有自动注入，日志只有一条 "shell could not be detected" 警告，符合预期。
  - 设 `terminal.shell_integration = on` 后 clink 发 OSC 133 `A/B/C/D` 和 OSC 9;9（ConEmu 的工作目录序列，值是 `C:\Windows` 这样的原生路径）。核心原来把 OSC 9;9 的值当 URI 解析，报 "OSC 7 scheme must be file or kitty-shell-cwd, got: C" 并丢弃。改为 Windows 上先接受原生盘符绝对路径（`C:\x`、`C:/x`，可带引号），再走 URI 解析（`stream_handler.zig` 的 `windowsDrivePath`，有单测）。
  - 应用内实测：`cd C:\Windows` 后核心记录 `terminal pwd: C:\Windows`，每条命令有 `command took …`，日志无警告。未验证：clink 下新建分屏继承目录（测试脚本发的快捷键没生效，窗口失焦，未查明原因）。
  - 用户要在 Ghostty 里得到 clink 的集成，需要自己设 `clink set terminal.shell_integration on`。
- 其余未开始：WSL 启动配置示例、性能剖析、`install.ps1`/卸载脚本。

合计约 15–17 周；M5 与 M2–M4 并行时约 12 周。

## 6. 测试与验证

- **Zig**：每项核心改动配单测，用 `zig build test -Dtest-filter=...` 定向运行。
- **C#**：SplitTree、配置值映射、快捷键解析等纯逻辑放 `Ghostty.Tests`（xUnit）。
- **渲染回归**：固定配置与输入序列，截图做像素对比。M5 期间对比的是 interop 与 D3D11 两条路径；interop 已删除，之后的回归以 D3D11 的截图为准。
- **手工验收清单**：每个里程碑一份，覆盖中文/日文 IME、多显示器不同 DPI、暗色模式切换、vim/htop/tmux、ssh、WSL。
- **跨平台**：核心改动在 Linux 和 macOS 上构建并运行测试。

## 7. 风险

| 风险 | 影响 | 应对 |
| --- | --- | --- |
| WinUI 3 自定义控件的 TSF 支持不完整 | 中文输入体验差，阻塞日用 | M1 首周验证；回退到顶层 HWND 上的 IMM32 |
| WGL_NV_DX_interop 在部分驱动上不稳定 | 黑屏或崩溃 | 启动时探测失败即回退 CPU 路径；M5 用 D3D11 根治 |
| 标签拖出成新窗口在 WinUI 3 中需大量自定义 | M2 延期 | 先做菜单"移到新窗口"（已有 `move_tab_to_new_window` action），拖出放最后 |
| 字体回退与彩色 emoji 显示不正确 | 显示缺字或单色 emoji | M1 内评估，必要时加 DirectWrite 回退 |
| 与上游 main 分叉越来越大 | 合并成本上升 | 核心改动保持小而独立，每个里程碑 rebase 一次 |
| Windows 上 Ghostty 核心路径少有人跑 | 隐藏的崩溃和行为差异 | 开启 Debug 构建的安全检查日用一段时间，崩溃集中记录 |

## 8. 待确认

1. 宿主 UI 框架是否采用 C# + WinUI 3。
2. 最低系统版本：建议 Windows 10 22H2 起；只支持 Windows 11 可直接用 Mica 和圆角，少写回退代码。
3. 键位风格：沿用 Linux 风格的 `ctrl+shift+*`，还是提供一套类 macOS 的映射（例如用 `ctrl` 对应 `cmd`）。
