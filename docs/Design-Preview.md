# WinSteady Design Preview Mode

Run the launch script from the source checkout in an ordinary PowerShell window on Windows. The script uses the .NET 10 SDK pinned in `global.json`. It can use the copy under `.build/sdk` or the SDK available through `PATH`. The launch uses the .NET Desktop Runtime included with the SDK.

```powershell
.\scripts\design-preview.ps1
```

The script builds the local WPF executable and opens it. Use `-BuildOnly` to build and print the executable path. The default executable is `.build/design-preview/bin/WinSteady.App/debug/WinSteady.DesignPreview.exe`. Close the dashboard before rebuilding so the build can replace its files. The ordinary WinSteady dashboard and the design dashboard use separate GUI slots per Windows account and interactive session.

The window title says **Design Preview Mode**. A selector at the bottom of the left rail, above Settings, changes the scenario to Healthy, Warning, Critical, Unknown, Blocked, Failed or Interrupted. **Check now** refreshes simulated evidence. To inspect an interrupted scan, choose **Interrupted**, open **Maintenance** and use **Run** on the system file check. Check the result and History. **Maintenance** also holds the simulated scheduled restart. [Production feature map](GUI-Features.md)

Use **Maintenance** and **Settings** to exercise hour and minute selectors, frequency dropdowns, numeric constraints and switches. Typed fields save when you leave them and refresh from the simulated configuration. Hover over a label or control for focused guidance. Technical observations and older history expand in place.

Open **Maintenance** to see the simulated task status and next scheduler run. Try the Interrupted scenario, run the simulated component scan, and open Overview to see how prior health observations are labeled. Windows Settings links in Design Preview show a local preview message instead of opening host settings.

Open **Maintenance** to edit frequencies and the monitoring time. On **Health**, toggle Create before system changes in the Recovery group. The switch should update immediately without a dialog and retain the new value throughout the preview session. Use **Power** for the hibernation timeouts and the two switches, **Storage** for drives and cleanup, and **Settings** for theme, the tray and startup switches and drive monitoring. Task registration and machine actions always remain separate from preferences.

Check the app in a normal window before maximizing. At 125% display scaling, try about 680 × 555 pixels for the compact labeled rail and 1080 × 735 pixels for labeled navigation. Check that you can reach **Check now** and the first Run buttons on Maintenance in those layouts. Use **Settings → App theme** to inspect System, Light and Dark. The compact navigation retains tooltips and accessibility names. [Windowed validation](Validation.md#windowed-presentation-refinement)

The approved sidebar mark keeps its teal and white in every theme. The title bar, dialogs, executable, Start menu shortcut and installer use `src/WinSteady.App/Assets/WinSteady.ico` with the same artwork and color arrangement.

The preview lists three simulated drives, an SSD with two partitions and a hard drive, to show grouping by disk. The Welcome guide appears at startup only when `WINSTEADY_PREVIEW_WELCOME=1` is set, so automation is not blocked. The tray icon works in the preview, but the startup entry is never written. Settings, theme, operation history and simulated system changes live in memory and reset on exit. The export dialog demonstrates file selection and reports a simulated export. It writes no report. The design executable has no Windows maintenance provider or elevation implementation. It rejects an elevated launch. Release, runtime-specific and VM-bound builds reject the design property, and the design project cannot produce a publish or pack payload.

Run the hosting and isolation tests with the build artifact present using the companion script.

```powershell
.\scripts\test-design-preview.ps1
```

The installed dashboard uses a different backend. The foot of the navigation rail shows **User mode** or **Administrator mode**. In user mode, every setting and action stays visible but dimmed, and selecting **User mode** requests elevation for the same Windows account. Selecting **Administrator mode** asks the desktop shell to open an ordinary window and closes the elevated one. The original window stays available if the user dismisses UAC or if the elevated window fails its handoff. The handoff carries the selected page and focused action, Maintenance section, theme, normal window bounds and maximized state. Any operation still requires its own review and confirmation. Interactive consent and cross-account refusal need an installed WinSteady-Test session. [Validation scope](Validation.md#fluent-dashboard-redesign)

### Windowed regression, 2026-12-15
At 120 DPI, checked Maintenance at 680 × 555, a Light warning at 800 × 600, Dark settings, integrity and Overview at 1280 × 800, and Power and Storage at 1450 × 960. Confirmed navigation from Configure and simulated a change to Every 14 days with confirmation and editor readback. Captures are under .build/gui-detail. Additional DPI levels and high contrast still need review for this revision.

### Six-destination regression before direct saving
At 120 DPI in Dark mode, inspected Recovery and Power at 680 × 555 and Recovery, Overview and Maintenance at 1280 × 800 or 1280 × 870. UI Automation Toggle on RestorePoints opened the simulation confirmation. Cancel kept Off, Save change returned On, and the control remained On after leaving and returning to Recovery. The preview retains that simulated setting only until exit. Other DPI levels, high contrast and production changes were outside this pass.

### Direct preference saving
Changed monitoring to 12:35, selected Every 14 days and enabled Create before system changes without a separate confirmation in Design Preview. Opening the simulated restore point action still required approval and was cancelled. No Windows task was changed.

### Maintenance-first smoke check
At 120 DPI, inspected Dark at 680 × 555 and 1280 × 920 and Light at 1080 × 735. Set simulated SFC daily, left component checks weekly and selected a 30-day online disk interval. Confirmed the plan reflected all three selections, closed it and checked the daily selection survived navigation. Cancelling the simulated task change preserved On. This tests UI behavior only.
