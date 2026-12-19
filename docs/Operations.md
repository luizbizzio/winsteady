# Operations and configuration

## Safe inspection

Use `capabilities` to identify a package without collecting diagnostics. `status` reads the installed summary. `check` requests live read-only evidence. A module name filters results. SMART, Disk, Mapping, Free space, Write cache and Buffer flushing use a shorter inventory path. A narrow query omits broader hardware and event preflight and cannot authorize repairs. `report` exports a redacted snapshot to a new local .html or .json file from an ordinary account. `run --dry-run` previews manual Run, including enabled routines that completed recently. Safety checks, repair rules, retry limits and build restrictions still apply. Preview never advances history, schedules a repair, creates a restore point, deletes files, performs a repair-capable scan or restarts Windows.

Portable GUI preview evaluates defaults against a fresh snapshot. The installed GUI and ordinary installed CLI show a timestamped plan from the last protected cycle. An installed administrator can request a fresh evaluation with protected state. Settings can change after the snapshot. The configured window does not verify registration. Windows may defer or miss it. GUI cancellation discards incomplete checks and cannot interrupt a native repair.

Use `configure` to read settings. In the portable or standard-user context it shows defaults. `configure TempDays 14 --dry-run` previews a change. Removing the preview flag requires an installed administrative interactive session and confirmation. Saving a changed time or restart schedule triggers task registration and readback. A failed registration remains pending for retry. Scheduled workers defer until the saved schedule matches the protected registration receipt. Changing the daily time leaves the automatic switch unchanged. No live changes are authorized by this document.

## Operating limits

With `OnlyOnAc` enabled, automatic maintenance skips battery power. Turning it off permits only ScanHealth and the Defender quick scan on confirmed battery power. Unknown power defers all maintenance jobs. The manual Run bypasses calendar intervals and pause windows, while retaining per-job power and safety checks.

Stop scan in the dashboard (administrator window) cancels a Defender scan only when the Defender log shows exactly one unfinished scan, of the same kind, started after WinSteady started its own. Anything else, including a scan started in Windows Security, is left running, and the dashboard says so. WinSteady checks for one start and one matching terminal Defender event during the scan. A confirmed stop returns exit 13. Missing or ambiguous evidence with an otherwise successful command returns exit 12. Neither advances the successful scan timestamp.

The local dashboard uses per-report aliases to associate disks and volumes. Exports remove those aliases. Dismissing an individual warning affects the overview only. It stays dismissed while the same issue is reported again (same module, target, source, message and recommendation, ignoring the numbers in them). A different or new warning shows. Critical findings are never hidden. It leaves the health assessment, history and future observations intact.

## Configuration

### Additional read-only previews

The following commands inspect state and never authorize a change.

```powershell
& '.\cli\WinSteady.Cli.exe' --json trim enable --dry-run
& '.\cli\WinSteady.Cli.exe' --json hibernate full --dry-run
& '.\cli\WinSteady.Cli.exe' --json hibernate ac --dry-run
& '.\cli\WinSteady.Cli.exe' --json hibernate dc --dry-run
& '.\cli\WinSteady.Cli.exe' --json faststartup disable --dry-run
& '.\cli\WinSteady.Cli.exe' --json faststartup enable --dry-run
& '.\cli\WinSteady.Cli.exe' --json boot-check --dry-run
```

