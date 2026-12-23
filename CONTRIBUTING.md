# Contributing to MyShell

Thanks for your interest in MyShell! Contributions of every kind are welcome: bug reports, feature ideas,
translations, code, tests and documentation. This document gets you set up and explains how changes are reviewed.

**Languages:** English or Simplified Chinese are both fine in issues and pull requests. The UI is currently Simplified Chinese only.

## Before you start

- Check the [issue list](https://github.com/yangfei/MyShell/issues) — someone may already be working on it.
- For anything larger than a small fix, open an issue first so we can agree on the approach. That saves you time.
- **Never post passwords, private keys, session files exported from a real machine, or real hostnames / IP addresses of servers
  you are not allowed to disclose.** Use `203.0.113.0/24`, `198.51.100.0/24` or `192.0.2.0/24` (documentation ranges) in examples and screenshots.

## Development setup

- Windows 10 / 11, **.NET 11 SDK (11.0.100 or newer)**
- Optional, for the end-to-end tools: Python 3 with `paramiko`, `cryptography` and `Pillow`

```powershell
git clone https://github.com/<your-fork>/MyShell.git
cd MyShell
dotnet build MyShell.slnx -v q --nologo     # must finish with 0 warnings and 0 errors
dotnet test MyShell.slnx --no-build         # all unit tests must pass
```

Run the app with `dotnet src\MyShell.App\bin\Debug\net11.0\MyShell.dll`.
For a clean slate, start it with a temporary data directory: `--uiprobe <some folder>`.

## Verifying a change

Please run whatever is relevant to your change and paste the results in the pull request:

| What | Command | Notes |
| --- | --- | --- |
| Build | `dotnet build MyShell.slnx -v q --nologo` | 0 warnings, 0 errors |
| Unit tests | `dotnet test MyShell.slnx --no-build` | xUnit v3 |
| SSH connection layer | `python tools\sshtest\run.py` | local mock SSH / SFTP server |
| UI probe | `python tools\uiprobe\run.py` | drives the real main window; exit code 0 = pass |
| Remote Desktop (manual) | `python tools\rdpcheck\run.py --server <host> --user <user>` | only against a machine you are allowed to RDP into; password via `MYSHELL_PROBE_PASSWORD` |
| Docs screenshots | `python tools\screenshots\run.py` | regenerate when the UI changes |

The UI probe takes about a minute and needs an unlocked desktop session. Keep it green: if you add a dialog, a tab type or a
shortcut, add a step to `src/MyShell.App/Testing/UiProbe.cs`.

## Code guidelines

- C# with file-scoped namespaces and nullable reference types; keep the existing style of the file you are editing
  (comment density, naming, Chinese comments and user-facing strings).
- Keep protocol, transfer and session logic in `MyShell.Core` / `MyShell.Terminal` (no UI references) so it stays unit-testable;
  put only rendering and interaction in `MyShell.App`.
- The UI framework (AwAUI) has no synchronization context: after any `await`, hop back to the UI thread with `await workspace.ToUi()`.
- User-facing text is Simplified Chinese, matching the Xshell / Xftp Chinese editions.
- Add or adjust unit tests for behavior changes. Do not weaken an assertion to make a test pass.

## Commit messages

Use [Conventional Commits](https://www.conventionalcommits.org): `feat:`, `fix:`, `docs:`, `test:`, `refactor:`, `ci:`, `chore:`,
with a short imperative summary. Breaking changes get a `!` and a `BREAKING CHANGE:` footer.

## Pull requests

1. Fork, create a topic branch on your fork and commit your changes.
2. Run the relevant checks from the table above.
3. Open the pull request against `main` and fill in the template. Link the issue it addresses.
4. Keep the PR focused — one logical change per PR is easiest to review. Add screenshots for UI changes (with demo data).

A maintainer will review it, usually within a few days. CI must pass before merge.

## Reporting security issues

Please do not open a public issue for security problems — see [SECURITY.md](SECURITY.md).

## Code of conduct

Be kind and constructive. By participating in this project you agree to abide by the [Code of Conduct](CODE_OF_CONDUCT.md).
