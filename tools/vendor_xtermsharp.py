#!/usr/bin/env python3
"""把 XtermSharp.Net（MIT 许可）的终端仿真引擎与测试复制进本仓库。

用法:
  python tools/vendor_xtermsharp.py                      # 从 .ref/xtermsharp-v0.2.19 复制
  python tools/vendor_xtermsharp.py --upgrade v0.2.20    # 先按新标签下载，再复制

复制规则:
  引擎源码  -> src/MyShell.Terminal/Engine/   （命名空间保持 XtermSharp.Net，便于日后与上游对比）
  版权声明  -> src/MyShell.Terminal/Engine/UPSTREAM-LICENSE / UPSTREAM-NOTICE
  测试与夹具 -> tests/MyShell.Terminal.Tests/
不复制: 包元数据（LibraryInfo.cs）、公开接口基线文件、上游项目文件。
目标目录里已有的同名文件会被覆盖；目标目录里多出来的文件（我们自己的扩展）不动。
"""
import argparse
import shutil
import subprocess
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
DEFAULT_TAG = "v0.2.19"
ENGINE_EXCLUDE = {"LibraryInfo.cs"}
TEST_EXCLUDE_DIRS = {"bin", "obj"}


def copy_tree(src: Path, dst: Path, patterns: list[str], exclude_names: set[str]) -> int:
    count = 0
    for pattern in patterns:
        for path in src.rglob(pattern):
            if not path.is_file():
                continue
            if any(part in TEST_EXCLUDE_DIRS for part in path.parts):
                continue
            if path.name in exclude_names:
                continue
            target = dst / path.relative_to(src)
            target.parent.mkdir(parents=True, exist_ok=True)
            shutil.copy2(path, target)
            count += 1
    return count


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--tag", default=DEFAULT_TAG, help="上游标签，默认 " + DEFAULT_TAG)
    ap.add_argument("--upgrade", help="新的上游标签：先下载再复制")
    args = ap.parse_args()

    tag = args.upgrade or args.tag
    ref_dir = ROOT / ".ref" / f"xtermsharp-{tag}"
    if not ref_dir.exists():
        if not args.upgrade:
            print(f"找不到参考源码目录 {ref_dir}；请先运行：", file=sys.stderr)
            print(f"  python tools/fetch_github_archive.py --owner sokol-44 --repo XtermSharp.Net --ref {tag} --dest {ref_dir}",
                  file=sys.stderr)
            return 2
        cmd = [sys.executable, str(ROOT / "tools" / "fetch_github_archive.py"),
               "--owner", "sokol-44", "--repo", "XtermSharp.Net", "--ref", tag, "--dest", str(ref_dir)]
        subprocess.run(cmd, check=True)

    engine_src = ref_dir / "src" / "XtermSharp.Net"
    tests_src = ref_dir / "tests" / "XtermSharp.Net.Tests"
    if not engine_src.is_dir() or not tests_src.is_dir():
        print("参考源码目录结构与预期不符", file=sys.stderr)
        return 3

    engine_dst = ROOT / "src" / "MyShell.Terminal" / "Engine"
    tests_dst = ROOT / "tests" / "MyShell.Terminal.Tests"
    engine_dst.mkdir(parents=True, exist_ok=True)
    tests_dst.mkdir(parents=True, exist_ok=True)

    n = copy_tree(engine_src, engine_dst, ["*.cs"], ENGINE_EXCLUDE)
    shutil.copy2(engine_src / "LICENSE", engine_dst / "UPSTREAM-LICENSE")
    # NOTICE 在上游仓库根目录，不在引擎目录里
    shutil.copy2(ref_dir / "NOTICE", engine_dst / "UPSTREAM-NOTICE")
    print(f"引擎: 复制 {n} 个源文件到 {engine_dst}")

    n = copy_tree(tests_src, tests_dst, ["*.cs"], set())
    n_fix = copy_tree(tests_src / "Fixtures", tests_dst / "Fixtures", ["*"], set())
    print(f"测试: 复制 {n} 个源文件、{n_fix} 个夹具文件到 {tests_dst}")

    commit = subprocess.run(
        ["git", "ls-remote", f"https://github.com/sokol-44/XtermSharp.Net.git", f"refs/tags/{tag}"],
        capture_output=True, text=True).stdout.split("\t")[0].strip()
    (engine_dst / "PROVENANCE.md").write_text(
        "# 来源说明\n\n"
        f"- 上游仓库: https://github.com/sokol-44/XtermSharp.Net\n"
        f"- 标签: {tag}\n"
        f"- 提交: {commit or '未取到'}\n"
        "- 许可: MIT（见 UPSTREAM-LICENSE 与 UPSTREAM-NOTICE）\n"
        "- 引入方式: tools/vendor_xtermsharp.py\n\n"
        "本目录内的源码保持上游命名空间 `XtermSharp.Net`，便于与上游逐文件对比和合并修复。\n"
        "MyShell 自己的扩展放在 Engine 目录之外（命名空间 `MyShell.Terminal`）。\n",
        encoding="utf-8")
    print(f"已写入 {engine_dst / 'PROVENANCE.md'}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
