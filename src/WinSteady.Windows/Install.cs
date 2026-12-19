using System.Security.AccessControl;
using System.Security.Principal;
using System.Runtime.InteropServices;
using WinSteady.Core;
namespace WinSteady.Windows;

public static class Install
{
    static readonly SecurityIdentifier SystemSid = new(WellKnownSidType.LocalSystemSid, null);
    static readonly SecurityIdentifier AdminSid = new(WellKnownSidType.BuiltinAdministratorsSid, null);
    static readonly SecurityIdentifier UsersSid = new(WellKnownSidType.BuiltinUsersSid, null);
    static readonly string Root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "WinSteady");
    public static string Cli => Path.Combine(Root, "cli", "WinSteady.Cli.exe");
    public static string Data => Cleanup.MachineData;
    public static string Public => Path.Combine(Data, "Summary");
    public static string Private => Path.Combine(Data, "Machine");
    public static bool Installed => (string.Equals(Environment.ProcessPath, Cli, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(Environment.ProcessPath, Path.Combine(Root, "app", "WinSteady.exe"), StringComparison.OrdinalIgnoreCase))
        && Microsoft.Win32.Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\WinSteady", "Owner", null) is "BB6FB310-F5DE-458C-A395-4EA003BBF348";
    public static bool Admin
    {
        get { using var id = WindowsIdentity.GetCurrent(); return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator); }
    }
    public static void Trusted(string path)
    {
        SecureStore.CheckPath(path);
        FileSystemSecurity acl = Directory.Exists(path) ? new DirectoryInfo(path).GetAccessControl() : new FileInfo(path).GetAccessControl();
        if (new RawSecurityDescriptor(acl.GetSecurityDescriptorBinaryForm(), 0).DiscretionaryAcl == null)
            throw new UnauthorizedAccessException("Missing access controls");
        bool Allowed(IdentityReference? sid) => sid == AdminSid || sid == SystemSid ||
            sid?.Value == "S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464";
        if (!Allowed(acl.GetOwner(typeof(SecurityIdentifier)))) throw new UnauthorizedAccessException("Ownership mismatch");
        const FileSystemRights modify = FileSystemRights.Write | FileSystemRights.Delete | FileSystemRights.ChangePermissions |
            FileSystemRights.DeleteSubdirectoriesAndFiles | FileSystemRights.TakeOwnership;
        foreach (FileSystemAccessRule rule in acl.GetAccessRules(true, true, typeof(SecurityIdentifier)))
            if (rule.AccessControlType == AccessControlType.Allow && (rule.PropagationFlags & PropagationFlags.InheritOnly) == 0 &&
               (rule.FileSystemRights & modify) != 0 && !Allowed(rule.IdentityReference))
                throw new UnauthorizedAccessException("Untrusted write access");
    }
    public static void Check(bool system = false)
    {
        Gates.RequireTarget();
        using var id = WindowsIdentity.GetCurrent();
        if (!Installed || !Admin || system && !id.IsSystem || RuntimeInformation.ProcessArchitecture != RuntimeInformation.OSArchitecture)
            throw new UnauthorizedAccessException("A native protected installation and authorized caller are required.");
        Trusted(Root);
        VerifyPayload();
        using var file = File.OpenRead(Cli);
        string digest = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(file));
        if (!digest.Equals(Microsoft.Win32.Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\WinSteady", "CliHash", null) as string,
            StringComparison.OrdinalIgnoreCase)) throw new UnauthorizedAccessException("Installer identity mismatch");
    }
    internal static Dictionary<string, string> Manifest(IEnumerable<string> lines)
    {
        var files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in lines)
        {
            if (line.Length <= 66 || line[64..66] != "  " || !line[..64].All(Uri.IsHexDigit)) throw new InvalidDataException();
            string path = line[66..];
            if (path.Split('\\').Any(x => string.IsNullOrEmpty(x) || x.Trim() != x || x.EndsWith('.') ||
                x.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) || !files.TryAdd(path, line[..64]))
                throw new InvalidDataException("Invalid package manifest");
        }
        return files;
    }
    static void VerifyPayload()
    {
        var path = Path.Combine(Root, "manifest.sha256");
        Trusted(path);
        using var stream = File.OpenRead(path);
        if (stream.Length > 1024 * 1024 || !Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(stream)).Equals(
            Microsoft.Win32.Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\WinSteady", "ManifestHash", null) as string,
            StringComparison.OrdinalIgnoreCase)) throw new UnauthorizedAccessException("Untrusted package inventory");
        var manifest = Manifest(File.ReadLines(path));
        VerifyTree(Path.GetDirectoryName(Cli)!, manifest);
        VerifyTree(Path.Combine(Root, "app"), manifest);
        if (manifest.Keys.Any(x => x.StartsWith(@"cli\", StringComparison.OrdinalIgnoreCase) || x.StartsWith(@"app\", StringComparison.OrdinalIgnoreCase)))
            throw new UnauthorizedAccessException("Missing packaged files");
    }
    static void VerifyTree(string folder, Dictionary<string, string> files)
    {
        Trusted(folder);
        foreach (var f in Directory.EnumerateFiles(folder))
        {
            Trusted(f);
            if (!files.Remove(Path.GetRelativePath(Root, f), out var hash)) throw new UnauthorizedAccessException("Unlisted dependency");
            using var input = File.OpenRead(f);
            if (!hash.Equals(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(input)), StringComparison.OrdinalIgnoreCase))
                throw new UnauthorizedAccessException("Payload changed");
        }
        foreach (var child in Directory.EnumerateDirectories(folder)) VerifyTree(child, files);
    }
    static void NewFolder(string path, bool visible)
    {
        var acl = new DirectorySecurity();
        acl.SetAccessRuleProtection(true, false);
        acl.SetOwner(AdminSid);
        void Grant(SecurityIdentifier sid, FileSystemRights access, InheritanceFlags flags) =>
            acl.AddAccessRule(new FileSystemAccessRule(sid, access, flags, PropagationFlags.None, AccessControlType.Allow));
        const InheritanceFlags both = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
        Grant(AdminSid, FileSystemRights.FullControl, both); Grant(SystemSid, FileSystemRights.FullControl, both);
        if (visible) Grant(UsersSid, FileSystemRights.ReadAndExecute, both);
        new DirectoryInfo(path).Create(acl);
        Trusted(path);
    }
    public static SecureStore OpenStore(bool initialize = false, bool system = false)
    {
        Check(system);
        if (initialize && !Directory.Exists(Data))
        {
            NewFolder(Data, true);
            NewFolder(Private, false);
            NewFolder(Public, true);
            var fresh = new SecureStore(Private);
            using var guard = fresh.Acquire();
            fresh.Put("installation.json", new Ownership(Guid.NewGuid(), "WinSteady"));
            fresh.Put("settings.json", new Settings());
            fresh.Put("history.json", new History());
        }
        Trusted(Data); Trusted(Private); Trusted(Public);
        foreach (var file in Directory.EnumerateFiles(Private)) Trusted(file);
        foreach (var file in Directory.EnumerateFiles(Public)) Trusted(file);
        var s = new SecureStore(Private);
        var owner = s.Read<Ownership>("installation.json");
        if (owner.Product != "WinSteady" || owner.Id == Guid.Empty) throw new InvalidDataException();
        if (initialize) { s.Read<Settings>("settings.json").Validate(); s.Load(); }
        return s;
    }
    public record Ownership(Guid Id, string Product);
    public record ScheduleOff(DateTimeOffset Since);
    static string ScheduleOffFile => Path.Combine(Private, "schedule-off.json");

    // Install and verify the requested policy before allowing workers to consume shared data.
    public static void Prepare()
    {
        var store = OpenStore();
        Settings cfg;
        using (store.Acquire())
        {
            cfg = store.Read<Settings>("settings.json");
            // Settings created by the first previews kept their old defaults. Untouched ones move to the current defaults.
            if (cfg.Maintenance == new TimeOnly(12, 0) && cfg.WeeklyDays == 7 && cfg.LogDays == 30 && cfg.WarningGiB == 15 && cfg.CriticalGiB == 5 &&
                cfg.WarningPercent == 10 && cfg.CriticalPercent == 3 && cfg.IdleMinutes == 30 && cfg.CountdownMinutes == 5 &&
                cfg.MaxCpuPercent == 35 && !cfg.RestorePoints && cfg.RestartDays == 0 && cfg.WindowStart == null)
            {
                var d = new Settings();
                cfg = cfg with
                {
                    Maintenance = d.Maintenance, WeeklyDays = d.WeeklyDays, LogDays = d.LogDays, WarningGiB = d.WarningGiB, CriticalGiB = d.CriticalGiB,
                    WarningPercent = d.WarningPercent, CriticalPercent = d.CriticalPercent, IdleMinutes = d.IdleMinutes, CountdownMinutes = d.CountdownMinutes,
                    MaxCpuPercent = d.MaxCpuPercent, RestorePoints = d.RestorePoints, WindowStart = d.WindowStart, WindowEnd = d.WindowEnd
                };
                cfg.Validate();
                store.Put("settings.json", cfg);
            }
            // The low space warning moved from 15% to 10%. Done once, so choosing 15% later is kept.
            if (!File.Exists(Path.Combine(Private, "space-default.json")))
            {
                if (cfg is { WarningPercent: 15, CriticalPercent: 5, WarningGiB: 50, CriticalGiB: 25 })
                {
                    cfg = cfg with { WarningPercent = 10 };
                    store.Put("settings.json", cfg);
                }
                store.Put("space-default.json", new ScheduleOff(DateTimeOffset.UtcNow));
            }
            // The critical space level moved from 25 GiB or 5% to 10 GiB or 1%: it holds the jobs that need room,
            // and the old one held them on most small SSDs. Done once, so choosing the old values later is kept.
            if (!File.Exists(Path.Combine(Private, "critical-space-default.json")))
            {
                if (cfg is { CriticalGiB: 25, CriticalPercent: 5 })
                {
                    cfg = cfg with { CriticalGiB = 10, CriticalPercent = 1 };
                    cfg.Validate();
                    store.Put("settings.json", cfg);
                }
                store.Put("critical-space-default.json", new ScheduleOff(DateTimeOffset.UtcNow));
            }
            // Waiting for a quiet CPU used to be on at 60%. It is now off by default. Done once, so turning it on later is kept.
            if (!File.Exists(Path.Combine(Private, "cpu-default.json")))
            {
                if (cfg.MaxCpuPercent == 60)
                {
                    cfg = cfg with { MaxCpuPercent = 0 };
                    store.Put("settings.json", cfg);
                }
                store.Put("cpu-default.json", new ScheduleOff(DateTimeOffset.UtcNow));
            }
            // Turning maintenance off used to remove the task. It is now a saved setting, so the switch works without administrator.
            if (File.Exists(ScheduleOffFile))
            {
                cfg = cfg with { Automatic = false };
                store.Put("settings.json", cfg);
                File.Delete(ScheduleOffFile);
            }
            // Older versions could let a chosen account change settings without administrator access.
            foreach (var file in new[] { "access.json", "access-pending.json", "queued-request.json" })
                foreach (var copy in new[] { file, file + ".last" }) File.Delete(Path.Combine(Private, copy));
            foreach (var copy in new[] { "answers.json", "answers.json.last" }) File.Delete(Path.Combine(Public, copy));
            Shared.Publish(store);
            // A step cut off by a shutdown, with no tool left running, becomes a failure to retry. Otherwise its journal
            // would make registering the tasks fail, and setup could not finish.
            if (!ServicingActivity.LeftBehind())
                try { if (store.Abandon(cfg, DateTimeOffset.UtcNow) is { } abandoned) store.Log(abandoned); }
                catch (InvalidDataException) { }
            Synchronize(store, cfg, force: true);
            RegisterApply(store);
        }
    }
    // An administrator's full check reads what a normal window cannot (System Protection, recovery tools), so it
    // also refreshes the report user mode shows. The published plan, history and settings stay as they were.
    public static void Republish(Summary snapshot)
    {
        if (!Installed || !Admin) return;
        try
        {
            if (Last() is not { } published) return;
            new SecureStore(Public).Put("summary.json", (snapshot with { History = published.History, Next = published.Next,
                Preferences = published.Preferences, Plan = published.Plan, PlannedAt = published.PlannedAt }).Published());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException) { }
    }

    public static Summary? Last()
    {
        if (!Installed || !File.Exists(Path.Combine(Public, "summary.json"))) return null;
        Trusted(Data); Trusted(Public);
        Trusted(Path.Combine(Public, "summary.json"));
        return new SecureStore(Public).Read<Summary>("summary.json");
    }

    public static (bool Registered, bool Enabled, DateTimeOffset? Next) ReadMonitoringTask()
    {
        var store = OpenStore();
        var owner = store.Read<Ownership>("installation.json");
        (bool Registered, bool Enabled, DateTimeOffset? Next) result = default;
        Queries.Com("Schedule.Service", service =>
        {
            service.Connect();
            dynamic folder;
            try { folder = service.GetFolder(Tasks.Folder); }
            catch (Exception ex) when (IsMissingTaskObject(ex)) { return; }
            CheckTaskAcl((string)folder.GetSecurityDescriptor(7));
            if (store.Read<Ownership>("task-owner.json") != owner) throw new UnauthorizedAccessException();
            dynamic task;
            try { task = folder.GetTask("Maintenance"); }
            catch (Exception ex) when (IsMissingTaskObject(ex)) { return; }
            CheckOwnedTask(task, "WinSteady/" + owner.Id.ToString("N"), "worker maintenance");
            bool enabled = task.Enabled;
            DateTimeOffset? next = enabled
                ? FutureMonitoringTime(DateTime.SpecifyKind((DateTime)task.NextRunTime, DateTimeKind.Unspecified), TimeZoneInfo.Local, DateTimeOffset.Now)
                : null;
            result = (true, enabled, next);
        });
        return result;
    }

    internal static DateTimeOffset? FutureMonitoringTime(DateTime local, TimeZoneInfo zone, DateTimeOffset now)
    {
        if (local.Year < 1900 || zone.IsAmbiguousTime(local) || zone.IsInvalidTime(local)) return null;
        var time = new DateTimeOffset(local, zone.GetUtcOffset(local));
        return time > now ? time : null;
    }

    static void CheckOwnedTask(dynamic task, string source, string arguments)
    {
        CheckTaskAcl((string)task.GetSecurityDescriptor(7));
        if ((string)task.Definition.RegistrationInfo.Source != source ||
            (int)task.Definition.Actions.Count != 1 || (string)task.Definition.Actions.Item(1).Path != Cli ||
            (string)task.Definition.Actions.Item(1).WorkingDirectory != Path.GetDirectoryName(Cli) ||
            (string)task.Definition.Actions.Item(1).Arguments != arguments)
            throw new UnauthorizedAccessException("Unrelated task");
    }
    internal sealed record Schedule(TimeOnly Daily, int RestartDays, TimeOnly? Restart)
    {
        internal static Schedule From(Settings cfg) => new(cfg.Maintenance, cfg.RestartDays, cfg.RestartDays == 0 ? null : cfg.WindowStart);
    }
    const string VerifiedSchedule = "verified-schedule.json";
    internal static bool Synchronized(SecureStore store, Settings cfg) =>
        store.Exists(VerifiedSchedule) && store.Read<Schedule>(VerifiedSchedule) == Schedule.From(cfg);

    // The dashboard may read the public copy. Workers trust only the protected receipt.
    public static bool SchedulePublished(Settings cfg)
    {
        try { return Synchronized(new SecureStore(Public), cfg); }
        catch (Exception ex) when (Queries.Expected(ex) || ex is InvalidDataException or System.Text.Json.JsonException) { return false; }
    }

    // Invalidate the previous receipt before the first change. A crash or partial registration
    // must also require verification if an administrator later restores the old preference.
    internal static void RecordSchedule(SecureStore store, Settings cfg, Action registerAndVerify)
    {
        store.Put(VerifiedSchedule, new Schedule(default, -1, null));
        registerAndVerify();
        store.Put(VerifiedSchedule, Schedule.From(cfg));
    }

    static void Synchronize(SecureStore store, Settings cfg, bool force = false)
    {
        if (!force && Synchronized(store, cfg) && SchedulePublished(cfg)) return;
        var dashboard = new SecureStore(Public);
        dashboard.Put(VerifiedSchedule, new Schedule(default, -1, null));
        RecordSchedule(store, cfg, () => SetTask(store, cfg));
        dashboard.Put(VerifiedSchedule, Schedule.From(cfg));
    }

    internal static void Save(SecureStore store, Settings cfg, bool refresh = false)
    {
        cfg.Validate();
        store.Load();
        store.Put("settings.json", cfg);
        try
        {
            Shared.Publish(store);
            if (Last() is { } summary)
                new SecureStore(Public).Put("summary.json", summary with { Preferences = cfg, PlannedAt = null, Plan = null });
            Synchronize(store, cfg, refresh);
        }
        catch
        {
            // Apply itself is retried by Task Scheduler. An interactive save needs to request that retry.
            using var caller = WindowsIdentity.GetCurrent();
            if (!caller.IsSystem) StartApply();
            throw;
        }
    }

    static void SetTask(SecureStore store, Settings cfg)
    {
        // Reads (and so validates) the history. An interrupted or restart-pending job does not stop scheduling: the
        // next maintenance run needs this schedule, and the job keeps its own hold there.
        store.Load();
        cfg.Validate();
        var owner = store.Read<Ownership>("installation.json");
        string source = "WinSteady/" + owner.Id.ToString("N");
        if (store.Read<Settings>("settings.json") != cfg) throw new InvalidDataException("Settings changed");
        Queries.Com("Schedule.Service", service =>
        {
            service.Connect();
            dynamic folder;
            try { folder = service.GetFolder(Tasks.Folder); }
            catch (Exception e) when (IsMissingTaskObject(e))
            {
                folder = service.GetFolder(@"\").CreateFolder("WinSteady", TaskAcl);
                store.Put("task-owner.json", owner);
            }
            if (store.Read<Ownership>("task-owner.json") != owner) throw new UnauthorizedAccessException();
            CheckTaskAcl((string)folder.GetSecurityDescriptor(7));
            // Validate both existing tasks before changing the first. Recheck each on the write pass.
            foreach (bool preflight in new[] { true, false })
                foreach (bool restart in new[] { false, true })
                {
                    string name = restart ? "RestartEvaluation" : "Maintenance";
                    dynamic? old = null;
                    try { old = folder.GetTask(name); }
                    catch (Exception e) when (IsMissingTaskObject(e)) { }
                    if (old != null)
                    {
                        CheckOwnedTask(old, source, restart ? "worker restart" : "worker maintenance");
                        if ((int)old.State is 0 or 2 or 4) throw new InvalidOperationException("Task active or unavailable");
                    }
                    if (preflight) continue;
                    if (restart && cfg.RestartDays == 0)
                    {
                        if (old != null)
                        {
                            folder.DeleteTask(name, 0);
                            try { folder.GetTask(name); throw new InvalidOperationException("Restart task still registered."); }
                            catch (Exception e) when (IsMissingTaskObject(e)) { }
                        }
                        continue;
                    }
                    var xml = System.Xml.Linq.XElement.Parse(Tasks.Definition(Cli, restart, restart ? cfg.WindowStart!.Value : cfg.Maintenance));
                    var ns = xml.Name.Namespace;
                    xml.Element(ns + "RegistrationInfo")!.Add(new System.Xml.Linq.XElement(ns + "Source", source));
                    folder.RegisterTask(name, xml.ToString(), (old == null ? 2 : 4) | ExplicitPrincipal, "SYSTEM", null, 5, TaskAcl);
                    dynamic registered = folder.GetTask(name);
                    registered.SetSecurityDescriptor(TaskAcl, ExplicitPrincipal);
                    CheckOwnedTask(registered, source, TaskArguments(name));
                    VerifyTaskAcl((string)registered.GetSecurityDescriptor(7));
                    if (!(bool)registered.Enabled || !Tasks.Matches((string)registered.Xml, restart ? cfg.WindowStart!.Value : cfg.Maintenance, restart))
                        throw new InvalidDataException("Task schedule readback failed.");
                }
        });
    }
    // Only administrators and SYSTEM may read or start WinSteady's tasks.
    // TASK_DONT_ADD_PRINCIPAL_ACE. Our protected DACL already grants SYSTEM full access.
    const int ExplicitPrincipal = 0x10;
    const string TaskAcl = "O:BAG:BAD:P(A;;FA;;;SY)(A;;FA;;;BA)";

    // Called after confirmation with execution.lock held. Keep evidence for later review.
    internal static void RemoveTasks(SecureStore store)
    {
        if (!File.Exists(Path.Combine(Private, "task-owner.json"))) return;
        var owner = store.Read<Ownership>("installation.json");
        if (store.Read<Ownership>("task-owner.json") != owner) throw new UnauthorizedAccessException();
        string source = "WinSteady/" + owner.Id.ToString("N");
        Queries.Com("Schedule.Service", service =>
        {
            service.Connect();
            dynamic folder;
            try { folder = service.GetFolder(Tasks.Folder); }
            catch (Exception e) when (IsMissingTaskObject(e)) { return; }
            CheckTaskAcl((string)folder.GetSecurityDescriptor(7));
            var tasks = new List<(string Name, string Xml, string Acl)>();
            foreach (var name in new[] { "Apply", "Maintenance", "RestartEvaluation" })
            {
                dynamic task;
                try { task = folder.GetTask(name); }
                catch (Exception e) when (IsMissingTaskObject(e)) { continue; }
                CheckOwnedTask(task, source, TaskArguments(name));
                if ((int)task.State is 0 or 2 or 4) throw new InvalidOperationException("Task active or unavailable");
                tasks.Add((name, (string)task.Xml, (string)task.GetSecurityDescriptor(7)));
            }
            RemoveWithRollback(tasks, item =>
            {
                dynamic task = folder.GetTask(item.Name);
                CheckOwnedTask(task, source, TaskArguments(item.Name));
                if ((int)task.State is 0 or 2 or 4 || (string)task.Xml != item.Xml || (string)task.GetSecurityDescriptor(7) != item.Acl)
                    throw new InvalidOperationException("Task changed before removal.");
                folder.DeleteTask(item.Name, 0);
            }, item => folder.RegisterTask(item.Name, item.Xml, 2 | 0x20, "SYSTEM", null, 5, item.Acl));
        });
    }

    // Create only, with registration triggers suppressed. Never replace a new task.
    internal static void RemoveWithRollback<T>(IEnumerable<T> items, Action<T> remove, Action<T> restore)
    {
        var deleted = new Stack<T>();
        try
        {
            foreach (var item in items) { remove(item); deleted.Push(item); }
        }
        catch (Exception failure)
        {
            List<Exception> errors = [failure];
            foreach (var item in deleted)
                try { restore(item); } catch (Exception error) { errors.Add(error); }
            if (errors.Count > 1) throw new AggregateException("Restore task registration with setup.", errors);
            throw;
        }
    }

    static string TaskArguments(string name) => name switch
    {
        "Apply" => "worker apply", "Maintenance" => "worker maintenance", "RestartEvaluation" => "worker restart",
        _ => throw new ArgumentException()
    };

    static void RegisterApply(SecureStore store)
    {
        var owner = store.Read<Ownership>("installation.json");
        string source = "WinSteady/" + owner.Id.ToString("N"), acl = TaskAcl;
        Queries.Com("Schedule.Service", service =>
        {
            service.Connect();
            dynamic folder;
            try { folder = service.GetFolder(Tasks.Folder); }
            catch (Exception e) when (IsMissingTaskObject(e))
            {
                folder = service.GetFolder(@"\").CreateFolder("WinSteady", acl);
                store.Put("task-owner.json", owner);
            }
            if (store.Read<Ownership>("task-owner.json") != owner) throw new UnauthorizedAccessException();
            CheckTaskAcl((string)folder.GetSecurityDescriptor(7));
            folder.SetSecurityDescriptor(acl, 0);
            VerifyTaskAcl((string)folder.GetSecurityDescriptor(7));
            foreach (string name in new[] { "Apply", "Maintenance", "RestartEvaluation" })
            {
                dynamic? old = null;
                try { old = folder.GetTask(name); }
                catch (Exception e) when (IsMissingTaskObject(e)) { }
                if (old != null) CheckOwnedTask(old, source, TaskArguments(name));
                if (name != "Apply")
                {
                    if (old == null) continue;
                    old.SetSecurityDescriptor(TaskAcl, ExplicitPrincipal);
                    VerifyTaskAcl((string)old.GetSecurityDescriptor(7));
                    continue;
                }
                var xml = System.Xml.Linq.XElement.Parse(Tasks.ApplyDefinition(Cli));
                var ns = xml.Name.Namespace;
                xml.Element(ns + "RegistrationInfo")!.Add(new System.Xml.Linq.XElement(ns + "Source", source));
                dynamic registered = folder.RegisterTask(name, xml.ToString(), (old == null ? 2 : 4) | ExplicitPrincipal, "SYSTEM", null, 5, acl);
                registered.SetSecurityDescriptor(acl, ExplicitPrincipal);
                VerifyTaskAcl((string)registered.GetSecurityDescriptor(7));
            }
        });
    }

    // A scheduled worker uses it to retry a failed synchronization after leaving its active task.
    internal static void StartApply()
    {
        Queries.Com("Schedule.Service", service =>
        {
            service.Connect();
            service.GetFolder(Tasks.Folder).GetTask("Apply").Run(null);
        });
    }

    // SYSTEM, from the Apply task: makes the published copy and the schedule match the saved settings.
    public static void Apply()
    {
        var store = OpenStore(system: true);
        using var guard = store.Acquire();
        var cfg = store.Read<Settings>("settings.json");
        cfg.Validate();
        if (!Synchronized(store, cfg) || !SchedulePublished(cfg) || Shared.Read() != cfg) Save(store, cfg);
    }

    internal static void VerifyTaskAcl(string sddl)
    {
        CheckTaskAcl(sddl);
        bool system = false, admins = false;
        foreach (GenericAce entry in new RawSecurityDescriptor(sddl).DiscretionaryAcl!)
        {
            if (entry is not CommonAce { AceQualifier: AceQualifier.AccessAllowed, IsCallback: false } ace ||
                (ace.AceFlags & AceFlags.InheritOnly) != 0) throw new UnauthorizedAccessException();
            if (ace.SecurityIdentifier == SystemSid || ace.SecurityIdentifier == AdminSid)
            {
                if ((ace.AccessMask & 0x10000000) == 0 && (ace.AccessMask & 0x1F01FF) != 0x1F01FF)
                    throw new UnauthorizedAccessException("Insufficient administrator or SYSTEM task access.");
                if (ace.SecurityIdentifier == SystemSid) system = true; else admins = true;
                continue;
            }
            throw new UnauthorizedAccessException("Unexpected task access.");
        }
        if (!admins || !system) throw new UnauthorizedAccessException("Missing task access.");
    }

    // COM interop maps HRESULT_FROM_WIN32(ERROR_FILE_NOT_FOUND) to FileNotFoundException.
    internal static bool IsMissingTaskObject(Exception error) => error.HResult == unchecked((int)0x80070002);

    internal static void CheckTaskAcl(string sddl)
    {
        var descriptor = new RawSecurityDescriptor(sddl);
        if (descriptor.Owner != SystemSid && descriptor.Owner != AdminSid || descriptor.DiscretionaryAcl == null)
            throw new UnauthorizedAccessException("Task ownership or ACL mismatch.");
        // Anyone else may only read and start: file read and execute rights, or their generic forms.
        const int readAndRun = 0x1200A9 | unchecked((int)0xA0000000);
        foreach (GenericAce entry in descriptor.DiscretionaryAcl)
            if (entry is not CommonAce ace || ace.AceQualifier == AceQualifier.AccessAllowed &&
                ace.SecurityIdentifier != AdminSid && ace.SecurityIdentifier != SystemSid && (ace.AccessMask & ~readAndRun) != 0)
                throw new UnauthorizedAccessException("Unexpected task principal.");
    }
}
