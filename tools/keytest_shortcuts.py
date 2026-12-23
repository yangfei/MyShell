#!/usr/bin/env python3
"""实验 2 的自动化核对：让 MyShell 按脚本回放全部快捷键与一批终端按键，再核对日志。

做法:
  1. 从 src/MyShell.App/Shell/ShellCommands.cs 读出 Xshell 默认快捷键表（数据来自手册 17.7 节）。
  2. 生成按键脚本（终端按键 + 全部快捷键），用 --keytest 让程序自己回放（屏幕锁定时也能跑）。
  3. 核对日志：
       - 每条快捷键恰好触发一次，且没有作为终端输入泄漏出去；
       - 每个终端按键发出的字节序列与预期完全一致，且恰好一次。

用法:
  python tools/keytest_shortcuts.py            # 运行并核对
  python tools/keytest_shortcuts.py --keep     # 保留生成的脚本与日志
"""
import argparse
import re
import subprocess
import sys
from pathlib import Path

sys.stdout.reconfigure(encoding="utf-8")

ROOT = Path(__file__).resolve().parent.parent
COMMANDS = ROOT / "src" / "MyShell.App" / "Shell" / "ShellCommands.cs"
OUT = Path(r"D:\tmp\myshell\keytest")
PY = sys.executable

MOD_ORDER = {"None": "", "Ctrl": "ctrl", "Alt": "alt", "Shift": "shift", "CtrlAlt": "ctrl+alt",
             "CtrlShift": "ctrl+shift", "ShiftAlt": "shift+alt", "CtrlShiftAlt": "ctrl+shift+alt"}
KEY_NAMES = {"Enter": "enter", "Insert": "insert", "ArrowLeft": "left", "ArrowRight": "right", "ArrowUp": "up",
             "ArrowDown": "down", "BracketLeft": "[", "BracketRight": "]", "Pause": "pause", "Tab": "tab",
             "End": "end", "Home": "home", "PageDown": "pagedown", "PageUp": "pageup", "Space": "space",
             "Delete": "delete", "Escape": "esc", "Backspace": "backspace"}
ESC = "\x1b"

# (组合键, 期望发到远端的序列；None 表示不应发送)
TERMINAL_KEYS = [
    ("up", f"{ESC}[A"), ("down", f"{ESC}[B"), ("right", f"{ESC}[C"), ("left", f"{ESC}[D"),
    ("home", f"{ESC}[H"), ("end", f"{ESC}[F"), ("insert", f"{ESC}[2~"), ("delete", f"{ESC}[3~"),
    ("pageup", f"{ESC}[5~"), ("pagedown", f"{ESC}[6~"),
    ("f1", f"{ESC}OP"), ("f2", f"{ESC}OQ"), ("f3", f"{ESC}OR"), ("f4", f"{ESC}OS"),
    ("f5", f"{ESC}[15~"), ("f6", f"{ESC}[17~"), ("f7", f"{ESC}[18~"), ("f8", f"{ESC}[19~"),
    ("f9", f"{ESC}[20~"), ("f10", f"{ESC}[21~"), ("f11", f"{ESC}[23~"), ("f12", f"{ESC}[24~"),
    ("enter", "\r"), ("backspace", "\x7f"), ("tab", "\t"), ("esc", ESC),
    ("ctrl+c", "\x03"), ("ctrl+z", "\x1a"), ("ctrl+a", "\x01"), ("ctrl+d", "\x04"), ("ctrl+u", "\x15"),
    ("ctrl+l", "\x0c"), ("ctrl+w", "\x17"), ("ctrl+backspace", "\x08"),
    ("shift+enter", "\r"), ("shift+f5", f"{ESC}[15;2~"), ("alt+f1", f"{ESC}[1;3P"),
    ("ctrl+left", f"{ESC}[1;5D"), ("ctrl+right", f"{ESC}[1;5C"), ("ctrl+home", f"{ESC}[1;5H"),
    ("ctrl+delete", f"{ESC}[3;5~"), ("shift+delete", f"{ESC}[3;2~"),
    # 没有被快捷键表占用的替换键组合：发送「退出键 + 字符」
    ("alt+x", f"{ESC}x"), ("alt+b", f"{ESC}b"), ("alt+f", f"{ESC}f"), ("alt+u", f"{ESC}u"),
    ("alt+up", f"{ESC}[1;5A"), ("alt+down", f"{ESC}[1;5B"),
    ("alt+backspace", f"{ESC}\x7f"), ("alt+delete", f"{ESC}[3;3~"),
]
# 打字：期望原样发出
TYPING = ["hello world", "中文输入abc123", "A!@#$%^&*()_+-=[]{};:,.<>/?`~\"'\\"]


