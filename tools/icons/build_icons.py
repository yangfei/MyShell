#!/usr/bin/env python3
"""生成 MyShell 的程序图标：蓝青渐变的圆角方块，白色的终端提示符「>」加一对上下箭头（文件传输）。

用法:
  python tools/icons/build_icons.py            生成 assets/myshell.ico、assets/icons/*.png 与预览图
  python tools/icons/build_icons.py --preview  只出预览图（tools/icons/out/icon-preview.png）

每个尺寸单独按 16 倍超采样画一遍再缩小：小尺寸的线条按比例加粗、细节按尺寸精简，16 像素时也看得清。
图标文件（ico）里小尺寸放未压缩的位图，大尺寸放压缩过的，兼容性最好。
依赖: Pillow、numpy
"""
import argparse
import io
import math
import struct
from pathlib import Path

import numpy
from PIL import Image, ImageDraw

ROOT = Path(__file__).resolve().parents[2]
ASSETS = ROOT / "assets"
OUT = ROOT / "tools" / "icons" / "out"

TOP_LEFT = (0x2F, 0x74, 0xF0)      # 左上的蓝
BOTTOM_RIGHT = (0x08, 0xA9, 0xC9)  # 右下的青
UNIT = 1024.0                      # 设计坐标系的边长，下面的尺寸都按它给
SUPERSAMPLE = 16
SIZES = [16, 20, 24, 32, 40, 48, 64, 128, 256]


def gradient_square(size: int, radius: float) -> Image.Image:
    """对角渐变的圆角方块（带透明通道），四周留一点空隙。"""
    side = int(round(size * 0.96))
    y, x = numpy.mgrid[0:side, 0:side].astype(numpy.float32)
    # 左上到右下的渐变，再在左上方加一团柔和高光
    t = numpy.clip((x + y) / (2.0 * (side - 1)), 0.0, 1.0)
    glow = numpy.exp(-(((x - side * 0.18) / (side * 0.62)) ** 2 + ((y - side * 0.10) / (side * 0.55)) ** 2))
    strength = numpy.clip(t * 0.92 - glow * 0.30, 0.0, 1.0)[..., None]
    first = numpy.array(TOP_LEFT, dtype=numpy.float32)
    second = numpy.array(BOTTOM_RIGHT, dtype=numpy.float32)
    colors = first * (1.0 - strength) + second * strength
    alpha = numpy.full((side, side, 1), 255.0, dtype=numpy.float32)
    square = numpy.concatenate((colors, alpha), axis=2).astype(numpy.uint8)
    image = Image.fromarray(square, "RGBA")
    mask = Image.new("L", (side, side), 0)
    ImageDraw.Draw(mask).rounded_rectangle((0, 0, side - 1, side - 1), radius=radius * side / size, fill=255)
    image.putalpha(mask)
    canvas = Image.new("RGBA", (size, size), (0, 0, 0, 0))
    offset = (size - side) // 2
    canvas.paste(image, (offset, offset))
    return canvas


def rounded_polyline(draw: ImageDraw.ImageDraw, points, width: float, fill) -> None:
    """圆头的粗折线。"""
    half = width / 2
    draw.line(points, fill=fill, width=int(round(width)), joint="curve")
    for x, y in (points[0], points[-1]):
        draw.ellipse((x - half, y - half, x + half, y + half), fill=fill)


def arrow(draw: ImageDraw.ImageDraw, x: float, top: float, bottom: float, width: float, head: float, fill, upward: bool) -> None:
    """一根带箭头的竖线。upward 为真时箭头在上端。尖端的圆头往外伸出线宽的一半。"""
    tip = top + head if upward else bottom - head
    rounded_polyline(draw, [(x, tip), (x, bottom if upward else top)], width, fill)
    shoulder = head * 0.78
    rounded_polyline(draw, [(x - shoulder, tip + (shoulder if upward else -shoulder)), (x, tip),
                            (x + shoulder, tip + (shoulder if upward else -shoulder))], width, fill)


