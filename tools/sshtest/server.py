#!/usr/bin/env python3
"""联调用的安全外壳协议测试服务端：只监听本机回环地址，用来验证 MyShell 的连接、认证、跳板、文件传输、重连。

  它不是真实的操作系统外壳，只实现一套够用的「测试外壳协议」：
  登录时打开括号粘贴模式（客户端粘贴的内容两头会带标记，外壳像命令行一样把标记吃掉，并在日志里记「bracketed_paste」）；
  提示符是 test$ ；回车执行一行命令：
    echo <文字>            输出这段文字
    stty size              输出「行数 列数」
    raw on <字节数>        进入原始回显：之后收到的恰好这么多字节原样发回，然后回到普通模式（测字节完整性）
    flood <字节数>         连续发送这么多字节（测吞吐）
    drop                   服务端直接掐断连接（测重连）
    clear / title <文字> / bel / hidecursor / showcursor / cursorbar / cursorunderline / wide
    exit                   关闭外壳
  另外支持：公钥 / 密码 / 键盘交互（可带双因素）三种认证、SFTP 子系统（根目录由 --root 指定）、
  exec 请求、direct-tcpip（经它连到别的地址，测跳板）。

用法:
  python tools/sshtest/server.py --port 0 --ready 就绪文件 --log 日志文件 --root 目录 --user tester --password secret --pubkey 公钥 --pubkey 另一把公钥

日志是「每行一个 JSON 对象」，run.py 用它核对「认证了几次」「经过几层跳板」「窗口改成了多少」。
"""
import argparse
import base64
import json
import os
import select
import socket
import sys
import threading
import time
from pathlib import Path

sys.stdout.reconfigure(encoding="utf-8")

import paramiko

PROMPT = b"test$ "


class Log:
    def __init__(self, path: str):
        self.path = path
        self.lock = threading.Lock()
        Path(path).parent.mkdir(parents=True, exist_ok=True)
        Path(path).write_text("", encoding="utf-8")

    def write(self, event: str, **fields):
        # paramiko 有时给 bytes：按 UTF-8 解开再记
        plain = {key: (value.decode("utf-8", "replace") if isinstance(value, bytes) else value) for key, value in fields.items()}
        line = json.dumps({"event": event, "time": round(time.time(), 3), **plain}, ensure_ascii=False)
        with self.lock:
            with open(self.path, "a", encoding="utf-8") as f:
                f.write(line + "\n")


