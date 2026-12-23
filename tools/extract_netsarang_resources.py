#!/usr/bin/env python3
"""从 Xshell / Xftp 的程序文件与中文语言包里提取界面基线：菜单结构（中英文对照）、快捷键表、工具栏按钮、字符串表、对话框文字。

这些是「照搬 Xshell / Xftp」的对照数据：实现菜单、快捷键、对话框时以它为准。
只读取解析，不运行这些程序。

用法:
  python tools/extract_netsarang_resources.py                    # 提取全部，写到 docs/baseline/
  python tools/extract_netsarang_resources.py --only accelerators   # 只提取快捷键表
  python tools/extract_netsarang_resources.py --install-dir "C:/Program Files (x86)/NetSarang"

产物（docs/baseline/）:
  xshell.menus.json / xftp.menus.json          菜单树：每项的编号、英文名、中文名、快捷键文字、命令编号
  xshell.accelerators.json / xftp.accelerators.json   快捷键表：按键组合 → 命令编号（并尽量对上菜单项）
  xshell.toolbars.json / xftp.toolbars.json    工具栏按钮顺序与提示文字
  xshell.strings.json / xftp.strings.json      字符串表（编号 → 英文 / 中文）
  xshell.dialogs.json / xftp.dialogs.json      对话框：标题与控件文字
  menus.md                                     菜单树的人读版本（中文 + 快捷键）
"""
import argparse
import json
import struct
import sys
from pathlib import Path

sys.stdout.reconfigure(encoding="utf-8")

try:
    import pefile
except ImportError:
    print("需要 pefile：pip install pefile", file=sys.stderr)
    sys.exit(2)

ROOT = Path(__file__).resolve().parent.parent
OUT = ROOT / "docs" / "baseline"

RT_MENU, RT_DIALOG, RT_STRING, RT_ACCELERATOR = 4, 5, 6, 9
RT_TOOLBAR = 241

# 虚拟键码 → 按键文字（Windows 的标准名称；只列菜单与快捷键表里常见的）
VK_NAMES = {
    0x08: "Backspace", 0x09: "Tab", 0x0D: "Enter", 0x0A: "Enter", 0x1B: "Esc", 0x13: "Pause", 0x14: "Caps Lock",
    0x20: "Space", 0x21: "Page Up", 0x22: "Page Down", 0x23: "End", 0x24: "Home", 0x25: "Left", 0x26: "Up",
    0x27: "Right", 0x28: "Down", 0x2C: "Print Screen", 0x2D: "Insert", 0x2E: "Delete", 0x5D: "Menu",
    0x90: "Num Lock", 0x6A: "Num *", 0x6B: "Num +", 0x6D: "Num -", 0x6E: "Num .", 0x6F: "Num /",
    0x5B: "Win", 0x5C: "Win",
}
for _n in range(1, 25):
    VK_NAMES[0x6F + _n] = f"F{_n}"          # 0x70–0x87
for _n in range(10):
    VK_NAMES[0x60 + _n] = f"Num {_n}"
# 标点键（按美式布局的字符）
VK_NAMES.update({0xBA: ";", 0xBB: "=", 0xBC: ",", 0xBD: "-", 0xBE: ".", 0xBF: "/", 0xC0: "`",
                 0xDB: "[", 0xDC: chr(92), 0xDD: "]", 0xDE: "'"})
for _c in range(0x30, 0x5B):
    if 0x30 <= _c <= 0x39 or 0x41 <= _c <= 0x5A:
        VK_NAMES.setdefault(_c, chr(_c))

# 菜单项标志
MF_POPUP, MF_GRAYED, MF_DISABLED, MF_CHECKED, MF_MENUBARBREAK, MF_MENUBREAK, MF_END, MF_OWNERDRAW = 0x10, 0x1, 0x2, 0x8, 0x20, 0x40, 0x80, 0x100


def load(path: Path):
    pe = pefile.PE(str(path), fast_load=True)
    pe.parse_data_directories(directories=[pefile.DIRECTORY_ENTRY["IMAGE_DIRECTORY_ENTRY_RESOURCE"]])
    return pe


