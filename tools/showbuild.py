#!/usr/bin/env python3
"""读构建输出，去掉重复，只留下错误与警告的要点（路径缩短到工程内）。

用法: python tools/showbuild.py 构建输出文件 [最多显示几条]
"""
import re
import sys
from pathlib import Path

sys.stdout.reconfigure(encoding="utf-8")
text = Path(sys.argv[1]).read_text(encoding="utf-8", errors="replace")
limit = int(sys.argv[2]) if len(sys.argv) > 2 else 90
root = str(Path(__file__).resolve().parents[1])
seen = set()
shown = 0
summary = ""
for line in text.splitlines():
    if "个警告" in line or "个错误" in line:
        summary += line.strip() + "  "
    if ("error " in line or "warning " in line) and line not in seen:
        seen.add(line)
        line = re.sub(r"\s*\[[^\]]*\]\s*$", "", line)          # 去掉结尾的 [工程] 标记
        line = line.replace(root + "\\src\\", "").replace(root + "\\tests\\", "").replace(root + "\\", "")
        print(line)
        shown += 1
        if shown >= limit:
            break
print(summary)
