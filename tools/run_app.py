#!/usr/bin/env python3
"""启动 MyShell、做一串操作、截取窗口画面并收集日志（会先关掉标题为 MyShell 的旧实例）。

用法:
  python tools/run_app.py --out D:\\tmp\\myshell\\window.png [--delay 3] [--click 60,58 --click 130,58] [--keys "ctrl+shift+t"] [--extra "--bench"]

--out    截图保存路径；程序的标准输出与标准错误写到同名 .log.txt，运行结束时打印出来
--delay  看到窗口后、做任何操作前等待的秒数（给启动、连接、首帧留时间），默认 3
--do     按出现顺序执行的操作，可重复：click:X,Y（窗口内坐标，逻辑像素）  keys:ctrl+shift+t（一组按键）
         text:文字（逐个字符输入）  wait:秒  shot:路径（中途再截一张图）
--extra  透传给 MyShell 的参数，可重复
"""
import argparse
import ctypes
import os
import subprocess
import sys
import time
from ctypes import wintypes
from pathlib import Path

import PIL.ImageGrab

ROOT = Path(__file__).resolve().parent.parent
# 优先用环境变量 MYSHELL_DOTNET，其次本机私有安装的 .NET 11 SDK，最后 PATH 里的 dotnet。
_LOCAL_DOTNET = Path(os.environ.get("LOCALAPPDATA", "")) / "Microsoft" / "dotnet11" / "dotnet.exe"
DOTNET = Path(os.environ.get("MYSHELL_DOTNET") or (_LOCAL_DOTNET if _LOCAL_DOTNET.exists() else "dotnet"))
APP_DLL = ROOT / "src" / "MyShell.App" / "bin" / "Debug" / "net11.0" / "MyShell.dll"
TITLE = "MyShell"

sys.stdout.reconfigure(encoding="utf-8")
sys.stderr.reconfigure(encoding="utf-8")

user32 = ctypes.windll.user32
user32.SetProcessDPIAware()

WM_LBUTTONDOWN, WM_LBUTTONUP = 0x0201, 0x0202
MK_LBUTTON = 0x0001

VIRTUAL_KEYS = {
    "ctrl": 0x11, "control": 0x11, "alt": 0x12, "shift": 0x10, "win": 0x5B,
    "enter": 0x0D, "return": 0x0D, "esc": 0x1B, "escape": 0x1B, "tab": 0x09, "space": 0x20,
    "backspace": 0x08, "delete": 0x2E, "insert": 0x2D, "home": 0x24, "end": 0x23,
    "pageup": 0x21, "pagedown": 0x22, "left": 0x25, "up": 0x26, "right": 0x27, "down": 0x28,
    "pause": 0x13, "printscreen": 0x2C, "scroll": 0x91, "numlock": 0x90, "apps": 0x5D,
    "f1": 0x70, "f2": 0x71, "f3": 0x72, "f4": 0x73, "f5": 0x74, "f6": 0x75, "f7": 0x76, "f8": 0x77,
    "f9": 0x78, "f10": 0x79, "f11": 0x7A, "f12": 0x7B, "f13": 0x7C, "f14": 0x7D, "f15": 0x7E,
    "f16": 0x7F, "f17": 0x80, "f18": 0x81, "f19": 0x82, "f20": 0x83, "f21": 0x84, "f22": 0x85,
    "f23": 0x86, "f24": 0x87,
}

# 小键盘数字与运算
for _i in range(10):
    VIRTUAL_KEYS[f"num{_i}"] = 0x60 + _i
VIRTUAL_KEYS.update({"numadd": 0x6B, "numsub": 0x6D, "nummul": 0x6A, "numdiv": 0x6F, "numdecimal": 0x6E})


_CTRL_HELD = False


def vk(name: str) -> int:
    key = name.strip().lower()
    if key in VIRTUAL_KEYS:
        return VIRTUAL_KEYS[key]
    if len(key) == 1 and key.isdigit():
        return 0x30 + int(key)          # 主键盘数字
    if len(key) == 1 and key.isalpha():
        return ord(key.upper())
    if key == "pause" and _CTRL_HELD:
        return 0x03                 # 控制键 + 暂停键 = 中断键（虚拟键 3）
    if len(key) == 1:
        # 标点：按当前键盘布局求虚拟键码（需要按上档的符号由 press 补上上档键）
        code = user32.VkKeyScanW(ord(key))
        if code != -1:
            return code & 0xFF
    raise SystemExit(f"不认识的按键：{name}")


def needs_shift(name: str) -> bool:
    key = name.strip().lower()
    return len(key) == 1 and not (key.isalnum()) and user32.VkKeyScanW(ord(key)) != -1 and (user32.VkKeyScanW(ord(key)) >> 8) & 1 != 0


class KeybdInput(ctypes.Structure):
    _fields_ = [("wVk", ctypes.c_ushort), ("wScan", ctypes.c_ushort), ("dwFlags", ctypes.c_ulong),
                ("time", ctypes.c_ulong), ("dwExtraInfo", ctypes.POINTER(ctypes.c_ulong))]


