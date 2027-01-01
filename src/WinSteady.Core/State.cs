namespace WinSteady.Core;

public sealed class Stamp
{
    public DateTimeOffset? Attempt { get; set; }
    public DateTimeOffset? Success { get; set; }
    public DateOnly? Day { get; set; }
    public int Failures { get; set; }
    public DateTimeOffset? Retry { get; set; }
    public Result? Last { get; set; }
}
public sealed class History
{
    [System.Text.Json.Serialization.JsonRequired] public int Version { get; set; } = 1;
    [System.Text.Json.Serialization.JsonRequired] public Dictionary<string, Stamp> Jobs { get; set; } = [];
    public Dictionary<string, string> Checkpoints { get; set; } = [];
    public Dictionary<string, DateTimeOffset> Notices { get; set; } = [];
    public List<Evidence> Trends { get; set; } = [];
    public List<Result> Recent { get; set; } = [];
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool ImageNonRepairable { get; set; }
    public DateTimeOffset? SfcOwed { get; set; }
    public DateTimeOffset? LastRecovery { get; set; }
    public DateTimeOffset? LastBattery { get; set; }
    public int BatteryAnchor { get; set; } = 1;
    public DateTimeOffset? LastCycle { get; set; }
    public List<Evidence> RecoverySnapshot { get; set; } = [];
    public int Catchups { get; set; }
    public Dictionary<string, string> Offline { get; set; } = [];
    public Stamp Get(Request r) => Jobs.GetValueOrDefault(Key(r)) ?? new();
    public static string Key(Request r) => $"{r.Job}/{r.Target}";
    public IEnumerable<Evidence> CriticalHolds(DateTimeOffset now)
    {
        foreach (var group in Trends.Where(e => e.Module is "Disk" or "SMART").GroupBy(e => (e.Module, e.Source, e.Target)))
        {
            var risk = group.Where(e => e.Health == Health.Critical).MaxBy(e => e.Observed);
            if (risk != null && !group.Any(e => Clears(e, risk) && e.Observed > risk.Observed && e.Observed <= now))
                yield return risk;
        }
    }
    // A later reading from the same provider that settles a critical one. Device counters are never "healthy" (no
    // universal threshold), so for them a non-critical reading with every counter the critical one had is enough.
    // Missing telemetry settles nothing.
    public static bool Clears(Evidence e, Evidence risk) => e.Health == Health.Healthy ||
        e.Module == "SMART" && e.Health is Health.Warning or Health.Unknown && e.Metrics is { Count: > 0 } metrics &&
        (risk.Metrics ?? []).Keys.All(metrics.ContainsKey);

    public void ClearVisibleHistory(DateTimeOffset now)
    {
        Recent.Clear();
        Trends = Trends.Where(e => e.Source.StartsWith("System/", StringComparison.Ordinal) ||
            e.Source.StartsWith("Application/", StringComparison.Ordinal)).Union(CriticalHolds(now)).OrderBy(e => e.Observed).ToList();
    }

    public IEnumerable<Result> Outstanding() => Jobs.Values.Select(s => s.Last!)
        .Where(r => r.Status is Outcome.Interrupted or Outcome.PendingRestart).OrderBy(r => r.Started).ThenBy(r => r.Id);

