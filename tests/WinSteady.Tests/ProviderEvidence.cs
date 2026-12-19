using System.Globalization;
using WinSteady.Core;
using WinSteady.Windows;

namespace WinSteady.Tests;

// These strings are synthetic parser inputs, not evidence from localized Windows images.
public class ProviderEvidence
{
    const string Power = "DISPLAY:\nNone.\nSYSTEM:\nNone.\nAWAYMODE:\nNone.\nEXECUTION:\nNone.\nPERFBOOST:\nNone.\nACTIVELOCKSCREEN:\nNone.";
    const string WinRE = "Windows RE status: Enabled\r\nWindows RE location: \\\\?\\GLOBALROOT\\device\\harddisk0\\partition4\\Recovery\\WindowsRE";
    const string Repaired = "Windows Resource Protection found corrupt files and successfully repaired them.";

    [Theory]
    [InlineData("en-US")]
    [InlineData("pt-BR")]
    [InlineData("de-DE")]
    [InlineData("fr-FR")]
    [InlineData("ja-JP")]
    [InlineData("tr-TR")]
    [InlineData("ar-SA")]
    public void StructuredEvidenceAndKnownTokenParsingAreCultureIndependent(string culture)
    {
        var before = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);
            Assert.True(Recovery.CloudState("préface <WindowsRE><CloudRemediation state='1'/></WindowsRE>"));
            Assert.True(Recovery.WindowsReStatus(new(0, WinRE)));
            Assert.False(Sessions.PowerRequest(new(0, Power)));
            Assert.Equal(BootStatus.Clear, Offline.Parse(new(0, "C: is not dirty."), "C:"));
            Assert.True(IntegrityResults.Sfc(new(Job.Sfc), 0, Repaired).Success);
            Assert.Equal(new TimeOnly(22, 45), SettingsEditor.Change(new(), "Maintenance", "22:45").Maintenance);
            Assert.True(Tasks.Matches(Tasks.Definition(@"C:\Test\WinSteady.Cli.exe", false, new(22, 45)), new(22, 45)));
        }
        finally { CultureInfo.CurrentCulture = before; }
    }

    [Theory]
    [InlineData("Nenhum.", "Status do Windows RE: Habilitado", "C: não está sujo.", "A Proteção de Recursos do Windows não encontrou violações de integridade.")]
    [InlineData("Keine.", "Windows RE-Status: Aktiviert", "C: ist nicht fehlerhaft.", "Der Windows-Ressourcenschutz hat keine Integritätsverletzungen gefunden.")]
    [InlineData("Aucune.", "État de Windows RE : Activé", "C: est intègre.", "Aucune violation d’intégrité.")]
    [InlineData("なし。", "Windows RE の状態: 有効", "C: は正常です。", "整合性違反は検出されませんでした。")]
    public void UnknownNativeMessagesDoNotAuthorizeMaintenance(string none, string status, string disk, string files)
    {
        Assert.False(Sessions.PowerRequest(new(0, Power.Replace("None.", none))));
        Assert.Null(Recovery.WindowsReStatus(new(0, status)));
        Assert.Equal(BootStatus.Unknown, Offline.Parse(new(0, disk), "C:"));
        Assert.Equal(Outcome.Inconclusive, IntegrityResults.Sfc(new(Job.Sfc), 0, files).Status);
    }

    // A driver holding a request all day (an audio stream) does not hold an automatic restart. A program or service does.
    [Fact]
    public void DriverPowerRequestsDoNotHoldRestart()
    {
        string audio = Power.Replace("SYSTEM:\nNone.", "SYSTEM:\n[DRIVER] Realtek High Definition Audio (HDAUDIO\\FUNC_01)\nAn audio stream is currently in use.\n[DRIVER] Legacy Kernel Caller");
        Assert.NotEqual(Power, audio);
        Assert.False(Sessions.PowerRequest(new(0, audio)));
        string video = audio.Replace("DISPLAY:\nNone.", "DISPLAY:\n[PROCESS] \\Device\\HarddiskVolume3\\Program Files\\VideoLAN\\VLC\\vlc.exe\nPlaying video");
        Assert.NotEqual(audio, video);
        Assert.True(Sessions.PowerRequest(new(0, video)));
        Assert.True(Sessions.PowerRequest(new(0, Power.Replace("EXECUTION:\nNone.", "EXECUTION:\n[SERVICE] \\Device\\HarddiskVolume3\\Windows\\System32\\svchost.exe (wuauserv)"))));
        Assert.Null(Sessions.PowerRequest(new(0, Power.Replace("SYSTEM:\nNone.", "SYSTEM:\nSomething\nunexpected"))));
        Assert.Null(Sessions.PowerRequest(new(0, Power.Replace("\nACTIVELOCKSCREEN:\nNone.", ""))));
        Assert.Null(Sessions.PowerRequest(new(0, Power.Replace("SYSTEM:\nNone.\n", "SYSTEM:\n"))));
        Assert.False(Sessions.PowerRequest(new(0, "ディスプレイ：\nなし。\nシステム：\nなし。\nアウェイモード：\nなし。\n実行：\nなし。\nPERFBOOST：\nなし。\nACTIVELOCKSCREEN：\nなし。")));
        // The same list from a Windows in another language.
        Assert.False(Sessions.PowerRequest(new(0, "ÉCRAN :\nAucune.\nSYSTÈME :\nAucune.\nMODE ABSENCE :\nAucune.\nEXÉCUTION :\nAucune.\nPERFBOOST :\nAucune.\nACTIVELOCKSCREEN :\nAucune.")));
    }
    // On a Windows in another language the boot check state comes from the dirty flag and the boot-time list.
    [Fact]
    public void BootCheckStateWithoutEnglishText()
    {
        Assert.Equal(BootStatus.Clear, Offline.FromFacts(false, ["autocheck autochk *"]));
        Assert.Equal(BootStatus.Scheduled, Offline.FromFacts(false, ["autocheck autochk /p \\??\\C:", "autocheck autochk *"]));
        Assert.Equal(BootStatus.Dirty, Offline.FromFacts(true, ["autocheck autochk *"]));
        Assert.Equal(BootStatus.Unknown, Offline.FromFacts(null, ["autocheck autochk *"]));
        Assert.Equal(BootStatus.Unknown, Offline.FromFacts(false, null));
        Assert.Equal(BootStatus.Clear, Offline.FromFacts(false, ["autocheck autochk /q /v *"]));
    }
    [Fact]
    public void PartialAndContradictorySignalsFailClosed()
    {
        Assert.Null(Sessions.PowerRequest(new(0, Power, false)));
        Assert.Null(Sessions.PowerRequest(new(0, Power.Replace("AWAYMODE:", "SYSTEM:"))));
        Assert.Null(Recovery.WindowsReStatus(new(0, WinRE, false)));
        Assert.Null(Recovery.WindowsReStatus(new(0, WinRE + "\nWindows RE status: Disabled")));
        Assert.False(IntegrityResults.Sfc(new(Job.Sfc), -1, Repaired).Success);
        Assert.False(IntegrityResults.Sfc(new(Job.Sfc), 0, Repaired + " Output truncated").Success);
    }

    [Fact]
    public void OnlyKnownNonMutatingQueriesAreBounded()
    {
        Assert.True(Native.BoundedQuery(Tool.Chkntfs, ["C:"]));
        Assert.True(Native.BoundedQuery(Tool.Powercfg, ["/requests"]));
        Assert.True(Native.BoundedQuery(Tool.Reagentc, ["/info"]));
        Assert.False(Native.BoundedQuery(Tool.Chkntfs, ["/c", "C:"]));
        Assert.False(Native.BoundedQuery(Tool.Powercfg, ["/hibernate", "/type", "full"]));
        Assert.False(Native.BoundedQuery(Tool.Fsutil, ["behavior", "set", "DisableDeleteNotify", "1"]));
        foreach (Tool tool in Enum.GetValues<Tool>()) Assert.False(Native.BoundedQuery(tool, ["unexpected"]));
    }

    [Fact]
    public void InertWaitHandlesModelTimeoutAndLostProcess()
    {
        List<int> waits = [];
        int stops = 0;
        Assert.Throws<TimeoutException>(() => Native.WaitForQuery(ms => { waits.Add(ms); return waits.Count == 2; }, () => stops++));
        Assert.Equal([30000, 5000], waits);
        Assert.Equal(1, stops);
        Native.WaitForQuery(_ => true, () => throw new InvalidOperationException());
        Assert.False(PseudoConsole.ProcessExited(258));
        Assert.True(PseudoConsole.ProcessExited(0));
        Assert.Throws<UnverifiedProcessException>(() => PseudoConsole.ProcessExited(-1));
    }

    [Fact]
    public void ConflictingSfcSummariesCannotConfirmRepair()
    {
        const string clean = "Windows Resource Protection did not find any integrity violations.";
        Assert.False(IntegrityResults.Sfc(new(Job.Sfc), 0, Repaired + "\r\n" + clean).Success);
    }

    [Theory]
    [InlineData(0, 1, 1, true)]
    [InlineData(0, 0, 0, true)]
    [InlineData(1, 1, 1, false)]
    [InlineData(0, 1, 0, false)]
    public void PartialCleanupCannotGrantUserSweep(int cacheExit, long candidates, long removed, bool expected)
    {
        var files = new CleanupSummary(Category.WindowsTemp, candidates, 100, removed, 0, 3, "fixture");
        var result = Cleanup.Summarize(new(Job.Cleanup), cacheExit, files);
        Assert.Equal(expected, result.Success);
        if (!expected)
        {
            Assert.DoesNotContain("Nothing old to remove", result.Detail);
            Assert.NotEqual(Outcome.Completed, result.Status);
            // Files in use are skipped quietly. A failed cache command is the only warning.
            Assert.Equal(cacheExit != 0 ? Health.Warning : Health.NotApplicable, result.Health);
        }
    }

    [Fact]
    public void FolderThatCannotBeCheckedDoesNotFailCleanup()
    {
        var temp = new CleanupSummary(Category.WindowsTemp, 0, 0, 0, 0, 0, "", Checked: false);
        var logs = new CleanupSummary(Category.Logs, 2, 100, 2, 100, 0, "fixture");
        var result = Cleanup.Summarize(new(Job.Cleanup), 0, temp, logs);
        Assert.Equal(Outcome.Inconclusive, result.Status);
        Assert.Equal(Health.NotApplicable, result.Health);
        Assert.False(result.Success);
        Assert.StartsWith("Removed 2 old files.", result.Detail);
        Assert.Contains("Some folders could not be checked", result.Detail);
    }

    [Fact]
    public void HeartbeatDoesNotCountAsNewProgress()
    {
        var now = DateTimeOffset.UtcNow;
        var active = new Running.Activity(Job.Sfc, 30, now, now.AddMinutes(-60), now.AddMinutes(-16));
        Assert.True(active.ProgressOverdue(now));
        Assert.False((active with { LastProgress = now }).ProgressOverdue(now));
    }
}
