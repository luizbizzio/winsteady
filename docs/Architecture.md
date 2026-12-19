# Architecture and threat model

## Build profiles

Preview disables manual and automatic Windows maintenance, including repairs, file removal, power changes and restarts. Installation, WinSteady preferences, scheduled monitoring, diagnostic history and explicit report exports still write their own state. Release enables all five Windows maintenance capabilities. The build refuses other combinations. Tests check the actual capabilities and assembly metadata in both profiles.

## Execution

WinSteady.Core targets net10.0. It defines operation records, scheduling, safety decisions, the journal interface, versioned data, reports and a local snapshot implementation. Domain decisions use injected preflight, executor, journal, time and restart interfaces. The filesystem store is independent of native Windows providers. WinSteady.Windows targets Windows SDK 26100 and implements CIM/WMI, COM, P/Invoke, event queries, session handling and fixed process adapters. The CLI and WPF application consume the same engine. WPF runs as the interactive user. The dashboard loads localized resources from the application package.

The CLI hosts a restricted worker. Scheduled task arguments are fixed by the task definition. An operator cannot submit a task command, a plugin, a script, an executable path or an arbitrary volume repair path. Interactive actions request elevation of the installed CLI and require the elevated process to validate the request. Read-only status uses a redacted machine summary. A typed request has job and target identity, manual intent and authorization. The policy checks safety before work, then the executor refreshes the evidence at the point of use. The desktop application can stay resident in the notification area. Only administrators and SYSTEM may change settings, read or start the tasks, or write the published settings copy; ordinary accounts can only read that copy. It expires after two minutes and runs once. The Apply task validates it; long work is handed to the maintenance task through the protected folder.

WinSteady.Notifications uses session-targeted Windows Terminal Services messaging from a short-lived worker. Operation GUID, session identity, expiry and boot identity limit consent. Restart requires Release and an enabled policy. End-to-end interactive approval still needs validation. The unelevated dashboard handles user temporary files only after successful machine cleanup and a fresh authorization.

## Trust boundaries

Assume malicious local standard users, malformed device names, incomplete Windows results and crash interruption. Local administrators, the verified installer and Microsoft system binaries are privileged trust anchors. A compromised administrator or operating system cannot be made trustworthy by this application.

| Boundary | Defense | Residual risk to validate |
|---|---|---|
| Installation | Native Program Files path, HKLM identity, installer-recorded CLI digest, protected file ACL and owner checks | Unsigned package provenance, runtime initialization before managed validation, pre-existing object races |
| Task | Fixed folder, protected DACL, per-install source identifier, expected action path, system token check | Real COM registration, DACL inheritance, conflicting tasks and upgrade interleaving |
| Persistence | Separate machine and public directories, write lock, flushed same-directory replacement, journal and previous snapshot | Power loss across external calls and multi-file writes |
| Native tools | System directory, controlled environment, argument list, no shell, restricted DLL search | Driver-specific errors, legacy encodings, child lifetime after failure |
| UI | Fixed commands, administrator confirmation, no generic broker | Real UAC transitions and multiple sessions |
| Cleanup | Limited categories, top-level NTFS only, handle identity, reparse and link rejection, no ownership changes | Concurrent path substitution, permission and lock behavior require destructive fixture testing |
| Reports | Explicit redaction, escaped HTML, restrictive content policy, local create-new file | Review reports for identifying information before external sharing |
| Dependency chain | SDK pin, lock files, CI action pins, native compiler signature, ZIP manifests | Review upstream patches and rebuild bundled runtimes |

## Data model

Health describes available evidence. Execution status describes what ran. Unknown, unsupported, stale and not applicable remain distinct. A result includes an operation ID, action target, times, status, health, evidence summary, optional diagnostic reference, native result, reboot and permission information. A completed process is insufficient proof of repaired health.

State schema 1 stores UTC attempt and success, local completion day, retry counters, pending follow-up SFC, observations, event checkpoints, notices and bounded history. A machine-wide exclusive file lock lives in the ACL-protected machine directory. The operation journal precedes a sensitive call. State replacement precedes journal removal. A surviving journal, once no Windows repair tool is running, is recorded as a failure to retry at the next maintenance run, update or setup. A damaged history or settings file falls back to the copy from the previous save. Future schemas require explicit migration before adoption. Never reset history to resolve a damaged snapshot.

## Dependency and update decisions

Normal self-contained multi-file .NET 10 publishing keeps WPF, COM and native dependencies together. Runtime libraries are shipped separately in the app and CLI folders to avoid filename collisions. No trimming, Native AOT or unmanaged kernel driver. Review [the runtime servicing policy](https://dotnet.microsoft.com/en-us/platform/support/policy/dotnet-core) regularly. Reissue manual packages for runtime security updates. Installed machine-wide runtime patches do not service these copies.

The product license is Apache-2.0. The release script includes dependency metadata, runtime license files and a CycloneDX component inventory. Development-only xUnit and compiler packages are outside the installed runtime. No installer signing credentials, private logs, CI tokens or real diagnostic fixtures belong in source control.
