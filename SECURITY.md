# Security Policy

## Supported versions

MyShell is currently in early development. Security fixes are provided for the latest
release only.

| Version | Supported |
| --- | --- |
| 0.1.x (pre-release) | Yes |
| Older | No |

## Reporting a vulnerability

**Please do not report security vulnerabilities through public GitHub issues,
discussions or pull requests.**

Use GitHub's private vulnerability reporting:

1. Go to <https://github.com/yangfei/MyShell/security/advisories/new>
2. Describe the issue, affected version/commit, reproduction steps and potential impact.
3. If possible, include a proof of concept that does not contain real credentials or
   production hostnames.

You should receive an acknowledgement within a few days. Please allow time to investigate
and prepare a fix before publicly disclosing the issue. We will credit reporters in the
advisory unless you prefer to remain anonymous.

## Scope

Areas of particular interest:

- Credential storage and encryption (DPAPI-protected secrets, import of saved passwords).
- SSH host-key verification and connection handling (including jump hosts).
- Session import parsers (Xshell `.xsh`, Xftp `.xfp`, Xshell color schemes).
- Dependencies with known vulnerabilities.

## Security design notes

- Passwords and passphrases are never written to disk in plaintext; they are protected with
  the Windows Data Protection API (DPAPI) bound to the current Windows user.
- Host keys are verified before authentication and stored in OpenSSH `known_hosts` format.
- Imported Xshell/Xftp sessions are copied into MyShell's own session store; original files
  are not modified.

## Out of scope

- Issues requiring a compromised local Windows account or physical access to an unlocked
  machine.
- Vulnerabilities in third-party SSH servers or in Xshell/Xftp themselves.
- Reports generated solely by automated scanners without a practical attack scenario.

Thank you for helping keep MyShell and its users safe.