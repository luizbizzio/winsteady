# Installation, upgrade, rollback and removal

## Access and removal

Only administrators change settings. The tasks are readable and startable only by administrators and SYSTEM, and the shared settings file is read-only for ordinary accounts. Setup removes the request file and delegation policy older versions created. A failure to verify the shared file or the scheduled task permissions fails setup.

Interactive removal waits for confirmation before removing tasks or closing the dashboard. It checks task ownership and activity before removal. If one task cannot be removed, WinSteady attempts to restore the registrations already removed. If restoration fails or setup is interrupted after task removal, rerun trusted setup to repair registration. Machine data remains on disk. A live operation journal requires [reconciliation](Operations.md#interrupted-operations) first. Recorded interruptions and pending restarts can be retained during removal without certifying a repair.

## Testing

The validation workflow requires separate clean installs and upgrades from a pinned, older release on disposable GitHub-hosted Windows x64 and ARM64 runners. It checks the installed files and CLI, tasks, that a standard account cannot change settings or start a task, and uninstallation. Release jobs depend on this matrix. A workflow definition alone is not evidence that these tests passed. `scripts/test-local-run.ps1` runs the same paths on a real PC, plus real repairs, a normal account kept out and every page of the window. Setup verifies listed files and checks reparse paths, shortcut conflicts and existing installation records. No installed state is discarded to resolve an ownership conflict. The installer is unsigned; its SHA-256 is published with each release.

## Packaging decision

Use the free-to-use [Inno Setup 6.7.3 compiler](https://raw.githubusercontent.com/jrsoftware/issrc/is-6_7_3/license.txt) for this preview. No WiX EULA was accepted. This yields an EXE installer and uninstaller without a separate MSI. Inno's installation rollback cannot guarantee rollback of arbitrary external Windows state. Review the [WiX build terms](https://docs.firegiant.com/wix/osmf/) if MSI distribution is revisited.
