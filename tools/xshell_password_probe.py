#!/usr/bin/env python3
"""实验 4：Xshell / Xftp 会话文件里保存的密码能不能解开（决定导入时要不要让用户重输密码）。

会话文件（.xsh / .xfp）把密码加密后存成文本，密钥由当前 Windows 用户的安全标识派生，所以：
只有「保存密码时的那个 Windows 用户」在同一台机器上才能解开；换机器、重装系统后就解不开了。

已知的三代算法（正式实现在 src/MyShell.Core/Sessions/Import/NetsarangPassword.cs）：
  Xshell/Xftp 7 起：Base64；密钥 = SHA256(安全标识逐字符反转 + 登录用户名)；末尾 32 字节是明文的 SHA256
  Xftp 5/6：        Base64；密钥 = SHA256(安全标识)；末尾 32 字节是明文的 SHA256
  Xshell 5/6：      十六进制；密钥 = MD5(安全标识 + 用户名)；开头 16 字节是明文的 MD5（照公开资料整理，没有真实样本验证过）
只有校验值、没有内容的占位等于「没有保存」。

安全：只在本地计算，不打印任何密码明文、主机、用户名，只报告「解开了没有」与明文的长度。
用法:
  python tools/xshell_password_probe.py                    # 扫描 Xshell 7、8 的全部会话文件
  python tools/xshell_password_probe.py --sessions-dir 目录
"""
import argparse
import base64
import hashlib
import os
import re
import subprocess
import sys
from pathlib import Path

sys.stdout.reconfigure(encoding="utf-8")


def current_sid() -> str:
    script = "[System.Security.Principal.WindowsIdentity]::GetCurrent().User.Value"
    for shell in (["pwsh", "-NoProfile", "-Command", script], ["powershell", "-NoProfile", "-Command", script]):
        result = subprocess.run(shell, capture_output=True, text=True)
        if result.returncode == 0 and result.stdout.strip():
            return result.stdout.strip()
    raise SystemExit("取不到当前用户的安全标识")


def read_session(path: Path) -> str:
    raw = path.read_bytes()
    if raw[:2] in (b"\xff\xfe", b"\xfe\xff"):
        return raw.decode("utf-16")
    return raw.decode("utf-8-sig", errors="replace")


def field(text: str, section: str, name: str) -> str | None:
    """节名与键名都不区分大小写。"""
    for candidate in (section, section.upper(), section.lower()):
        match = re.search(r"^\[" + re.escape(candidate) + r"\](.*?)(?=^\[|\Z)", text, re.S | re.M)
        if not match:
            continue
        found = re.search(r"^" + re.escape(name) + r"=(.*)$", match.group(1), re.I | re.M)
        if found:
            return found.group(1).strip()
    return None


def rc4(key: bytes, data: bytes) -> bytes:
    """RC4 流密码（解密与加密是同一个运算）。"""
    table = list(range(256))
    j = 0
    for i in range(256):
        j = (j + table[i] + key[i % len(key)]) & 0xFF
        table[i], table[j] = table[j], table[i]
    out = bytearray()
    i = j = 0
    for byte in data:
        i = (i + 1) & 0xFF
        j = (j + table[i]) & 0xFF
        table[i], table[j] = table[j], table[i]
        out.append(byte ^ table[(table[i] + table[j]) & 0xFF])
    return bytes(out)


def _sha256_family(cipher: bytes, key: bytes) -> bytes | None:
    if len(cipher) < 32:
        return None
    plain = rc4(key, cipher[:-32])
    return plain if hashlib.sha256(plain).digest() == cipher[-32:] else None


def decrypt_saved(stored: str, sid: str, username: str) -> tuple[str, bytes] | None:
    """三代算法依次试。返回 (用的哪代算法, 明文)；都解不开返回 None。"""
    text = stored.strip()
    if len(text) % 2 == 0 and all(c in "0123456789abcdefABCDEF" for c in text):
        cipher = bytes.fromhex(text)
        if len(cipher) > 16:
            plain = rc4(hashlib.md5((sid + username).encode()).digest(), cipher[16:])
            if hashlib.md5(plain).digest() == cipher[:16]:
                return "Xshell 5/6", plain
    cipher = base64.b64decode(text)
    plain = _sha256_family(cipher, hashlib.sha256((sid[::-1] + username).encode("ascii")).digest())
    if plain is not None:
        return "Xshell/Xftp 7+", plain
    plain = _sha256_family(cipher, hashlib.sha256(sid.encode("ascii")).digest())
    if plain is not None:
        return "Xftp 5/6", plain
    return None


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--sessions-dir", action="append", default=[])
    args = ap.parse_args()

    sid = current_sid()
    username = os.environ.get("USERNAME", "")
    print(f"当前 Windows 用户已取到，安全标识已取到（不显示）")

    base = Path(os.environ["USERPROFILE"]) / "Documents" / "NetSarang Computer"
    paths: list[Path] = []
    for folder in args.sessions_dir or [str(base / "8"), str(base / "7")]:
        paths += sorted(p for p in Path(folder).rglob("*") if p.suffix.lower() in (".xsh", ".xfp"))
    print(f"找到 {len(paths)} 个会话文件")

    solved = failed = placeholders = 0
    files_without_password = 0
    for index, path in enumerate(paths, 1):
        text = read_session(path)
        kind = path.suffix.lower()
        section = "CONNECTION:AUTHENTICATION" if kind == ".xsh" else "Connection"
        version = field(text, "SessionInfo", "Version") or field(text, "Information", "MajorVersion") or "?"
        has_key = bool(field(text, section, "UserKey"))
        names = ["Password"] + (["Passphrase", "UserKeyPassPhrase"] if has_key else [])   # 没配私钥时口令字段是没有意义的残留
        results = []
        for name in names:
            stored = field(text, section, name)
            if not stored:
                continue
            outcome = decrypt_saved(stored, sid, username)   # 密钥用的是 Windows 登录用户名，不是会话里的登录名
            if outcome is None:
                results.append(f"{name} 未解开")
                failed += 1
            elif outcome[1] == b"":
                results.append(f"{name} 是空占位（没有保存）")
                placeholders += 1
            else:
                algorithm, plain = outcome
                results.append(f"{name} 用{algorithm}算法解开（明文 {len(plain)} 字节）")
                solved += 1
        print(f"  #{index}（{kind}，版本 {version}）：{'; '.join(results) or '没有保存的密码'}")
        if not any(name == "Password" and field(text, section, name) for name in names):
            files_without_password += 1
    print(f"合计：解开 {solved} 项，未解开 {failed} 项，空占位 {placeholders} 项，没有保存密码的文件 {files_without_password} 个")
    return 0


if __name__ == "__main__":
    sys.exit(main())
