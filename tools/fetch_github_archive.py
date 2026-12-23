#!/usr/bin/env python3
"""下载 GitHub 仓库的源码压缩包并解压到指定目录。

用法:
  python tools/fetch_github_archive.py --owner AwAUI --repo AwAUI --ref v0.3.8 --dest .ref/awaui-v0.3.8
  python tools/fetch_github_archive.py --url https://codeload.github.com/o/r/zip/refs/heads/main --dest .ref/r-main

--ref 可以是标签名；要下载分支请直接用 --url（refs/heads/<分支>）。
目标目录必须不存在或为空，避免覆盖已有文件。
"""
import argparse
import shutil
import sys
import tempfile
import urllib.request
import zipfile
from pathlib import Path, PurePosixPath


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--owner")
    ap.add_argument("--repo")
    ap.add_argument("--ref")
    ap.add_argument("--url")
    ap.add_argument("--dest", required=True)
    args = ap.parse_args()

    url = args.url or f"https://codeload.github.com/{args.owner}/{args.repo}/zip/refs/tags/{args.ref}"
    dest = Path(args.dest)
    if dest.exists() and any(dest.iterdir()):
        print(f"目标目录非空，拒绝覆盖: {dest}", file=sys.stderr)
        return 2
    dest.mkdir(parents=True, exist_ok=True)

    dest_root = dest.resolve()
    with tempfile.TemporaryDirectory() as tmp:
        archive = Path(tmp) / "src.zip"
        print(f"下载 {url}")
        with urllib.request.urlopen(url, timeout=180) as resp, open(archive, "wb") as out:
            shutil.copyfileobj(resp, out)
        print(f"压缩包 {archive.stat().st_size / 1024:.0f} KB")

        count = 0
        with zipfile.ZipFile(archive) as zf:
            members = [m for m in zf.infolist() if not m.is_dir()]
            roots = {PurePosixPath(m.filename).parts[0] for m in members}
            if len(roots) != 1:
                print(f"压缩包顶层目录不唯一: {roots}", file=sys.stderr)
                return 3
            for member in members:
                # 去掉压缩包最外层的 "<仓库>-<引用>/" 目录
                rel = PurePosixPath(member.filename).parts[1:]
                if not rel:
                    continue
                target = dest.joinpath(*rel)
                if not target.resolve().is_relative_to(dest_root):
                    print(f"跳过越界路径: {member.filename}", file=sys.stderr)
                    continue
                target.parent.mkdir(parents=True, exist_ok=True)
                with zf.open(member) as src, open(target, "wb") as out:
                    shutil.copyfileobj(src, out)
                count += 1
        print(f"已解压 {count} 个文件到 {dest}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
