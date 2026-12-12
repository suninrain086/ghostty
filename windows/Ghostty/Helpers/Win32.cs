using System.Runtime.InteropServices;

namespace Ghostty.Helpers;

/// Win32 calls the WinUI layer does not cover.
internal static unsafe partial class Win32
{
    public const int VK_SHIFT = 0x10;
    public const int VK_CONTROL = 0x11;
    public const int VK_MENU = 0x12;
    public const int VK_CAPITAL = 0x14;
    public const int VK_LWIN = 0x5B;
    public const int VK_RWIN = 0x5C;
    public const int VK_NUMLOCK = 0x90;
    public const int VK_RSHIFT = 0xA1;
    public const int VK_RCONTROL = 0xA3;
    public const int VK_RMENU = 0xA5;
    public const int VK_PROCESSKEY = 0xE5;
    public const int VK_PACKET = 0xE7;

    public const uint MAPVK_VK_TO_CHAR = 2;
    public const uint MAPVK_VK_TO_VSC_EX = 4;

    /// With a null handler, add=false clears the process's "ignore Ctrl+C"
    /// flag, which children inherit.
    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool SetConsoleCtrlHandler(nint handler, [MarshalAs(UnmanagedType.Bool)] bool add);

    [LibraryImport("user32.dll")]
    public static partial short GetKeyState(int vk);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool GetKeyboardState(byte* state);

    [LibraryImport("user32.dll", EntryPoint = "MapVirtualKeyW")]
    public static partial uint MapVirtualKey(uint code, uint mapType);

    [LibraryImport("user32.dll")]
    public static partial nint GetKeyboardLayout(uint threadId);

    [LibraryImport("user32.dll")]
    public static partial int ToUnicodeEx(uint vk, uint scanCode, byte* keyState, char* buf, int bufLen, uint flags, nint hkl);

    public static bool IsDown(int vk) => (GetKeyState(vk) & 0x8000) != 0;

    public static bool IsToggled(int vk) => (GetKeyState(vk) & 1) != 0;
}
