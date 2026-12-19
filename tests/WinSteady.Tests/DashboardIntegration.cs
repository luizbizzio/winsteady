using WinSteady.App;
using WinSteady.Core;
using WinSteady.Windows;

namespace WinSteady.Tests;

public class DashboardIntegration
{
    [Fact]
    public void NavigationGroupsEveryExistingPageAndKeepsSettingsAtTheEnd()
    {
        Assert.Equal(["Overview", "Health", "Maintenance", "History", "Settings", "About"],
            Presentation.Navigation.Select(page => page.Name));
        Assert.Equal("Health", Presentation.Destination("Recovery"));
        Assert.Equal("Health", Presentation.Destination("Windows integrity"));
        Assert.Equal("Health", Presentation.Destination("Storage"));
        Assert.Equal("Health", Presentation.Destination("Power"));
        Assert.Equal("Overview", Presentation.Destination("Overview"));
        Assert.Equal("About", Presentation.Navigation[^1].Name);
        // Each page belongs to exactly one grouping, so no page can appear under two destinations.
        Assert.All(DashboardModel.Sections.Keys, page =>
            Assert.Contains(Presentation.Navigation, entry => entry.Name == Presentation.Destination(page)));
    }
    [Fact]
    public void CommonIntervalsAreFirstAndAllLegalIntervalsRemainSelectable()
    {
        Assert.Equal([0, 1, 3, 7, 14, 30], Presentation.Intervals(true).Take(6));
        Assert.Equal(Enumerable.Range(0, 91), Presentation.Intervals(true).Order());
        Assert.Equal(Enumerable.Range(1, 90), Presentation.Intervals(false).Order());
    }

    [Fact]
    public void OnlyVerifiedPeriodicSuccessShowsAnEligibilityDate()
    {
        var now = DateTimeOffset.Now;
        var result = new Result(new(Job.Sfc), Outcome.Completed, Health.Healthy, "verified") { Started = now.AddMinutes(-1), Ended = now };
        Assert.Contains("Due ", Presentation.RoutineHistory(Job.Sfc, [result], 1, now));
        Assert.DoesNotContain("Due ", Presentation.RoutineHistory(Job.Sfc, [result], 0, now));
        Assert.DoesNotContain("Due ", Presentation.RoutineHistory(Job.Sfc, [result with { Health = Health.Unknown }], 1, now));
        Assert.DoesNotContain("Due ", Presentation.RoutineHistory(Job.Sfc, [result with { Status = Outcome.Interrupted }], 1, now));
    }

    [Fact]
    public void SelectionConsentIsBoundToOnePreferenceAndValue()
    {
        var edit = new DashboardAction("Frequency", ["configure", "SfcDays"], Administrator: true, Preference: "SfcDays");
        const string prompt = "Change machine setting SfcDays to 14?";
        Assert.True(Presentation.MatchesEdit(edit, "14", prompt));
        Assert.False(Presentation.MatchesEdit(edit, "7", prompt));
        Assert.False(Presentation.MatchesEdit(edit, "14", "Change WinSteady scheduling?"));
        Assert.False(Presentation.MatchesEdit(edit with { Arguments = ["schedule", "enable"] }, "14", prompt));
        Assert.False(Presentation.MatchesEdit(edit with { Preference = "RestartDays" }, "14", prompt));
    }

    [Fact]
    public void RestrictedWritesAreAbsentInPreviewAndPortable()
    {
        var features = (false, false, false, false, false);
        var preview = DashboardModel.Sections.Keys.SelectMany(page => DashboardModel.Actions(page, true, features)).ToArray();
        Assert.Contains(preview, a => a.Arguments is ["schedule", "enable"] && a.Administrator);
        Assert.DoesNotContain(preview, a => !a.Preview && a.Arguments is ["repair" or "hibernate" or "rollback", ..]);
        var production = DashboardModel.Sections.Keys.SelectMany(page => DashboardModel.Actions(page, true, (true, true, true, true, true))).ToArray();
        Assert.Contains(production, a => a.Arguments is ["repair", "Sfc"] && a.Administrator && !a.Preview);
        Assert.Contains(production, a => a.Arguments is ["hibernate", "ac"] && a.Administrator);
        Assert.Contains(production, a => a.Arguments is ["rollback", "ac"] && a.Administrator);
        Assert.DoesNotContain(preview, a => !a.Preview && a.Arguments is ["trim", ..] or ["boot-check"] or ["cleanup", ..] or ["run"]);
        Assert.DoesNotContain(preview, a => a.Arguments is ["restart"] && !a.Preview);
        Assert.All(DashboardModel.Sections.Keys.SelectMany(page => DashboardModel.Actions(page, false, features)),
            action => Assert.True(action.Preview && !action.Administrator));
    }

