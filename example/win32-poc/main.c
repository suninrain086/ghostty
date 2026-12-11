// Minimal Win32 host for libghostty (proof of concept).
//
// One window, one surface. libghostty renders offscreen with OpenGL (WGL)
// and hands us CPU frames, which we blit with StretchDIBits. Keyboard
// input is sent as scancodes (with 0xe0 for extended keys), which is what
// Ghostty's keycode table uses for Windows; text comes from WM_CHAR.
//
// Not covered on purpose: IME, clipboard confirmation UI, tabs, splits.

#define WIN32_LEAN_AND_MEAN
#ifndef UNICODE
#define UNICODE
#endif
#include <windows.h>
#include <windowsx.h>
#include <imm.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>

#include "ghostty.h"

#define WM_GHOSTTY_WAKEUP (WM_APP + 1)

static HWND g_hwnd;
static ghostty_app_t g_app;
static ghostty_surface_t g_surface;
static double g_scale = 1.0;
static FILE* g_log;

static void logf(const char* fmt, ...) {
  if (!g_log) return;
  va_list ap;
  va_start(ap, fmt);
  vfprintf(g_log, fmt, ap);
  va_end(ap);
  fputc('\n', g_log);
  fflush(g_log);
}

//-------------------------------------------------------------------
// Runtime callbacks

static void on_wakeup(void* ud) {
  (void)ud;
  // Called from any thread; hop to the UI thread to tick.
  PostMessageW(g_hwnd, WM_GHOSTTY_WAKEUP, 0, 0);
}

static bool on_action(ghostty_app_t app, ghostty_target_s target, ghostty_action_s action) {
  (void)app;
  (void)target;
  switch (action.tag) {
    case GHOSTTY_ACTION_RENDER:
      InvalidateRect(g_hwnd, NULL, FALSE);
      return true;
    case GHOSTTY_ACTION_SET_TITLE: {
      const char* t = action.action.set_title.title;
      wchar_t wt[512];
      MultiByteToWideChar(CP_UTF8, 0, t, -1, wt, 512);
      SetWindowTextW(g_hwnd, wt);
      return true;
    }
    case GHOSTTY_ACTION_QUIT:
    case GHOSTTY_ACTION_CLOSE_WINDOW:
      PostMessageW(g_hwnd, WM_CLOSE, 0, 0);
      return true;
    default:
      return false;
  }
}

static char* clipboard_get_utf8(void) {
  if (!OpenClipboard(g_hwnd)) return NULL;
  char* out = NULL;
  HANDLE h = GetClipboardData(CF_UNICODETEXT);
  if (h) {
    const wchar_t* w = (const wchar_t*)GlobalLock(h);
    if (w) {
      int n = WideCharToMultiByte(CP_UTF8, 0, w, -1, NULL, 0, NULL, NULL);
      out = (char*)malloc(n);
      WideCharToMultiByte(CP_UTF8, 0, w, -1, out, n, NULL, NULL);
      GlobalUnlock(h);
    }
  }
  CloseClipboard();
  return out;
}

static ghostty_clipboard_read_result_e on_read_clipboard(
    void* ud, ghostty_clipboard_e loc, void* state,
    const char* const* mimes, size_t mimes_len, bool list) {
  (void)ud;
  (void)mimes;
  (void)mimes_len;
  (void)list;
  if (loc != GHOSTTY_CLIPBOARD_STANDARD) return GHOSTTY_CLIPBOARD_READ_UNSUPPORTED;
  char* text = clipboard_get_utf8();
  ghostty_clipboard_content_s content = {"text/plain", text ? text : "", text ? strlen(text) : 0};
  ghostty_clipboard_complete_s complete = {0};
  complete.contents = &content;
  complete.contents_len = 1;
  complete.confirmed = false;
  ghostty_surface_complete_clipboard_request(g_surface, &complete, state);
  free(text);
  return GHOSTTY_CLIPBOARD_READ_STARTED;
}

