using System.Security.Principal;

namespace WinSteady.App;

// Local kernel namespace scopes the mutexes to the interactive Windows session.
internal sealed class GuiLease : IDisposable
{
    readonly Mutex owner;
    readonly Mutex startup;
    bool owns;
    bool reserves;

    internal GuiLease(string name)
    {
        startup = new Mutex(false, name + ".Startup");
        try { owner = new Mutex(false, name + ".Active"); }
        catch { startup.Dispose(); throw; }
    }

    internal static GuiLease ForCurrentUser()
    {
        using var id = WindowsIdentity.GetCurrent();
        // The Design Preview runs beside an installed copy, so it keeps its own single-window lease.
#if WINSTEADY_DESIGN_PREVIEW
        return new(@"Local\WinSteady.DesignPreview.Gui." + (id.User?.Value ?? throw new UnauthorizedAccessException()));
#else
        return new(@"Local\WinSteady.Gui." + (id.User?.Value ?? throw new UnauthorizedAccessException()));
#endif
    }

    static bool TryTake(Mutex mutex)
    {
        try { return mutex.WaitOne(0); }
        catch (AbandonedMutexException) { return true; }
    }

    internal bool TryEnter()
    {
        if (!Reserve()) return false;
        try { return TryOwn(); }
        finally { ReleaseReservation(); }
    }

    internal bool Reserve() => reserves || (reserves = TryTake(startup));
    internal bool TryOwn() => owns || (owns = TryTake(owner));

    internal void ReleaseOwnership()
    {
        if (!owns) return;
        owner.ReleaseMutex();
        owns = false;
    }

    internal void ReleaseReservation()
    {
        if (!reserves) return;
        startup.ReleaseMutex();
        reserves = false;
    }

    public void Dispose()
    {
        ReleaseOwnership();
        ReleaseReservation();
        owner.Dispose();
        startup.Dispose();
    }
}
