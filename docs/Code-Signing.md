# Code signing policy

Current installers are unsigned. A SHA-256 published alongside an installer can detect corruption. It cannot establish independent publisher identity.

## In-app updates

The startup check reads release metadata only. After an explicit click in the installed app, WinSteady prefers the registered Microsoft App Installer package. It asks WinGet for the exact ID, source, version and process architecture. The installer URL must match the release asset and its digest must match the published checksum. A failed query or discrepancy stops the update. WinGet performs the interactive upgrade and its own manifest verification. A successful handoff does not establish that installation succeeded.

This path trusts the WinGet catalog and does not establish the publisher's Authenticode identity. Until the matching manifest reaches the catalog, the update may be visible on GitHub but unavailable in WinGet. No catalog submission is automatic.

### Direct installer fallback

Only when WinGet is unavailable, or does not list the version yet, can WinSteady use the direct installer path below. When that path is disabled too (no trusted publisher configured, as in current unsigned builds), Install now opens `https://github.com/luizbizzio/winsteady/releases/tag/v<version>` instead. The person downloads and runs the installer from there. WinSteady downloads and runs nothing in that case. In the administrator window it shows the address instead of starting a browser.

Release engineering must obtain the SHA-256 of the publisher's DER-encoded signing certificate from a separately trusted source. Set the MSBuild property `WinSteadyPublisherSha256` to its 64 hexadecimal digits when building the app. No private key belongs in this property. An absent or invalid value leaves release discovery available and disables installer download and launch.

The updater checks the package hash, embedded Authenticode signature, signing certificate fingerprint, code-signing chain with online revocation checks, product name and release version. It repeats these checks with the file held open before requesting elevation. Sign the final installers before generating checksums. A certificate change requires distributing a build with the new fingerprint through a trusted channel. Validate both architectures with signed, tampered, unsigned and wrong-publisher fixtures before enabling this path for users.

## What gets signed

- The Windows installers (`WinSteady-Setup-x64.exe` and `WinSteady-Setup-arm64.exe`) and the programs inside them.
- Only files built from this public repository by the release workflow on GitHub Actions. Nothing built on a personal computer is signed.

## Who can approve a signature

- The maintainer, [luizbizzio](https://github.com/luizbizzio), approves every release. Two-factor authentication is required on the GitHub account and on the signing service.

## Privacy

WinSteady checks GitHub for updates. Windows may contact certificate authorities during certificate validation. See the Privacy row on the About page.

## Reporting a problem

If a signed file is not one of ours, or you find a malicious file with our signature, [open an issue](https://github.com/luizbizzio/winsteady/issues).
