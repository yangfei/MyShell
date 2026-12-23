#!/usr/bin/env python3
"""远程桌面（RDP）真机自检的驱动脚本：让 MyShell 以自检模式启动，连一台真实的远程桌面服务器，核对画面嵌入标签、
位置和大小跟随窗口、切标签 / 菜单 / 对话框时让开、断开与重新连接，然后读结果。

用法:
  set MYSHELL_PROBE_PASSWORD=远程桌面的密码
  python tools/rdpcheck/run.py --server 主机 --user 用户名 [--port 3389] [--no-build] [--published]

--published  测发布包里的程序（publish/MyShell.exe 与 publish/RdpHost），不构建
--debug      让远程桌面宿主把连接过程写进日志（不含密码）

结果 rdpcheck.json 与窗口截图（png）放在 tools/rdpcheck/out/ 下。退出码 0 表示每一项都通过。
自检用的是临时数据目录，不碰真实的会话库和设置。脚本与结果里不出现密码；打印时主机与用户名也换成 ***。
依赖: Pillow（把程序截的位图转成 png）
"""
import argparse
import json
import os
import shutil
import subprocess
import sys
import time
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
OUT = ROOT / "tools" / "rdpcheck" / "out"
APP_DLL = ROOT / "src" / "MyShell.App" / "bin" / "Debug" / "net11.0" / "MyShell.dll"
PUBLISHED_EXE = ROOT / "publish" / "MyShell.exe"


def build() -> None:
    """构建 Debug 版（复用 SSH 自测脚本里的 dotnet 路径与构建函数）。"""
    sys.path.insert(0, str(ROOT / "tools" / "sshtest"))
    import run as sshtest
    sshtest.APP_DLL = APP_DLL
    sshtest.build()
    return sshtest.DOTNET


def to_png() -> int:
    """程序截的是位图，转成 png 方便查看。"""
    from PIL import Image
    count = 0
    for bmp in sorted(OUT.glob("*.bmp")):
        with Image.open(bmp) as image:
            image.save(bmp.with_suffix(".png"))
        bmp.unlink()
        count += 1
    return count


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--server", required=True, help="远程桌面服务器")
    parser.add_argument("--user", default="", help="登录用户名")
    parser.add_argument("--port", type=int, default=3389, help="远程桌面端口")
    parser.add_argument("--no-build", action="store_true", help="不重新构建")
    parser.add_argument("--published", action="store_true", help="测发布包里的程序（publish/MyShell.exe），不构建")
    parser.add_argument("--timeout", type=int, default=300, help="最多等多少秒")
    parser.add_argument("--debug", action="store_true", help="让远程桌面宿主把连接过程写进日志（不含密码）")
    options = parser.parse_args()

    if not os.environ.get("MYSHELL_PROBE_PASSWORD"):
        raise SystemExit("没有设置环境变量 MYSHELL_PROBE_PASSWORD（远程桌面的密码）。")

    if options.published:
        if not PUBLISHED_EXE.exists():
            raise SystemExit("找不到发布包里的程序：" + str(PUBLISHED_EXE))
        command = [str(PUBLISHED_EXE)]
    else:
        dotnet = None if options.no_build else build()
        if not APP_DLL.exists():
            raise SystemExit("找不到程序：" + str(APP_DLL))
        if dotnet is None:
            sys.path.insert(0, str(ROOT / "tools" / "sshtest"))
            import run as sshtest
            dotnet = sshtest.DOTNET
        command = [str(dotnet), str(APP_DLL)]
    command += ["--uiprobe", str(OUT), "--rdpcheck", options.server, "--rdpuser", options.user, "--port", str(options.port)]

    if OUT.exists():
        shutil.rmtree(OUT)
    OUT.mkdir(parents=True)
    environment = dict(os.environ)
    if options.debug:
        environment["MYSHELL_RDP_DEBUG"] = str(OUT / "rdphost.log")
    with open(OUT / "app.log", "w", encoding="utf-8") as log:
        process = subprocess.Popen(command, stdout=log, stderr=subprocess.STDOUT, cwd=str(ROOT), env=environment)
        deadline = time.time() + options.timeout
        while process.poll() is None and time.time() < deadline:
            time.sleep(0.2)
        if process.poll() is None:
            process.kill()
            print("自检超时，已结束进程")
            return 2
    shutil.rmtree(OUT / "data", ignore_errors=True)
    print(f"截图 {to_png()} 张")

    result_path = OUT / "rdpcheck.json"
    if not result_path.exists():
        print("自检没有写出结果。程序日志的最后几行：")
        print((OUT / "app.log").read_text(encoding="utf-8", errors="replace")[-3000:])
        return 2
    result = json.loads(result_path.read_text(encoding="utf-8"))
    print(f"通过 {result['passed']} 项，失败 {result['failed']} 项")
    secrets = [options.server] + ([options.user] if options.user else [])
    for item in result["results"]:
        detail = item["detail"]
        for secret in secrets:
            detail = detail.replace(secret, "***")
        print(f"  {'通过' if item['passed'] else '失败'}  {item['name']}：{detail}")
    return 0 if result["failed"] == 0 and result["passed"] > 0 else 1


if __name__ == "__main__":
    sys.exit(main())
