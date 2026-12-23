# Changelog

All notable changes to MyShell are documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

### Added

- Work in progress toward Milestone 2 (Xshell feature parity).

## [0.1.0] - 2026-12-23

First public pre-release: Milestone 1 — a usable SSH terminal.

### Added

- SSH terminal with password, private-key (with passphrase) and keyboard-interactive
  authentication.
- Multi-hop jump hosts, OpenSSH `known_hosts`-compatible host-key verification, keep-alive
  and reconnect.
- Terminal emulation based on vendored XtermSharp.Net with CJK wide-character support,
  true color, scrollback and reflow, rendered via AwAUI on Direct3D 11.
- Session manager with folder tree, search filter, and create/edit/duplicate/delete dialogs;
  JSON session store under `Documents\MyShell\Sessions`.
- Import wizard for Xshell (`.xsh`) and Xftp (`.xfp`) sessions, including folder hierarchy,
  saved-password migration to Windows DPAPI protection and Xshell color schemes.
- Xshell 8 default shortcut table, copy/paste, address bar, tabs, menu bar, toolbar and
  status bar.
- Simplified Chinese interface, high-DPI support and IME input.
- GitHub Actions CI (build and test) and automated Windows x64 self-contained release
  workflow.

[Unreleased]: https://github.com/yangfei/MyShell/compare/v0.1.0...main
[0.1.0]: https://github.com/yangfei/MyShell/releases/tag/v0.1.0