class RootSftpInterface(paramiko.SFTPServerInterface):
    """把一个本地目录当作文件系统提供给文件传输客户端。paramiko 5 起不再自带这套实现，只剩全部返回「不支持」的接口。"""

    def __init__(self, server, root):
        super().__init__(server)
        self.root = Path(root).resolve()

    def local(self, path) -> Path:
        """把客户端给的路径换成本地路径；一律限制在根目录里。"""
        text = path.decode("utf-8", "surrogateescape") if isinstance(path, bytes) else path
        text = text.replace("\\", "/")
        if not text.startswith("/"):
            text = "/" + text
        candidate = (self.root / text.lstrip("/")).resolve()
        if candidate != self.root and self.root not in candidate.parents:
            raise PermissionError(text)
        return candidate

    def canonicalize(self, path):
        try:
            return "/" + self.local(path).relative_to(self.root).as_posix()
        except Exception:
            return "/"

    def stat(self, path):
        return self._stat(path, os.stat)

    def lstat(self, path):
        return self._stat(path, os.lstat)

    def _stat(self, path, operation):
        try:
            return paramiko.SFTPAttributes.from_stat(operation(self.local(path)))
        except OSError:
            return paramiko.SFTP_NO_SUCH_FILE

    def list_folder(self, path):
        try:
            entries = []
            for child in sorted(self.local(path).iterdir()):
                attributes = paramiko.SFTPAttributes.from_stat(child.lstat())
                attributes.filename = child.name
                entries.append(attributes)
            return entries
        except OSError:
            return paramiko.SFTP_NO_SUCH_FILE

    def open(self, path, flags, attr):
        # paramiko 交给这里的是换算过的操作系统标志（os.O_RDONLY / O_WRONLY / O_RDWR 与 O_CREAT 等）
        access = flags & (os.O_RDONLY | os.O_WRONLY | os.O_RDWR)
        read = access in (os.O_RDONLY, os.O_RDWR)
        write = access in (os.O_WRONLY, os.O_RDWR)
        append = bool(flags & os.O_APPEND)
        truncate = bool(flags & os.O_TRUNC)
        try:
            local = self.local(path)
            if read and not write:
                file = open(local, "rb")
            elif append:
                file = open(local, "ab")
            elif read and write:
                file = open(local, "r+b") if local.exists() else open(local, "w+b")
            elif truncate or not local.exists():
                file = open(local, "wb")
            else:
                file = open(local, "r+b")
        except PermissionError:
            return paramiko.SFTP_PERMISSION_DENIED
        except FileNotFoundError:
            return paramiko.SFTP_NO_SUCH_FILE
        except OSError:
            return paramiko.SFTP_FAILURE
        handle = paramiko.SFTPHandle(flags)
        if read:
            handle.readfile = file
        if write:
            handle.writefile = file
        handle.stat = paramiko.SFTPAttributes.from_stat(os.fstat(file.fileno()))
        return handle

    def remove(self, path):
        return self._do(lambda: os.remove(self.local(path)))

    def mkdir(self, path, attr):
        return self._do(lambda: os.mkdir(self.local(path)))

    def rmdir(self, path):
        return self._do(lambda: os.rmdir(self.local(path)))

    def rename(self, oldpath, newpath):
        return self._do(lambda: os.rename(self.local(oldpath), self.local(newpath)))

    def posix_rename(self, oldpath, newpath):
        return self._do(lambda: os.replace(self.local(oldpath), self.local(newpath)))

    def chattr(self, path, attr):
        if attr.st_mode is not None:
            return self._do(lambda: os.chmod(self.local(path), attr.st_mode & 0o7777))
        return paramiko.SFTP_OK

    def readlink(self, path):
        return paramiko.SFTP_OP_UNSUPPORTED

    def symlink(self, target_path, path):
        return paramiko.SFTP_OP_UNSUPPORTED

    @staticmethod
    def _do(action):
        try:
            action()
            return paramiko.SFTP_OK
        except FileNotFoundError:
            return paramiko.SFTP_NO_SUCH_FILE
        except OSError:
            return paramiko.SFTP_FAILURE


