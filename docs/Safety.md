# Safety, diagnostics and recovery

## Protect storage first

A critical disk report, serious I/O events or increasing uncorrectable errors warrant an immediate backup to separate reliable media. Avoid repairs, cleanup, optimization and repeated scans while hardware failure is suspected. If the device is unstable or important files cannot be read, consider professional data recovery. Software cannot repair physical SSD damage.

The provider uses MSFT_Disk, MSFT_PhysicalDisk, MSFT_Partition, MSFT_Volume and available reliability counters. Only a conservative subset of direct associations is eligible for heavy work. A critical disk can block unrelated disks when the affected set cannot be established. Missing optional counters do not establish failure. Complex Storage Spaces, RAID, VMD, USB and virtual storage can hide information. Device firmware and enclosure behavior require real tests. Never compare raw SMART values across manufacturers using one universal wear cutoff.

NTFS delete notifications, reported TRIM capability and the outcome of ReTrim are independent observations. Even a successful Windows request cannot prove internal media behavior. Keep the Windows optimization task enabled. WinSteady requests only ReTrim on confirmed eligible storage. If delete notifications are disabled, review Windows and organizational policy before using the documented Windows storage settings. No global repair is applied automatically.

The preferred Device Manager policy is write caching enabled where appropriate, with **Turn off Windows write-cache buffer flushing on the device** unchecked. The preview can inspect a documented write-cache property. It cannot infer the second checkbox from flush support or protected power. Use Device Manager → Disk drives → device properties → Policies. Follow driver and organizational restrictions. Never disable flushing protection, including during rollback.

