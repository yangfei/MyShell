#!/usr/bin/env python3
"""按窗口标题截取某个窗口的画面，保存成图片（只截这个窗口的矩形区域，不含其它窗口）。

用法:
  python tools/capture_window.py --title MyShell --out D:\\tmp\\myshell\\window.png [--delay 3] [--list]

--delay  截图前等待的秒数（给程序留出启动时间），默认 2
--list    只列出所有可见顶层窗口的标题后退出
依赖: Pillow（pip install Pillow）
"""
import argparse
import ctypes
import sys
import time
from ctypes import wintypes

import PIL.ImageGrab

user32 = ctypes.windll.user32
user32.SetProcessDPIAware()


def list_windows() -> list[tuple[int, str]]:
    found: list[tuple[int, str]] = []

    @ctypes.WINFUNCTYPE(wintypes.BOOL, wintypes.HWND, wintypes.LPARAM)
    def callback(hwnd, _):
        if not user32.IsWindowVisible(hwnd):
            return True
        length = user32.GetWindowTextLengthW(hwnd)
        if length == 0:
            return True
        buf = ctypes.create_unicode_buffer(length + 1)
        user32.GetWindowTextW(hwnd, buf, length + 1)
        found.append((hwnd, buf.value))
        return True

    user32.EnumWindows(callback, 0)
    return found


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--title", help="窗口标题包含的文字")
    ap.add_argument("--out", help="输出图片路径")
    ap.add_argument("--delay", type=float, default=2.0)
    ap.add_argument("--list", action="store_true")
    args = ap.parse_args()

    if args.list:
        for hwnd, title in list_windows():
            print(f"{hwnd:#010x}  {title}")
        return 0
    if not args.title or not args.out:
        ap.error("需要 --title 和 --out")

    deadline = time.time() + max(args.delay, 0)
    hwnd = None
    while True:
        matches = [(h, t) for h, t in list_windows() if args.title.lower() in t.lower()]
        if matches:
            hwnd = matches[0][0]
            break
        if time.time() >= deadline:
            print(f"没有找到标题包含“{args.title}”的可见窗口", file=sys.stderr)
            return 2
        time.sleep(0.2)

    # 再等一小会儿，让窗口完成首帧绘制
    time.sleep(1.5)
    user32.SetForegroundWindow(hwnd)
    time.sleep(0.5)
    rect = wintypes.RECT()
    if not user32.GetWindowRect(hwnd, ctypes.byref(rect)):
        print("取窗口矩形失败", file=sys.stderr)
        return 3
    box = (rect.left, rect.top, rect.right, rect.bottom)
    image = PIL.ImageGrab.grab(bbox=box, all_screens=True)
    image.save(args.out)
    print(f"已截取窗口“{args.title}” {image.size[0]}×{image.size[1]} -> {args.out}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
