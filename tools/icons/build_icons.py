#!/usr/bin/env python3
"""从 assets/myshell.svg 中内嵌的熊猫原图和圆形裁切路径生成程序图标。

用法:
  python tools/icons/build_icons.py            生成 assets/myshell.ico、assets/icons/*.png 与预览图
  python tools/icons/build_icons.py --preview  只出预览图（tools/icons/out/icon-preview.png）

图标文件（ico）里小尺寸放未压缩的位图，大尺寸放压缩过的，兼容性最好。
依赖: Pillow、resvg-py
"""
import argparse
import io
import struct
from pathlib import Path

import resvg_py
from PIL import Image

ROOT = Path(__file__).resolve().parents[2]
ASSETS = ROOT / "assets"
OUT = ROOT / "tools" / "icons" / "out"

SIZES = [16, 20, 24, 32, 40, 48, 64, 128, 256]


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
    width, height = 1444, 504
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
    # 先按原图大小渲染圆形图标，各尺寸都从同一份原图缩放，避免逐级缩放损失细节。
    png = resvg_py.svg_to_bytes(svg_path=str(ASSETS / "myshell.svg"), skip_system_fonts=True)
    with Image.open(io.BytesIO(png)) as source:
        icon = source.convert("RGBA")
    images = {size: icon.resize((size, size), Image.LANCZOS) for size in SIZES}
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