def key_name(physical: str) -> str:
    if physical.startswith("Digit"):
        return physical[5:]
    if physical.startswith("Key"):
        return physical[3:].lower()
    if physical.startswith("F") and physical[1:].isdigit():
        return physical.lower()
    return KEY_NAMES[physical]


def load_defaults() -> list[tuple[str, str, str]]:
    """返回 (组合键, 操作标识, 参数)。只读终端界面用的 Xshell 默认表（Xftp 的表在文件标签页里才生效）。"""
    source = COMMANDS.read_text(encoding="utf-8")
    # 操作标识在源码里是常量名，日志里写的是常量值
    values = dict(re.findall(r'public const string (\w+) = "([^"]+)";', source))
    start = source.index("XshellDefaults { get; } =")
    end = source.index("];", start)
    rows = []
    pattern = re.compile(r'new\((\w+), "[^"]*", PhysicalKey\.(\w+), (\w+)(?:, (-?\d+))?\)')
    for match in pattern.finditer(source, start, end):
        ident, physical, mods, argument = match.groups()
        parts = [p for p in MOD_ORDER[mods].split("+") if p] + [key_name(physical)]
        rows.append(("+".join(parts), values[ident], argument or "0"))
    return rows


def escape(text: str) -> str:
    """与程序里的写法一致：退出键写成 ^[，控制字符写成 ^+字母。"""
    out = []
    for ch in text:
        if ch == ESC:
            out.append("^[")
        elif ch < " ":
            out.append("^" + chr(ord(ch) + 0x40))
        elif ch == "\x7f":
            out.append("^?")
        else:
            out.append(ch)
    return "".join(out)