class TestServer(paramiko.ServerInterface):
    counter = 0
    counter_lock = threading.Lock()

    def __init__(self, config, log: Log, address):
        self.config = config
        self.log = log
        self.address = address
        with TestServer.counter_lock:
            TestServer.counter += 1
            self.id = TestServer.counter
        self.username = ""
        self.size = (80, 24)          # 列, 行
        self.raw_remaining = 0        # 还要原样回显多少字节；0 表示普通模式
        self.cwd = "/"                # 当前工作目录（cd 命令更新，并通过 OSC 7 告诉客户端）
        self.line = bytearray()      # 行模式下正在拼的一行
        self.pending = b""           # 上一块数据停在一个括号粘贴标记的中间时攒下的那几个字节
        self.finished = False
        self.transport = None
        self.log.write("connect", id=self.id, peer=f"{address[0]}:{address[1]}")

    def record(self, event: str, **fields):
        self.log.write(event, id=self.id, **fields)

    def password_ok(self, username, password):
        # 交互专用用户名只走键盘交互；其它用户名（含当跳板机用的 jump1、jump2）密码对了就通过
        return username != self.config.interactive_only_user and password == self.config.password

    # ------------------------------------------------------------ 认证

    def get_allowed_auths(self, username):
        if username == self.config.interactive_only_user:
            return "keyboard-interactive"
        allowed = []
        if not self.config.deny_password:
            allowed.append("password")
        if not self.config.deny_publickey:
            allowed.append("publickey")
        if not self.config.deny_interactive:
            allowed.append("keyboard-interactive")
        return ",".join(allowed)

    def check_auth_password(self, username, password):
        self.username = username
        ok = self.password_ok(username, password)
        self.record("auth", method="password", user=username, ok=ok)
        return paramiko.AUTH_SUCCESSFUL if ok else paramiko.AUTH_FAILED

    def check_auth_publickey(self, username, key):
        self.username = username
        expected = self.config.public_keys
        ok = username == self.config.user and key.get_base64() in {k.get_base64() for k in expected}
        self.record("auth", method="publickey", user=username, ok=ok, key_bits=key.get_bits())
        return paramiko.AUTH_SUCCESSFUL if ok else paramiko.AUTH_FAILED

    def check_auth_interactive(self, username, submethods):
        self.username = username
        if username not in (self.config.user, self.config.interactive_only_user):
            return paramiko.AUTH_FAILED
        prompts = [("Password: ", False)]
        # 双因素只对交互专用用户启用
        if username == self.config.interactive_only_user and self.config.interactive_code:
            prompts.append(("Verification Code: ", False))
        self.record("auth", method="keyboard-interactive", user=username, prompts=len(prompts))
        return paramiko.InteractiveQuery("login", "请输入凭据", *prompts)

    def check_auth_interactive_response(self, responses):
        expected = [self.config.password]
        if self.username == self.config.interactive_only_user and self.config.interactive_code:
            expected.append(self.config.interactive_code)
        answers = list(responses or [])
        ok = answers == expected
        self.record("auth_response", ok=ok, answers=len(answers))
        return paramiko.AUTH_SUCCESSFUL if ok else paramiko.AUTH_FAILED

    # ------------------------------------------------------------ 通道

    def check_channel_request(self, kind, chanid):
        if kind == "session":
            self.record("session")
            return paramiko.OPEN_SUCCEEDED
        return paramiko.OPEN_FAILED_ADMINISTRATIVELY_PROHIBITED

    def check_channel_pty_request(self, channel, term, width, height, pixelwidth, pixelheight, modes):
        self.size = (width, height)
        if isinstance(term, bytes):
            term = term.decode("utf-8", "replace")
        self.record("pty", term=term, cols=width, rows=height, pixels=f"{pixelwidth}x{pixelheight}")
        return True

    def check_channel_window_change_request(self, channel, width, height, pixelwidth, pixelheight):
        self.size = (width, height)
        self.record("resize", cols=width, rows=height, pixels=f"{pixelwidth}x{pixelheight}")
        return True

    def check_channel_shell_request(self, channel):
        self.record("shell")
        threading.Thread(target=self.shell_loop, args=(channel,), daemon=True, name=f"shell-{self.id}").start()
        return True

    def check_channel_exec_request(self, channel, command):
        text = command.decode("utf-8", "replace") if isinstance(command, bytes) else command
        self.record("exec", command=text)

        def run():
            try:
                channel.sendall(f"exec: {text}\r\n".encode("utf-8"))
                channel.send_exit_status(0)
                channel.close()
            except Exception:
                pass

        threading.Thread(target=run, daemon=True).start()
        return True

    def check_channel_subsystem_request(self, channel, name):
        if name == "sftp" and self.config.root:
            self.record("subsystem", name=name)
            threading.Thread(target=self.run_sftp, args=(channel,), daemon=True).start()
            return True
        return False

    def run_sftp(self, channel):
        try:
            server = paramiko.SFTPServer(channel, "sftp", self, sftp_si=RootSftpInterface, root=self.config.root)
            server.start()
            server.join()
        except Exception as error:
            self.record("sftp_error", reason=str(error)[:200])

    def check_channel_direct_tcpip_request(self, chanid, origin, destination):
        """客户端要经这台机器连到别处（跳板）。通道要到本回调返回之后才登记，所以另起线程等它出现再搬数据。"""
        self.record("direct_tcpip", origin=f"{origin[0]}:{origin[1]}", target=f"{destination[0]}:{destination[1]}")
        threading.Thread(target=self.bridge, args=(chanid, destination), daemon=True).start()
        return paramiko.OPEN_SUCCEEDED

    def bridge(self, chanid, destination):
        """把一条直接转发通道与目标地址之间的数据双向搬运。通道对象不是套接字，不能放进选择器，所以轮询两边。"""
        try:
            upstream = socket.create_connection(destination, timeout=10)
        except Exception as error:
            self.record("direct_tcpip_failed", reason=str(error)[:200])
            return
        deadline = time.time() + 10
        channel = self.transport._channels.get(chanid)
        while channel is None and time.time() < deadline:
            time.sleep(0.005)
            channel = self.transport._channels.get(chanid)
        if channel is None:
            upstream.close()
            self.record("direct_tcpip_failed", reason="转发通道没有登记")
            return
        channel.settimeout(0.0)
        try:
            while not channel.closed:
                moved = False
                if channel.recv_ready():
                    data = channel.recv(65536)
                    if not data:
                        break
                    upstream.sendall(data)
                    moved = True
                readable, _, _ = select.select([upstream], [], [], 0 if moved else 0.02)
                if readable:
                    data = upstream.recv(65536)
                    if not data:
                        break
                    channel.sendall(data)
        except Exception as error:
            self.record("direct_tcpip_failed", reason=str(error)[:200])
        finally:
            try:
                channel.close()
            except Exception:
                pass
            upstream.close()

    # ------------------------------------------------------------ 测试外壳

    def send(self, channel, text: str):
        channel.sendall(text.encode("utf-8"))

    def shell_loop(self, channel):
        cols, rows = self.size
        self.send(channel, f"\x1b[?2004hTEST-SHELL READY cols={cols} rows={rows} user={self.username}\r\n")
        channel.sendall(PROMPT)
        try:
            while not self.finished:
                data = channel.recv(65536)
                if not data:
                    break
                pos = 0
                while pos < len(data) and not self.finished:
                    if self.raw_remaining > 0:
                        # 原始回显：这一块里能取多少取多少，取够就回到普通模式，剩下的字节按行处理
                        take = min(len(data) - pos, self.raw_remaining)
                        channel.sendall(data[pos:pos + take])
                        pos += take
                        self.raw_remaining -= take
                        if self.raw_remaining == 0:
                            channel.sendall(b"\r\n" + PROMPT)
                        continue
                    pos = self.line_mode(channel, data, pos)
        except Exception as error:
            if not self.finished:
                self.record("shell_error", reason=str(error)[:200])
        finally:
            self.record("shell_closed")
            try:
                channel.close()
            except Exception:
                pass

    def line_mode(self, channel, data, start):
        """按行处理从 data[start] 开始的字节，回显每个字符、遇到回车执行一行。返回处理到的位置：
        执行「raw on」之后立即返回，剩下的字节交给原始回显。

        外壳登录时打开了「括号粘贴」模式，客户端粘贴的内容两头带 \\x1b[200~ … \\x1b[201~：
        像开了这个模式的命令行一样把标记吃掉、中间的字节当普通输入，并在日志里记一笔。
        标记可能正好被拆在两块数据的交界上，所以要能跨块识别。
        """
        marks = (b"\x1b[200~", b"\x1b[201~")
        index = start
        while index < len(data) and not self.finished:
            byte = data[index]
            if byte == 27 or self.pending:
                held = self.pending
                probe = held + data[index:index + 6 - len(held)]
                taken = len(probe) - len(held)
                if probe in marks:
                    self.pending = b""
                    self.record("bracketed_paste", begin=probe == marks[0])
                    index += taken
                    continue
                if len(probe) < 6 and index + taken >= len(data) and any(mark.startswith(probe) for mark in marks):
                    # 这一块数据停在了标记的中间：先攒着，等下一块接上再看
                    self.pending = probe
                    break
                # 不是括号粘贴的标记：攒下的字节和当前字节都按普通输入处理
                self.pending = b""
                for earlier in held:
                    if not self.feed(channel, earlier):
                        return len(data)
            if not self.feed(channel, byte):
                return len(data)
            index += 1
            if self.raw_remaining > 0 and index < len(data):
                return index
        return len(data)

    def feed(self, channel, byte) -> bool:
        """行模式下的一个普通字节：回显它，遇到回车执行这一行。返回 False 表示外壳结束了。"""
        line = self.line
        if byte in (13, 10):
            channel.sendall(b"\r\n")
            command = line.decode("utf-8", "replace")
            line.clear()
            if not self.execute(channel, command):
                self.finished = True
                return False
            # 进入原始回显之后不再发提示符（那边的提示是「RAW MODE n」）
            if self.raw_remaining == 0:
                channel.sendall(PROMPT)
        elif byte in (3, 4):
            channel.sendall(b"^C\r\n")
            line.clear()
            channel.sendall(PROMPT)
        elif byte in (8, 127):
            if line:
                line.pop()
                channel.sendall(b"\b \b")
        elif byte == 9:
            channel.sendall(b"<TAB>")
            line.append(byte)
        elif byte == 27:
            channel.sendall(b"^[")
            line.append(byte)
        else:
            line.append(byte)
            channel.sendall(bytes([byte]))
        return True

    def execute(self, channel, command: str) -> bool:
        """执行一行命令；返回 False 表示外壳结束。"""
        self.record("command", command=command[:200])
        cols, rows = self.size
        verb, _, argument = command.partition(" ")
        if verb == "exit":
            self.send(channel, "logout\r\n")
            return False
        if verb == "echo":
            self.send(channel, argument + "\r\n")
        elif verb == "stty":
            self.send(channel, f"{rows} {cols}\r\n")
        elif verb == "raw" and argument.startswith("on"):
            self.raw_remaining = max(0, min(int(argument[2:].strip() or "0"), 64 * 1024 * 1024))
            self.send(channel, f"RAW MODE {self.raw_remaining}\r\n")
        elif verb == "flood":
            count = max(0, min(int(argument or "0"), 64 * 1024 * 1024))
            block = (b"x" * 78 + b"\r\n") * 1024
            sent = 0
            while sent < count:
                chunk = block[: min(len(block), count - sent)]
                channel.sendall(chunk)
                sent += len(chunk)
            self.record("flooded", bytes=sent)
        elif verb == "drop":
            self.send(channel, "dropping connection\r\n")
            self.record("drop")
            self.finished = True
            threading.Timer(0.05, self.transport.close).start()
            return False
        elif verb == "clear":
            self.send(channel, "\x1b[2J\x1b[H")
        elif verb == "cd":
            target = argument.strip() or "/"
            if len(target) >= 2 and target[0] == target[-1] and target[0] in ("'", '"'):
                target = target[1:-1]
            if not target.startswith("/"):
                target = (self.cwd.rstrip("/") + "/" + target)
            parts = []
            for piece in target.split("/"):
                if piece in ("", "."):
                    continue
                if piece == "..":
                    if parts:
                        parts.pop()
                    continue
                parts.append(piece)
            self.cwd = "/" + "/".join(parts)
            self.send(channel, "\x1b]7;file://localhost" + self.cwd + "\x07")
        elif verb == "title":
            self.send(channel, "\x1b]0;" + argument + "\x07")
        elif verb == "bel":
            self.send(channel, "\x07")
        elif verb == "hidecursor":
            self.send(channel, "\x1b[?25l")
        elif verb == "showcursor":
            self.send(channel, "\x1b[?25h")
        elif verb == "cursorbar":
            self.send(channel, "\x1b[5 q")
        elif verb == "cursorunderline":
            self.send(channel, "\x1b[4 q")
        elif verb == "wide":
            self.send(channel, "\x1b[1m  服务        状态     CPU     内存\x1b[0m\r\n")
            self.send(channel, "\x1b[33m├─\x1b[0m nginx      \x1b[32m● 运行中\x1b[0m   3.1%   128 MB\r\n")
            self.send(channel, "中文与 English 混排 0123456789\r\n")
        elif command == "":
            pass
        else:
            self.send(channel, f"unknown command: {command}\r\n")
        return True


