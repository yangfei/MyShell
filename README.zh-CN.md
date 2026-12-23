# MyShell

[English](README.md) | **简体中文**

[![CI](https://github.com/yangfei/MyShell/actions/workflows/ci.yml/badge.svg)](https://github.com/yangfei/MyShell/actions/workflows/ci.yml)
[![Release](https://img.shields.io/github/v/release/yangfei/MyShell?include_prereleases&label=release)](https://github.com/yangfei/MyShell/releases)
[![License: MIT](https://img.shields.io/badge/license-MIT-blue.svg)](LICENSE)
[![.NET 11](https://img.shields.io/badge/.NET-11.0-512BD4.svg)](https://dotnet.microsoft.com/download/dotnet/11.0)

MyShell 是一个开源的 Windows 原生终端与文件传输客户端，目标是作为 **Xshell** 与 **Xftp** 的
一体化替代品。程序使用 C# 与 **.NET 11** 编写，界面基于
[AwAUI](https://www.nuget.org/packages/AwAUI.Desktop.App)——一个纯 C# 自绘、由 Direct3D 11
硬件加速的界面框架。

目标是在一个程序里同时提供终端（SSH、本地终端、Telnet、串口）与文件传输（SFTP、FTP/FTPS），
沿用 Xshell / Xftp 的快捷键、对话框与操作习惯，并以 MIT 许可证开源。

> **项目状态：早期开发阶段（预发布）。**
> 里程碑 1（可用的 SSH 终端）已完成，当前版本为 `v0.1.0`。
> 里程碑 2（对齐 Xshell 全功能）、里程碑 3（文件管理 Xftp）、里程碑 4（脚本与远程桌面）
> 正在推进或已列入计划。详见[路线图](#路线图)。

## 已实现功能

### 当前可用（v0.1.0）

- **SSH 终端**
  - 支持密码、私钥（含口令）与键盘交互三种认证方式。
  - 支持多级跳板机、主机密钥校验（OpenSSH `known_hosts` 格式）、连接保活、断线重连。
  - 终端仿真核心基于 [XtermSharp.Net](https://github.com/sokol-44/XtermSharp.Net)
    （源码引入，MIT 许可），并补齐全角/中文宽字符、真彩色、回滚缓冲区与窗口缩放重排等能力。
  - 通过 AwAUI（Direct3D 11）进行 GPU 加速绘制。
  - 复制粘贴、选区、清屏/清回滚、标签页管理与地址栏。
- **会话管理**
  - 文件夹树、搜索过滤、新建/编辑/复制/删除会话。
  - 每个会话一个 JSON 文件，按子目录分组，保存在 `文档\MyShell\Sessions`。
- **导入 Xshell / Xftp**
  - 导入 `.xsh` / `.xfp` 会话文件，保留原始分组结构与备注。
  - 迁移 Xshell 已保存的密码（改用 Windows DPAPI 重新加密保存）以及配色方案。
- **键盘与界面**
  - 实现 Xshell 8 的默认快捷键表（手册中列出的全部预定义快捷键）。
  - 单窗口多标签界面：菜单栏、标准工具栏、地址栏、状态栏。
  - 简体中文界面，术语沿用 Xshell / Xftp 中文版；支持高分辨率缩放与中文输入法。
- **安全**
  - 密码使用 Windows 数据保护接口（DPAPI）加密后保存在本机。
  - 认证前校核主机密钥，并以 `known_hosts` 格式保存信任记录。

### 尚未实现

- Xftp 风格的文件管理：SFTP/FTP/FTPS 文件浏览器、双栏文件标签、传输队列、文件夹同步、
  书签、权限修改等。
- 隧道/端口转发窗格、ZMODEM/trzsz、本地终端（CMD/PowerShell/WSL）、
  Telnet/Rlogin/串口协议。
- 撰写栏、快速命令窗格、会话日志、高亮集、完整的选项与配色编辑器、主密码、
  用户密钥管理器与主机密钥管理器、托盘与通知。
- 脚本引擎（JavaScript/Python）、RDP 远程桌面标签页。

部分属于后续功能的菜单项已经占位，点击后只会在状态栏提示“尚未实现”。

## 系统要求

- **操作系统：** Windows 10 / 11（x64）——目前仅支持 Windows。
- **显卡：** 支持 Direct3D 11 的显卡。
- **运行环境：** 发布的压缩包为自包含单文件程序，无需另外安装 .NET 运行时；
  从源码构建需要 .NET 11 SDK（11.0.100 或更新版本）。

## 下载与运行

1. 到 [Releases](https://github.com/yangfei/MyShell/releases) 下载最新压缩包
   （例如 `MyShell-0.1.0-win-x64.zip`）。
2. 可选：对照同名的 `.sha256` 文件校验压缩包的 SHA-256。
3. 解压后运行 `MyShell.exe`。首次启动时如果检测到本机的 Xshell / Xftp 会话，
   导入向导会提示迁移。

### 数据保存位置

| 路径 | 内容 |
| --- | --- |
| `文档\MyShell\Sessions\` | 会话文件（JSON）；子目录就是分组 |
| `文档\MyShell\known_hosts` | 受信任的 SSH 主机密钥（OpenSSH 格式） |
| `文档\MyShell\ColorSchemes\` | 配色方案（`.scs` / `.json`） |
| `文档\MyShell\settings.json` | 全局设置 |
| `%LOCALAPPDATA%\MyShell\window.json` | 窗口位置、大小与面板布局缓存 |

## 从源码构建

前置条件：

- Windows 10 / 11（x64）
- [.NET 11 SDK](https://dotnet.microsoft.com/download/dotnet/11.0)（`11.0.100` 或更新；
  仓库在 `global.json` 中固定了 SDK 版本）

```powershell
git clone https://github.com/yangfei/MyShell.git
cd MyShell

# 还原、构建与运行
dotnet build MyShell.slnx
dotnet test MyShell.slnx
dotnet run --project src/MyShell.App

# 自包含单文件发布（Windows x64）
dotnet publish src/MyShell.App/MyShell.App.csproj `
  -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true -o publish
```

仓库结构：

```
.
├─ src/
│  ├─ MyShell.App/        界面层：AwAUI 组件、对话框、外壳与终端视图
│  ├─ MyShell.Core/       与界面无关的逻辑：SSH、会话、导入、安全、配置
│  └─ MyShell.Terminal/   终端仿真核心（引入的 XtermSharp.Net 源码与扩展）
├─ tests/                 三个工程的单元测试（xUnit v3）
├─ docs/baseline/         提取的 Xshell/Xftp 菜单与快捷键基线
├─ tools/                 开发、探针与测试服务端脚本
└─ .github/               CI、发布工作流与 Issue/PR 模板
```

验证方式：

- `dotnet test MyShell.slnx`——终端仿真、导入/存储/安全与界面逻辑的单元测试（共 350+ 项）。
- `python -I tools/sshtest/run.py --no-build`——针对本机测试服务端的 SSH 连接层端到端自测。
- `python -I tools/uiprobe/run.py --no-build`——程序自己驱动主窗口的界面探针（需要 Windows
  桌面会话）。

## 路线图

- **里程碑 1——可用的 SSH 终端（已完成，v0.1.0）：** 工程骨架、会话模型与存储、
  Xshell/Xftp 导入、连接管理器、终端仿真与视图、Xshell 快捷键表、认证与主机密钥提示、
  复制粘贴、断线重连。
- **里程碑 2——对齐 Xshell 全功能（进行中）：** 会话属性与选项、配色/字体/高亮编辑器、
  查找栏、会话日志、撰写栏、快速命令、按键映射、隧道与跳板机界面、本地终端、
  Telnet/串口、主密码、托盘与通知。
- **里程碑 3——文件管理（Xftp）：** 文件标签页、传输引擎与队列、与资源管理器互拖、
  书签、权限、直接编辑、文件夹同步、计划任务、FTP/FTPS、与终端联动。
- **里程碑 4——脚本与 RDP：** 兼容 Xshell 脚本接口的 JavaScript/Python 脚本、RDP 标签页、
  导出、单实例、打包发布与文档。

## 参与贡献

欢迎提交缺陷报告、功能建议、文档改进与代码。开始之前请先阅读
[贡献指南](CONTRIBUTING.md) 与[行为准则](CODE_OF_CONDUCT.md)。
发现安全漏洞时**不要**公开提交 Issue，请按[安全策略](SECURITY.md)私下报告。

- [提交 Issue](https://github.com/yangfei/MyShell/issues/new/choose)
- [参与讨论](https://github.com/yangfei/MyShell/discussions)
- [更新日志](CHANGELOG.md)

## 免责声明

MyShell 是独立的开源项目，**与 NetSarang Computer, Inc. 没有任何关联、认可或赞助关系**。
Xshell、Xftp 与 NetSarang 是其各自权利人的商标。MyShell 不是 Xshell/Xftp 的再分发或修改版，
而是独立实现，仅用于兼容已有的会话文件与用户熟悉的快捷键布局。

## 致谢

- [AwAUI](https://www.nuget.org/packages/AwAUI.Desktop.App)——纯 C# 自绘界面框架。
- [SSH.NET](https://github.com/sshnet/SSH.NET)——SSH 协议实现。
- [XtermSharp.Net](https://github.com/sokol-44/XtermSharp.Net)——终端仿真核心
  （源码引入，MIT 许可）。
- [NStack.Core](https://www.nuget.org/packages/NStack.Core)——文本与编码辅助库。

## 许可证

[MIT](LICENSE) © MyShell contributors