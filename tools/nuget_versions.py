#!/usr/bin/env python3
"""查询 NuGet 包的版本列表。

用法:
  python tools/nuget_versions.py AwAUI SSH.NET ...
  python tools/nuget_versions.py --has 0.3.8 AwAUI AwAUI.Markup ...

不带 --has 时，每个包打印最新稳定版、最新预览版和最近 5 个版本；
带 --has 时，只报告每个包是否存在该版本。
"""
import argparse
import json
import sys
import urllib.request

INDEX = "https://api.nuget.org/v3-flatcontainer/{id}/index.json"


def fetch_versions(package_id: str) -> list[str]:
    url = INDEX.format(id=package_id.lower())
    with urllib.request.urlopen(url, timeout=30) as resp:
        return json.load(resp)["versions"]


def is_stable(version: str) -> bool:
    return "-" not in version


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("packages", nargs="+")
    ap.add_argument("--has", help="检查这些包是否存在指定版本")
    ap.add_argument("--recent", type=int, default=5, help="不带 --has 时显示最近几个版本")
    args = ap.parse_args()

    missing = []
    for pid in args.packages:
        try:
            versions = fetch_versions(pid)
        except Exception as ex:  # 网络错误或包不存在
            print(f"{pid}: 查询失败（{ex}）")
            missing.append(pid)
            continue
        if args.has:
            ok = args.has in versions
            print(f"{pid}: {args.has} {'存在' if ok else '不存在'}")
            if not ok:
                missing.append(pid)
            continue
        stable = [v for v in versions if is_stable(v)]
        prerelease = [v for v in versions if not is_stable(v)]
        latest_stable = stable[-1] if stable else "无"
        latest_pre = prerelease[-1] if prerelease else "无"
        recent = ", ".join(versions[-args.recent:])
        print(f"{pid}: 最新稳定 {latest_stable}，最新预览 {latest_pre}，共 {len(versions)} 个；最近: {recent}")

    return 1 if missing else 0


if __name__ == "__main__":
    sys.exit(main())
