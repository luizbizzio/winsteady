using System.Text.Json;
using WinSteady.Core;

namespace WinSteady.Windows;

public sealed record CommandResult(object Data, int Code);

public static class MaintenanceCommands
{
    const string CleanupPrompt = "Remove old top-level .tmp files, old error reports, the update sharing cache and expired WinSteady logs? The normal window also cleans your own Temp folder after a successful run. This cannot be undone.";
    const string Help = """
        WinSteady · Windows maintenance and diagnostics
        status                         Show the last protected summary
        reconcile [--dry-run]          Inspect interrupted work or record an unverified outcome
        reconcile boot <observation>   Report executed, unnecessary, cancelled, failed or unverified
        check [module]                 Collect read-only evidence
        run [--dry-run]                Run all enabled routines, ignoring intervals (safety gates apply)
        repair <job> [--dry-run]       Installed, interactive, elevated and safety checked
        cleanup [category] --dry-run   Estimate eligible files only
        configure [key value]          Show settings or change a supported preference
        restart [--dry-run]             Settings or read-only eligibility and session counts
        boot-check [--dry-run]         Conditional system NTFS boot check, never SpotFix
        report <new.html|new.json>     Create a redacted local report
        install | upgrade | uninstall  Show trusted setup procedure
        schedule enable|disable        Manage installed monitoring tasks
        hibernate ac|dc                Apply configured timeout after approval
        hibernate full | trim enable   Review opt-in changes with --dry-run
        faststartup enable|disable     Review or change Windows Fast Startup (opt-in)
        rollback type|trim|faststartup Review a recorded setting before restoring it
        rollback ac|dc                 Restore owned hibernation timeout
        capabilities                   Inspect this package without probing Windows
        --json                         Structured stdout, no prompts
        Jobs: ScanHealth, RestoreHealth, Sfc, CheckDisk, Retrim, Defrag, RestorePoint, ComponentCleanup, DefenderScan, DefenderFullScan.
        RestoreHealth includes follow-up SFC. Online NTFS scans may repair files.
        Off-line and surface repairs require separate manual review and a backup.
        """;
    public static (bool Settings, bool Offline, bool Restart, bool Cleanup, bool Automation) Features =>
        (SettingsChange.Available, Offline.Available, Gates.Restart, Gates.Cleanup, Gates.Automation);