static void on_confirm_read_clipboard(void* ud, const ghostty_clipboard_confirm_s* c,
                                      void* state, ghostty_clipboard_request_e req) {
  (void)ud;
  (void)c;
  (void)req;
  // PoC: no confirmation UI, deny unsafe pastes.
  ghostty_surface_deny_clipboard_request(g_surface, state);
}

static void on_write_clipboard(void* ud, ghostty_clipboard_e loc,
                               const ghostty_clipboard_content_s* contents,
                               size_t len, bool confirm) {
  (void)ud;
  (void)confirm;
  if (loc != GHOSTTY_CLIPBOARD_STANDARD || len == 0) return;
  for (size_t i = 0; i < len; i++) {
    if (strcmp(contents[i].mime, "text/plain") != 0) continue;
    int n = MultiByteToWideChar(CP_UTF8, 0, contents[i].data, (int)contents[i].len, NULL, 0);
    HGLOBAL h = GlobalAlloc(GMEM_MOVEABLE, (n + 1) * sizeof(wchar_t));
    wchar_t* w = (wchar_t*)GlobalLock(h);
    MultiByteToWideChar(CP_UTF8, 0, contents[i].data, (int)contents[i].len, w, n);
    w[n] = 0;
    GlobalUnlock(h);
    if (OpenClipboard(g_hwnd)) {
      EmptyClipboard();
      SetClipboardData(CF_UNICODETEXT, h);
      CloseClipboard();
    }
    return;
  }
}

static void on_close_surface(void* ud, bool process_alive) {
  (void)ud;
  (void)process_alive;
  PostMessageW(g_hwnd, WM_CLOSE, 0, 0);
}

//-------------------------------------------------------------------
// Input

static ghostty_input_mods_e current_mods(void) {
  int m = GHOSTTY_MODS_NONE;
  if (GetKeyState(VK_SHIFT) & 0x8000) m |= GHOSTTY_MODS_SHIFT;
  if (GetKeyState(VK_CONTROL) & 0x8000) m |= GHOSTTY_MODS_CTRL;
  if (GetKeyState(VK_MENU) & 0x8000) m |= GHOSTTY_MODS_ALT;
  if ((GetKeyState(VK_LWIN) | GetKeyState(VK_RWIN)) & 0x8000) m |= GHOSTTY_MODS_SUPER;
  if (GetKeyState(VK_CAPITAL) & 1) m |= GHOSTTY_MODS_CAPS;
  if (GetKeyState(VK_NUMLOCK) & 1) m |= GHOSTTY_MODS_NUM;
  return (ghostty_input_mods_e)m;
}

// True when the last WM_KEYDOWN already carried its text, so the
// WM_CHAR that follows must not send it again.
static bool g_key_had_text;

static uint32_t scancode_of(WPARAM vk, LPARAM lp) {
  uint32_t sc = (lp >> 16) & 0xff;
  if (lp & (1 << 24)) sc |= 0xe000;
  // Injected input (SendInput without KEYEVENTF_SCANCODE) has no
  // scancode; derive one from the virtual key.
  if (sc == 0) {
    UINT v = MapVirtualKeyW((UINT)vk, MAPVK_VK_TO_VSC_EX);
    sc = (v & 0xff) | ((v & 0xff00) ? 0xe000 : 0);
  }
  return sc;
}

// Text produced by the pending WM_CHAR for the current WM_KEYDOWN.
static uint32_t peek_char_for_key(void) {
  MSG m;
  if (PeekMessageW(&m, g_hwnd, WM_CHAR, WM_CHAR, PM_NOREMOVE)) return (uint32_t)m.wParam;
  return 0;
}

