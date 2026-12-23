#!/usr/bin/env python3
"""实验 3 的联调脚本：生成测试密钥 → 起测试服务端 → 跑 MyShell 的连接层自测 → 按服务端日志核对。

用法:
  python tools/sshtest/run.py            构建后跑一遍（先用 dotnet11 构建，再跑）
  python tools/sshtest/run.py --no-build 不构建

退出码 0 表示自测与日志核对全部通过。
"""
import argparse
import json
import os
import shutil
import subprocess
import sys
import tempfile
import time
from pathlib import Path
sys.stdout.reconfigure(encoding="utf-8")

ROOT = Path(__file__).resolve().parents[2]
# 优先用环境变量 MYSHELL_DOTNET，其次本机私有安装的 .NET 11 SDK，最后 PATH 里的 dotnet。
_LOCAL_DOTNET = Path(os.environ.get("LOCALAPPDATA", "")) / "Microsoft" / "dotnet11" / "dotnet.exe"
DOTNET = Path(os.environ.get("MYSHELL_DOTNET") or (_LOCAL_DOTNET if _LOCAL_DOTNET.exists() else "dotnet"))
APP_DLL = ROOT / "src" / "MyShell.App" / "bin" / "Debug" / "net11.0" / "MyShell.dll"
SERVER = ROOT / "tools" / "sshtest" / "server.py"
PASSWORD = "secret"
INTERACTIVE_CODE = "424242"
RAW_MAGIC_LENGTH = len("MYSHRAW")


def make_keys(work: Path) -> list[Path]:
    """生成两把测试私钥（Ed25519，一把没有口令，一把口令为 keypass），都是 OpenSSH 格式。"""
    from cryptography.hazmat.primitives import serialization
    from cryptography.hazmat.primitives.asymmetric import ed25519

    public_keys = []
    for name, passphrase in (("id_ed25519_test", None), ("id_ed25519_locked_test", b"keypass")):
        key = ed25519.Ed25519PrivateKey.generate()
        encryption = serialization.NoEncryption() if passphrase is None else serialization.BestAvailableEncryption(passphrase)
        (work / name).write_bytes(key.private_bytes(serialization.Encoding.PEM, serialization.PrivateFormat.OpenSSH, encryption))
        public = work / f"{name}.pub"
        public.write_bytes(key.public_key().public_bytes(serialization.Encoding.OpenSSH, serialization.PublicFormat.OpenSSH))
        public_keys.append(public)
    return public_keys


def build() -> None:
    print("构建……", flush=True)
    done = subprocess.run([DOTNET, "build", str(ROOT / "MyShell.slnx"), "-c", "Debug", "-v", "q", "-nologo"],
                          cwd=ROOT, capture_output=True, text=True, encoding="utf-8", errors="replace")
    if done.returncode != 0:
        print(done.stdout[-4000:])
        print(done.stderr[-2000:])
        raise SystemExit("构建失败")


def start_server(work: Path, port: int, sftp_root: Path, public_keys: list[Path], debug: bool = False) -> tuple[subprocess.Popen, int]:
    ready = work / "ready.txt"
    if ready.exists():
        ready.unlink()
    log = work / "server.log"
    command = [sys.executable, str(SERVER), "--port", str(port), "--ready", str(ready), "--log", str(log),
               "--root", str(sftp_root), "--user", "tester", "--password", PASSWORD,
               "--interactive-only-user", "interactive", "--interactive-code", INTERACTIVE_CODE]
    for public in public_keys:
        command += ["--pubkey", str(public)]
    if debug:
        command.append("--debug")
    output = open(work / "server.out", "w", encoding="utf-8")
    process = subprocess.Popen(command, stdout=output, stderr=subprocess.STDOUT, cwd=str(work))
    deadline = time.time() + 30
    while time.time() < deadline:
        if ready.exists() and ready.read_text(encoding="utf-8").strip():
            return process, int(ready.read_text(encoding="utf-8").strip())
        if process.poll() is not None:
            raise SystemExit("测试服务端启动失败：\n" + (work / "server.out").read_text(encoding="utf-8")[-2000:])
        time.sleep(0.05)
    raise SystemExit("等测试服务端就绪超时")


def load_events(path: Path) -> list[dict]:
    if not path.exists():
        return []
    return [json.loads(line) for line in path.read_text(encoding="utf-8").splitlines() if line.strip()]