    public static CommandResult Execute(string[] a, bool dry, Func<string, bool> Confirm, IProgress<string>? progress = null, Guid? cleanupRequest = null,
        Func<string, object[], string>? translate = null)
    {
        string Prompt(string format, params object[] values) => translate?.Invoke(format, values) ?? string.Format(format, values);
        CommandResult Print(object value, int code = 0) => new(value, code);
        CommandResult Results(List<Result> r) => Print(r, OperationExit.Code(r));
        var previousProgress = Native.ProgressSink.Value;
        Native.ProgressSink.Value = progress;
        try
        {
            Gates.RequireTarget();
            if (a.Length == 0 || a is ["--help"] or ["help"]) return Print($"{Gates.Profile} profile{Environment.NewLine}{Help}");
            if (a is ["--version"]) return Print("WinSteady " + System.Reflection.CustomAttributeExtensions
                .GetCustomAttribute<System.Reflection.AssemblyInformationalVersionAttribute>(typeof(MaintenanceCommands).Assembly)?.InformationalVersion.Split('+')[0]);
            if (a is ["capabilities"]) return Print(new
            {
                Product = "WinSteady",
                Gates.Profile,
                Runtime = Environment.Version.ToString(),
                Architecture = System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture.ToString(),
                Install.Installed,
                AutomaticRepairs = Gates.Automation,
                Deletion = Gates.Cleanup,
                Restart = Gates.Restart,
                BootCheck = Offline.Available,
                MachineSettings = SettingsChange.Available,
                Jobs = Enum.GetNames<Job>()
            });
            if (a is ["install"] or ["upgrade"]) return Print("Verify the architecture and trusted SHA-256 reference, then run WinSteady-Setup. No silent updates.");
            if (a is ["uninstall"]) return Print("Disable owned tasks and use Installed apps → WinSteady → Uninstall. Machine data is retained.");
            if (a is ["rollback"]) return Print("Use rollback ac or rollback dc to restore an owned timeout. Repairs cannot be undone.");
            if (a is ["status"]) return Install.Last() is { } last ? Print(last) : Print("No saved summary. Use check for read-only observations.", 11);
            if (a is ["initialize"] && !dry) { Install.OpenStore(true); return Print("Protected state initialized."); }
            if (a is ["lifecycle", "prepare"] && !dry)
            {
                Install.Prepare();
                return Print("Ready.");
            }
            if (a is ["lifecycle", "upgrade" or "uninstall"] && !dry)
            {
                var store = Install.OpenStore();
                using (var guard = store.Acquire())
                {
                    var settings = store.Read<Settings>("settings.json");
                    settings.Validate();
                    // A step cut off by a shutdown, with its tool gone, becomes a failure to retry, as at the next scheduled run.
                    if (!ServicingActivity.LeftBehind())
                        try { if (store.Abandon(settings, DateTimeOffset.UtcNow) is { } abandoned) store.Log(abandoned); }
                        catch (InvalidDataException) { }
                    // Reading the history confirms no step is running (its journal would make this throw). A job waiting
                    // for a restart is not touched by replacing the program files, so an update goes ahead: refusing it
                    // would block every update while Windows waits for a restart, which can last weeks.
                    var state = store.Load();
                    if (a[1] == "uninstall")
                    {
                        if (state.Outstanding().Any() && ServicingActivity.LeftBehind())
                            return Print("Wait for active or unverified servicing.", 5);
                        Install.RemoveTasks(store);
                    }
                }
                return Print("Ready.");
            }
            if (a is ["worker", "apply"] && !dry)
            {
                Install.Apply();
                return Print("Applied.");
            }
            if (a is ["worker", "maintenance"] && !dry) return Results(Engine.Maintain(true));
            if (a is ["hardware", "reviewed"])
            {
                if (dry) return Print("Marks the hardware errors shown now as reviewed. They stop holding maintenance. A new error shows again.");
                if (!Install.Installed || !Install.Admin) return Print("Marking hardware errors as reviewed needs the installed app running as administrator.", 5);
                int marked = StorageEvents.MarkReviewed();
                const string none = "No unreviewed hardware errors.";
                return Print(marked == 0 ? none : "Marked as reviewed.");
            }
            if (a is ["history", "clear"])
            {
                if (dry) return Print("Removes the list of past maintenance results. Schedules and settings stay.");
                if (!Install.Installed || !Install.Admin) return Print("Clearing history needs the installed app running as administrator.", 5);
                if (!Confirm("Clear maintenance history and diagnostic logs for all users? This cannot be undone. Unresolved safety holds stay.")) return Print("Approval required.", 6);
                try { Engine.ClearHistory(); }
                catch (IOException) { return Print("Maintenance is running. Try again when it finishes.", 5); }
                return Print("History cleared.");
            }
            if (a is ["worker", "restart"] && !dry) { var d = Sessions.EvaluateScheduled(); return Print(d, d.Permit == Permit.Allow ? 0 : 5); }
            if (a is ["worker", "restart"] && dry)
            {
                bool available = Sessions.VerifyShutdownPrivilege();
                return Print(available ? "Shutdown privilege was enabled and restored on the worker token." :
                    "Shutdown privilege was not verified.", available ? 0 : 5);
            }
            if (!dry && !Features.Automation && a is ["repair", _] or ["run"] or ["boot-check"] or
                ["cleanup", ..] or ["restart", "now"] or ["hibernate" or "rollback" or "faststartup" or "trim", ..])
                return Print("Preview supports diagnostics only. Windows maintenance is disabled.", 4);
            var cfg = Install.Installed && Install.Admin ? Install.OpenStore().Read<Settings>("settings.json") : new Settings();
            cfg.Validate();
            if (a is ["reconcile"] or ["reconcile", "boot", "executed" or "unnecessary" or "cancelled" or "failed" or "unverified"])
            {
                var store = Install.OpenStore();
                Result? pending;
                using (store.Acquire()) pending = store.ReviewCandidate();
                if (pending == null) return Print("No outstanding operation.");
                string? observation = a.Length == 3 ? a[2] : null;
                if (observation != null && (pending.Action.Job != Job.BootCheck || pending.Status == Outcome.Running))
                    return Print("First reconcile the current operation.", 5);
                if (dry) return Print(new { pending.Id, pending.Action.Job, pending.Action.Target, pending.Started, pending.Status });
                bool journal = pending.Status == Outcome.Running;
                string step = journal ? "Reconcile the protected journal without repeating the action?" :
                    "Release this hold as inconclusive? Automatic maintenance may resume. No repair is certified.";
                step = Prompt(step);
                if (observation != null) step += " " + Prompt("Record operator observation '{0}'.", observation);
                if (!Confirm(Prompt("Review Windows logs and verify that {0} on {1} from {2:u} has stopped. {3}", pending.Action.Job, pending.Action.Target, pending.Started, step)))
                    return Print("Approval required.", 6);
                using var guard = store.Acquire();
                if (store.Read<Settings>("settings.json") != cfg || store.ReviewCandidate() != pending) throw new InvalidDataException();
                var data = new Probe(cfg).Capture();
                if (data.ExternalWork || data.Servicing != false) return Print("Wait for active or unverified servicing.", 5);
                Result result;
                if (journal) result = store.Reconcile(pending.Id, cfg);
                else
                {
                    if (!Offline.CanReview(pending, data))
                        return Print("Verify the full boot, volume identity, dirty flag and outstanding Windows disk checks before retrying.", 5);
                    var state = store.Load();
                    result = state.Acknowledge(pending, DateTimeOffset.UtcNow, observation);
                    store.Put("history.json", state);
                }
                store.Log(result);
                if (Install.Last() is { } published)
                    new SecureStore(Install.Public).Put("summary.json", (published with
                        { History = store.Load().Recent.TakeLast(200).ToList(), Plan = null, PlannedAt = null }).Published());
                return Print(result, OperationExit.Code([result]));
            }
            if (a is ["hibernate", "full"] or ["trim", "enable"] or ["faststartup", "enable" or "disable"] or ["rollback", "type" or "trim" or "faststartup"])
            {
                string setting = a[0] == "trim" || a[1] == "trim" ? "Trim" : a[0] == "faststartup" || a[1] == "faststartup" ? "FastStartup" : "HibernateType";
                bool undo = a[0] == "rollback";
                // Only a setting WinSteady changed can be put back. Without its record there is nothing of ours to restore.
                if (undo && !dry && setting != "HibernateType" && !File.Exists(Path.Combine(Install.Private, setting + ".json")))
                    return Print("WinSteady did not change this setting, so there is nothing to restore.", 5);
                var current = SettingsChange.Read(setting);
                var desired = undo ? (setting == "HibernateType" ? "reduced" : Install.OpenStore().Read<SettingChange>(setting + ".json").Before) :
                    SettingsChange.Proposal(setting, current, "machine")?.Applied;
                if (a[0] == "faststartup" && desired != (a[1] == "enable" ? "enabled" : "disabled")) desired = null;
                string warning = setting == "FastStartup" ? "Changes the Windows Fast Startup setting for this PC. Undo restores the previous value. Requires hibernation to be available." : setting == "Trim" ? "System-wide NTFS and legacy ReFS policy. Verify device support and organization policy. Rollback restores the prior disabled notifications." :
                    "Full hibernation needs additional disk space. Restoring reduced mode removes full hibernate capability.";
                if (dry) return Print(new { Setting = setting, Current = current, Desired = desired, SettingsChange.Available, Warning = warning });
                if (!SettingsChange.Available || current == null || desired == null) return Print("Unavailable in this build or no verified change applicable.", 5);
                if (!Confirm(Prompt("{0} from {1} to {2}. {3}", setting, current, desired, Prompt(warning)))) return Print("Approval required.", 6);
                return Results([SettingsChange.Apply(cfg, setting, current, undo)]);
            }
            if (a is ["hibernate" or "rollback", "ac" or "dc"])
            {
                bool rollback = a[0] == "rollback", ac = a[1] == "ac";
                if (rollback && !dry && !File.Exists(Path.Combine(Install.Private, ac ? "HibernateAC.json" : "HibernateDC.json")))
                    return Print("WinSteady did not change this timeout, so there is nothing to reset.", 5);
                var change = rollback ? Install.OpenStore().Read<SettingChange>(ac ? "HibernateAC.json" : "HibernateDC.json") : PowerPlan.Preview(cfg, ac);
                if (dry) return Print(change);
                if (!Confirm(Prompt("{0} {1}: saved {2}s, applied {3}s. Verify full hibernation support.", a[0], change.Name, change.Before, change.Applied))) return Print("Approval required.", 6);
                return Results([PowerPlan.Apply(change, rollback, cfg)]);
            }
            if (a is ["boot-check"])
            {
                var inventory = new Probe(cfg).Capture();
                if (inventory.Find("machine") is not { Ntfs: true } target) return Print("Unsupported system volume.", 4);
                var h = Install.Installed && Install.Admin ? Install.OpenStore().Load() : new History();
                inventory.Compare(h);
                var assessment = Offline.Assess(inventory, h, cfg, target, Offline.Status(target), Protection.Dirty(target), DateTimeOffset.UtcNow);
                if (dry) return Print(new { Offline.Available, assessment, TargetedSpotFix = false });
                if (!Offline.Available || assessment.Permit != Permit.Allow) return Print(new { Offline.Available, assessment }, 5);
                if (!Confirm(Prompt("Schedule a conditional boot check on {0}? If dirty Windows may repair files at the next boot. It may add boot time. Confirm backup and review existing checks first. No restart or targeted SpotFix.", target.Letter))) return Print("Approval required.", 6);
                return Results([Offline.Schedule(cfg, target)]);
            }
            if (a is ["restart", "now"])
            {
                if (!Features.Restart) return Print("Restarting is not available in this build.", 4);
                if (dry) return Print("Restarts this PC without forcing programs to close.");
                if (!Confirm("Restart this PC now?")) return Print("Approval required.", 6);
                // Holding the lock means no maintenance job is in the middle of changing Windows.
                using var guard = Install.OpenStore().Acquire();
                return Sessions.RestartByRequest() ? Print("Windows is restarting.") : Print("Windows declined the restart.", 5);
            }
            if (a is ["restart"] && dry)
            {
                var facts = new Sessions(cfg, Install.Installed && Install.Admin ? Install.OpenStore().Load() : null).Read();
                return Print(new
                {
                    Enabled = Gates.Restart && cfg.RestartDays != 0,
                    Policy = Restarts.Evaluate(cfg, facts, Guid.NewGuid(), []),
                    Interactive = facts.Users?.Count,
                    Locked = facts.Users?.Count(x => x.Locked),
                    Disconnected = facts.Users?.Count(x => !x.Active),
                    facts.Uptime,
                    facts.PowerRequest
                });
            }
            if (a is ["configure"] or ["restart"]) return Print(cfg);
            if (a is ["configure", var key, var value])
            {
                var proposed = SettingsEditor.Change(cfg, key, value);
                if (dry) return Print(proposed);
                if (!Confirm("Change machine setting " + key + " to " + value + "?")) return Print("Interactive confirmation required.", 6);
                var store = Install.OpenStore();
                using var guard = store.Acquire();
                store.Load();
                if (store.Read<Settings>("settings.json") != cfg) throw new InvalidDataException();
                Install.Save(store, proposed);
                return Print(proposed);
            }
            if (a is ["schedule", "enable" or "disable"])
            {
                if (dry) return Print("Would " + a[1] + " installed WinSteady monitoring.");
                if (!Confirm("Change WinSteady scheduling?")) return Print("Approval required.", 6);
                var proposed = cfg with { Automatic = a[1] == "enable" };
                var store = Install.OpenStore();
                using (store.Acquire())
                {
                    if (store.Read<Settings>("settings.json") != cfg) throw new InvalidDataException();
                    Install.Save(store, proposed, refresh: proposed.Automatic);
                }
                return Print(proposed.Automatic ? "Automatic maintenance is on." : "Automatic maintenance is off.");
            }
            if (a is ["cleanup"] or ["cleanup", _])
            {
                if (!dry)
                {
#if WINSTEADY_VALIDATED_CLEANUP
                    if (a is ["cleanup", "WindowsTemp"] && Install.Installed && Install.Admin)
                    {
                        if (!Confirm(CleanupPrompt)) return Print("Approval required.", 6);
                        return Results(Engine.Maintain(false, new(Job.Cleanup, Manual: true, Approved: true), cleanupRequest: cleanupRequest));
                    }
#endif
                    return Print("Deleting files needs the installed app running as administrator.", 5);
                }
                var category = a.Length == 1 ? Category.UserTemp : Enum.Parse<Category>(a[1], true);
                if (!Enum.IsDefined(category)) return Print("Unknown category", 2);
                if (category == Category.UserTemp && Install.Installed && !Install.Admin)
                    cfg = Shared.Read() ?? throw new InvalidDataException("Cleanup policy unavailable.");
                return Print(Cleanup.Preview(category, cfg));
            }
            var engine = new Engine(cfg);
            var history = Install.Installed && Install.Admin ? Install.OpenStore().Load() : new History();
            if (a is ["check"] or ["check", _] or ["report", _])
            {
                if (a[0] == "report" && (dry || Install.Admin)) return Print("Export as an ordinary user to a new local file.", 5);
                bool narrow = a is ["check", _] && new[] { "SMART", "Disk", "Write cache", "Buffer flushing", "Mapping", "Free space" }.Contains(a[1], StringComparer.OrdinalIgnoreCase);
                var snapshot = Engine.Summarize(narrow ? new Probe(cfg).Capture(true) : engine.Read(history), history, cfg);
                if (!narrow && Install.Installed && !Install.Admin) snapshot = snapshot.WithPublished(Install.Last());
                if (!narrow && a[0] == "check") Install.Republish(snapshot);
                if (a[0] == "report") { snapshot.Export(a[1]); return Print("Redacted report created."); }
                if (a.Length == 2) return Print(snapshot.Checks.Where(x => x.Module.Equals(a[1], StringComparison.OrdinalIgnoreCase)).ToArray());
                return Print(snapshot);
            }
            if (a is ["run"] or ["repair", _])
            {
                Request? single = null;
                if (a.Length == 2)
                {
                    if (!Enum.GetNames<Job>().Contains(a[1], StringComparer.OrdinalIgnoreCase)) return Print("Unknown job.", 2);
                    var j = Enum.Parse<Job>(a[1], true);
                    if (j is Job.Surface or Job.BadClusters or Job.Fix or Job.SpotFix)
                        return Print("Back up first. Check existing repair requests and use Windows drive error checking. Extended scans may take hours and stress damaged media.", 4);
                    if (j is not (Job.ScanHealth or Job.RestoreHealth or Job.Sfc or Job.CheckDisk or Job.Retrim or Job.Defrag or Job.ComponentCleanup or Job.RestorePoint or Job.DefenderScan or Job.DefenderFullScan))
                        return Print("Use Windows settings for this action.", 4);
                    single = new(j, Manual: true);
                }
                if (dry && Install.Installed && !Install.Admin && single == null)
                    return Install.Last() is { Plan: not null } saved ? Print(new { saved.PlannedAt, saved.Plan }) : Print("No published plan. Use an installed administrator dry run.", 11);
                if (dry)
                {
                    var evidence = new Probe(cfg).Capture();
                    evidence.Compare(history);
                    return Results(engine.Preview(evidence, history, single, force: a is ["run"]));
                }
                if (!Install.Installed || !Install.Admin) return Print("Use an elevated protected installation. Portable mode is read-only.", 3);
#if WINSTEADY_VALIDATED_AUTOMATION
                if (single == null && !Confirm("Run all enabled routines now, even those recently completed? Windows repairs, disk changes and irreversible cleanup may run. Back up important files first."))
                    return Print("Approval required.", 6);
#endif
                if (single != null)
                {
                    if (!Confirm(Prompt("Run {0} on the Windows volume? Files may change. RestoreHealth also runs SFC. Back up first.", single.Job))) return Print("Approval required.", 6);
                    single = single with { Approved = true };
                }
                return Results(Engine.Maintain(false, single, force: a is ["run"]));
            }
            return Print("Invalid command. Use --help.", 2);
        }
        catch (UnauthorizedAccessException) { return Print("Authorization or installation trust check failed.", 3); }
        catch (Exception ex) when (ex is InvalidDataException or JsonException) { return Print("Invalid or interrupted state. Inspect protected snapshots before retrying.", 10); }
        catch (Exception ex) when (ex is ArgumentException or FormatException or OverflowException) { return Print("Invalid argument or value.", 2); }
        catch (IOException e) when ((e.HResult & 65535) == 32) { return Print("Operation already active or file in use.", 9); }
        catch (Exception ex) { return Print($"WinSteady could not finish (0x{ex.HResult:X8}).", 1); }
        finally { Native.ProgressSink.Value = previousProgress; }
    }
}