def build_script(shortcuts) -> str:
    lines = ["# 实验 2：键盘与快捷键", "sleep 800", "focus"]
    lines.append("shot " + str(OUT / "start.png"))
    lines.append("type " + TYPING[0])
    lines.append("type " + TYPING[1])
    lines.append("type " + TYPING[2])
    lines.append("shot " + str(OUT / "typing.png"))
    lines += [f"key {combo}" for combo, _ in TERMINAL_KEYS]
    lines.append("shot " + str(OUT / "terminal-keys.png"))
    lines += [f"key {combo}" for combo, _, _ in shortcuts]
    # 替换键（欧洲布局的第三层字符）：Windows 把它报成「控制键 + 替换键」，快捷键表要能按这个组合匹配上
    lines += [f"key altgr+{k}" for k in ("t", "n", "f", "]", "q")]
    lines.append("sleep 300")
    lines.append("shot " + str(OUT / "shortcuts.png"))
    lines.append("quit")
    return "\n".join(lines) + "\n"


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--keep", action="store_true")
    args = ap.parse_args()
    OUT.mkdir(parents=True, exist_ok=True)

    shortcuts = load_defaults()
    script = OUT / "shortcuts.keys"
    script.write_text(build_script(shortcuts), encoding="utf-8")
    # 运行脚本的日志与 --out 同名（后缀换成 .log.txt）
    log = OUT / "unused.log.txt"
    if log.exists():
        log.unlink()
    result = subprocess.run([PY, str(ROOT / "tools" / "run_app.py"), "--keytest", str(script), "--timeout", "120",
                             "--out", str(OUT / "unused.png")], capture_output=True)
    if result.returncode != 0 or not log.exists():
        print(result.stdout.decode("utf-8", errors="replace")[-2000:])
        print(result.stderr.decode("utf-8", errors="replace")[-2000:])
        print("运行失败：没有拿到日志", file=sys.stderr)
        return 2
    text = log.read_text(encoding="utf-8", errors="replace")
    (OUT / "shortcuts.full.log.txt").write_text(text, encoding="utf-8")

    # 把日志整理成时间顺序的事件流：快捷键触发、终端输入
    events: list[tuple[str, str]] = []
    current = None
    for line in text.splitlines():
        if line.startswith("[脚本] 按键 "):
            current = line[len("[脚本] 按键 "):].split()[0]
            events.append(("key", current))
        elif line.startswith("[脚本] 打字 "):
            events.append(("type", line[len("[脚本] 打字 "):]))
        elif line.startswith("[快捷键] "):
            body = line[len("[快捷键] "):]
            events.append(("shortcut", body.split(" 按键=")[0]))
        elif line.startswith("[输入] "):
            events.append(("input", line[len("[输入] "):]))

    failures = []
    position = 0

    def next_index(kind: str, start: int) -> int | None:
        for i in range(start, len(events)):
            if events[i][0] in ("key", "type"):
                return None
            if events[i][0] == kind:
                return i
        return None

    # 1. 快捷键：每个组合键恰好触发一次，没有终端输入
    for combo, ident, argument in shortcuts:
        while position < len(events) and not (events[position][0] == "key" and events[position][1] == combo):
            position += 1
        end = position + 1
        while end < len(events) and events[end][0] not in ("key", "type"):
            end += 1
        group = events[position + 1:end]
        hits = [g for g in group if g[0] == "shortcut" and g[1] == f"{ident} 参数={argument}"]
        leaks = [g for g in group if g[0] == "input"]
        if len(hits) != 1:
            failures.append(f"快捷键 {combo}（{ident} 参数 {argument}）触发了 {len(hits)} 次，应为 1 次；实际记录：{group}")
        if leaks:
            failures.append(f"快捷键 {combo}（{ident}）同时被当成终端输入发了出去：{leaks}")

    # 2. 终端按键：恰好一条输入，内容与预期一致
    for combo, expected in TERMINAL_KEYS:
        hits = [i for i, e in enumerate(events) if e[0] == "key" and e[1] == combo]
        assert len(hits) == 1, (combo, hits)
        end = hits[0] + 1
        while end < len(events) and events[end][0] not in ("key", "type"):
            end += 1
        group = events[hits[0] + 1:end]
        inputs = [g[1] for g in group if g[0] == "input"]
        want = escape(expected)
        if inputs != [want]:
            failures.append(f"终端按键 {combo} 发出 {inputs}，应为 ['{want}']")

    # 3. 打字：每个字符恰好发出一条输入，原样、不多不少
    typed = "".join(TYPING)
    got = []
    for i, e in enumerate(events):
        if e[0] != "type":
            continue
        if i + 1 < len(events) and events[i + 1][0] == "input":
            got.append(events[i + 1][1])
        else:
            failures.append(f"打字「{e[1]}」后面没有输入记录")
    if "".join(got) != typed:
        failures.append(f"打字发出的内容是「{''.join(got)}」，应为「{typed}」")

    # 4. 替换键组合：按「控制键 + 替换键」匹配快捷键；没有对应快捷键时不触发任何东西，字符由字符消息另行给出
    for suffix, ident in (("t", "window.newTerminal"), ("n", "window.new"), ("f", "window.newFileTransfer"), ("]", "session.exitToLocalPrompt")):
        hits = [i for i, e in enumerate(events) if e[0] == "key" and e[1] == "altgr+" + suffix]
        assert len(hits) == 1, (suffix, hits)
        end = hits[0] + 1
        while end < len(events) and events[end][0] not in ("key", "type"):
            end += 1
        group = events[hits[0] + 1:end]
        if [g[1] for g in group if g[0] == "shortcut"] != [f"{ident} 参数=0"] or any(g[0] == "input" for g in group):
            failures.append(f"替换键 + {suffix} 的结果是 {group}，应只触发 {ident}")
    hits = [i for i, e in enumerate(events) if e[0] == "key" and e[1] == "altgr+q"]
    end = hits[0] + 1
    while end < len(events) and events[end][0] not in ("key", "type"):
        end += 1
    if events[hits[0] + 1:end]:
        failures.append(f"替换键 + Q 没有对应快捷键，却产生了 {events[hits[0] + 1:end]}")

    print(f"快捷键 {len(shortcuts)} 条，替换键组合 5 个，终端按键 {len(TERMINAL_KEYS)} 个，打字 {len(TYPING)} 段")
    if failures:
        print(f"未通过 {len(failures)} 项：")
        for f in failures:
            print("  ✗ " + f)
        return 1
    print("全部通过：每条快捷键恰好触发一次且没有泄漏到终端；每个终端按键发出的序列与预期一致；打字原样发出。")
    return 0


if __name__ == "__main__":
    sys.exit(main())