class MouseInput(ctypes.Structure):
    _fields_ = [("dx", ctypes.c_long), ("dy", ctypes.c_long), ("mouseData", ctypes.c_ulong),
                ("dwFlags", ctypes.c_ulong), ("time", ctypes.c_ulong), ("dwExtraInfo", ctypes.POINTER(ctypes.c_ulong))]


class InputUnion(ctypes.Union):
    _fields_ = [("ki", KeybdInput), ("mi", MouseInput)]


class Input(ctypes.Structure):
    _fields_ = [("type", ctypes.c_ulong), ("u", InputUnion)]


KEYEVENTF_KEYUP, KEYEVENTF_UNICODE = 0x0002, 0x0004
KEYEVENTF_EXTENDEDKEY, KEYEVENTF_SCANCODE = 0x0001, 0x0008
INPUT_KEYBOARD, INPUT_MOUSE = 1, 0
# 这些键在键盘消息里带「扩展键」标志：不带的活系统会把它们当成小键盘上的同名键（方向键、翻页键等）
EXTENDED_KEYS = {0x21, 0x22, 0x23, 0x24, 0x25, 0x26, 0x27, 0x28, 0x2D, 0x2E, 0x2F, 0x5B, 0x5C, 0x5D, 0x6F, 0x90, 0xA3, 0xA5}
# 这两个键的前缀是 E1 而不是 E0，按扫描码发不对：按虚拟键发
VK_ONLY_KEYS = {0x13, 0x2C}
MOUSEEVENTF_LEFTDOWN, MOUSEEVENTF_LEFTUP = 0x0002, 0x0004
MOUSEEVENTF_WHEEL = 0x0800


kernel32 = ctypes.windll.kernel32


def send(inp: Input) -> None:
    for attempt in range(20):
        kernel32.SetLastError(0)
        if user32.SendInput(1, ctypes.byref(inp), ctypes.sizeof(Input)) == 1:
            return
        error = kernel32.GetLastError()
        # 偶尔被系统的输入保护短暂拒绝（刚切换前台窗口时会出现），稍等重试
        time.sleep(0.05)
    raise OSError(f"SendInput 失败（系统错误码 {error}，可能是被更高权限的窗口挡住，或当前桌面不是输入桌面）")


def key_down_up(code: int, *, unicode: int | None = None) -> None:
    """按下并放开一个键。给 unicode 时按字符输入；否则按虚拟键码换算成扫描码发（系统据此填出正确的键盘消息）。"""
    if unicode is not None:
        down = (unicode, 0, KEYEVENTF_UNICODE)
    elif code in VK_ONLY_KEYS:
        down = (code, 0, 0)
    else:
        scan = user32.MapVirtualKeyW(code, 0)
        down = (0, scan, KEYEVENTF_SCANCODE | (KEYEVENTF_EXTENDEDKEY if code in EXTENDED_KEYS else 0))
    vk_code, scan, flags = down
    send(Input(INPUT_KEYBOARD, InputUnion(ki=KeybdInput(vk_code, scan, flags, 0, None))))
    time.sleep(0.03)
    send(Input(INPUT_KEYBOARD, InputUnion(ki=KeybdInput(vk_code, scan, flags | KEYEVENTF_KEYUP, 0, None))))


def press(combo: str, hold: float = 0.03) -> None:
    """按下并放开一组键，例如 ctrl+shift+t。"""
    parts = [part for part in combo.split("+") if part.strip()]
    global _CTRL_HELD
    _CTRL_HELD = any(part.strip().lower() in ("ctrl", "control") for part in parts)
    codes = [vk(part) for part in parts]
    _CTRL_HELD = False
    # 上档符号（例如“{”）按布局自动补上档键
    if any(needs_shift(part) for part in parts) and 0x10 not in codes:
        codes.insert(0, 0x10)
    inputs: list[tuple[int, int, int]] = []
    for code in codes:
        if code in VK_ONLY_KEYS:
            inputs.append((code, 0, 0))
        else:
            scan = user32.MapVirtualKeyW(code, 0)
            inputs.append((0, scan, KEYEVENTF_SCANCODE | (KEYEVENTF_EXTENDEDKEY if code in EXTENDED_KEYS else 0)))
    for vk_code, scan, flags in inputs:
        send(Input(INPUT_KEYBOARD, InputUnion(ki=KeybdInput(vk_code, scan, flags, 0, None))))
        time.sleep(0.02)
    time.sleep(hold)
    for vk_code, scan, flags in reversed(inputs):
        send(Input(INPUT_KEYBOARD, InputUnion(ki=KeybdInput(vk_code, scan, flags | KEYEVENTF_KEYUP, 0, None))))
        time.sleep(0.02)


def type_text(text: str) -> None:
    for ch in text:
        key_down_up(0, unicode=ord(ch))
        time.sleep(0.02)


def mouse_event(flags: int, data: int = 0) -> None:
    send(Input(INPUT_MOUSE, InputUnion(mi=MouseInput(0, 0, data, flags, 0, None))))