    // The operator reviewed the exact operation. This is neither a retry nor proof of success.
    public Result Acknowledge(Result pending, DateTimeOffset now, string? bootObservation = null)
    {
        if (pending.Status is not (Outcome.Interrupted or Outcome.PendingRestart) ||
            pending.Ended is not { } end || end > now || Get(pending.Action).Last != pending)
            throw new InvalidDataException("Outstanding operation changed.");
        if (bootObservation != null && (pending.Action.Job != Job.BootCheck ||
            bootObservation is not ("executed" or "unnecessary" or "cancelled" or "failed" or "unverified")))
            throw new InvalidDataException("Invalid boot review.");
        string observation = pending.Action.Job == Job.BootCheck ? $" Operator reported {bootObservation ?? "unverified"}." : "";
        var reviewed = new Result(pending.Action, Outcome.Inconclusive, Health.Unknown,
            $"Administrator reviewed {pending.Action.Job} ({pending.Id}).{observation} Outcome unverified. Recheck required.")
            { Started = now, Ended = now };
        // Do not call Record here. An acknowledgment must not satisfy SFC or alter attempt/backoff stamps.
        Get(pending.Action).Last = reviewed;
        if (pending.Action.Job == Job.CheckDisk) Offline.Remove(pending.Action.Target);
        Recent.Add(reviewed);
        Recent = Recent.TakeLast(4096).ToList();
        return reviewed;
    }
    public void ConfirmBoot(DateTimeOffset boot, DateTimeOffset now)
    {
        if (boot > now) return;
        foreach (var stamp in Jobs.Values)
        {
            // An interrupted step is cleared the same way: after a full boot its tool is certainly no longer running, and
            // leaving it would hold the Windows and disk repairs until someone reviewed it.
            if (stamp.Last is not { Status: Outcome.PendingRestart or Outcome.Interrupted } pending || pending.Action.Job == Job.BootCheck ||
                pending.Action.Job == Job.CheckDisk && Offline.ContainsKey(pending.Action.Target) ||
                pending.Ended == null || pending.Ended >= boot) continue;
            // A later full boot allows another assessment, never a success stamp.
            stamp.Last = pending with
            {
                Status = Outcome.Skipped,
                Health = Health.Unknown,
                Reboot = false,
                Detail = "Full boot observed. Recheck required."
            };
            // The list of past results says so too. A repair that only runs when needed would otherwise read "Restart required"
            // long after the restart.
            int listed = Recent.FindIndex(x => x.Id == pending.Id);
            if (listed >= 0) Recent[listed] = stamp.Last;
        }
    }
    // A clock that was far ahead during a run leaves times in the future, and every routine and the schedule itself would
    // wait for that date, which can be years away. With the clock right again, they count from now.
    public void CorrectClock(DateTimeOffset now, TimeZoneInfo zone)
    {
        var limit = now.AddDays(1);
        DateTimeOffset? Past(DateTimeOffset? at) => at > limit ? now : at;
        Result Dated(Result r) => r.Started > limit || r.Ended > limit ? r with { Started = r.Started > limit ? now : r.Started, Ended = now } : r;
        foreach (var stamp in Jobs.Values)
        {
            if (stamp.Success > limit) (stamp.Success, stamp.Day) = (now, Calendar.Day(now, zone));
            stamp.Attempt = Past(stamp.Attempt);
            stamp.Retry = Past(stamp.Retry);
            if (stamp.Last is { } last) stamp.Last = Dated(last);
        }
        Recent = Recent.Select(Dated).ToList();
        Trends.RemoveAll(e => e.Observed > limit);
        RecoverySnapshot.RemoveAll(e => e.Observed > limit);
        foreach (var key in Notices.Where(x => x.Value > limit).Select(x => x.Key).ToArray()) Notices.Remove(key);
        SfcOwed = Past(SfcOwed);
        if (LastCycle > limit) LastCycle = null;
        if (LastRecovery > limit) LastRecovery = null;
        if (LastBattery > limit) LastBattery = null;
    }
    public void Record(Result result, TimeZoneInfo zone, Settings cfg)
    {
        // The clock can move back during a long job (a time sync after a wrong startup time). An end before the start
        // would make the saved history invalid and stop every later run.
        if (result.Ended < result.Started) result = result with { Ended = result.Started };
        var time = result.Ended ?? throw new InvalidDataException();
        var action = result.Action;
        var stamp = Get(action);
        if (action.Job is Job.ScanHealth or Job.RestoreHealth)
        {
            // A failed probe must not erase the last definitive DISM assessment.
            if (stamp.Last?.Health == Health.Critical || result.Health == Health.Critical) ImageNonRepairable = true;
            if (result.Success && result.Health is Health.Healthy or Health.Warning) ImageNonRepairable = false;
        }
        stamp.Last = result;
        if (result.Status is not (Outcome.Deferred or Outcome.Skipped or Outcome.NotDue))
            stamp.Attempt = result.Started;
        if (result.Success)
        {
            stamp.Success = time;
            stamp.Day = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(time, zone).DateTime);
            stamp.Failures = 0;
            stamp.Retry = null;
        }
        else if (result.Status == Outcome.Failed)
        {
            stamp.Failures = Math.Min(100, stamp.Failures + 1);
            stamp.Retry = stamp.Failures > cfg.RetryLimit ? null :
                time.AddMinutes(new[] { 30, 120, 360 }[stamp.Failures - 1]);
        }
        // Completing the required scan and proving integrity are independent facts.
        // After a repair that failed (no internet, no repair files), one scan is enough, whatever it found. SFC cannot fix files
        // from a damaged store, so waiting for it to succeed would keep the repair from ever being tried again.
        bool repairFailed = Get(new(Job.RestoreHealth)).Last?.Status == Outcome.Failed;
        if (action.Job == Job.Sfc && (result.Success || result.Status == Outcome.Inconclusive || result.Status == Outcome.Failed && repairFailed) &&
            result.Started >= SfcOwed)
            SfcOwed = null;
        Jobs[Key(action)] = stamp;
        Recent.Add(result);
        Recent = Recent.Where(x => x.Ended >= time.AddDays(-cfg.HistoryDays)).TakeLast(4096).ToList();
    }
}