    [Fact]
    public void SettingValidationAndPortableTrustUseTheSharedDispatcher()
    {
        var selected = DashboardModel.Actions("Maintenance", true, (false, false, false, false, false))
            .Single(a => a.Preference == "ScanHealthDays");
        Assert.Equal(2, MaintenanceCommands.Execute([..selected.Arguments, "91"], false, _ => throw new InvalidOperationException()).Code);
        var preview = MaintenanceCommands.Execute([..selected.Arguments, "15"], true, _ => throw new InvalidOperationException());
        var settings = Assert.IsType<Settings>(preview.Data);
        Assert.Equal("15", DashboardModel.PreferenceValue(settings, "ScanHealthDays"));
        var dir = Directory.CreateTempSubdirectory("WinSteady-GuiSettings-");
        try
        {
            var store = new SecureStore(dir.FullName);
            store.Put("settings.json", settings);
            var reloaded = store.Read<Settings>("settings.json");
            Assert.Equal(settings, reloaded);
            Assert.False(Calendar.Due(new Stamp { Success = DateTimeOffset.UtcNow.AddDays(-8) }, reloaded.ScanHealthDays,
                DateTimeOffset.UtcNow, TimeZoneInfo.Utc, reloaded));
        }
        finally { File.Delete(Path.Combine(dir.FullName, "settings.json")); dir.Delete(); }
        Assert.Equal(6, MaintenanceCommands.Execute([..selected.Arguments, "15"], false, _ => false).Code);
        Assert.Equal(3, MaintenanceCommands.Execute([..selected.Arguments, "15"], false, _ => true).Code);
    }

    [Theory]
    [InlineData(Outcome.Deferred, 5)]
    [InlineData(Outcome.Interrupted, 10)]
    [InlineData(Outcome.Completed, 0)]
    [InlineData(Outcome.Failed, 7)]
    public void DashboardDisplaysNativeOutcomeWithoutInferringSuccess(Outcome outcome, int code)
    {
        var result = new Result(new(Job.ScanHealth), outcome, Health.Unknown, "backend detail");
        Assert.Equal(code, OperationExit.Code([result]));
        var row = Assert.Single(DashboardModel.Results(new(new[] { result }, code)));
        Assert.Equal(outcome.ToString(), row.Status);
        Assert.Equal("backend detail", row.Detail);
    }

    [Fact]
    public void CompletionNotificationRequiresOptInAndVerifiedResults()
    {
        var success = new Result(new(Job.Sfc), Outcome.Completed, Health.Healthy, "verified");
        var cfg = new Settings { NotifySuccess = true };
        Assert.True(Sessions.ShouldNotifyCompletion(cfg, [success]));
        Assert.False(Sessions.ShouldNotifyCompletion(new(), [success]));
        Assert.False(Sessions.ShouldNotifyCompletion(cfg, [success with { Health = Health.Unknown }]));
        Assert.True(Sessions.ShouldNotifyCompletion(cfg, [success, success with { Status = Outcome.Deferred }]));
        Assert.False(Sessions.ShouldNotifyCompletion(cfg, [success, success with { Status = Outcome.Failed }]));
    }

    // The message window can take focus from a game: warnings never open it, only critical findings.
    [Fact]
    public void OnlyCriticalFindingsOpenAMessage()
    {
        Evidence Check(Health h) => new("Disk", "machine", h, "test", "detail", DateTimeOffset.UtcNow);
        var success = new Result(new(Job.Sfc), Outcome.Completed, Health.Healthy, "verified");
        var cfg = new Settings { NotifySuccess = true };
        Assert.Null(Sessions.NoticeKind(false, [Check(Health.Warning)], new(), []));
        Assert.Null(Sessions.NoticeKind(false, [Check(Health.Warning)], cfg, [success]));
        Assert.Equal("storage-", Sessions.NoticeKind(true, [Check(Health.Warning), Check(Health.Critical)], new(), []));
        // A critical finding that does not risk data (low free space, a USB stick) opens nothing.
        Assert.Null(Sessions.NoticeKind(false, [Check(Health.Critical)], cfg, [success]));
        Assert.Equal("completion-", Sessions.NoticeKind(false, [Check(Health.Healthy)], cfg, [success]));
        Assert.Null(Sessions.NoticeKind(false, [Check(Health.Healthy)], new(), [success]));
    }