def resources(pe, kind: int) -> dict[int, bytes]:
    """某一类资源的全部条目：编号 → 数据。"""
    found = {}
    for entry in getattr(pe, "DIRECTORY_ENTRY_RESOURCE", []).entries:
        if entry.id != kind:
            continue
        for item in entry.directory.entries:
            for language in item.directory.entries:
                data = pe.get_data(language.data.struct.OffsetToData, language.data.struct.Size)
                found.setdefault(item.id, data)     # 同一编号有多种语言时取第一种
    return found


def key_text(virt: int, key: int) -> str:
    """加速键表里的按键 → 文字。"""
    parts = []
    if virt & 0x04:
        parts.append("Shift")
    if virt & 0x08:
        parts.append("Ctrl")
    if virt & 0x10:
        parts.append("Alt")
    name = VK_NAMES.get(key)
    if name is None:
        name = chr(key) if 0x20 <= key < 0x7F else f"键码 {key}"
    parts.append(name)
    return "+".join(parts)


def parse_accelerators(data: bytes) -> list[dict]:
    """ACCEL 表：每条 8 字节 = 标志 1 + 保留 1 + 按键 2 + 命令编号 2 + 保留 2；全零表示表结束。"""
    rows = []
    for offset in range(0, len(data) - 7, 8):
        virt, _pad, key, command = struct.unpack_from("<BBHH", data, offset)
        if virt == 0 and key == 0 and command == 0:
            break
        if command == 0:
            continue
        rows.append({"key": key_text(virt, key), "key_code": key, "flags": virt, "command": command})
    return rows


def read_wide(data: bytes, pos: int) -> tuple[str, int]:
    """读以空字符结尾的 UTF-16 字符串。"""
    chars = []
    while pos + 1 < len(data):
        unit = struct.unpack_from("<H", data, pos)[0]
        pos += 2
        if unit == 0:
            break
        chars.append(chr(unit))
    return "".join(chars), pos


def clean(text: str) -> str:
    """去掉助记符标记，拆出快捷键文字。返回 (名称, 快捷键文字)。"""
    parts = text.split("\t")
    name = parts[0].replace("&", "")
    shortcut = parts[-1].strip() if len(parts) > 1 else ""
    return name.strip(), shortcut


def parse_menu(data: bytes) -> list[dict]:
    """菜单资源 → 菜单项列表（保留层级）。

    「本层最后一项」标志对弹出项的含义是：它是所在那一层的最后一项，但它自己的子项仍紧随其后。
    所以弹出项带这个标志时先记一笔，等它的子项读完再连父层一起收尾。
    """
    version = struct.unpack_from("<H", data, 0)[0]
    items: list[dict] = []
    extended = version == 1
    pos = 8 if extended else 4
    stack: list[dict] = []
    pending_end = 0
    while pos + 2 <= len(data):
        if extended:
            if pos + 12 > len(data):
                break
            item_type, state, item_id, res_info = struct.unpack_from("<IIHH", data, pos)
            pos += 12
            popup = bool(res_info & 0x01)
            text, pos = read_wide(data, pos)
            if popup:
                pos += 4                          # 弹出项后跟帮助编号
            option_end = bool(res_info & MF_END)
            flags = {"grayed": bool(state & 0x3), "checked": bool(state & 0x8)}
        else:
            option = struct.unpack_from("<H", data, pos)[0]
            pos += 2
            popup = bool(option & MF_POPUP)
            item_id = None if popup else struct.unpack_from("<H", data, pos)[0]
            if not popup:
                pos += 2
            text, pos = read_wide(data, pos)
            option_end = bool(option & MF_END)
            flags = {"grayed": bool(option & MF_GRAYED), "checked": bool(option & MF_CHECKED)}
        name, shortcut = clean(text)
        node = {"id": None if popup else item_id, "text": text, "name": name, "shortcut": shortcut, "popup": popup,
                "children": [], "separator": name == "" and not popup and item_id == 0, **flags}
        (stack[-1]["children"] if stack else items).append(node)
        if popup:
            stack.append(node)
            if option_end:
                pending_end += 1
            continue
        if option_end:
            if stack:
                stack.pop()
            while pending_end and stack:
                stack.pop()
                pending_end -= 1
            if not stack:
                pending_end = 0
    return items