public interface IJournal
{
    void Begin(Result running);
    void Commit(History state);
}
public sealed class SecureStore(string root) : IJournal
{
    string PathOf(string name)
    {
        if (!System.Text.RegularExpressions.Regex.IsMatch(name, @"\A[A-Za-z][A-Za-z0-9-]{0,40}\.json\z"))
            throw new InvalidDataException("Invalid internal file name");
        return Path.Combine(root, name);
    }
    public static void CheckPath(string path)
    {
        for (string? p = Path.GetFullPath(path); p != null; p = Path.GetDirectoryName(p))
            if ((File.GetAttributes(p) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Unexpected reparse point");
    }
    public FileStream Acquire()
    {
        CheckPath(root);
        return new FileStream(Path.Combine(root, "execution.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    }
    public bool Exists(string name) => File.Exists(PathOf(name));
    public T Read<T>(string name) where T : class
    {
        string path = PathOf(name);
        CheckPath(path);
        if (new FileInfo(path).Length > 16 * 1024 * 1024) throw new InvalidDataException("State exceeds limit");
        if (name != "settings.json") return Wire.Read<T>(File.ReadAllText(path));
        // Damaged or invalid settings would stop every scheduled run. The copy from the previous save stands in until the
        // next save, and with no usable copy the defaults do: maintenance on the default schedule beats none at all.
        foreach (string file in new[] { path, path + ".last" })
        {
            try
            {
                if (file != path && !File.Exists(file)) continue;
                CheckPath(file);
                if (new FileInfo(file).Length > 16 * 1024 * 1024) continue;
                var value = Wire.Read<T>(File.ReadAllText(file));
                if (value is Settings settings) settings.Validate();
                return value;
            }
            catch (Exception e) when (e is InvalidDataException or System.Text.Json.JsonException) { }
        }
        if (new Settings() is T defaults) return defaults;
        throw new InvalidDataException("Invalid WinSteady configuration or unsupported version.");
    }
    public void Put<T>(string name, T value)
    {
        CheckPath(root);
        string file = PathOf(name), tmp = Path.Combine(root, Guid.NewGuid() + ".new");
        byte[] bytes = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(value, Wire.Options);
        if (bytes.Length > 16 * 1024 * 1024) throw new InvalidDataException("State exceeds limit");
        using (var stream = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            stream.Write(bytes);
            stream.Flush(true);
        }
        if (File.Exists(file))
        {
            CheckPath(file);
            File.Replace(tmp, file, file + ".last");
        }
        else File.Move(tmp, file);
    }
    public History Load()
    {
        if (File.Exists(PathOf("operation.json"))) throw new InvalidDataException("Interrupted operation. Reconcile before continuing.");
        return Validated();
    }
    // A damaged history (a disk error, or a file cut short) would stop every scheduled run for good. The copy kept by the
    // previous save is one step older and is used instead; the next save replaces the damaged file.
    History Validated()
    {
        static bool Damaged(Exception e) => e is InvalidDataException or System.Text.Json.JsonException or ArgumentException;
        string last = PathOf("history.json") + ".last";
        try { return Check(Read<History>("history.json")); }
        catch (Exception e) when (Damaged(e) && File.Exists(last))
        {
            History? older = null;
            try
            {
                CheckPath(last);
                if (new FileInfo(last).Length <= 16 * 1024 * 1024) older = Check(Wire.Read<History>(File.ReadAllText(last)));
            }
            catch (Exception other) when (Damaged(other)) { }
            if (older == null) throw;
            return older;
        }
    }
    static History Check(History h)
    {
        static bool Invalid(Result r) => r == null || r.Action == null || !Enum.IsDefined(r.Action.Job) ||
            string.IsNullOrWhiteSpace(r.Action.Target) || r.Id == Guid.Empty || r.Ended == null ||
            r.Ended < r.Started || r.Status == Outcome.Running || r.Detail == null;
        if (h.Version != 1 || h.Jobs == null || h.Recent == null || h.Trends == null ||
            h.Offline == null || h.Checkpoints == null || h.Notices == null || h.RecoverySnapshot == null || h.BatteryAnchor is < 1 or > 31 ||
            h.Catchups is < 0 or > 3 || h.Recent.Count > 4096 || h.Recent.Any(Invalid) ||
            h.Trends.Concat(h.RecoverySnapshot).Any(e => e == null || e.Target == null || e.Module == null || e.Source == null || e.Detail == null) ||
            h.Jobs.Any(pair => pair.Value is not { } s || s.Failures is < 0 or > 100 || s.Success.HasValue != s.Day.HasValue ||
               s.Last is not { } last || Invalid(last) || History.Key(last.Action) != pair.Key))
            throw new InvalidDataException("Invalid history. Review protected snapshots.");
        return h;
    }
    public Result Pending()
    {
        var op = Read<Result>("operation.json");
        // A start in the future is a clock that was wrong then. Refusing it would hold all maintenance until that date.
        if (op.Status != Outcome.Running || op.Id == Guid.Empty || op.Ended != null || op.Action == null || !Enum.IsDefined(op.Action.Job) ||
           op.Started == default || string.IsNullOrWhiteSpace(op.Action.Target))
            throw new InvalidDataException("Invalid operation journal.");
        return op;
    }
    public Result? ReviewCandidate() => File.Exists(PathOf("operation.json")) ? Pending() : Load().Outstanding().FirstOrDefault();
    // Caller holds the machine lock and has separately established operator authorization.
    public Result Reconcile(Guid expected, Settings cfg)
    {
        cfg.Validate();
        var op = Pending();
        if (op.Id != expected) throw new InvalidDataException("Journal changed");
        var h = Validated();
        var done = h.Recent.SingleOrDefault(x => x.Id == op.Id);
        if (done != null && (done.Action != op.Action || done.Started != op.Started)) throw new InvalidDataException("Journal conflict");
        if (done == null)
        {
            done = op with
            {
                Ended = DateTimeOffset.UtcNow,
                Status = Outcome.Interrupted,
                Health = Health.Unknown,
                Detail = "Interrupted. Outcome unverified. Review Windows logs before a supervised retry."
            };
            h.Record(done, TimeZoneInfo.Local, cfg);
            if (op.Action.Job == Job.RestoreHealth) h.SfcOwed = op.Started;
        }
        Commit(h);
        return done;
    }
    // The scheduled run found a step that never finished: the PC lost power, was shut down or the task was stopped.
    // Its tool is no longer running (the caller checked), so it is recorded as a failure and tried again after the
    // usual backoff, instead of stopping all maintenance until someone reviews it. Caller holds the machine lock.
    public Result? Abandon(Settings cfg, DateTimeOffset now)
    {
        if (!File.Exists(PathOf("operation.json"))) return null;
        var op = Pending();
        var h = Validated();
        var done = h.Recent.SingleOrDefault(x => x.Id == op.Id);
        if (done == null)
        {
            done = op with
            {
                Ended = now < op.Started ? op.Started : now,
                Status = Outcome.Failed,
                Health = Health.Unknown,
                Detail = "Did not finish. The PC restarted or the task stopped. It is tried again later."
            };
            h.Record(done, TimeZoneInfo.Local, cfg);
            if (op.Action.Job == Job.RestoreHealth) h.SfcOwed = op.Started;
        }
        Commit(h);
        return done;
    }
    public void Begin(Result running)
    {
        if (File.Exists(PathOf("operation.json"))) throw new InvalidDataException("Unresolved operation");
        Put("operation.json", running);
    }
    public void Commit(History state)
    {
        Put("history.json", state);
        File.Delete(PathOf("operation.json"));
    }
    public void Log(Result r)
    {
        // Only fixed classifications, never tool output, user-supplied paths or exception strings.
        var line = Wire.Json(new { r.Id, r.Started, r.Ended, r.Action.Job, r.Status, r.Health, r.NativeCode });
        string path = Path.Combine(root, $"WinSteady-{r.Started.UtcDateTime:yyyyMMdd}.jsonl");
        if (!File.Exists(path) || new FileInfo(path).Length < 4 * 1024 * 1024)
            File.AppendAllText(path, line + Environment.NewLine);
    }
}
