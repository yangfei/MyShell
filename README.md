# MyShell

**English** | [简体中文](README.zh-CN.md)

[![CI](https://github.com/yangfei/MyShell/actions/workflows/ci.yml/badge.svg)](https://github.com/yangfei/MyShell/actions/workflows/ci.yml)
[![Release](https://img.shields.io/github/v/release/yangfei/MyShell?include_prereleases&label=release)](https://github.com/yangfei/MyShell/releases)
[![License: MIT](https://img.shields.io/badge/license-MIT-blue.svg)](LICENSE)
[![.NET 11](https://img.shields.io/badge/.NET-11.0-512BD4.svg)](https://dotnet.microsoft.com/download/dotnet/11.0)

MyShell is an open-source, native Windows terminal and file-transfer client intended as a
drop-in replacement for **Xshell** and **Xftp**. It is written in C# on **.NET 11** and renders
its user interface with [AwAUI](https://www.nuget.org/packages/AwAUI.Desktop.App), a
self-drawn, Direct3D 11-backed UI framework.

The goal is a single application that covers both terminals (SSH, local shells, Telnet,
serial) and file transfer (SFTP, FTP/FTPS), while keeping Xshell/Xftp shortcuts, dialogs and
workflows familiar — and remaining open source under the MIT license.

> **Project status: early development (pre-release).**
> Milestone 1 (a usable SSH terminal) is complete and published as `v0.1.0`.
> Xshell feature parity (Milestone 2), file management (Milestone 3) and scripting/RDP
> (Milestone 4) are in progress or planned. See [Roadmap](#roadmap).

## Features

### Available now (v0.1.0)

- **SSH terminal**
  - Password, private-key (with passphrase) and keyboard-interactive authentication.
  - Multi-hop jump hosts, host-key verification (OpenSSH `known_hosts` format), keep-alive,
    reconnect.
  - Terminal emulation based on [XtermSharp.Net](https://github.com/sokol-44/XtermSharp.Net)
    (vendored source, MIT), extended for CJK/wide characters, true color, scrollback and
    reflow.
  - GPU-accelerated rendering through AwAUI (Direct3D 11).
  - Copy/paste, selection, scrollback clearing, tab management and address bar.
- **Session management**
  - Folder tree with search/filter, create/edit/duplicate/delete sessions.
  - One JSON file per session, grouped by sub-directory, stored under
    `Documents\MyShell\Sessions`.
- **Import from Xshell / Xftp**
  - Imports `.xsh` / `.xfp` session files including folder hierarchy and notes.
  - Migrates saved passwords (re-encrypted with Windows DPAPI) and Xshell color schemes.
- **Keyboard & UI**
  - Xshell 8 default shortcut table (all predefined shortcuts from the manual).
  - Single-window tabbed workspace with menu bar, toolbar, address bar and status bar.
  - Simplified Chinese UI using Xshell/Xftp terminology, high-DPI aware, IME support.
- **Security**
  - Passwords are encrypted at rest with Windows Data Protection API (DPAPI).
  - Host keys are verified before authentication and stored in `known_hosts` format.

### Not implemented yet

- Xftp-style file management: SFTP/FTP/FTPS browser, dual-pane file tabs, transfer queue,
  synchronization, bookmarks, permission editing.
- Tunnels/port forwarding pane, ZMODEM/trzsz, local terminals (CMD/PowerShell/WSL),
  Telnet/Rlogin/serial protocols.
- Compose bar, quick-command pane, logging, highlight sets, full options/palette editors,
  master password, user-key and host-key managers, tray integration.
- Scripting (JavaScript/Python), RDP tabs.

Some menu entries exist for these upcoming features and show a notice in the status bar when
selected.

## System requirements

- **OS:** Windows 10 / 11 (x64) — Windows only for now.
- **GPU:** Direct3D 11 capable graphics adapter.
- **Runtime:** none for the published build (self-contained single executable);
  .NET 11 SDK (11.0.100 or newer) is required only for building from source.

## Download & run

1. Download the latest archive from [Releases](https://github.com/yangfei/MyShell/releases)
   (for example `MyShell-0.1.0-win-x64.zip`).
2. Verify its SHA-256 checksum against the published `.sha256` file (optional).
3. Extract and run `MyShell.exe`. On first launch, if Xshell/Xftp sessions are found, the
   import wizard offers to migrate them.

### Where MyShell stores data

| Path | Contents |
| --- | --- |
| `Documents\MyShell\Sessions\` | Session files (JSON); sub-folders are session groups |
| `Documents\MyShell\known_hosts` | Trusted SSH host keys (OpenSSH format) |
| `Documents\MyShell\ColorSchemes\` | Color schemes (`.scs` / `.json`) |
| `Documents\MyShell\settings.json` | Global settings |
| `%LOCALAPPDATA%\MyShell\window.json` | Window position, size and panel layout cache |

## Building from source

Prerequisites:

- Windows 10/11 x64
- [.NET 11 SDK](https://dotnet.microsoft.com/download/dotnet/11.0) (`11.0.100` or newer;
  the repository pins the SDK in `global.json`)

```powershell
git clone https://github.com/yangfei/MyShell.git
cd MyShell

# Restore, build and run
dotnet build MyShell.slnx
dotnet test MyShell.slnx
dotnet run --project src/MyShell.App

# Self-contained single-file release (Windows x64)
dotnet publish src/MyShell.App/MyShell.App.csproj `
  -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true -o publish
```

The repository layout:

```
.
├─ src/
│  ├─ MyShell.App/        UI layer: AwAUI components, dialogs, shell, terminal view
│  ├─ MyShell.Core/       UI-agnostic logic: SSH, sessions, import, security, config
│  └─ MyShell.Terminal/   Terminal emulation core (vendored XtermSharp.Net + extensions)
├─ tests/                 Unit tests (xUnit v3) for all three projects
├─ docs/baseline/         Extracted Xshell/Xftp menu & shortcut baseline
├─ tools/                 Development, probe and test-server scripts
└─ .github/               CI, release workflow and issue/PR templates
```

Test suites:

- `dotnet test MyShell.slnx` — unit tests for terminal emulation, import/storage/security and
  UI logic (350+ tests).
- `python -I tools/sshtest/run.py --no-build` — end-to-end SSH connection layer test against a
  local test server.
- `python -I tools/uiprobe/run.py --no-build` — self-driving UI probe that opens the main
  window and exercises key paths (requires a Windows desktop session).

## Roadmap

- **Milestone 1 — usable SSH terminal (done, v0.1.0):** project skeleton, session model and
  storage, Xshell/Xftp import, connection manager, terminal emulation and view, Xshell
  shortcut table, auth/host-key prompts, copy/paste, reconnect.
- **Milestone 2 — Xshell feature parity (in progress):** session properties and options,
  palette/font/highlight editors, find bar, logging, compose bar, quick commands, key mapping,
  tunnels and jump hosts UI, local terminals, Telnet/serial, master password, tray.
- **Milestone 3 — file management (Xftp):** file tabs, transfer engine and queue, drag & drop
  with Explorer, bookmarks, permissions, direct edit, synchronization, scheduled tasks,
  FTP/FTPS, terminal integration.
- **Milestone 4 — scripting & RDP:** JavaScript/Python scripting compatible with Xshell
  script APIs, RDP tabs, export, single instance, packaging and documentation.

## Contributing

Contributions are welcome — bug reports, feature requests, documentation and code. Please read
[CONTRIBUTING.md](CONTRIBUTING.md) and our [Code of Conduct](CODE_OF_CONDUCT.md) first.
For security vulnerabilities, do **not** open a public issue; follow [SECURITY.md](SECURITY.md).

- [Open an issue](https://github.com/yangfei/MyShell/issues/new/choose)
- [Start a discussion](https://github.com/yangfei/MyShell/discussions)
- [Changelog](CHANGELOG.md)

## Disclaimer

MyShell is an independent open-source project and is **not affiliated with, endorsed by, or
sponsored by NetSarang Computer, Inc.** Xshell, Xftp and NetSarang are trademarks of their
respective owners. MyShell is not a redistribution or modification of Xshell/Xftp; it is an
independent implementation designed to interoperate with existing session files and familiar
shortcut layouts.

## Acknowledgments

- [AwAUI](https://www.nuget.org/packages/AwAUI.Desktop.App) — self-drawn UI framework.
- [SSH.NET](https://github.com/sshnet/SSH.NET) — SSH protocol implementation.
- [XtermSharp.Net](https://github.com/sokol-44/XtermSharp.Net) — terminal emulation core
  (vendored source, MIT).
- [NStack.Core](https://www.nuget.org/packages/NStack.Core) — text/encoding helpers.

## License

[MIT](LICENSE) © MyShell contributors