static void send_key(ghostty_input_action_e action, WPARAM vk, LPARAM lp) {
  if (action != GHOSTTY_ACTION_RELEASE) g_key_had_text = false;
  ghostty_input_key_s ev = {0};
  ev.action = action;
  ev.mods = current_mods();
  ev.consumed_mods = GHOSTTY_MODS_NONE;
  ev.keycode = scancode_of(vk, lp);

  // Unshifted codepoint: what the key produces with no modifiers.
  UINT ch = MapVirtualKeyW((UINT)vk, MAPVK_VK_TO_CHAR) & 0x7fffffff;
  ev.unshifted_codepoint = (ch >= 'A' && ch <= 'Z') ? ch + 32 : ch;

  // Attach printable text (from the WM_CHAR TranslateMessage queued).
  char utf8[8] = {0};
  if (action != GHOSTTY_ACTION_RELEASE) {
    uint32_t c = peek_char_for_key();
    if (c >= 0x20 && c != 0x7f) {
      wchar_t w[2] = {(wchar_t)c, 0};
      WideCharToMultiByte(CP_UTF8, 0, w, 1, utf8, sizeof(utf8) - 1, NULL, NULL);
      ev.text = utf8;
      g_key_had_text = true;
      if (ev.mods & GHOSTTY_MODS_SHIFT) ev.consumed_mods = GHOSTTY_MODS_SHIFT;
    }
  }
  bool handled = ghostty_surface_key(g_surface, ev);
  logf("key action=%d vk=0x%x sc=0x%x mods=0x%x text=%s handled=%d", action, (unsigned)vk, ev.keycode, ev.mods, ev.text ? ev.text : "", handled);
}

//-------------------------------------------------------------------
// Painting

static void paint(HWND hwnd) {
  PAINTSTRUCT ps;
  HDC dc = BeginPaint(hwnd, &ps);
  ghostty_frame_s f = {0};
  if (g_surface && ghostty_surface_take_frame(g_surface, &f)) {
    // RGBA -> BGRA for GDI, in place on a copy.
    size_t n = (size_t)f.width * f.height;
    uint8_t* bgra = (uint8_t*)malloc(n * 4);
    for (size_t i = 0; i < n; i++) {
      bgra[i * 4 + 0] = f.pixels[i * 4 + 2];
      bgra[i * 4 + 1] = f.pixels[i * 4 + 1];
      bgra[i * 4 + 2] = f.pixels[i * 4 + 0];
      bgra[i * 4 + 3] = 255;
    }
    BITMAPINFO bi = {0};
    bi.bmiHeader.biSize = sizeof(bi.bmiHeader);
    bi.bmiHeader.biWidth = (LONG)f.width;
    bi.bmiHeader.biHeight = -(LONG)f.height;  // top-down
    bi.bmiHeader.biPlanes = 1;
    bi.bmiHeader.biBitCount = 32;
    bi.bmiHeader.biCompression = BI_RGB;
    StretchDIBits(dc, 0, 0, f.width, f.height, 0, 0, f.width, f.height, bgra, &bi,
                  DIB_RGB_COLORS, SRCCOPY);
    free(bgra);
    ghostty_surface_free_frame(g_surface, &f);
  }
  EndPaint(hwnd, &ps);
}

//-------------------------------------------------------------------
// Window