The [Windows NVMe storage query](https://learn.microsoft.com/en-us/windows/win32/fileio/working-with-nvme-devices) requests [health log 02](https://learn.microsoft.com/en-us/windows/win32/api/nvme/ns-nvme-nvme_health_info_log) for a unique direct association. Counters are cumulative. A clean page is limited to the reported fields. CIM authorization failures remain visible. A protected critical observation requires newer healthy evidence from the same device and source. If the device is replaced, this conservative rule can require manual review.

[WHEA severity](https://learn.microsoft.com/en-us/windows-hardware/drivers/ddi/ntddk/ne-ntddk-_whea_error_severity) describes the historical record. A fatal record in the 30-day observation window, inaccessible hardware log or truncated WHEA history defers work independently of disk health. An informational NTFS 98 version 0 record with action state zero does not establish corruption. [Kernel-PnP 219](https://learn.microsoft.com/en-us/troubleshoot/windows-client/setup-upgrade-and-drivers/event-id-219-when-device-plugged-in-windows-system) may be transient. History preserves individual records for comparison with current device status.

The [volume repair method](https://learn.microsoft.com/en-us/windows-hardware/drivers/storage/repair-msft-volume) can initiate a repair. WinSteady cannot establish a supported schedule-only targeted operation from that contract. An existing check, dirty flag or matched post-boot record is evidence for review only. No repair is automatically queued. After backing up and assessing hardware, review the drive's Properties → Tools → Error checking and the corresponding Application log records. Do not use a generic boot check as verification of SpotFix.

### Storage contract review · 2026-12-14

- [CHKDSK](https://learn.microsoft.com/en-us/windows-server/administration/windows-commands/chkdsk) can queue defects found by an online scan with forceofflinefix. Its spotfix option performs repairs. Neither this interface nor the volume repair contract above establishes a verifiable schedule-only receipt for a selected SpotFix at the next boot. [chkntfs /c](https://learn.microsoft.com/en-us/windows-server/administration/windows-commands/chkntfs) is a conditional boot check. Keep its explicit readback separate from proof of completed repair. Do not edit BootExecute or mark a volume dirty for validation.
- The [write cache descriptor](https://learn.microsoft.com/en-us/windows-hardware/drivers/ddi/ntddstor/ns-ntddstor-_storage_write_cache_property) distinguishes flush-command support and whether power protection is configurable. Neither field verifies the active flushing policy. [Get-StorageAdvancedProperty](https://learn.microsoft.com/en-us/powershell/module/storage/get-storageadvancedproperty) reports device cache and power protection fields. Both returned error 40001 here. Even available values require independent mapping and comparison to the exact device and driver policy. Keep effective flushing unsupported, with no automatic change or rollback.

## Integrity sequence

Security Center registration and aggregate health are independent of Defender's current protection. Confirm the list in Windows Security → Settings → Manage providers. Normal mode with a false real-time or on-access flag warrants review even if Security Center reports a product On. Passive Defender alone is informational. A missing provider list is unknown. The app does not modify security settings.

The WHEA reader consults System and Kernel-WHEA/Errors and suppresses matching cross-channel payloads. It interprets bounded [CPER sections](https://uefi.org/specs/UEFI/2.10/Apx_N_Common_Platform_Error_Record.html) and [Intel record types](https://github.com/intel/crashlog/blob/9dee3f8e123ae1246deffbdaf8ef7020457a1f04/lib/src/header/record_types.rs) locally. A record type identifies the source of telemetry. A named subsystem is not a diagnosis of a defective part. A boot notification may reflect an earlier condition.

Perform lightweight checks first. A daily eligible fixed NTFS scan can modify filesystem metadata and repair online issues. Do not include it in a dry run. Existing dirty-volume or offline repair evidence requires review. Consult Event Viewer → Windows Logs → Application, inspect Chkdsk and Wininit records, and compare volume identity, time and result with the original issue. Generic boot checking cannot prove a specific SpotFix appointment. Use Windows drive error checking or supported technician guidance if targeted scheduling cannot be verified. No forced dismount, repeated boot scheduling, bootloader changes or automatic surface scans. A larger offline fix requires separate approval. Extended surface diagnostics can stress failing media and require a backup.

On ordinary days scan the store then request SFC. If RestoreHealth is due, skip the separate scan. Repairable corruption can trigger RestoreHealth sooner. A successful RestoreHealth moves its seven-day timestamp. Failed or uncertain results never establish store health. SFC can follow an unsuccessful repair when prerequisites still pass. Reboots and interrupted work can delay verification. The preview does not automatically add a second repair cycle.

Inspect the Windows directory's Logs/DISM/dism.log and Logs/CBS/CBS.log. Only newly appended CBS indications are counted when available. They do not prove final integrity. If a repair source is missing, use Windows Update where permitted or ask an administrator to configure an approved compatible source. Verify edition, language, image index, architecture and servicing level. No automatic media discovery or untrusted downloads.

## Troubleshooting

| Observation | Response |
|---|---|
| No current summary | Run a read-only assessment in an authorized environment. Inspect installation ownership before scheduling |
| Several unknown providers | Check Windows edition, provider access, localization and organization policy. Do not grant broad access or disable controls |
| Disk reset then crash after update | Preserve chronology and stop code. Check controller, drive and driver evidence. Timing alone does not determine cause |
| Pending servicing reboot | Finish Windows servicing and restart manually when work is saved. Do not clear markers |
| Repair blocked by state | Preserve the protected journal and last-known-good copy. Verify operation identity, native workers, event records and pending restart before supervised recovery |
| No new restore point | Check protection, available space, policy and recent restore points. Windows may reuse a sequence within 24 hours |
| WinRE unknown | Inspect Windows Recovery settings or supported REAgentC information. Leave BCD and recovery partitions untouched |
| Quick recovery unavailable | Check Settings → System → Recovery, Windows build, management and network prerequisites. Use Windows controls to opt in. Never share raw recovery configuration |
| Defender passive | Check Windows Security for the active antivirus product or management policy |
| Uptime differs from last shutdown | Sleep, hibernation and Fast Startup can preserve a kernel session. A genuinely new full boot requires corroboration |
| Unexpected hibernation timing | Review available sleep states, full hibernation support and AC/DC power plan. Modern Standby can vary |
| Cleanup skipped files | Locked, young, linked, inaccessible and unrelated content is intentionally excluded |

WinSteady does not alter antivirus, Windows Update, pagefile, drivers, firmware, VSS, bootloader or encryption automatically. Keep BitLocker recovery material safely backed up externally. Restore points supplement backups and cannot universally undo repairs. No registry cleaning, debloating, forced SSD defragmentation, service disabling, security exceptions or irreversible component cleanup.

## References

The implementation uses the [DISM health API](https://learn.microsoft.com/en-us/windows-hardware/manufacture/desktop/dism/dismcheckimagehealth-function?view=windows-11), [CHKDSK behavior](https://learn.microsoft.com/en-us/windows-server/administration/windows-commands/chkdsk), [storage provider optimization](https://learn.microsoft.com/en-us/windows-hardware/drivers/storage/optimize-msft-volume), [write-cache properties](https://learn.microsoft.com/en-us/windows-hardware/drivers/ddi/ntddstor/ns-ntddstor-_storage_write_cache_property), [System Restore behavior](https://learn.microsoft.com/en-us/windows/win32/api/srrestoreptapi/nf-srrestoreptapi-srsetrestorepointw) and [Quick Machine Recovery documentation](https://learn.microsoft.com/en-us/windows/configuration/quick-machine-recovery).
