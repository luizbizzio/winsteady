# Security policy

WinSteady runs Windows repairs as the system account, so a flaw in it can matter. Thank you for reporting one privately.

## Supported versions

Only the latest release gets security fixes. Update with `winget upgrade luizbizzio.WinSteady` or **About → Install now**.

## Reporting a vulnerability

Please do not open a public issue. Use **[Report a vulnerability](https://github.com/luizbizzio/winsteady/security/advisories/new)** on GitHub, or write to contact@luizbizzio.com.

Include what you found, the WinSteady version, your Windows version, and the steps to reproduce it. A proof of concept helps.

You can expect a reply within 7 days. Once a fix is released, the advisory is published with credit to you, unless you prefer otherwise.

## What is in scope

- A standard account, or another program, changing WinSteady's settings, its tasks or its files without administrator access.
- Making WinSteady run code, delete files or change Windows settings it should not.
- The update path: installing a package whose version, architecture, URL or hash was not verified.
- Data leaving the PC, or a report that keeps something its redaction should remove.

Out of scope: problems that need an administrator account already, since an administrator controls the PC anyway, and the installer not being code signed, which is known.

See [Architecture and threat model](docs/Architecture.md) for how WinSteady is built to resist these.