def render(size: int) -> Image.Image:
    """画一个尺寸的图标（返回 size×size 的 RGBA）。"""
    side = size * SUPERSAMPLE
    image = gradient_square(side, 228)
    draw = ImageDraw.Draw(image)
    white = (255, 255, 255, 255)
    u = side / UNIT
    if size >= 24:
        # 「>」在左，一对上下箭头在右（终端 + 文件传输）
        stroke = 104 * u
        rounded_polyline(draw, [(210 * u, 396 * u), (350 * u, 512 * u), (210 * u, 628 * u)], stroke, white)
        line = 66 * u
        arrow(draw, 546 * u, 370 * u, 654 * u, line, 88 * u, white, upward=True)
        arrow(draw, 766 * u, 370 * u, 654 * u, line, 88 * u, white, upward=False)
    else:
        # 很小的时候箭头看不清：用「>」加一条短横线（终端提示符 >_）
        stroke = 150 * u
        rounded_polyline(draw, [(196 * u, 308 * u), (392 * u, 512 * u), (196 * u, 716 * u)], stroke, white)
        rounded_polyline(draw, [(520 * u, 690 * u), (824 * u, 690 * u)], stroke, white)
    return image.resize((size, size), Image.LANCZOS)


def bmp_bytes(image: Image.Image) -> bytes:
    """图标文件里一项的未压缩位图：信息头（高度记两倍）+ 自底向上的像素 + 透明的掩码。"""
    width, height = image.size
    pixels = image.load()
    rows = bytearray()
    mask_rows = bytearray()
    for y in range(height - 1, -1, -1):
        mask_row = bytearray()
        byte = 0
        bit = 0
        for x in range(width):
            red, green, blue, alpha = pixels[x, y]
            rows += bytes((blue, green, red, alpha))
            byte = (byte << 1) | (0 if alpha else 1)
            bit += 1
            if bit == 8:
                mask_row.append(byte)
                byte, bit = 0, 0
        if bit:
            mask_row.append(byte << (8 - bit))
        while len(mask_row) % 4:
            mask_row.append(0)
        mask_rows += mask_row
    header = struct.pack("<IiiHHIIiiII", 40, width, height * 2, 1, 32, 0, len(rows) + len(mask_rows), 0, 0, 0, 0)
    return header + bytes(rows) + bytes(mask_rows)


def png_bytes(image: Image.Image) -> bytes:
    buffer = io.BytesIO()
    image.save(buffer, format="PNG", optimize=True)
    return buffer.getvalue()


def build_ico(images: dict) -> bytes:
    """把各尺寸的图标打进一个图标文件：128 像素以下用位图，再大的用压缩格式。"""
    entries = []
    data = bytearray()
    offset = 6 + 16 * len(images)
    for size in sorted(images):
        payload = png_bytes(images[size]) if size >= 128 else bmp_bytes(images[size])
        entries.append(struct.pack("<BBBBHHII", 0 if size == 256 else size, 0 if size == 256 else size, 0, 0, 1, 32, len(payload), offset))
        data += payload
        offset += len(payload)
    return struct.pack("<HHH", 0, 1, len(images)) + b"".join(entries) + bytes(data)


def preview(images: dict) -> Image.Image:
    """预览：左边浅色背景、右边深色背景。上排小尺寸放大 3 倍，下排大尺寸原样。"""
    scale = 3
    small = [16, 20, 24, 32, 40, 48]
    width, height = 1080, 700
    sheet = Image.new("RGBA", (width, height), (243, 244, 246, 255))
    sheet.paste(Image.new("RGBA", (width // 2, height), (30, 32, 38, 255)), (width // 2, 0))

    def put(icon: Image.Image, x: int, y: int) -> None:
        sheet.alpha_composite(icon, (x, y))
        sheet.alpha_composite(icon, (x + width // 2, y))

    x, y = 26, 26
    for size in small:
        icon = images[size].resize((size * scale, size * scale), Image.NEAREST)
        put(icon, x, y)
        x += size * scale + 26
    put(images[64], 26, 220)
    put(images[128], 130, 220)
    put(images[256], 290, 220)
    return sheet


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--preview", action="store_true", help="只出预览图")
    options = parser.parse_args()
    images = {size: render(size) for size in SIZES}
    OUT.mkdir(parents=True, exist_ok=True)
    preview(images).save(OUT / "icon-preview.png")
    print("预览图：" + str(OUT / "icon-preview.png"))
    if options.preview:
        return 0
    (ASSETS / "icons").mkdir(parents=True, exist_ok=True)
    for size, image in images.items():
        image.save(ASSETS / "icons" / f"myshell-{size}.png", optimize=True)
    (ASSETS / "myshell.ico").write_bytes(build_ico(images))
    print("图标文件：" + str(ASSETS / "myshell.ico"))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