def parse_toolbar(data: bytes) -> dict:
    """MFC 工具栏资源：版本、位图尺寸、按钮的命令编号列表（-1 是分隔符）。"""
    if len(data) < 12:
        return {}
    version, width, height, count = struct.unpack_from("<HHHH", data, 0)
    ids = [struct.unpack_from("<H", data, 8 + i * 2)[0] for i in range(count)] if version == 1 else []
    return {"version": version, "bitmap_width": width, "bitmap_height": height, "buttons": ids}


def parse_strings(data: bytes, block: int) -> dict[int, str]:
    """字符串表的一块：16 条，每条是「长度 + UTF-16」。"""
    found = {}
    pos = 0
    for slot in range(16):
        if pos + 2 > len(data):
            break
        length = struct.unpack_from("<H", data, pos)[0]
        pos += 2
        text = data[pos:pos + length * 2].decode("utf-16-le", errors="replace")
        pos += length * 2
        if text:
            found[block * 16 + slot] = text
    return found


def parse_dialog(data: bytes) -> dict | None:
    """标准对话框模板：标题、菜单、控件文字。扩展模板（字体等）只取标题与文字。"""
    if len(data) < 18:
        return None
    style, ext = struct.unpack_from("<II", data, 0)
    pos = 16                                   # style, ext, cdit, x, y, cx, cy 各 2/4 字节
    item_count = struct.unpack_from("<H", data, 8)[0]
    pos = 18
    menu, pos = (None, pos + 2) if struct.unpack_from("<H", data, pos)[0] == 0 else read_wide(data, pos + 2)
    if struct.unpack_from("<H", data, pos)[0] == 0:
        pos += 2                               # 没有自定义类
    else:
        _, pos = read_wide(data, pos + 2) if struct.unpack_from("<H", data, pos)[0] != 0xFFFF else (None, pos)
        if struct.unpack_from("<H", data, pos)[0] == 0xFFFF:
            pos += 2
    title, pos = read_wide(data, pos)
    return {"style": style, "count": item_count, "title": title, "menu": menu}


def walk(items: list[dict], path: tuple[str, ...] = ()) -> list[tuple[tuple[str, ...], dict]]:
    """把菜单树摊平：(各级名称路径, 菜单项)。"""
    rows = []
    for item in items:
        name_path = path + (item["name"],)
        if item["popup"]:
            rows.extend(walk(item["children"], name_path))
        else:
            rows.append((path, item))
    return rows


