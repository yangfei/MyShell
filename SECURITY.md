# Security policy

## Supported versions

MyShell is in pre-release development. Only the **latest release** (and `main`) receives security fixes.

## Reporting a vulnerability

Please **do not** open a public issue for security problems.

Use GitHub's private vulnerability reporting for this repository:

**https://github.com/yangfei/MyShell/security/advisories/new**

Include a description, the affected version, reproduction steps and — if you have one — a proof of concept. You can expect an
initial reply within a few days. If a fix is warranted, a patch release will be issued and the reporter credited in the release
notes unless they prefer otherwise.

## What counts as a security issue

Of particular interest for a terminal / file-transfer client:

- credential exposure: saved passwords or key passphrases recoverable without the Windows account or master password,
  secrets leaking into logs, command lines, crash reports or temporary files
- host key verification bypass, acceptance of a wrong or changed host key
- path traversal or arbitrary file write in SFTP / FTP / ZMODEM file handling, or in the handling of remote file names
- command or script injection through remote data (terminal output, script bridges)
- loading of the Remote Desktop host or other executables from an untrusted location

## Out of scope

- Issues that require an attacker to already have code execution under your Windows account.
- The remote machines you connect to being misconfigured; always verify host keys and use strong credentials.
- Vulnerabilities in third-party dependencies: report them upstream, and open a regular issue here so we can update the package.

## Safe harbor

We consider security research conducted in good faith, on systems you own or are authorized to test, and reported as described
above, to be welcome and beneficial to the project.
