using System.IO.Pipes;
using System.Reflection;
using System.Runtime.Loader;
using System.Text;
using WinSteady.App;
using WinSteady.Core;

namespace WinSteady.Tests;

public class GuiHosting
{
    [Fact]
    public async Task OnlyOneOwnerCanEnterAndReservationCoversTransfer()
    {
        string name = @"Local\WinSteady.Test." + Guid.NewGuid().ToString("N");
        // All operations on each owned mutex stay on the same thread.
        await Task.Run(() =>
        {
            using var old = new GuiLease(name);
            Assert.True(old.TryEnter());
            Assert.False(Compete());
            Assert.True(old.Reserve());
            old.ReleaseOwnership();
            Assert.False(Compete());
            old.ReleaseReservation();
            Assert.True(Compete());
        });
        bool Compete()
        {
            bool entered = false;
            var other = new Thread(() =>
            {
                using var second = new GuiLease(name);
                entered = second.TryEnter();
            });
            other.Start();
            other.Join();
            return entered;
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task ElevationRequiresReadyBeforeReleaseAndShownBeforeCommit(bool ready, bool shown)
    {
        string name = "WinSteady.Test." + Guid.NewGuid().ToString("N");
        using var server = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        using var client = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var accept = server.WaitForConnectionAsync(deadline.Token);
        await client.ConnectAsync(deadline.Token);
        await accept;
        GuiHandoff.VerifyPeer(server, true, Environment.ProcessId);
        GuiHandoff.VerifyPeer(client, false, Environment.ProcessId);
        Assert.Throws<UnauthorizedAccessException>(() => GuiHandoff.VerifyPeer(server, true, -1));
        bool relinquished = false;
        bool hidden = false;
        var transfer = GuiHandoff.TransferWindow(server, () => relinquished = true, () => hidden = true, deadline.Token);
        if (ready)
        {
            await client.WriteAsync(new byte[] { GuiHandoff.Ready }, deadline.Token);
            await GuiHandoff.Expect(client, GuiHandoff.Transfer, deadline.Token);
        }
        if (shown)
        {
            await client.WriteAsync(new byte[] { GuiHandoff.Shown }, deadline.Token);
            await GuiHandoff.Expect(client, GuiHandoff.Finish, deadline.Token);
            await transfer;
        }
        else
        {
            client.Dispose();
            await Assert.ThrowsAnyAsync<IOException>(() => transfer);
        }
        Assert.Equal(ready, relinquished);
        Assert.Equal(shown, hidden);
    }

    [Fact]
    public void HandoffAcceptsOnlySafeNavigationData()
    {
        const string navigation = "{\"Page\":\"Power\",\"Theme\":1,\"Left\":100,\"Top\":200,\"Width\":900,\"Height\":650,\"Maximized\":true,\"ActionIndex\":2}";
        var state = GuiHandoff.Decode(Encoding.UTF8.GetBytes(navigation));
        Assert.Equal(new NavigationState("Power", 1, 100, 200, 900, 650, true, 2), state);
        Assert.Throws<InvalidDataException>(() => GuiHandoff.Decode(Encoding.UTF8.GetBytes(navigation.Replace("Power", "Run"))));
        Assert.Throws<InvalidDataException>(() => GuiHandoff.Decode(Encoding.UTF8.GetBytes(navigation.Replace("\"ActionIndex\":2", "\"ActionIndex\":999"))));
        string maintenance = navigation.Replace("Power", "Maintenance").Insert(1, "\"Section\":2,");
        Assert.Equal(2, GuiHandoff.Decode(Encoding.UTF8.GetBytes(maintenance)).Section);
        Assert.Throws<InvalidDataException>(() => GuiHandoff.Decode(Encoding.UTF8.GetBytes(maintenance.Replace("Maintenance", "Power"))));
        Assert.Throws<System.Text.Json.JsonException>(() => GuiHandoff.Decode(Encoding.UTF8.GetBytes(navigation.Insert(1, "\"Command\":\"repair\","))));
        Assert.Null(typeof(MainWindow).Assembly.GetType("WinSteady.App.DesignDashboard"));
    }

    [Fact]
    public void DesignArtifactUsesAllSimulatedOutcomesWithoutWindowsBackend()
    {
        var path = Environment.GetEnvironmentVariable("WINSTEADY_TEST_DESIGN_ASSEMBLY");
        if (string.IsNullOrEmpty(path)) return; // Executed by scripts/test-design-preview.ps1 with the isolated artifact.
        var assembly = AssemblyLoadContext.Default.LoadFromAssemblyPath(path);
        Assert.DoesNotContain(assembly.GetReferencedAssemblies(), reference => reference.Name is "WinSteady.Windows" or "WinSteady.Notifications" or "WinSteady.Cli");
        Assert.Null(assembly.GetType("WinSteady.App.WindowsDashboard"));
        Assert.Null(assembly.GetType("WinSteady.App.GuiHandoff"));
        var backend = assembly.GetType("WinSteady.App.DesignDashboard", throwOnError: true)!;
        var instance = Activator.CreateInstance(backend, nonPublic: true)!;
        var scenario = backend.GetProperty("Scenario")!;
        var execute = backend.GetMethod("Execute")!;
        var last = backend.GetMethod("Last")!;
        foreach (var (name, code) in new[] { ("Healthy", 0), ("Warning", 0), ("Critical", 5), ("Unknown", 12), ("Blocked", 5), ("Failed", 7), ("Interrupted", 10) })
        {
            scenario.SetValue(instance, Enum.Parse(scenario.PropertyType, name));
            var seeded = Assert.IsType<Summary>(last.Invoke(instance, null)).History.Count;
            Assert.Equal(code, Execute(["boot-check"], true));
            var history = Assert.IsType<Summary>(last.Invoke(instance, null)).History;
            Assert.Equal(seeded + 1, history.Count);
            Assert.Single(history, r => r.Action.Job == Job.BootCheck);
        }
        Assert.Equal(6, Execute(["design-restart"], false));
        Assert.Equal(2, Execute(["configure", "ScanHealthDays", "999"], true));
        Assert.Equal(0, Execute(["configure", "ScanHealthDays", "12"], true));
        var snapshot = Assert.IsType<Summary>(last.Invoke(instance, null));
        Assert.Equal(12, snapshot.Preferences!.ScanHealthDays);
        Assert.Contains(snapshot.History, r => r.Action.Job == Job.Sfc && r.Status == Outcome.Interrupted);
        var fresh = Assert.IsType<Summary>(last.Invoke(Activator.CreateInstance(backend, nonPublic: true), null));
        Assert.Equal(new Settings(), fresh.Preferences);
        Assert.Contains(fresh.History, r => r.Action.Job == Job.Sfc && r.Status == Outcome.Repaired);
        Assert.DoesNotContain(fresh.History, r => r.Action.Job == Job.BootCheck || r.Status == Outcome.Interrupted);

        scenario.SetValue(instance, Enum.Parse(scenario.PropertyType, "Healthy"));
        var features = (true, true, true, true, true);
        foreach (var action in DashboardModel.Sections.Keys.SelectMany(page => DashboardModel.Actions(page, true, features)))
        {
            var args = action.Preference == null ? action.Arguments
                : [.. action.Arguments, DashboardModel.PreferenceValue(snapshot.Preferences, action.Preference)];
            if (action.Preference is "WindowStart" or "WindowEnd") args[^1] = "02:00";
            int actual = Execute(args, false, action.Preview);
            Assert.True(actual == (action.Preview ? 0 : 6), $"{action.Label} returned {actual}.");
        }
        Assert.Equal(0, Execute(["schedule", "enable"], true));
        Assert.NotNull(Assert.IsType<Summary>(last.Invoke(instance, null)).Next);
        Assert.Equal(0, Execute(["schedule", "disable"], true));
        Assert.Null(Assert.IsType<Summary>(last.Invoke(instance, null)).Next);
        string reportPath = Path.Combine(Path.GetTempPath(), $"WinSteady-design-{Guid.NewGuid():N}.html");
        backend.GetMethod("Export")!.Invoke(instance, [snapshot, reportPath]);
        Assert.False(File.Exists(reportPath));

        int Execute(string[] args, bool confirm, bool preview = false)
        {
            object result = execute.Invoke(instance, [args, preview, (Func<string, bool>)(_ => confirm), new Progress<string>()])!;
            return (int)result.GetType().GetProperty("Code")!.GetValue(result)!;
        }
    }
}
