#if !WINSTEADY_DESIGN_PREVIEW
using System.IO;
using System.Runtime.InteropServices;
using WinSteady.Windows;

namespace WinSteady.App;

// Going back from the administrator window to an ordinary one. The desktop shell runs as the signed-in user without
// elevation, so asking it to start WinSteady gives a normal window. This is the documented way to drop elevation.
internal static class UserMode
{
    [ComImport, Guid("85CB6900-4D95-11CF-960C-0080C7F4EE85"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
    interface IShellWindows
    {
        int Count { get; }
        [return: MarshalAs(UnmanagedType.IDispatch)] object Item(object index);
        [return: MarshalAs(UnmanagedType.IUnknown)] object _NewEnum();
        int Register([MarshalAs(UnmanagedType.IDispatch)] object window, int hwnd, int swClass);
        int RegisterPending(int thread, ref object loc, ref object locRoot, int swClass);
        void Revoke(int cookie);
        void OnNavigate(int cookie, ref object loc);
        void OnActivated(int cookie, bool active);
        [return: MarshalAs(UnmanagedType.IDispatch)]
        object FindWindowSW(ref object loc, ref object locRoot, int swClass, out int hwnd, int options);
    }

    [ComImport, Guid("6D5140C1-7436-11CE-8034-00AA006009FA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IServiceProvider
    {
        [return: MarshalAs(UnmanagedType.IUnknown)] object QueryService(ref Guid service, ref Guid riid);
    }

    // Only the slots before QueryActiveShellView matter here, so the earlier ones are placeholders.
    [ComImport, Guid("000214E2-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellBrowser
    {
        void GetWindow(); void ContextSensitiveHelp(); void InsertMenusSB(); void SetMenuSB(); void RemoveMenusSB(); void SetStatusTextSB();
        void EnableModelessSB(); void TranslateAcceleratorSB(); void BrowseObject(); void GetViewStateStream(); void GetControlWindow();
        void SendControlMsg();
        IShellView QueryActiveShellView();
    }

    [ComImport, Guid("000214E3-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellView
    {
        void GetWindow(); void ContextSensitiveHelp(); void TranslateAccelerator(); void EnableModeless(); void UIActivate(); void Refresh();
        void CreateViewWindow(); void DestroyViewWindow(); void GetCurrentInfo(); void AddPropertySheetPages(); void SaveViewState(); void SelectItem();
        [return: MarshalAs(UnmanagedType.IDispatch)] object GetItemObject(uint item, ref Guid riid);
    }

    const int Desktop = 8; // SWC_DESKTOP
    const int NeedDispatch = 1; // SWFO_NEEDDISPATCH

    // Starts WinSteady as the desktop user. Throws when the shell cannot do it.
    internal static void Start()
    {
        string path = Environment.ProcessPath ?? throw new InvalidOperationException();
        Install.Trusted(path);
        DesktopShell().ShellExecute(path, "--user-mode", Path.GetDirectoryName(path)!, "open", 1);
    }

    // Opens a page of the project in the desktop user's own browser, never an elevated one. Throws when the shell cannot do it.
    internal static void Open(string page)
    {
        if (!ProjectPage(page)) throw new InvalidOperationException("The update comes from an unexpected address.");
        DesktopShell().ShellExecute(page, "", "", "open", 1);
    }

    internal static bool ProjectPage(string page)
    {
        const string project = "https://github.com/" + Updater.Repository;
        return Uri.TryCreate(page, UriKind.Absolute, out var uri) && uri.AbsoluteUri == page &&
            (page == project || page.StartsWith(project + "/", StringComparison.Ordinal) || page.StartsWith(project + "#", StringComparison.Ordinal));
    }

    static dynamic DesktopShell()
    {
        var windows = (IShellWindows)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("9BA05972-F6A8-11CF-A442-00A0C90A8F39"), true)!)!;
        object loc = 0, root = null!; // CSIDL_DESKTOP, and an empty root
        var desktop = (IServiceProvider)windows.FindWindowSW(ref loc, ref root, Desktop, out _, NeedDispatch);
        Guid topLevel = new("4C96BE40-915C-11CF-99D3-00AA004AE837"), browserId = typeof(IShellBrowser).GUID;
        var browser = (IShellBrowser)desktop.QueryService(ref topLevel, ref browserId);
        Guid dispatch = new("00020400-0000-0000-C000-000000000046");
        dynamic view = browser.QueryActiveShellView().GetItemObject(0, ref dispatch); // SVGIO_BACKGROUND
        return view.Application;
    }
}
#endif