static LRESULT CALLBACK wndproc(HWND hwnd, UINT msg, WPARAM wp, LPARAM lp) {
  switch (msg) {
    case WM_GHOSTTY_WAKEUP:
      if (g_app) ghostty_app_tick(g_app);
      return 0;
    case WM_PAINT:
      paint(hwnd);
      return 0;
    case WM_ERASEBKGND:
      return 1;
    case WM_SIZE:
      if (g_surface) ghostty_surface_set_size(g_surface, LOWORD(lp), HIWORD(lp));
      return 0;
    case WM_DPICHANGED: {
      g_scale = HIWORD(wp) / 96.0;
      if (g_surface) ghostty_surface_set_content_scale(g_surface, g_scale, g_scale);
      RECT* r = (RECT*)lp;
      SetWindowPos(hwnd, NULL, r->left, r->top, r->right - r->left, r->bottom - r->top,
                   SWP_NOZORDER | SWP_NOACTIVATE);
      return 0;
    }
    case WM_SETFOCUS:
      logf("focus in");
      if (g_surface) ghostty_surface_set_focus(g_surface, true);
      return 0;
    case WM_KILLFOCUS:
      if (g_surface) ghostty_surface_set_focus(g_surface, false);
      return 0;
    case WM_KEYDOWN:
    case WM_SYSKEYDOWN:
      // The IME owns this key; its result arrives as WM_CHAR.
      if (wp == VK_PROCESSKEY) return 0;
      if (g_surface) send_key((lp & (1 << 30)) ? GHOSTTY_ACTION_REPEAT : GHOSTTY_ACTION_PRESS, wp, lp);
      return 0;
    case WM_KEYUP:
    case WM_SYSKEYUP:
      if (g_surface) send_key(GHOSTTY_ACTION_RELEASE, wp, lp);
      return 0;
    case WM_CHAR:
    case WM_SYSCHAR: {
      // Text usually goes out with the key event. When an IME is active
      // the key-down is VK_PROCESSKEY with no text, and the character
      // only shows up here, so send it as its own key event.
      uint32_t c = (uint32_t)wp;
      if (g_surface && !g_key_had_text && c >= 0x20 && c != 0x7f) {
        char utf8[8] = {0};
        wchar_t w[2] = {(wchar_t)c, 0};
        WideCharToMultiByte(CP_UTF8, 0, w, 1, utf8, sizeof(utf8) - 1, NULL, NULL);
        ghostty_input_key_s ev = {0};
        ev.action = GHOSTTY_ACTION_PRESS;
        ev.mods = current_mods();
        ev.consumed_mods = ev.mods & GHOSTTY_MODS_SHIFT;
        ev.text = utf8;
        ev.unshifted_codepoint = c;
        bool handled = ghostty_surface_key(g_surface, ev);
        logf("char U+%04x handled=%d", c, handled);
      }
      g_key_had_text = false;
      return 0;
    }
    case WM_MOUSEMOVE:
      if (g_surface) ghostty_surface_mouse_pos(g_surface, GET_X_LPARAM(lp), GET_Y_LPARAM(lp), current_mods());
      return 0;
    case WM_LBUTTONDOWN:
    case WM_LBUTTONUP:
    case WM_RBUTTONDOWN:
    case WM_RBUTTONUP:
    case WM_MBUTTONDOWN:
    case WM_MBUTTONUP: {
      if (!g_surface) return 0;
      bool down = msg == WM_LBUTTONDOWN || msg == WM_RBUTTONDOWN || msg == WM_MBUTTONDOWN;
      ghostty_input_mouse_button_e b =
          (msg == WM_LBUTTONDOWN || msg == WM_LBUTTONUP)   ? GHOSTTY_MOUSE_LEFT
          : (msg == WM_RBUTTONDOWN || msg == WM_RBUTTONUP) ? GHOSTTY_MOUSE_RIGHT
                                                           : GHOSTTY_MOUSE_MIDDLE;
      if (down) SetCapture(hwnd); else ReleaseCapture();
      ghostty_surface_mouse_button(g_surface, down ? GHOSTTY_MOUSE_PRESS : GHOSTTY_MOUSE_RELEASE, b,
                                   current_mods());
      return 0;
    }
    case WM_MOUSEWHEEL:
      if (g_surface) ghostty_surface_mouse_scroll(g_surface, 0, GET_WHEEL_DELTA_WPARAM(wp) / 120.0, 0);
      return 0;
    case WM_CLOSE:
      DestroyWindow(hwnd);
      return 0;
    case WM_DESTROY:
      PostQuitMessage(0);
      return 0;
  }
  return DefWindowProcW(hwnd, msg, wp, lp);
}

