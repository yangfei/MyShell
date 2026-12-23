# Changelog

All notable changes to MyShell are documented here. The format follows
[Keep a Changelog](https://keepachangelog.com/en/1.1.0/) and the project adheres to [Semantic Versioning](https://semver.org/).

## [Unreleased]

## [0.3.0] - 2026-12-23

The main window is redrawn to match the Xshell 8 interface, while keeping every existing feature.

### Changed

- **Xshell 8-style main window**: seven top-level menus (File, Edit, View, Tools, Tabs, Window, Help), a grouped toolbar with split
  drop-down buttons (new / open session, disconnect / reconnect, session properties, find, encoding, font, color schemes, highlight sets,
  full screen, key map, compose bar, logging, quick commands, scripts, new terminal / file transfer, layout direction), a full-width
  session bar with a session drop-down, the hint bar, an always-visible top find bar (`↑` / `↓` / `Aa` / `全字` / `.*`, match count),
  numbered tabs with a blue active tab, `+`, scroll buttons and an all-tabs drop-down, and a status bar with terminal size
  (`columns x rows`), cursor position, session count and `CAP` / `NUM` indicators.
- The session manager (and tunnel pane) starts collapsed like Xshell 8: open it from the toolbar buttons, `Alt+O` / `Alt+M` or View → Session Manager.
- The quick command bar is hidden by default; enable it from View → Quick Command Bar (`Ctrl+F1`–`Ctrl+F12` still work).
- The find bar moved from the terminal's top-right overlay to a fixed bar under the hint bar; `Esc` clears the matches and returns focus to the terminal.
- The toolbar's new-terminal split button exposes New File Transfer (also `Ctrl+Alt+F`).
- New Tabs menu: new tab, new tab group (right / bottom / top / left), duplicate session, close / close others / close to the right / close all,
  show numbers, show status icon.
- The font picker changes font family, style (Normal / Bold) and size for the current session (bold style is now rendered);
  the encoding picker updates the session's encoding setting; the layout picker splits in the four directions.
- Toolbar icons are original line icons (Lucide-based, ISC) plus two project-drawn colored icons — similar in spirit to Xshell's, not copies.

## [0.2.0] - 2026-12-23

A large step from the first open-source drop: the remaining Xshell / Xftp feature set, Remote Desktop embedded in tabs, and a proper project identity.

### Added

- **Terminal**: search bar (`Ctrl+Shift+F`), compose bar, 12 quick commands, session logging (manual or auto start, timestamps),
  color scheme manager with import of `.scs` schemes, highlight sets, key map dialog, ZMODEM receive / send, local terminal (ConPTY),
  Telnet, Rlogin and serial ports, port forwarding / tunnels pane and tunnels dialog, keep-alive, automatic reconnect.
- **Layouts and tabs**: multi-pane layouts (two columns, two rows, 2×2, full-screen multi-pane), compact layout, full screen,
  always on top, tab manager.
- **File transfer (Xftp style)**: file tabs with two panes, SFTP reusing the terminal's SSH connection (`Ctrl+Alt+F`),
  FTP / FTPS, transfer queue with progress / retry / resume, bookmarks, permissions editing, edit-and-upload, Explorer drag and drop.
- **Remote Desktop (RDP)**: RDP sessions open as tabs and connect automatically; the remote desktop is drawn **inside the tab**
  (hosted by the `MyShell.RdpHost` process attached as a child window of the main window); the remote resolution follows the window
  size without reconnecting; menus and dialogs step aside while open; disconnect reasons are shown in the tab.
- **Scripting**: `xsh` object model for JavaScript (Jint) and Python (external interpreter with the `xsh.py` bridge), script manager.
- **Security**: optional master password, user key manager, host key manager.
- **Desktop integration**: single instance, tray icon with close-to-tray, notifications.
- **Icons**: a designed app icon (blue-cyan rounded square, white prompt and up/down arrows) used for the executable, window,
  taskbar and tray, and colorful per-protocol icons in the session tree and on tabs.
- **Developer tooling**: real-machine Remote Desktop self-check (`tools/rdpcheck`), real-server SSH probe (`tools/RealProbe`),
  icon generators (`tools/icons`) and documentation screenshots (`tools/screenshots`).
- Community files: English and Chinese README with screenshots, contributing guide, code of conduct, security policy.

### Changed

- Opening an RDP session now creates a tab that connects right away instead of a separate window.
- Release packages now include `RdpHost\MyShell.RdpHost.exe` so Remote Desktop works out of the box.

### Fixed

- RDP connections to servers with Network Level Authentication stayed blank: the control's CredSSP support is now enabled.
- Transfer completion notification race: local and remote streams are closed before the completion event fires.
- Various terminal rendering, selection, input and dialog issues found by the UI probe.

## [0.1.0] - 2026-12-23

Initial open-source release.

- SSH terminal with password / private key / keyboard-interactive authentication, host key verification.
- Session manager with folder tree, Xshell / Xftp session import, 47 Xshell shortcuts, copy and paste, reconnect.

[Unreleased]: https://github.com/yangfei/MyShell/compare/v0.3.0...HEAD
[0.3.0]: https://github.com/yangfei/MyShell/compare/v0.2.0...v0.3.0
[0.2.0]: https://github.com/yangfei/MyShell/compare/v0.1.0...v0.2.0
[0.1.0]: https://github.com/yangfei/MyShell/releases/tag/v0.1.0