def instrument(transport, log: Log):
    """调试用：在分发前记下每一个与通道有关的包（类型与长度），用来判断某个方向的数据到底有没有发出来。
    「打开通道」走传输层的表，其余与通道有关的包走按通道分发的表。"""
    names = {90: "打开通道", 91: "通道已打开", 92: "打开通道被拒", 93: "窗口调整", 94: "通道数据", 95: "通道扩展数据",
             96: "通道结束", 97: "关闭通道", 98: "通道请求", 99: "请求成功", 100: "请求失败"}

    def record(ptype, rest):
        log.write("packet", kind=names[ptype], length=len(rest), head=repr(rest[:48]) if ptype in (94, 98) else "")

    for ptype in (90, 91, 92):
        original = transport._handler_table.get(ptype)
        if original is None:
            continue

        def wrap_open(ptype=ptype, original=original):
            def handler(message):
                rest = message.get_remainder()
                record(ptype, rest)
                original(paramiko.Message(rest))
            return handler
        transport._handler_table[ptype] = wrap_open()

    for ptype in range(93, 101):
        original = transport._channel_handler_table.get(ptype)
        if original is None:
            continue

        def wrap_channel(ptype=ptype, original=original):
            def handler(chan, message):
                rest = message.get_remainder()
                record(ptype, rest)
                original(chan, paramiko.Message(rest))
            return handler
        transport._channel_handler_table[ptype] = wrap_channel()