def check_server_log(events: list[dict], port: int, scenarios: list[dict], work_dir: Path, full: bool = True) -> list[tuple[bool, str]]:
    """按服务端日志核对客户端那边看不到的事情：认证了几次、文件传输是不是落在同一条连接上、跳板转了几层……
    full 为假时（只跑了部分环节）只做与这些环节绑定的核对。"""
    results = []
    port_pattern = f"127.0.0.1:{port}"

    def add(ok: bool, text: str):
        results.append((ok, text))

    def ids_of(event: str, **match):
        return [e["id"] for e in events if e["event"] == event and e.get("id") is not None and all(e.get(k) == v for k, v in match.items())]

    def has(event: str, **match):
        return any(e["event"] == event and all(e.get(k) == v for k, v in match.items()) for e in events)

    passed = {s["Name"] for s in scenarios if s["passed"]}

    # 1. 密码错了：被拒一次，问了用户之后同一用户名通过一次
    if "密码认证：密码错误后向用户要密码" in passed:
        marker = ids_of("command", command="echo mark:password-retry")
        before = [e for e in events if not marker or (e.get("id") or 0) < marker[0]]
        rejected = sum(1 for e in before if e["event"] == "auth" and e.get("method") == "password" and e.get("ok") is False and e.get("user") == "tester")
        accepted_on_marker = len(marker) == 1 and has("auth", id=marker[0], method="password", ok=True)
        add(rejected == 1 and accepted_on_marker, f"密码错误被拒 {rejected} 次（应为 1），成功登录的那条连接只认证通过一次：{'是' if accepted_on_marker else '否'}")

    # 2. 文件传输落在终端那条连接上：子系统请求与标记命令同一个连接号，且该连接只认证过一次
    if "同一条连接：终端与文件传输并行" in passed:
        marker = ids_of("command", command="echo mark:shared-connection")
        subsystem = ids_of("subsystem", name="sftp")
        same = len(marker) == 1 and marker[0] in subsystem
        logins = sum(1 for e in events if e["event"] == "auth" and e.get("ok") is True and marker and e["id"] == marker[0])
        add(same and logins == 1, f"文件传输与终端在同一条连接（{marker} / {subsystem}），这条连接认证通过 {logins} 次（应为 1）")
    if subsystem:
        # 任何一次文件传输都应当落在一条已经开着终端的连接上，而不是另开一条新连接；
        # 唯一的例外是「共用不了时退回另开连接」那个环节，它故意验证退回路径
        shells = set(ids_of("shell"))
        stray = sorted(set(subsystem) - shells)
        expected = 1 if "共用不了时退回另开连接" in passed else 0
        add(len(stray) == expected, f"另开新连接做文件传输的次数：{len(stray)}（应为 {expected}）{('：' + str(stray)) if stray else ''}")
    if "共用不了时退回另开连接" in passed:
        marker = ids_of("command", command="echo mark:separate-connection")
        # 退回的那条新连接在标记命令之后建立，并且凭据直接可用：一次认证就通过
        later = [e for e in events if e["event"] == "auth" and marker and e.get("id", 0) > marker[0] and e["event"] == "auth"]
        ok_first = bool(later) and later[0].get("ok") is True and later[0].get("method") == "password"
        add(ok_first, f"退回另开的连接用的认证：{[(e.get('method'), e.get('ok')) for e in later[:3]]}（应一次密码认证就通过）")

    # 3. 跳板：每个走两级跳板的环节恰好两层转发，都指向测试服务端
    jump_scenarios = [name for name in ("两级跳板", "会话条目：跳板机按编号引用别的会话") if name in passed]
    if jump_scenarios:
        forwards = [e for e in events if e["event"] == "direct_tcpip"]
        targets = [e.get("target") for e in forwards]
        expected = 2 * len(jump_scenarios)
        add(len(forwards) == expected and all(t == port_pattern for t in targets), f"跳板转发 {len(forwards)} 层（{len(jump_scenarios)} 个环节，应为 {expected}）：{sorted(set(targets))}")

    # 4. 窗口缩放
    if "窗口缩放通知远端" in passed:
        resizes = ids_of("resize", cols=160, rows=50)
        add(len(resizes) == 1, f"收到 160×50 的窗口改变通知 {len(resizes)} 次（应为 1）")

    # 5. 断线重连：掐断一次，之后有新连接
    # 5. 断线重连：会掐断连接的每个环节恰好掐一次；之后经新连接继续
    drop_scenarios = [name for name in ("断线后自动重连", "会话条目：断了自动重连、屏幕保留", "会话条目：关掉自动重连就停在断开") if name in passed]
    if drop_scenarios:
        drops = ids_of("drop")
        reconnected = [e for e in events if e["event"] == "command" and str(e.get("command", "")).startswith("echo reconnected-")]
        add(len(drops) == len(drop_scenarios) and len(reconnected) == 1, f"服务端掐断 {len(drops)} 次（{len(drop_scenarios)} 个环节，应各一次），之后经新连接收到命令 {len(reconnected)} 次（应为 1）")

    # 6. 吞吐与原始回显的命令确实到达服务端
    if full:
        flooded = [e for e in events if e["event"] == "flooded"]
        add(any(e.get("bytes") == 4194304 for e in flooded), f"服务端发出的数据量：{[e.get('bytes') for e in flooded]}")
        raws = [e.get("command") for e in events if e["event"] == "command" and str(e.get("command", "")).startswith("raw on")]
        add(raws == [f"raw on {RAW_MAGIC_LENGTH + 256 * 1024}"], f"原始回显请求：{raws}")

        # 7. 认证方式统计
        tally = {}
        for e in events:
            if e["event"] == "auth":
                key = f"{e.get('method')} {'成功' if e.get('ok') else '失败'}"
                tally[key] = tally.get(key, 0) + 1
        add(True, "服务端看到的认证尝试：" + "，".join(f"{k} {v} 次" for k, v in sorted(tally.items())))

        # 8. 公钥认证：三把都应当直接通过，没有失败
        publickey_failed = sum(1 for e in events if e["event"] == "auth" and e.get("method") == "publickey" and e.get("ok") is False)
        add(publickey_failed == 0, f"公钥认证被拒 {publickey_failed} 次（应为 0）")

        # 9. 键盘交互：验证码错的那几次确实被拒了，双因素成功过
        responses_ok = sum(1 for e in events if e["event"] == "auth_response" and e.get("ok") is True)
        responses_bad = sum(1 for e in events if e["event"] == "auth_response" and e.get("ok") is False)
        add(responses_ok >= 1, f"键盘交互回答：通过 {responses_ok} 次，被拒 {responses_bad} 次")

    # 连接在握手阶段就被客户端断开（主机密钥被拒时就是这样），且没走到认证：属于预期
    authenticated = set(ids_of("auth"))
    rejected_keys = [e for e in events if e["event"] == "connection_error" and e.get("id") not in authenticated]
    errors = [e for e in events if e["event"] in ("connection_error", "shell_error", "sftp_error", "direct_tcpip_failed") and e not in rejected_keys]
    add(not errors, f"服务端报错 {len(errors)} 条" + ("：" + "; ".join(str(e.get('reason')) for e in errors[:3]) if errors else ""))
    if "主机密钥：首次询问、之后记住、变了就拒绝" in passed:
        add(len(rejected_keys) == 1, f"因主机密钥对不上而在握手阶段断开的连接 {len(rejected_keys)} 条（应为 1）")

    # 10. 主机密钥名单文件与 OpenSSH 同一个格式
    known_hosts = sorted(Path(work_dir).glob("known_hosts_test"))
    if known_hosts:
        rows = [line for line in known_hosts[0].read_text(encoding="utf-8").splitlines() if line.strip()]
        shaped = all(len(row.split(" ")) == 3 and row.split(" ")[1] for row in rows)
        add(len(rows) == 1 and shaped, f"名单文件 {len(rows)} 行，{'三列（主机 算法 密钥数据）' if shaped else '格式不对：' + str(rows[:1])}")
    else:
        add(False, "没有生成名单文件")

    return results


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--no-build", action="store_true", help="不重新构建")
    parser.add_argument("--port", type=int, default=0, help="测试服务端的端口，默认随机")
    parser.add_argument("--keep", action="store_true", help="跑完后一律保留工作目录（默认成功后删除、失败时保留）")
    parser.add_argument("--only", default="", help="只跑名字包含这段文字的环节，单独排错用")
    parser.add_argument("--debug", action="store_true", help="测试服务端打开调试日志与包级探针")
    args = parser.parse_args()

    if not args.no_build:
        build()
    if not APP_DLL.exists():
        raise SystemExit(f"找不到 {APP_DLL}，先构建")

    work = Path(tempfile.mkdtemp(prefix="myshell-sshtest-"))
    sftp_root = work / "sftp-root"
    sftp_root.mkdir()
    for index in range(5):
        (sftp_root / f"file{index}.txt").write_text(f"测试文件 {index}\n", encoding="utf-8")
    (sftp_root / "子目录").mkdir()
    public_keys = make_keys(work)

    server, port = start_server(work, args.port, sftp_root, public_keys, args.debug)
    print(f"测试服务端已监听 127.0.0.1:{port}，工作目录 {work}", flush=True)
    try:
        result_file = work / "result.json"
        command = [DOTNET, str(APP_DLL), "--sshtest", str(port), str(work), "--out", str(result_file)]
        if args.only:
            command += ["--only", args.only]
        run = subprocess.run(command, capture_output=True, text=True, encoding="utf-8", errors="replace", timeout=600, cwd=str(ROOT))
        print(run.stdout.rstrip())
        if run.stderr.strip():
            print("标准错误：", run.stderr.strip()[-2000:])
        scenarios = json.loads(result_file.read_text(encoding="utf-8")) if result_file.exists() else []
    finally:
        server.terminate()
        try:
            server.wait(timeout=5)
        except subprocess.TimeoutExpired:
            server.kill()

    # 服务端日志在进程退出前写完；给一点时间
    time.sleep(0.2)
    events = load_events(work / "server.log")
    print(f"\n服务端日志 {len(events)} 条，连接 {len([e for e in events if e['event'] == 'connect'])} 条。核对：")
    checks = check_server_log(events, port, scenarios, work, full=not args.only)
    for ok, text in checks:
        print(f"  {'通过' if ok else '失败'}  {text}")

    failed_scenarios = sum(1 for s in scenarios if not s["passed"])
    failed_checks = sum(1 for ok, _ in checks if not ok)
    print(f"\n自测 {len(scenarios)} 项，失败 {failed_scenarios} 项；日志核对 {len(checks)} 项，失败 {failed_checks} 项。")
    if failed_scenarios or failed_checks or not scenarios:
        print(f"排错用的工作目录：{work}")
        return 1
    if not args.keep:
        shutil.rmtree(work, ignore_errors=True)
    return 0


if __name__ == "__main__":
    sys.exit(main())
