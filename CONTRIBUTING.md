# Contributing to MyShell

Thanks for your interest in MyShell! Contributions of all sizes are welcome — bug reports,
feature requests, documentation improvements and code changes.

## Code of Conduct

By participating in this project you agree to abide by our
[Code of Conduct](CODE_OF_CONDUCT.md).

## Reporting bugs and requesting features

- Search existing [issues](https://github.com/yangfei/MyShell/issues) first to avoid duplicates.
- Use the issue templates when opening a new issue; include reproduction steps, expected vs.
  actual behavior, MyShell version and Windows version.
- **Never paste passwords, private keys, session files, server hostnames or other sensitive
  data** into issues, logs or screenshots. Redact them before posting.
- For security vulnerabilities, follow [SECURITY.md](SECURITY.md) instead of opening a public
  issue.

## Development setup

Requirements:

- Windows 10/11 x64
- [.NET 11 SDK](https://dotnet.microsoft.com/download/dotnet/11.0) (`11.0.100` or newer).
  The repository pins the SDK in `global.json`; `dotnet --version` in the repository root
  should report `11.0.x`.
- Python 3.11+ only for the optional probe scripts under `tools/`.

Build and test:

```powershell
dotnet build MyShell.slnx
dotnet test MyShell.slnx
dotnet run --project src/MyShell.App
```

Optional end-to-end verification (see `tools/sshtest/README` in script docstrings):

```powershell
python -I tools/sshtest/run.py
python -I tools/uiprobe/run.py
```

The UI probe launches the real application and drives it through a local test SSH server;
it requires an interactive Windows desktop session.

## Project layout

| Project | Responsibility |
| --- | --- |
| `src/MyShell.Terminal` | Terminal emulation core. `Engine/` is vendored XtermSharp.Net source (MIT, see `Engine/PROVENANCE.md`); MyShell extensions live outside `Engine/`. |
| `src/MyShell.Core` | UI-agnostic logic: SSH connections, sessions, Xshell/Xftp import, secrets, configuration. |
| `src/MyShell.App` | AwAUI-based UI layer: shell, tabs, terminal view, dialogs. |

## Coding guidelines

- Target framework is `net11.0`; nullable reference types and implicit usings are enabled.
- Package versions are managed centrally in `Directory.Packages.props` — do not add versions to
  individual project files.
- Match the surrounding style: Chinese XML doc comments and UI strings are used throughout the
  codebase; keep UI terminology consistent with the Simplified Chinese Xshell/Xftp wording.
- Keep UI-agnostic logic in `MyShell.Core` (or `MyShell.Terminal`) so it can be unit tested
  without opening a window.
- Do not change vendored files under `src/MyShell.Terminal/Engine/` directly; MyShell
  extensions belong outside `Engine/`. Upstream updates should be re-vendored with
  `tools/vendor_xtermsharp.py`.
- Record real credential handling changes carefully; new secrets must never be stored in
  plaintext.

## Tests

Please add or update tests for behavioral changes:

- Terminal emulation changes → `tests/MyShell.Terminal.Tests`
- Import, storage, SSH, security, configuration → `tests/MyShell.Core.Tests`
- UI logic and shortcut table → `tests/MyShell.App.Tests`

All tests must pass with `dotnet test MyShell.slnx`. For connection-layer changes, run
`python -I tools/sshtest/run.py` as well.

## Submitting a pull request

1. Fork the repository and create a topic branch from `main`.
2. Keep commits focused; write clear commit messages describing *why* the change is made.
3. Update documentation (`README.md`, `README.zh-CN.md`, `CHANGELOG.md`) when behavior or
   features change.
4. Make sure `dotnet build`, `dotnet test` and any relevant probe scripts pass.
5. Open a pull request describing the problem, the solution and how it was verified. Link
   related issues.

By submitting a contribution you agree that it is licensed under the repository's
[MIT License](LICENSE).