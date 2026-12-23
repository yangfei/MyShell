#!/usr/bin/env python3
"""界面探针的驱动脚本：生成测试密钥 → 起本机的测试服务端 → 让 MyShell 以探针模式启动并自己驱动界面 → 读结果。

用法:
  python tools/uiprobe/run.py             先构建再跑
  python tools/uiprobe/run.py --no-build  不构建
  python tools/uiprobe/run.py --keep      跑完保留数据目录

截图与 result.json 放在 tools/uiprobe/out/ 下。退出码 0 表示探针每一项都通过。
"""
import argparse
import json
import shutil
import subprocess
import sys
import time
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "tools" / "sshtest"))
import run as sshtest  # noqa: E402  复用起服务端与生成密钥的那几段

sys.stdout.reconfigure(encoding="utf-8")
OUT = ROOT / "tools" / "uiprobe" / "out"
APP_DLL = ROOT / "src" / "MyShell.App" / "bin" / "Debug" / "net11.0" / "MyShell.dll"
sshtest.APP_DLL = APP_DLL  # 构建函数里用的是这个路径


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--no-build", action="store_true", help="不重新构建")
    parser.add_argument("--port", type=int, default=0, help="测试服务端的端口，默认随机")
    parser.add_argument("--keep", action="store_true", help="跑完保留数据目录")
    parser.add_argument("--timeout", type=int, default=120, help="最多等多少秒")
    options = parser.parse_args()

    if not options.no_build:
        sshtest.build()
    if not APP_DLL.exists():
        raise SystemExit("找不到程序：" + str(APP_DLL))

    work = ROOT / "tools" / "uiprobe" / "work"
    if work.exists():
        shutil.rmtree(work)
    (work / "sftp").mkdir(parents=True)
    # 文件标签的探针步骤要看远端 SFTP 根目录里的内容：放几个测试文件和一个子文件夹（与 tools/sshtest/run.py 一致）
    for index in range(5):
        (work / "sftp" / f"file{index}.txt").write_text(f"测试文件 {index}\n", encoding="utf-8")
    (work / "sftp" / "子目录").mkdir()
    (work / "sftp" / "docs").mkdir()
    if OUT.exists():
        shutil.rmtree(OUT)
    OUT.mkdir(parents=True)

    keys = sshtest.make_keys(work)
    server, port = sshtest.start_server(work, options.port, work / "sftp", keys)
    print(f"测试服务端监听 127.0.0.1:{port}", flush=True)
    try:
        log = open(OUT / "app.log", "w", encoding="utf-8")
        process = subprocess.Popen([str(sshtest.DOTNET), str(APP_DLL), "--uiprobe", str(OUT), "--port", str(port), "--password", sshtest.PASSWORD],
                                   stdout=log, stderr=subprocess.STDOUT, cwd=str(ROOT))
        deadline = time.time() + options.timeout
        while process.poll() is None and time.time() < deadline:
            time.sleep(0.2)
        if process.poll() is None:
            process.kill()
            print("探针超时，已结束进程")
            return 2
    finally:
        server.terminate()
        try:
            server.wait(timeout=5)
        except subprocess.TimeoutExpired:
            server.kill()
        if not options.keep and work.exists():
            shutil.rmtree(work, ignore_errors=True)
        # 探针最后会从这台机器的 Xshell / Xftp 里真的导入一遍会话（保存过的密码按当前用户重新加密）：
        # 那是用户的真实数据，跑完就从探针的数据目录里删掉，不留在盘上
        shutil.rmtree(OUT / "data", ignore_errors=True)

    result_path = OUT / "result.json"
    if not result_path.exists():
        print("探针没有写出结果。程序日志的最后几行：")
        print((OUT / "app.log").read_text(encoding="utf-8", errors="replace")[-3000:])
        return 2
    result = json.loads(result_path.read_text(encoding="utf-8"))
    print(f"截图 {len(result['shots'])} 张；通过 {result['passed']} 项，失败 {result['failed']} 项")
    for item in result["results"]:
        print(f"  {'通过' if item['passed'] else '失败'}  {item['name']}：{item['detail']}")
    return 0 if result["failed"] == 0 and result["passed"] > 0 else 1


if __name__ == "__main__":
    sys.exit(main())
