#!/usr/bin/env python3
"""生成说明文档用的演示截图：起本机的测试服务端 → 让 MyShell 以演示截图模式启动，用一套虚构的会话把界面摆成几种样子并截图
→ 把图存进 docs/screenshots/。

用法:
  python tools/screenshots/run.py             先构建再跑
  python tools/screenshots/run.py --no-build  不构建

截图里不连任何真实的机器：终端连的是本机测试服务端，屏幕内容是演示文字，地址和用户名都是文档里保留的示例值。
依赖: paramiko（本机测试服务端）
"""
import argparse
import os
import shutil
import subprocess
import sys
import time
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "tools" / "sshtest"))
import run as sshtest  # noqa: E402  复用 dotnet 路径、构建函数和起服务端

sys.stdout.reconfigure(encoding="utf-8")
APP_DLL = ROOT / "src" / "MyShell.App" / "bin" / "Debug" / "net11.0" / "MyShell.dll"
sshtest.APP_DLL = APP_DLL
WORK = ROOT / "tools" / "screenshots" / "work"
SCREENSHOTS = ROOT / "docs" / "screenshots"

REMOTE_FILES = {
    "README.md": "# shop 服务（演示）\n\n这是一个演示用的目录，截图时显示在文件传输窗口的远端一栏。\n",
    "deploy.sh": "#!/usr/bin/env bash\nset -euo pipefail\necho '拉取镜像并滚动发布……（演示）'\n",
    "docker-compose.yml": "services:\n  api:\n    image: registry.example.com/shop/api:1.8.2\n    restart: always\n",
    "nginx.conf": "server {\n    listen 80;\n    server_name shop.example.com;\n    location / { proxy_pass http://127.0.0.1:8080; }\n}\n",
    ".env.example": "DATABASE_URL=postgres://shop@127.0.0.1:5432/shop\nREDIS_URL=redis://127.0.0.1:6379/0\n",
}
LOCAL_FILES = {
    "部署文档.md": "# 发布步骤\n\n1. 备份数据库\n2. 上传新的发布包\n3. 执行 deploy.sh\n4. 检查健康检查地址\n",
    "备份脚本.sh": "#!/usr/bin/env bash\npg_dump -Fc shop > /data/backups/shop-$(date +%F).dump\n",
    "发布包/说明.txt": "演示用的空目录：发布包放在这里。\n",
    "配置备份/nginx.conf.bak": "# 上周的 nginx 配置备份\n",
    "配置备份/docker-compose.yml.bak": "# 上周的编排文件备份\n",
}
REMOTE_DIRECTORIES = ["backups", "logs"]


def prepare(work: Path) -> Path:
    """准备远端（测试服务端的根目录）和本地（演示文件夹）两边的演示文件，返回本地演示文件夹。"""
    if work.exists():
        shutil.rmtree(work)
    remote = work / "sftp"
    local = work / "本地项目"
    for name in REMOTE_DIRECTORIES:
        (remote / name).mkdir(parents=True)
    for name, text in REMOTE_FILES.items():
        path = remote / name
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_text(text, encoding="utf-8")
    for name, text in LOCAL_FILES.items():
        path = local / name
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_text(text, encoding="utf-8")
    return local


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--no-build", action="store_true", help="不重新构建")
    parser.add_argument("--timeout", type=int, default=180, help="最多等多少秒")
    options = parser.parse_args()

    if not options.no_build:
        sshtest.build()
    if not APP_DLL.exists():
        raise SystemExit("找不到程序：" + str(APP_DLL))
    local_demo = prepare(WORK)
    out = WORK / "out"
    out.mkdir(parents=True)
    server, port = sshtest.start_server(WORK, 0, WORK / "sftp", [])
    print(f"测试服务端监听 127.0.0.1:{port}", flush=True)
    try:
        log = open(out / "app.log", "w", encoding="utf-8")
        process = subprocess.Popen([str(sshtest.DOTNET), str(APP_DLL), "--uiprobe", str(out), "--shots", str(SCREENSHOTS),
                                    "--port", str(port), "--password", sshtest.PASSWORD, "--local-demo", str(local_demo)],
                                   stdout=log, stderr=subprocess.STDOUT, cwd=str(ROOT))
        deadline = time.time() + options.timeout
        while process.poll() is None and time.time() < deadline:
            time.sleep(0.2)
        log.close()
        if process.poll() is None:
            process.kill()
            print("截图超时，已结束进程")
        text = (out / "app.log").read_text(encoding="utf-8", errors="replace")
    finally:
        server.terminate()
        try:
            server.wait(timeout=5)
        except subprocess.TimeoutExpired:
            server.kill()
        shutil.rmtree(WORK, ignore_errors=True)
    print("\n".join(line for line in text.splitlines() if "演示截图" in line or "出错" in line))
    shots = sorted(path.name for path in SCREENSHOTS.glob("*.png"))
    print(f"截图 {len(shots)} 张：" + "、".join(shots))
    return 0 if len(shots) >= 7 and "截图结束" in text else 1


if __name__ == "__main__":
    sys.exit(main())