In the type and TRIM previews, Current describes the provider reading. A null Desired means no applicable proposal was derived. Available reports the build gate. A null Current is insufficient evidence. Read the power plan independently of Fast Startup policy. The [powercfg options](https://learn.microsoft.com/en-us/windows-hardware/design/device-experiences/powercfg-command-line-options) support full and reduced hibernation files. The tool does not disable hibernation to change Fast Startup.

Changing the hibernation file type to full allows the user to select reduced mode later, even without a prior WinSteady change. This can disable hibernation. TRIM rollback requires a recorded prior value and matching target. Review the current [power configuration](https://learn.microsoft.com/en-us/windows-hardware/design/device-experiences/powercfg-command-line-options) before applying changes. A restore point is not guaranteed.

The conditional boot check uses [chkntfs](https://learn.microsoft.com/en-us/windows-server/administration/windows-commands/chkntfs) only after a recent, volume-matched NTFS error on a supported system volume. CHKDSK then runs at boot only if Windows judges the volume dirty. The app does not force a restart or modify boot configuration.

[Defaults](../config/defaults.json) are checked against the serialized Settings contract in the regression suite. Unknown properties, duplicate keys, unknown versions and unsafe thresholds are rejected. Time entry uses local HH:mm. The daily run starts at the chosen time (06:00 by default), with up to four more tries two hours apart while the PC is awake. It does not wake the machine. Repeated successful daily cycles are suppressed. Seven-day intervals use elapsed time after success. Monthly battery checks preserve the intended calendar day across short months. No maintenance deadlines are guaranteed.

| Setting | Initial value and intent |
|---|---|
| Maintenance, WeeklyDays | 06:00 local time and 14 days |
| ScanHealthDays, SfcDays, RetrimDays | Every three days, subject to eligibility |
| CheckDiskDays, DefragDays, ComponentCleanupDays | 14, 30 and 30 days respectively. An online disk scan can modify NTFS. |
| WarningGiB, CriticalGiB | 50 and 25 GiB |
| WarningPercent, CriticalPercent | 10 and 5 percent. Either threshold can flag a volume. |
| MaxCpuPercent | 0, off: maintenance runs however busy the CPU is. 30 to 90 waits while the whole CPU averages more than that over a minute |
| RetryLimit | Up to three transient retries after 30, 120 and 360 minutes. Task availability may extend delays |
| TempDays, ErrorDays | Minimum seven and thirty days respectively |
| HistoryDays, LogDays | 365 days of history and 60 days of logs |
| HibernateMinutes, HibernateBatteryMinutes | 180 minutes on AC and 120 on battery, applied after approval |
| RestartDays | Off (0). The default window is 03:00 to 12:00. Restart requires Release and an enabled policy. |
| IdleMinutes, CountdownMinutes | 120 and 15 minutes |
| RestorePoints | Enabled with a 14-day interval, subject to Windows support |
| CleanupDays | Seven days. Partial cleanup cannot authorize user file removal. |
| RestoreHealthPolicy | Smart. Repair depends on evidence and safety checks. |
| DefenderScanDays, DefenderFullScanDays | Both disabled (0) |
| AllowWindowsUpdateSource | True for official DISM repair sourcing, subject to Windows policy |

These thresholds are initial engineering choices, not manufacturer health limits. Adjust for volume size and workload. Persistent recurring failures need diagnosis.

## Installed operations for an approved VM

`initialize` creates protected state from the installed package. `schedule enable` and `schedule disable` require approval. `run` collects observations and writes machine state. Preview worker actions that could change Windows are deferred. Task identity and registration are detailed in [Lifecycle](Lifecycle.md).

`repair <job>` supports an explicitly confirmed manual ScanHealth, RestoreHealth, Sfc, CheckDisk, Retrim or RestorePoint on the eligible system volume. Use `--dry-run` first. Do not initiate these on a failing drive. RestoreHealth also requests SFC. A returned status may indicate a deferred operation. `hibernate ac` and `hibernate dc` review a hibernation timeout. `rollback ac` or `rollback dc` tries to restore an owned timeout. A restore point is not guaranteed. `restart` reports policy only. `restart --dry-run` reads session counts, available uptime and power blockers without prompting or initiating a restart. In the packaged preview all restart requests are disabled.

`cleanup UserTemp --dry-run` and `cleanup WindowsTemp --dry-run` estimate old top-level .tmp candidates. The interactive user must be unelevated for UserTemp. Other categories are Logs, Thumbnails, Shader, Delivery, ErrorReports and RecycleBin. The preview does not delete files.

In Release, user cleanup uses the same top-level filter and 10,000-file limit as its estimate. It skips directories, links, extra streams, protected attributes and files younger than the retention period. The file set can change between estimation and execution. Only the installed, unelevated window can remove user files. It must see a protected authorization issued after successful machine cleanup and a fresh safety check. The authorization expires after five minutes. A manual run also requires the matching request ID in that window. Closing the window can therefore skip user cleanup.

Automatic cleanup checks the current settings, pause, blocked hours, interval and AC power. The safety policy requires AC power even when the schedule permits a battery start. Changed or unreadable settings defer the user sweep. Clearing activity history retains unresolved critical disk readings until a later healthy reading from the same source and device.

## Interrupted operations

An interrupted journal blocks new work. An administrator can open History or use `reconcile --dry-run` to identify the journal or oldest outstanding operation. Check servicing, active processes, pending restarts, storage health and matching Windows logs. Each interactive `reconcile` requires confirmation, an unchanged operation, the machine lock and no observed servicing conflict.

1. With an active journal, reconciliation preserves any matching committed result. Otherwise it records Interrupted and returns exit 10. No Windows operation is repeated.
2. After reviewing the result and verifying the system is safe, run `reconcile --dry-run` again. A separate confirmation releases the identified hold as Inconclusive (exit 12). Automatic work may resume. This does not certify a repair, advance the success date or discharge a required SFC scan.
3. A pending restart requires a verified later full boot. Boot checks also require the original system volume and drive mapping, a clear dirty flag and clear check status. If the Windows report is missing, an administrator can use `reconcile boot unverified` or record an observation of `executed`, `unnecessary`, `cancelled` or `failed`. These are operator observations only. Ambiguous volume or check status keeps the hold.

For corrupted or inconsistent history, preserve the protected journal and .last files and review the VM snapshot.

Automatic failures use 30, 120 and 360 minute backoffs up to the configured retry limit. Once that budget is exhausted, a new calendar day does not rearm the job. A successful supervised execution clears the failure budget. An SFC run with exit 0 and inconclusive integrity returns exit 12. It can discharge the obligation to run SFC after RestoreHealth, while the verified success timestamp stays unchanged. Native operations emit elapsed-time notices on standard error during prolonged waits. A notice indicates that the operation remains in progress from the caller's perspective.

## Output contract

Use `--json` for a versioned object with Version, Code and Data. No interactive approval is inferred from JSON mode. Exit codes are 0 completed, 1 unexpected failure, 2 invalid command, 3 permission or installation issue, 4 unsupported, 5 deferred, 6 approval required, 7 failed action, 8 restart requested, 9 busy, 10 damaged or interrupted state, 11 unavailable summary, 12 inconclusive result and 13 cancelled Defender scan. Review health independently of the exit code. The installer uses its own exit codes.

No arbitrary script, arbitrary repair command, remote control endpoint or blanket force option exists.