int WINAPI wWinMain(HINSTANCE inst, HINSTANCE prev, PWSTR cmd, int show) {
  (void)prev;
  (void)cmd;
  SetProcessDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
  g_log = fopen("ghostty-poc.log", "w");

  char* argv[] = {"ghostty-poc", NULL};
  if (ghostty_init(1, argv) != GHOSTTY_SUCCESS) {
    logf("ghostty_init failed");
    MessageBoxW(NULL, L"ghostty_init failed", L"ghostty-poc", MB_ICONERROR);
    return 1;
  }
  logf("ghostty_init ok");

  WNDCLASSEXW wc = {sizeof(wc)};
  wc.style = CS_HREDRAW | CS_VREDRAW;
  wc.lpfnWndProc = wndproc;
  wc.hInstance = inst;
  wc.hCursor = LoadCursor(NULL, IDC_IBEAM);
  wc.lpszClassName = L"GhosttyPoc";
  RegisterClassExW(&wc);

  g_hwnd = CreateWindowExW(0, wc.lpszClassName, L"Ghostty (Windows PoC)", WS_OVERLAPPEDWINDOW,
                           CW_USEDEFAULT, CW_USEDEFAULT, 1000, 640, NULL, NULL, inst, NULL);
  g_scale = GetDpiForWindow(g_hwnd) / 96.0;

  ghostty_config_t config = ghostty_config_new();
  ghostty_config_load_default_files(config);
  ghostty_config_finalize(config);

  ghostty_runtime_config_s rt = {0};
  rt.supports_selection_clipboard = false;
  rt.wakeup_cb = on_wakeup;
  rt.action_cb = on_action;
  rt.read_clipboard_cb = on_read_clipboard;
  rt.confirm_read_clipboard_cb = on_confirm_read_clipboard;
  rt.write_clipboard_cb = on_write_clipboard;
  rt.close_surface_cb = on_close_surface;

  g_app = ghostty_app_new(&rt, config);
  if (!g_app) {
    logf("ghostty_app_new failed");
    MessageBoxW(NULL, L"ghostty_app_new failed", L"ghostty-poc", MB_ICONERROR);
    return 1;
  }
  logf("ghostty_app_new ok");

  ghostty_surface_config_s sc = ghostty_surface_config_new();
  sc.platform_tag = GHOSTTY_PLATFORM_WINDOWS;
  sc.platform.windows.hwnd = g_hwnd;
  sc.scale_factor = g_scale;
  g_surface = ghostty_surface_new(g_app, &sc);
  if (!g_surface) {
    logf("ghostty_surface_new failed");
    MessageBoxW(NULL, L"ghostty_surface_new failed", L"ghostty-poc", MB_ICONERROR);
    return 1;
  }
  logf("ghostty_surface_new ok scale=%.2f", g_scale);

  RECT rc;
  GetClientRect(g_hwnd, &rc);
  ghostty_surface_set_content_scale(g_surface, g_scale, g_scale);
  ghostty_surface_set_size(g_surface, rc.right, rc.bottom);
  ghostty_surface_set_focus(g_surface, true);

  // GHOSTTY_POC_NO_IME=1 detaches the IME from the window, for testing
  // raw key input on machines with a CJK IME enabled. IME support
  // (TSF) is not part of this PoC.
  if (getenv("GHOSTTY_POC_NO_IME")) {
    ImmAssociateContext(g_hwnd, NULL);
    logf("ime detached");
  }

  ShowWindow(g_hwnd, show);
  UpdateWindow(g_hwnd);

  MSG m;
  while (GetMessageW(&m, NULL, 0, 0) > 0) {
    TranslateMessage(&m);
    DispatchMessageW(&m);
  }

  ghostty_surface_free(g_surface);
  ghostty_app_free(g_app);
  ghostty_config_free(config);
  logf("exit");
  return 0;
}
