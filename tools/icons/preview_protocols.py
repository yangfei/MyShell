#!/usr/bin/env python3
"""把会话类型的彩色图标（src/MyShell.App/Assets/protocols/*.svg）画成预览图：tools/icons/out/protocol-preview.png。

只认这几个文件里用到的画法（圆角矩形、圆、只含直线段的路径、描边与填充），够核对效果就行。
上排是程序里的实际尺寸（15 像素，放大 6 倍看），下排是 24 与 48 像素原样。
依赖: Pillow
"""
import re
import xml.etree.ElementTree as ElementTree
from pathlib import Path

from PIL import Image, ImageDraw

ROOT = Path(__file__).resolve().parents[2]
ICONS = ROOT / "src" / "MyShell.App" / "Assets" / "protocols"
OUT = ROOT / "tools" / "icons" / "out"
SUPERSAMPLE = 8
NAMES = ["ssh", "telnet", "rlogin", "local", "serial", "sftp", "ftp", "ftps", "rdp"]


def color(value, fallback=None):
    if value in (None, "", "none"):
        return fallback
    value = value.strip()
    if value.startswith("#"):
        digits = value[1:]
        if len(digits) == 3:
            digits = "".join(c * 2 for c in digits)
        return tuple(int(digits[i:i + 2], 16) for i in (0, 2, 4)) + (255,)
    return fallback


def numbers(text: str) -> list[float]:
    return [float(v) for v in re.findall(r"-?\d*\.?\d+(?:e-?\d+)?", text)]


def path_points(data: str) -> list[list[tuple[float, float]]]:
    """把路径数据拆成几段折线：只支持 M/L/H/V（大小写都认）和 Z。"""
    tokens = re.findall(r"[MLHVZmlhvz]|-?\d*\.?\d+(?:e-?\d+)?", data)
    subpaths: list[list[tuple[float, float]]] = []
    current: list[tuple[float, float]] = []
    x = y = 0.0
    start = (0.0, 0.0)
    index = 0
    while index < len(tokens):
        command = tokens[index]
        index += 1
        if command in "Zz":
            if current:
                current.append(start)
            continue
        while True:
            if command in "Mm":
                nx, ny = float(tokens[index]), float(tokens[index + 1])
                index += 2
                if command == "m":
                    nx, ny = x + nx, y + ny
                if current:
                    subpaths.append(current)
                current = [(nx, ny)]
                x, y = start = nx, ny
                command = "L" if command == "M" else "l"
            elif command in "Ll":
                nx, ny = float(tokens[index]), float(tokens[index + 1])
                index += 2
                x, y = (x + nx, y + ny) if command == "l" else (nx, ny)
                current.append((x, y))
            elif command in "Hh":
                nx = float(tokens[index])
                index += 1
                x = x + nx if command == "h" else nx
                current.append((x, y))
            elif command in "Vv":
                ny = float(tokens[index])
                index += 1
                y = y + ny if command == "v" else ny
                current.append((x, y))
            else:
                raise ValueError("不认识的路径命令：" + command)
            # 同一个命令后面还跟着数字就是重复这个命令
            if index >= len(tokens) or tokens[index] in "MLHVZmlhvz":
                break
    if current:
        subpaths.append(current)
    return subpaths


def style(node, inherited: dict) -> dict:
    result = dict(inherited)
    for key in ("fill", "stroke", "stroke-width", "stroke-linecap", "stroke-linejoin", "opacity"):
        if node.get(key) is not None:
            result[key] = node.get(key)
    return result


def paint(draw: ImageDraw.ImageDraw, node, scale: float, inherited: dict) -> None:
    """按先后的顺序画一个节点（先描边后填充，避免填充盖住圆角）。"""
    name = node.tag.split("}")[-1]
    current = style(node, inherited)
    fill = None if current.get("fill") in (None, "", "none") else color(current.get("fill"))
    stroke = None if current.get("stroke") in (None, "", "none") else color(current.get("stroke"))
    width = float(current.get("stroke-width", "1")) * scale
    tag = name
    if tag in ("g", "svg"):
        for child in node:
            paint(draw, child, scale, current)
        return
    shapes: list = []
    if tag == "rect":
        x, y = float(node.get("x", 0)), float(node.get("y", 0))
        w, h = float(node.get("width")), float(node.get("height"))
        radius = float(node.get("rx", 0))
        shapes.append(("roundrect", (x * scale, y * scale, (x + w) * scale, (y + h) * scale), radius * scale))
    elif tag == "circle":
        cx, cy, r = float(node.get("cx")), float(node.get("cy")), float(node.get("r"))
        shapes.append(("ellipse", ((cx - r) * scale, (cy - r) * scale, (cx + r) * scale, (cy + r) * scale), 0.0))
    elif tag == "path":
        for points in path_points(node.get("d")):
            shapes.append(("line", [(px * scale, py * scale) for px, py in points], 0.0))
    else:
        raise ValueError("不认识的元素：" + tag)
    for kind, shape, radius in shapes:
        if kind == "line":
            if len(shape) < 2:
                continue
            if stroke is not None:
                draw.line(shape, fill=stroke, width=max(1, int(round(width))), joint="curve")
                if current.get("stroke-linecap") == "round":
                    half = width / 2
                    for px, py in (shape[0], shape[-1]):
                        draw.ellipse((px - half, py - half, px + half, py + half), fill=stroke)
        else:
            thickness = max(1, int(round(width)))
            if kind == "ellipse":
                if fill is not None:
                    draw.ellipse(shape, fill=fill)
                if stroke is not None:
                    draw.ellipse(shape, outline=stroke, width=thickness)
            else:
                if fill is not None:
                    draw.rounded_rectangle(shape, radius=radius, fill=fill)
                if stroke is not None:
                    draw.rounded_rectangle(shape, radius=radius, outline=stroke, width=thickness)


def render(path: Path, size: int) -> Image.Image:
    root = ElementTree.parse(path).getroot()
    view = [float(v) for v in root.get("viewBox").split()]
    side = size * SUPERSAMPLE
    scale = side / view[2]
    image = Image.new("RGBA", (side, side), (0, 0, 0, 0))
    paint(ImageDraw.Draw(image), root, scale, {"fill": "#000000"})
    return image.resize((size, size), Image.LANCZOS)


def main() -> int:
    zoom = 6
    cell_w, cell_h = 150, 190
    width, height = cell_w * len(NAMES), cell_h * 2
    sheet = Image.new("RGBA", (width, height), (243, 244, 246, 255))
    sheet.paste(Image.new("RGBA", (width, height // 2), (30, 32, 38, 255)), (0, 0))
    for column, name in enumerate(NAMES):
        path = ICONS / (name + ".svg")
        x = column * cell_w
        # 上半深色背景：程序里的实际尺寸（15 像素）放大 6 倍
        actual = render(path, 15)
        sheet.alpha_composite(actual.resize((15 * zoom, 15 * zoom), Image.NEAREST), (x + 30, 30))
        sheet.alpha_composite(actual, (x + 18, 120))
        sheet.alpha_composite(render(path, 20), (x + 45, 118))
        # 下半浅色背景：同样再来一遍
        base = height // 2
        sheet.alpha_composite(actual.resize((15 * zoom, 15 * zoom), Image.NEAREST), (x + 30, base + 30))
        sheet.alpha_composite(render(path, 24), (x + 50, base + 118))
        sheet.alpha_composite(render(path, 48), (x + 88, base + 106))
    OUT.mkdir(parents=True, exist_ok=True)
    sheet.save(OUT / "protocol-preview.png")
    print("预览图：" + str(OUT / "protocol-preview.png"))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