def window_origin(hwnd: int) -> tuple[int, int, float]:
    """窗口左上角的屏幕坐标与缩放比例。"""
    rect = wintypes.RECT()
    user32.GetWindowRect(hwnd, ctypes.byref(rect))
    return rect.left, rect.top, user32.GetDpiForWindow(hwnd) / 96.0


def click(hwnd: int, x: float, y: float) -> None:
    """点击窗口内 (x, y)（逻辑像素，相对窗口左上角）；结束后把鼠标放回原处。"""
    left, top, scale = window_origin(hwnd)
    old = wintypes.POINT()
    user32.GetCursorPos(ctypes.byref(old))
    user32.SetCursorPos(left + round(x * scale), top + round(y * scale))
    time.sleep(0.15)
    mouse_event(MOUSEEVENTF_LEFTDOWN)
    time.sleep(0.06)
    mouse_event(MOUSEEVENTF_LEFTUP)
    time.sleep(0.1)
    user32.SetCursorPos(old.x, old.y)


def grab(hwnd: int, path: str):
    rect = wintypes.RECT()
    user32.GetWindowRect(hwnd, ctypes.byref(rect))
    image = PIL.ImageGrab.grab(bbox=(rect.left, rect.top, rect.right, rect.bottom), all_screens=True)
    Path(path).parent.mkdir(parents=True, exist_ok=True)
    image.save(path)
    return image


def windows() -> list[int]:
    found: list[int] = []

    @ctypes.WINFUNCTYPE(wintypes.BOOL, wintypes.HWND, wintypes.LPARAM)
    def callback(hwnd: int, _: int) -> bool:
        length = user32.GetWindowTextLengthW(hwnd)
        buf = ctypes.create_unicode_buffer(length + 1)
        user32.GetWindowTextW(hwnd, buf, length + 1)
        if buf.value == TITLE:
            found.append(hwnd)
        return True

    user32.EnumWindows(callback, 0)
    return found


def close_old() -> None:
    for hwnd in windows():
        pid = wintypes.DWORD()
        user32.GetWindowThreadProcessId(hwnd, ctypes.byref(pid))
        subprocess.run(["taskkill", "/PID", str(pid.value), "/F"], capture_output=True)
        print(f"已关闭旧实例（进程 {pid.value}）")
    if windows():
        time.sleep(1)


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--out", required=True)
    ap.add_argument("--delay", type=float, default=3.0)
    ap.add_argument("--do", dest="actions", action="append", default=[])
    ap.add_argument("--extra", action="append", default=[])
    ap.add_argument("--keytest", help="按键脚本路径：交给程序自己回放（--keytest），屏幕锁定时也能跑；此时不做任何外部输入")
    ap.add_argument("--timeout", type=float, default=60.0, help="等待程序自己退出的最长时间（秒），用于 --keytest")
    args = ap.parse_args()

    close_old()
    out = Path(args.out)
    log = out.with_suffix(".log.txt")
    out.parent.mkdir(parents=True, exist_ok=True)
    extra = [*args.extra] + (["--keytest", args.keytest] if args.keytest else [])
    with open(log, "wb") as err:
        proc = subprocess.Popen([str(DOTNET), str(APP_DLL), *extra], stdout=err, stderr=subprocess.STDOUT, cwd=str(ROOT))
        try:
            if args.keytest:
                # 程序自己回放脚本，结束后自行退出
                try:
                    code = proc.wait(timeout=args.timeout)
                    print(f"程序已退出，退出码 {code}")
                except subprocess.TimeoutExpired:
                    print(f"等待 {args.timeout:g} 秒后程序仍未退出，改为强制结束")
                return 0
            deadline = time.time() + 60
            hwnd = None
            while time.time() < deadline:
                if windows():
                    hwnd = windows()[0]
                    break
                if proc.poll() is not None:
                    break
                time.sleep(0.2)
            if hwnd is None:
                print(f"没有出现窗口（退出码 {proc.poll()}）")
                return 2
            time.sleep(max(args.delay, 0))
            user32.SetForegroundWindow(hwnd)
            time.sleep(0.5)
            for index, action in enumerate(args.actions):
                kind, _, arg = action.partition(":")
                kind = kind.strip().lower()
                if kind == "click":
                    x, y = (float(v) for v in arg.split(","))
                    click(hwnd, x, y)
                elif kind == "keys":
                    for combo in arg.split():
                        press(combo)
                        time.sleep(0.1)
                elif kind == "text":
                    type_text(arg)
                elif kind == "wait":
                    time.sleep(float(arg))
                elif kind == "shot":
                    grab(hwnd, arg)
                else:
                    raise SystemExit(f"不认识的操作：{action}")
                time.sleep(0.4)
            image = grab(hwnd, str(out))
            print(f"已截取窗口 {image.size[0]}×{image.size[1]} -> {out}")
            return 0
        finally:
            if windows():
                close_old()
            time.sleep(0.3)
            print(f"----- 程序日志 {log} -----")
            print(log.read_bytes().decode("utf-8", errors="replace").strip())
    return 0


if __name__ == "__main__":
    sys.exit(main())