def markdown_menus(items: list[dict], level: int = 0) -> list[str]:
    # 上下文菜单的资源顶层只是一个占位的弹出项：从它的子项开始显示
    if level == 0 and len(items) == 1 and items[0]["popup"]:
        items = items[0]["children"]
    lines = []
    for item in items:
        if item["separator"]:
            lines.append("  " * level + "---")
            continue
        label = (item.get("name_zh") or item["name"]) or item["text"]
        if item.get("name_zh") and item["name"] and item["name"] != item.get("name_zh"):
            label += f"（{item['name']}）"
        if item["shortcut"]:
            label += f"　　`{item['shortcut']}`"
        if item.get("grayed"):
            label += "（默认置灰）"
        suffix = f"　命令 {item['id']}" if item["id"] is not None else ""
        lines.append("  " * level + "- " + label + suffix)
        if item["popup"]:
            lines.extend(markdown_menus(item["children"], level + 1))
    return lines


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--install-dir", default="C:/Program Files (x86)/NetSarang")
    ap.add_argument("--only", default="", help="menus / accelerators / toolbars / strings / dialogs，逗号分隔；默认全部")
    ap.add_argument("--out", default=str(OUT))
    args = ap.parse_args()
    wanted = {w.strip() for w in args.only.split(",") if w.strip()}
    out = Path(args.out)
    out.mkdir(parents=True, exist_ok=True)
    base = Path(args.install_dir)

    targets = [
        ("xshell", base / "Xshell 8" / "Xshell.exe", base / "Xshell 8" / "Languages" / "XshellCHS.dll"),
        ("xftp", base / "Xftp 8" / "Xftp.exe", base / "Xftp 8" / "Languages" / "XftpCHS.dll"),
    ]
    markdown = ["# Xshell 8 / Xftp 8 菜单基线（从程序资源提取）", ""]
    for app, english_path, chinese_path in targets:
        if not english_path.exists():
            print(f"找不到 {english_path}，跳过")
            continue
        english, chinese = load(english_path), load(chinese_path) if chinese_path.exists() else None
        section: dict = {"app": app, "source": str(english_path), "chinese_source": str(chinese_path) if chinese else None}

        # ----- 菜单：英文名取自主程序，中文名取自语言包（资源编号相同）
        en_menus, zh_menus = resources(english, RT_MENU), resources(chinese or english, RT_MENU)
        menus = {}
        for resource_id, data in sorted(en_menus.items()):
            en_tree = parse_menu(data)
            zh_tree = parse_menu(zh_menus[resource_id]) if resource_id in zh_menus else []

            def merge(en_items, zh_items):
                result = []
                for index, item in enumerate(en_items):
                    zh = zh_items[index]["name"] if index < len(zh_items) and zh_items[index] else ""
                    node = dict(item)
                    node["name_en"] = item["name"]
                    node["name_zh"] = zh or item["name"]
                    if item["popup"]:
                        node["children"] = merge(item["children"], zh_items[index]["children"] if index < len(zh_items) else [])
                    result.append(node)
                return result

            menus[str(resource_id)] = merge(en_tree, zh_tree)
        section["menus"] = menus
        main_menu = max(menus.values(), key=lambda tree: len(walk(tree))) if menus else []
        rows = walk(main_menu)

        # ----- 快捷键表：按键 → 命令编号，并尽量对上菜单项（主菜单与各个上下文菜单都查）
        names = {}
        for tree in menus.values():
            for path, item in walk(tree):
                if item["id"] is not None and item["id"] not in names:
                    names[item["id"]] = {"menu_en": list(path), "menu_zh": list(item.get("name_zh") or item["name"]),
                                         "name_en": item["name"], "name_zh": item.get("name_zh") or item["name"]}
        acc_rows = []
        for resource_id, data in sorted(resources(english, RT_ACCELERATOR).items()):
            for row in parse_accelerators(data):
                row.update(names.get(row["command"], {}))
                row["table"] = resource_id
                acc_rows.append(row)
        section["accelerators"] = acc_rows

        # ----- 工具栏：按钮顺序（命令编号），名称从菜单与字符串表里找
        toolbars = {}
        for resource_id, data in sorted(resources(english, RT_TOOLBAR).items()):
            toolbars[str(resource_id)] = parse_toolbar(data)
        section["toolbars"] = toolbars

        # ----- 字符串表
        en_strings, zh_strings = resources(english, RT_STRING), resources(chinese or english, RT_STRING)
        strings = {}
        for block, data in sorted(en_strings.items()):
            en = parse_strings(data, block - 1)
            zh = parse_strings(zh_strings[block], block - 1) if block in zh_strings else {}
            for string_id, text in en.items():
                strings[str(string_id)] = {"en": text, "zh": zh.get(string_id, "")}
        section["strings"] = strings

        # ----- 对话框标题
        dialogs = {}
        for resource_id, data in sorted(resources(english, RT_DIALOG).items()):
            parsed = parse_dialog(data)
            if parsed:
                zh_data = resources(chinese or english, RT_DIALOG).get(resource_id)
                parsed_zh = parse_dialog(zh_data) if zh_data else None
                dialogs[str(resource_id)] = {"title_en": parsed["title"], "title_zh": parsed_zh["title"] if parsed_zh else "",
                                             "control_count": parsed["count"]}
        section["dialogs"] = dialogs

        (out / f"{app}.json").write_text(json.dumps(section, ensure_ascii=False, indent=1), encoding="utf-8")
        acc_count = len(acc_rows)
        menu_count = len(rows)
        print(f"{app}: 菜单 {menu_count} 项，快捷键 {acc_count} 条，工具栏 {len(toolbars)} 个，字符串 {len(strings)} 条，对话框 {len(dialogs)} 个 → {out / (app + '.json')}")

        markdown += [f"## {app}", "", *markdown_menus(main_menu), "", "### 快捷键表", "",
                     "| 按键 | 命令 | 菜单项 |", "|---|---|---|"]
        for row in acc_rows:
            label = row.get("name_zh") or row.get("name_en") or ""
            markdown.append(f"| `{row['key']}` | {row['command']} | {label} |")
        markdown.append("")
    (out / "menus.md").write_text("\n".join(markdown), encoding="utf-8")
    print(f"人读版本 → {out / 'menus.md'}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