def handle(client, address, host_key, config, log: Log):
    transport = paramiko.Transport(client)
    server = None
    try:
        transport.add_server_key(host_key)
        server = TestServer(config, log, address)
        server.transport = transport
        transport.start_server(server=server)
        if config.debug:
            instrument(transport, log)
        while transport.is_active():
            time.sleep(0.1)
    except Exception as error:
        log.write("connection_error", id=getattr(server, "id", None), reason=str(error)[:300])
    finally:
        if server is not None:
            server.record("disconnect")
        transport.close()


def load_public_key(path: str):
    """读一个 OpenSSH 格式的公钥文件（一行：类型 数据 注释）。"""
    key_type, key_data, *_ = Path(path).read_text(encoding="utf-8").split()
    return paramiko.PKey.from_type_string(key_type, base64.b64decode(key_data))


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--port", type=int, default=0)
    ap.add_argument("--ready", default="", help="监听成功后把实际端口写进这个文件")
    ap.add_argument("--log", required=True)
    ap.add_argument("--root", default="", help="SFTP 子系统的根目录")
    ap.add_argument("--user", default="tester")
    ap.add_argument("--password", default="secret")
    ap.add_argument("--pubkey", action="append", default=[], help="接受的公钥文件，可以给多次")
    ap.add_argument("--interactive-only-user", default="interactive", help="这个用户名只接受键盘交互认证")
    ap.add_argument("--interactive-code", default="", help="键盘交互的第二个问题（验证码）的答案；给了就对交互专用用户启用双因素")
    ap.add_argument("--deny-password", action="store_true")
    ap.add_argument("--deny-publickey", action="store_true")
    ap.add_argument("--deny-interactive", action="store_true")
    ap.add_argument("--host-key", default="", help="主机密钥文件；不给就临时生成")
    ap.add_argument("--debug", action="store_true", help="把 paramiko 的调试日志打到标准错误")
    args = ap.parse_args()
    if args.debug:
        import logging
        logging.basicConfig(level=logging.DEBUG, format="%(asctime)s %(levelname)s %(name)s: %(message)s", stream=sys.stderr)
    args.public_keys = [load_public_key(path) for path in args.pubkey]

    host_key = paramiko.RSAKey.generate(2048) if not args.host_key else paramiko.PKey.from_path(args.host_key)
    listener = socket.socket(socket.AF_INET, socket.SOCK_STREAM)
    listener.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)
    listener.bind(("127.0.0.1", args.port))
    listener.listen(32)
    port = listener.getsockname()[1]
    log = Log(args.log)
    log.write("listen", port=port, host_key_sha256=host_key.fingerprint.replace("=", ""))
    if args.ready:
        Path(args.ready).write_text(str(port), encoding="utf-8")
    print(f"测试服务端已监听 127.0.0.1:{port}，日志 {args.log}", flush=True)
    while True:
        client, address = listener.accept()
        threading.Thread(target=handle, args=(client, address, host_key, args, log), daemon=True).start()


if __name__ == "__main__":
    sys.exit(main())
