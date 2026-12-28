# MyShell

[English](README.md) | **简体中文**

<img src="assets/icons/myshell-128.png" alt="MyShell" width="96" height="96" align="right" />

[![CI](https://github.com/yangfei/MyShell/actions/workflows/ci.yml/badge.svg)](https://github.com/yangfei/MyShell/actions/workflows/ci.yml)
[![Release](https://img.shields.io/github/v/release/yangfei/MyShell?include_prereleases&label=release)](https://github.com/yangfei/MyShell/releases)
[![License: MIT](https://img.shields.io/badge/license-MIT-blue.svg)](LICENSE)
[![.NET 11](https://img.shields.io/badge/.NET-11.0-512BD4.svg)](https://dotnet.microsoft.com/download/dotnet/11.0)

MyShell 是一个面向 Windows 的开源终端与文件传输工具，目标是把 **Xshell** 与 **Xftp** 的常用能力合并到一个程序里，
供个人日常使用，以 MIT 许可证开源。程序使用 C# 与 **.NET 11** 编写，界面基于
[AwAUI](https://www.nuget.org/packages/AwAUI.Desktop.App)——一个纯 C# 自绘、支持 Direct3D 11 硬件加速的界面框架。

界面与操作习惯尽量沿用 Xshell 8 / Xftp 中文版：终端页与文件页各自使用一整套菜单、工具栏和快捷键
（文件页为 文件、编辑、查看、命令、工具、窗口、帮助），红绿「新建终端 / 新建文件传输」按钮、按组排列并带下拉的工具栏按钮、
整行会话栏、可选的链接栏、顶部查找栏、带编号的蓝色活动标签和状态栏，
以及会话选择对话框、会话管理器和分组树、标签页、对话框、快捷键表、导入 Xshell / Xftp 已有会话，和现代终端所需的撰写栏、快速命令、日志、配色与高亮等。

> **项目状态：开发阶段（预发布）。** 功能仍在补齐与打磨，部分协议与细节只在单元测试、本机模拟服务端或界面探针里验证过，详见「已知限制与未完成项」。

## 界面

![MyShell 主窗口：Xshell 8 风格的菜单栏、工具栏、会话栏、查找栏、标签栏与状态栏，SSH 终端里的 error / warn 按高亮集着色](docs/screenshots/terminal.png)

| 多窗格布局（四宫格） | 文件传输（Xftp 风格双栏） |
| --- | --- |
| ![四宫格多窗格布局](docs/screenshots/multipane.png) | ![文件传输标签](docs/screenshots/files.png) |

| 远程桌面标签 | 选项对话框 |
| --- | --- |
| ![远程桌面标签](docs/screenshots/remote-desktop.png) | ![选项对话框](docs/screenshots/options.png) |

<details>
<summary>更多截图：按键对应、配色方案、突出显示集、隧道</summary>

| 按键对应 | 配色方案 |
| --- | --- |
| ![按键对应](docs/screenshots/keymap.png) | ![配色方案](docs/screenshots/colors.png) |

| 突出显示集 | 隧道 |
| --- | --- |
| ![突出显示集](docs/screenshots/highlights.png) | ![隧道](docs/screenshots/tunnels.png) |

</details>

截图由 `python tools\screenshots\run.py` 自动生成，里面的会话、地址和终端内容都是演示数据。

## 主要功能

### 终端与会话

- **SSH 终端**：密码、私钥（含口令）、键盘交互式认证；多级跳板机；主机密钥校验（OpenSSH `known_hosts` 格式）；
  连接超时、保活、断线自动重连；远端命令、端口转发（本地 / 远程 / 动态）。
- **其他终端协议**：本地终端（Windows 伪控制台，命令与工作目录可配置）、Telnet、Rlogin、串口（端口、波特率、数据位、校验、停止位、流控）。
- **终端仿真**：基于引入源码的 [XtermSharp.Net](https://github.com/sokol-44/XtermSharp.Net)（MIT），补全中文宽字符、
  真彩色、回滚缓冲区、窗口缩放重排；AwAUI（Direct3D 11）绘制；支持选区复制、右键粘贴、括号粘贴、
  顶部常驻的「在终端中查找」栏（`Ctrl+Shift+F` 聚焦，区分大小写 / 全字 / 正则、上一个 / 下一个、匹配数）、撰写栏。
- **界面布局（Xshell 8 / Xftp 8 风格）**：终端页七个顶级菜单（文件、编辑、查看、工具、选项卡、窗口、帮助），工具栏按组排列并带下拉
  （新建 / 打开会话、断开 / 重新连接、会话属性、复制 / 粘贴 / 查找、配色方案 / 编码 / 字体、新建终端 / 新建文件传输、全屏、
  按键对应 / 突出显示集 / 运行脚本、开始 / 停止记录、新选项卡组 / 排列），
  整行会话栏（输入已保存的会话名、「用户名@主机:端口」或 `sftp://主机/路径` 回车打开，左侧按钮打开会话选择对话框，右侧下拉列出会话），
  可选的链接栏，带编号、状态圆点、关闭按钮的标签栏（右侧有新建、滚动和所有标签下拉；双击空白打开本地终端），
  以及显示终端尺寸、光标位置、会话数和 CAP / NUM 的状态栏。切换标签时整组切换到该页的菜单、工具栏和快捷键；
  左侧会话管理器与 Xshell 8 一样默认收起，从工具栏、`Alt+O` 或「查看 → 会话管理器」打开。
- **外观与效率**：配色方案管理、突出显示集、按键对应、选项对话框、12 个快速命令（`Ctrl+F1`～`Ctrl+F12`，快速命令栏默认收起，可从「查看 → 快速命令」打开）、
  工具栏的编码 / 字体（字体、样式、字号）下拉，查看菜单的撰写栏，以及「新选项卡组」（右、底部、顶、左）和「排列」菜单；
  多窗格布局（单窗格 / 两栏 / 两行 / 四宫格 / 多窗格全屏）、简洁布局模式、全屏、总在最前、标签管理器。
- **菜单与键盘**：菜单栏支持 `Alt` + 助记字母、方向键进出子菜单、回车确认和 `Esc` 逐层收起；工具栏下拉与右键菜单同样支持方向键导航、
  子菜单、勾选和禁用项，关闭后焦点回到发起操作的控件。主菜单、右键菜单和工具栏悬停提示里的快捷键跟随「按键对应」设置更新。
- **日志**：手动开始 / 停止记录，支持按会话自动开始、时间戳、写入终端控制序列，打开日志文件或日志目录。
- **ZMODEM**：菜单提供「用 ZMODEM 接收 / 发送」，接收文件默认保存到 `文档\MyShell\Downloads`。
- **安全与密钥**：密码与私钥口令默认用 Windows 数据保护接口（DPAPI）加密保存；可选主密码；
  用户密钥管理器（生成 / 导入 / 复制 / 保存公钥）；主机密钥管理器（查看 / 删除 / 清空）。

### 文件传输（Xftp 风格）

- SFTP（复用安全外壳协议连接或在文件标签里新建）与 FTP / FTPS 文件标签，双栏浏览（左本地、右远端）；
  终端通过 OSC 7 报告当前目录时，打开文件传输优先定位到终端当前目录。
- 文件页有独立的 Xftp 风格菜单（文件、编辑、查看、命令、工具、窗口、帮助）、工具栏（向左 / 向右传输、打开会话、打开选中项、
  红终端、绿文件传输、本地选项卡、返回原终端等）和快捷键，与终端页整组切换。
- 目录导航、后退 / 前进 / 上级 / 刷新、路径输入跳转、本地与远端目录书签；文件列表支持方向键移动、回车打开、多选和 `Ctrl+C` / `Ctrl+V` 复制粘贴。
- 上传 / 下载、传输队列面板、进度与状态、失败重试、断点续传；目标已有同名文件时先确认覆盖，
  「清空已完成」只移除已完成的记录，失败和已取消的任务保留下来以便重试。
- 远端文件操作：用记事本编辑后上传、复制路径、权限编辑、在终端中打开、返回原终端；来源终端断开时文件页同步显示断开并可以重新连接。

### 脚本（xsh 对象模型）

- **JavaScript**：用 Jint 在本进程里执行 `.js` 脚本，注入全局 `xsh` 对象。
- **Python**：使用外部 Python 解释器运行 `.py` 脚本，主程序在本机回环地址开临时端口（随机令牌鉴权、JSON 行协议），
  并通过 `文档\MyShell\Scripts\xsh.py` 桥接模块提供同名的 `xsh` 接口；
  解释器查找顺序：环境变量 `MYSHELL_PYTHON`、常见安装位置、`PATH`、`py.exe`。
- `xsh` 接口：`xsh.Session.Send / SendLine / WaitForString / Sleep / Disconnect`、
  `xsh.Screen.Send / Get / GetLines / WaitForString`、`xsh.Dialog.MsgBox / Prompt`。
  脚本读写的是运行时当前活动的终端会话；`WaitForString` 出现返回 `true`、超时返回 `false`（默认 30 秒）。
- 工具 → 脚本：运行脚本文件（`.js` / `.py`）、脚本管理器（列出 `文档\MyShell\Scripts` 中的脚本，可运行 / 刷新 / 打开目录）；
  脚本在后台线程运行，同一时间只运行一个脚本。

### 远程桌面（RDP）

- 打开 RDP 会话就和终端一样：新建标签、自动连接，远程桌面画面直接显示在标签里，不再弹出独立窗口。
- 画面大小跟着窗口走：拖动窗口、开关侧栏、切换多窗格布局或全屏时，远程桌面的分辨率自动改成标签内容区的大小
  （用控件的 `UpdateSessionDisplaySettings`，不用重连）；控件或服务器不支持时改为整体缩放显示。
- 画面由单独的 `MyShell.RdpHost` 进程承载（Windows 自带的远程桌面 ActiveX 控件 `MsTscAx`），它把自己挂成主窗口的子窗口；
  支持服务器、端口、用户名、密码（经环境变量 `MYSHELL_RDP_PASSWORD` 传递，不出现在进程命令行）；连上以后连接断了会在标签里说明原因。
- 菜单、对话框盖在画面上时会先让开（它们是主窗口自己画的，盖不住另一个进程的窗口），关掉以后画面回来，连接不受影响。
- 会话属性连接页支持选择 RDP 协议并使用默认端口 3389；标签右键和工具栏提供「重新连接」「断开连接」。
- 拿不到主窗口句柄时退回独立窗口（仍然可用）。

### 图标

- 主程序和远程桌面宿主共用圆形熊猫图标，窗口标题栏、任务栏和托盘也使用这套图标。
  `assets/myshell.svg` 内嵌熊猫原图，生成脚本从中导出 9 种尺寸的 `assets/icons/*.png` 和多尺寸图标 `assets/myshell.ico`。
- 会话类型的彩色图标（`src/MyShell.App/Assets/protocols/*.svg`）：每种协议一个颜色——SSH 蓝、Telnet 青、Rlogin 靛、
  本地终端深灰蓝（都是「>_」），SFTP 青绿、FTP 琥珀、FTPS 深琥珀（都是上下箭头），远程桌面紫色（显示器），串口灰蓝（针脚）；
  显示在会话管理器的会话树和标签上。
- 安装生成工具的依赖（`python -m pip install Pillow resvg-py`）后，分别运行 `python tools\icons\build_icons.py`（程序图标）与 `python tools\icons\preview_protocols.py`（协议图标预览）。

### 会话管理、导入与桌面集成

- 文件夹树与搜索过滤、新建 / 编辑 / 复制 / 删除会话；每个会话一个 JSON 文件，按子目录分组保存在 `文档\MyShell\Sessions`。
- 导入 Xshell / Xftp 的 `.xsh` / `.xfp` 会话文件，保留分组与备注，迁移已保存的密码（改用本机保护方式重新加密）与配色方案。
- 系统托盘图标（最小化到托盘 / 关闭到托盘策略、托盘菜单恢复主窗口或退出）。
- 单实例：正常启动只允许一个实例，再次启动会把启动参数转发给已有实例、尝试激活已有窗口后退出；
  转发失败时提示后退出。探针 / 自测 / 按键回放 / 基准测试模式以及「窗口 → 新建窗口」显式启动的多窗口进程不受单实例限制。

## 系统要求

- **操作系统**：Windows 10 / 11（x64）。
- **显卡**：支持 Direct3D 11 的显卡（不可用时 AwAUI 会回退软件渲染）。
- **运行环境**：发布的单文件版本为自包含程序，无需另外安装 .NET 运行时；
  从源码构建和测试需要 **.NET 11 SDK（11.0.100 或更新）**。远程桌面宿主 `MyShell.RdpHost` 在同一个解决方案里，一起构建。

## 构建、运行、测试与发布

> **确认用的是 .NET 11 SDK。** 如果机器上的 `PATH` 里还有别的版本的 `dotnet`，请把下面的 `$dotnet` 换成 .NET 11 的 `dotnet.exe` 完整路径。

```powershell
$dotnet = 'dotnet'   # 或 'C:\Program Files\dotnet\dotnet.exe' 等 .NET 11 SDK 的路径

# 还原、构建（要求 0 警告 0 错误）
& $dotnet build MyShell.slnx -v q --nologo

# 全部单元测试（先构建，再用 --no-build）
& $dotnet test MyShell.slnx --no-build

# 直接运行 Debug 版本（也可以 & $dotnet run --project src/MyShell.App）
& $dotnet src\MyShell.App\bin\Debug\net11.0\MyShell.dll

# 自包含单文件发布（Windows x64）：主程序和远程桌面宿主各发布一次
& $dotnet publish src/MyShell.App/MyShell.App.csproj `
  -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o publish
& $dotnet publish src/MyShell.RdpHost/MyShell.RdpHost.csproj `
  -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:DebugType=none -o publish/RdpHost
```

发布目录里是 `publish\MyShell.exe` 和 `publish\RdpHost\MyShell.RdpHost.exe`，分发时两者要放在一起
（`MyShell.RdpHost.exe` 在 `MyShell.exe` 同目录或 `RdpHost\` 子目录里都能被找到，也可以用环境变量 `MYSHELL_RDPHOST` 指向它）。
远程桌面宿主是单独的进程：单独发布 `MyShell.App` 不会把它带出来，不带它时 RDP 标签会提示找不到宿主程序。
`release.yml` 打标签发布时会自动把两个程序一起打进压缩包。

### 界面探针与自测工具

- **SSH 连接层自测**（需要 Python 3 与 `cryptography`）：

  ```powershell
  python tools\sshtest\run.py --no-build
  ```

  会在临时目录生成本机测试密钥并启动本机测试 SSH 服务端（`tools/sshtest/server.py`），对连接层各环节做端到端核对；
  支持 `--no-build`、`--port`、`--keep`、`--only`、`--debug`。不带 `--no-build` 时会先调用 .NET 11 构建（可用环境变量 `MYSHELL_DOTNET` 指定）。

- **界面探针**（需要 Windows 桌面会话）：

  ```powershell
  python tools\uiprobe\run.py --no-build
  ```

  程序自己驱动主窗口走一遍关键路径，每步截图并把结果写到 `tools\uiprobe\out\result.json` 与 `*.png`；
  使用临时数据目录，不碰真实的会话库与设置；退出码 0 表示全部通过。支持 `--no-build`、`--keep`、`--port`、`--timeout`。

- **真机 SSH 联调探针 RealProbe**（手动使用；不要把密码写到命令行或仓库里）：

  ```powershell
  & $dotnet build tools\RealProbe\RealProbe.csproj -v q --nologo
  $env:MYSHELL_PROBE_PASSWORD = '<服务器密码>'
  & $dotnet tools\RealProbe\bin\Debug\net11.0\RealProbe.dll `
      --host <主机> --user <用户名> --kind linux --port 22
  ```

  密码只从环境变量 `MYSHELL_PROBE_PASSWORD` 读取；`--kind` 可取 `linux` 或 `windows`，可选 `--no-vim`；
  它会在服务器自己的临时位置写测试文件并在测完后删除，不安装软件、不改服务器配置。

- **远程桌面真机自检**（手动使用；需要一台可以远程桌面的 Windows 机器、Python 3 与 Pillow）：

  ```powershell
  $env:MYSHELL_PROBE_PASSWORD = '<远程桌面的密码>'
  python tools\rdpcheck\run.py --no-build --server <主机> --user <用户名> --port 3389
  ```

  程序启动后连这台机器，核对打开标签就自动连接、画面嵌在标签里且位置大小正确、窗口变大变小时远程分辨率跟着改、
  切标签 / 打开右键菜单 / 菜单栏下拉 / 对话框时画面让开与回来、断开与重新连接、关标签后宿主进程结束；
  结果写到 `tools\rdpcheck\out\rdpcheck.json`，画面截图为同目录的 `*.png`。同一个用户同时只保持一个远程桌面会话，
  自检期间不要用别的客户端登录同一个账号。

- 其他辅助工具：`tools\SshProbe`（用底层 SSH.NET 库做最小连接探针，`dotnet build tools\SshProbe\SshProbe.csproj`）、
  `tools\keytest_shortcuts.py`（让程序回放快捷键表并核对日志）、`tools\icons\`（生成程序图标与协议图标预览）。

仓库结构：

```text
.
├─ assets/                程序图标（ico / png / svg）
├─ src/
│  ├─ MyShell.App/        界面层：AwAUI 组件、对话框、外壳、终端与文件视图（Assets/protocols 是会话类型的彩色图标）
│  ├─ MyShell.Core/       与界面无关的逻辑：SSH、协议、会话、脚本、安全、配置
│  ├─ MyShell.Terminal/   终端仿真核心（引入的 XtermSharp.Net 源码与扩展）
│  └─ MyShell.RdpHost/    远程桌面宿主（WinForms + Windows 自带 ActiveX 控件；画面作为子窗口嵌在 RDP 标签里）
├─ tests/                 各工程单元测试（xUnit v3）
├─ docs/baseline/         提取的 Xshell / Xftp 菜单与快捷键基线
├─ tools/                 开发、探针、自检与测试服务端脚本
└─ .github/               CI、发布工作流与 Issue/PR 模板
```

## 数据目录

| 路径 | 内容 |
| --- | --- |
| `文档\MyShell\Sessions\` | 会话文件（每个会话一个 JSON）；子目录就是分组 |
| `文档\MyShell\known_hosts` | 受信任的 SSH 主机密钥（OpenSSH 格式） |
| `文档\MyShell\Keys\` | 用户私钥与同名 `.pub` 公钥 |
| `文档\MyShell\ColorSchemes\` | 配色方案（`.scs` / `.json`） |
| `文档\MyShell\HighlightSets\` | 高亮集（`.json`） |
| `文档\MyShell\Logs\` | 终端日志（按会话设置或手动选择路径） |
| `文档\MyShell\Downloads\` | ZMODEM 接收文件的默认保存目录 |
| `文档\MyShell\Scripts\` | `.js` / `.py` 脚本目录，以及 Python 桥接模块 `xsh.py` |
| `文档\MyShell\quick_commands.json` | 12 个快速命令 |
| `文档\MyShell\bookmarks.json` | 文件标签的本地 / 远端目录书签 |
| `文档\MyShell\settings.json` | 全局设置（外观、终端、快捷键覆盖、托盘等） |
| `文档\MyShell\master.json` | 主密码验证信息（盐、PBKDF2 迭代次数、验证哈希；不含明文） |
| `%LOCALAPPDATA%\MyShell\window.json` | 窗口位置、大小与面板布局缓存（丢了也无所谓） |

需要备份的是 `文档\MyShell` 目录。凭据的保护依赖当前 Windows 用户（DPAPI）或主密码文件，
把数据目录复制到别的机器或别的 Windows 用户下不一定能解出已保存的密码。

## 主要快捷键

下面是 `src/MyShell.App/Shell/ShellCommands.cs` 里 `XshellDefaults`
从 Xshell 8 快捷键表汇总的主要默认快捷键（完整表及可自定义项在「工具 → 按键对应」里查看和修改）：

| 快捷键 | 操作 |
| --- | --- |
| `Alt+1`～`Alt+9`、`Alt+0` | 切换到第 1～10 个会话标签 |
| `Ctrl+Tab` / `Ctrl+Shift+Tab` | 下一个 / 上一个会话标签 |
| `Shift+Tab` | 切换到最近使用的会话标签 |
| `Shift+Alt+N` | 打开新标签 |
| `Shift+Alt+T` | 复制当前会话 |
| `Ctrl+Shift+F4` | 关闭标签 |
| `Alt+N` / `Alt+O` | 新建会话 / 打开会话 |
| `Alt+P` / `Alt+C` | 会话属性 / 断开连接 |
| `Ctrl+Shift+R` | 重新连接 |
| `Ctrl+Alt+N` / `Ctrl+Alt+T` / `Ctrl+Alt+F` | 新建窗口 / 新建终端 / 新建文件传输 |
| `Alt+Left` / `Alt+Right` | 上一个 / 下一个窗口 |
| `Alt+D` / `Alt+M` | 焦点移到地址栏 / 会话管理器 |
| `Alt+I` / `Alt+J` | 焦点移到撰写栏 / 撰写窗格（撰写窗格尚未实现） |
| `Alt+S` / `Alt+L` | 简洁布局模式 / 更改布局 |
| `Shift+Alt+L` / `Shift+Alt+Enter` | 向上选择布局 / 多窗格全屏 |
| `Alt+Enter` / `Alt+A` | 切换全屏 / 总在最前 |
| `Alt+R` | 透明（尚未实现） |
| `Ctrl+Shift+Alt+[` / `Ctrl+Shift+Alt+]` | 减小 / 增大字号 |
| `Ctrl+Shift+C`、`Ctrl+Insert` | 复制 |
| `Ctrl+Shift+V`、`Shift+Insert` | 粘贴 |
| `Alt+Insert` | 粘贴选区 |
| `Ctrl+Shift+F` | 查找 |
| `Ctrl+Shift+L` | 清除屏幕 |
| `Ctrl+Shift+B` | 清除回滚缓冲区 |
| `Ctrl+Shift+A` | 清除屏幕与回滚缓冲区 |
| `Pause` / `Ctrl+Pause` | 发送中断信号（Ctrl+C） |
| `Shift+↑` / `Shift+↓` | 向上 / 向下滚动 |
| `Shift+PageUp` / `Shift+PageDown` | 向上 / 向下翻页 |
| `Shift+Home` / `Shift+End` | 滚动到开头 / 末尾 |
| `Ctrl+F1`～`Ctrl+F12` | 执行第 1～12 号快速命令 |
| `Ctrl+Alt+]` | 退回到本地提示符（尚未实现） |

文件标签页有单独的 Xftp 默认快捷键表，文件列表有焦点时生效：`Ctrl+Shift+F` 复制所选路径、`Ctrl+Shift+R` 复制当前文件夹路径、
`Ctrl+F` 搜索当前栏、`F5` 刷新当前栏、`Alt+←` / `Alt+→` 后退 / 前进、`Ctrl+C` / `Ctrl+V` 复制粘贴文件列表、
`Ctrl+E` 用记事本编辑、`Ctrl+Alt+T` / `Ctrl+Alt+F` 新建终端 / 文件传输、`Ctrl+D` 断开连接等；
同样可以在「工具 → 按键对应」里修改。

## 已知限制与未完成项

- **RDP 的一些细节**：画面来自另一个进程的窗口，所以菜单和对话框打开时它会先让开一下（画面闪一下再回来）；
  键盘焦点在远程桌面里时，主窗口的快捷键（如 `Alt+Enter` 全屏、`Ctrl+Shift+F4` 关标签）不会触发，要用鼠标点标签栏或工具栏；
  颜色深度固定 32，会话属性里暂时没有分辨率、颜色深度和全屏选项；远程分辩率按标签内容区的像素数设置（不随显示缩放放大远程里的文字）。
- **真机联调范围有限**：自动化测试里的 SSH 走本机模拟服务端，界面走界面探针；RDP 有 `tools\rdpcheck\run.py` 做真机自检，
  真实 SSH 服务器有 RealProbe；Telnet、Rlogin、串口、FTP / FTPS、ZMODEM 的端到端联调没有纳入自动验收，
  不排除真实设备 / 服务端上存在兼容性问题。
- **脚本**：Python 脚本依赖本机可用的外部 Python 解释器；同一时间只允许一个脚本运行，没有强制停止或执行超时；
  `xsh` 只实现了 `Session`、`Screen`、`Dialog` 的常用方法，不等同于 Xshell 的全部脚本接口；JavaScript 脚本在后台线程同步执行，死循环脚本会一直占用该后台线程。
- **主密码细节**：主密码只用于重新加密会话中保存的密码与私钥口令（`master.json` 存验证信息，不含明文），
  会话的其他字段、配色、脚本等文件不加密；忘记主密码无法找回已加密的凭据；启动时连续输错 3 次会退出程序。
- **尚未实现的菜单 / 快捷键**：退回到本地提示符、透明、焦点移到撰写窗格仍未实现；帮助与关于对话框已提供。
  文件夹同步、计划任务、导出、资源管理器拖放等 Xftp 高级功能尚未实现。
- **终端当前目录**：文件页定位到终端当前目录依赖命令行程序通过 OSC 7 报告工作目录；没有报告时会打开会话配置的起始目录或文件通道默认目录，
  并在提示条里说明实际落点。
- **字符编码**：工具栏的编码选择会把选择写进当前会话 / 全局设置，但终端文字解码目前固定按 UTF-8 处理，选 GBK 等编码不会改变解码方式。
- **单实例与新建窗口**：正常启动只允许一个实例；「窗口 → 新建窗口」通过环境变量显式允许多开窗口，因此该功能可以绕过单实例检查。
- **平台**：目前仅支持 Windows（x64）；界面与终端渲染依赖 Direct3D 11（不可用时自动回退软件渲染，性能会下降）。

## 参与贡献与许可

欢迎提交缺陷报告、功能建议和文档改进；开始之前请阅读[贡献指南](CONTRIBUTING.md)与[行为准则](CODE_OF_CONDUCT.md)。
发现安全漏洞时**不要**公开提交 Issue，请按[安全策略](SECURITY.md)私下报告。

- [提交 Issue](https://github.com/yangfei/MyShell/issues/new/choose)
- [参与讨论](https://github.com/yangfei/MyShell/discussions)
- [更新日志](CHANGELOG.md)

## 免责声明与致谢

MyShell 是独立的开源项目，**与 NetSarang Computer, Inc. 没有任何关联、认可或赞助关系**。
Xshell、Xftp 与 NetSarang 是其各自权利人的商标。MyShell 不是 Xshell / Xftp 的再分发或修改版。

本项目使用或参考了 [AwAUI](https://www.nuget.org/packages/AwAUI.Desktop.App)、
[SSH.NET](https://github.com/sshnet/SSH.NET)、[FluentFTP](https://github.com/robinrodricks/FluentFTP)、
[XtermSharp.Net](https://github.com/sokol-44/XtermSharp.Net)（源码引入，MIT）、
[NStack.Core](https://www.nuget.org/packages/NStack.Core)、[Jint](https://github.com/sebastienros/jint) 等开源组件。

## 许可证

[MIT](LICENSE) © MyShell contributors