    [Theory]
    [InlineData(Health.Unknown, Health.Unknown)]
    [InlineData(Health.Unsupported, Health.Unsupported)]
    [InlineData(Health.Warning, Health.Warning)]
    [InlineData(Health.Critical, Health.Critical)]
    [InlineData(Health.NotApplicable, Health.Healthy)]
    public void IncompleteOrSignificantEvidenceCannotBecomeHealthy(Health additional, Health expected)
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        var healthy = new Evidence("Defender", "local", Health.Healthy, "fixture", "available", now);
        var other = healthy with { Module = "Antivirus", Health = additional };
        Assert.Equal(expected, Presentation.Coverage([healthy, other], now));
        Assert.Equal(Health.Unknown, Presentation.Coverage([healthy with { Observed = now.AddHours(-33) }], now));
    }

    [Theory]
    [InlineData(Health.Critical)]
    [InlineData(Health.Warning)]
    [InlineData(Health.Unsupported)]
    [InlineData(Health.Unknown)]
    public void OverviewPrioritizesAdverseOrMissingEvidence(Health health)
    {
        var now = DateTimeOffset.UtcNow;
        var current = new Evidence("Defender", "local", Health.Healthy, "fixture", "available", now);
        var other = current with { Module = "Antivirus", Health = health };
        Assert.Same(other, Presentation.OverviewReading([current, other], ["Defender", "Antivirus"], now));
        Assert.Null(Presentation.OverviewReading([current, other], ["SMART"], now));
        var stale = current with { Observed = now.AddDays(-2) };
        Assert.Same(current, Presentation.OverviewReading([stale, current], ["Defender"], now));
    }

    [Fact]
    public void FriendlyLabelsAndTechnicalResultsRetainNativeEvidence()
    {
        Assert.Equal("Scan Windows components", Presentation.JobLabel(Job.ScanHealth));
        Assert.Equal("Scan system drive", Presentation.EvidenceLabel("CheckDisk"));
        Assert.Equal("Never", Presentation.FormatSaved("ScanHealthDays", "0"));
        var result = new CommandResult(new { Available = false, assessment = new Decision(Permit.Defer, "Existing native check") }, 5);
        var row = Assert.Single(DashboardModel.Results(result));
        Assert.Equal("Existing native check", row.Detail);
        Assert.Contains("Existing native check", row.Technical);
    }

    [Theory]
    [InlineData(0, 100, true)]
    [InlineData(35, 100, true)]
    [InlineData(105, 100, false)]
    [InlineData(0, 0, false)]
    [InlineData(double.NaN, 100, false)]
    public void CapacityRequiresUsableProviderNumbers(double free, double capacity, bool available)
    {
        var evidence = new Evidence("Free space", "volume", Health.Unknown, "fixture", "legacy", DateTimeOffset.Now);
        Assert.Null(Presentation.Capacity(evidence));
        Assert.Equal(available, Presentation.Capacity(evidence with { Metrics = new() { ["FreeBytes"] = free, ["CapacityBytes"] = capacity } }).HasValue);
    }

    [Fact]
    public void IntegrityHistoryKeepsAnInterruptionSeparateFromEarlierSuccess()
    {
        var previous = new Result(new(Job.ScanHealth), Outcome.Completed, Health.Healthy, "previous") { Started = DateTimeOffset.UtcNow.AddMinutes(-2) };
        var interrupted = new Result(new(Job.Sfc), Outcome.Interrupted, Health.Unknown, "interrupted") { Started = DateTimeOffset.UtcNow };
        var skipped = interrupted with { Started = interrupted.Started.AddMinutes(1), Status = Outcome.Skipped };
        Assert.Equal(interrupted, Presentation.LatestIntegrityRun([previous, skipped, interrupted]));
        Assert.False(interrupted.Success);
    }

    [Fact]
    public void SchedulerDateRequiresAnUnambiguousFutureTime()
    {
        var now = new DateTimeOffset(2026, 12, 15, 8, 0, 0, TimeSpan.Zero);
        Assert.Null(Install.FutureMonitoringTime(new DateTime(1899, 12, 30), TimeZoneInfo.Utc, now));
        Assert.Null(Install.FutureMonitoringTime(now.DateTime, TimeZoneInfo.Utc, now));
        Assert.Equal(now.AddHours(1), Install.FutureMonitoringTime(now.AddHours(1).DateTime, TimeZoneInfo.Utc, now));
    }

    [Fact]
    public void ResolvedListsOnlyProblemsThatAreNoLongerReported()
    {
        Evidence Item(string module, Health health) => new(module, "machine", health, "test", "detail", DateTimeOffset.UtcNow);
        var before = new[] { Item("Sfc", Health.Warning), Item("Defender", Health.Critical), Item("Power", Health.Healthy) };
        var after = new[] { Item("Sfc", Health.Healthy), Item("Defender", Health.Critical), Item("Power", Health.Healthy) };
        Assert.Equal(["Check system files"], Presentation.Resolved(before, after));
        Assert.Empty(Presentation.Resolved(after, after));
    }
}
