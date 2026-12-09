# How it works

[← Back to the README](../README.md)

## The taskbar replacement

**No administrator rights are needed.** DockHub runs `asInvoker`. Running it elevated is not recommended, because File Explorer cannot drag and drop into an elevated window (UIPI). Explorer is never closed; DockHub runs alongside it.

With *Settings › General › Replace the taskbar* set to **DockHub** (the default):

1. ManagedShell's task service tracks open windows, and its tray service takes over `Shell_TrayWnd` notifications so apps register their tray icons with the dock.
2. Explorer's "taskman" window is handed back, so the **Windows key** keeps opening Start.
3. The Windows taskbar state (`ABM_GETSTATE`) is written to `%AppData%\DockHub\session.json`. The taskbar is then switched to auto-hide and the `Shell_TrayWnd` / `Shell_SecondaryTrayWnd` windows are hidden.
4. A lightweight watcher running every 250 ms hides the Explorer taskbar again if it reappears on its own. It stays out of the way while Start, search or a shell menu is open.
5. An invisible, click-through AppBar reserves the dock's thickness at the screen edge, sized with the DPI of the dock's display. It registers again when Explorer restarts, and if Windows still leaves the dock's band in the work area, DockHub trims the work area itself (and undoes that when it exits).

In **Both** mode, the Windows taskbar is left untouched and the tray is not taken over; the dock sits above the taskbar. Switching modes restarts the app.

<p align="center">
  <img src="images/settings-general.jpg" alt="DockHub settings General page with the replace taskbar switch, autostart options and the restore taskbar button" width="88%">
</p>

### The Windows taskbar always comes back

The taskbar is restored automatically when:

- the mode is switched to **Both**,
- DockHub exits normally (dock menu, tray menu, `--exit`),
- the Windows session ends (`SessionEnding`),
- an unhandled error occurs (`UnhandledException` / `ProcessExit`),
- DockHub is uninstalled.

If DockHub is killed (Task Manager, power loss), the taskbar stays in auto-hide mode and still appears when the pointer reaches the bottom edge. On the next launch, or with `--restore-taskbar`, `session.json` is read and the original state is restored. A `TaskbarCreated` broadcast makes apps register their tray icons with Explorer again.

**In an emergency**, use any of these:

```powershell
DockHub.exe --restore-taskbar
```

- *Settings › General › Restore the Windows taskbar*
- Tray menu › *Restore taskbar*
- Last resort: restart `explorer.exe` and turn off *Settings › Personalization › Taskbar › Automatically hide the taskbar* in Windows.

### When DockHub crashes

- **Windows starts it again.** DockHub asks Windows Error Reporting to restart it after a crash or a hang. Windows only does this for a process that has run for at least a minute, and never after an update or a restart of the PC.
- **No endless loop.** If Windows has to restart DockHub a third time within 10 minutes, DockHub stops instead, gives the taskbar back and turns the automatic restart off (a notification says so). Starting DockHub yourself still works; turn the restart back on in *Settings › Backup and troubleshooting*. Ending DockHub in Task Manager does not count as a crash here.
- **You hear about it.** When the previous session did not end cleanly (a crash, or ending it in Task Manager), the next start shows a notification with *Report a problem* and *Open log*. A PC that restarted in the meantime (shutdown, power loss) is not reported.
- **The report says where, nothing personal.** DockHub reads what Windows recorded in the Application event log: the faulting module, exception code and offset, the .NET exception type and the first stack frames. Exception messages, file paths and window titles are left out. *Report a problem* adds this to the bug report, and *Settings › About › Last crash* shows it.

> [!IMPORTANT]
> Windows 11's network, volume and battery icons live inside Explorer, so the dock shows its own equivalents. Clicking them opens quick settings, like Win+A, and the clock opens the notification center. Do not run other taskbar replacements (StartAllBack, ExplorerPatcher, RetroBar and similar) at the same time.

## Performance

- **Timers.** Clock-based widgets share a single timer aligned to seconds or minutes. It ticks once a minute when no widget needs seconds and stops when nothing is subscribed. No timer runs more often than once per second, except the taskbar watcher (event driven, with a 2-second safety check that runs every 250 ms for 5 seconds after Explorer shows its taskbar) and the Start menu visibility poll (200 ms). The media notch and the volume indicator animate once per frame only while they move, and read audio levels about 30 times a second only while their level bars or mixer are on screen and something plays.
- **Only what's on the dock.** Services start the first time something uses them: without a Device batteries widget nothing scans for devices, without a Brightness widget nothing asks the monitors.
- **Monitoring.** System monitoring uses `GetSystemTimes` and `GlobalMemoryStatusEx`; disk usage is sampled once a minute. Network measurement runs only while a network widget is on the dock.
- **Event driven.** The window list and full screen detection update through ManagedShell's shell hooks. Media updates through SMTC events, and the progress bar ticks once per second only while playing.
- **Weather.** Widgets that share a location share one request and cache. Data refreshes every 30 minutes and retries after 3 minutes on failure.
- **Scrolling.** The scroll animation runs only while scrolling.
- **Start-up.** The dock is drawn first; the first weather, device battery and AI usage requests follow 2 to 8 seconds later instead of all at once. `log.txt` and *Settings › About › Copy diagnostics* show the time from launch to the first dock frame.
- **Measuring.** `tools/measure-idle.ps1` records DockHub's CPU, memory and garbage collector counters while the computer is idle (it needs [dotnet-counters](https://learn.microsoft.com/dotnet/core/diagnostics/dotnet-counters)) and compares them with the targets: under 0.1% CPU and under 10% memory growth.

## Known limitations

- **Window effects.** The blurred glass effect uses `SetWindowCompositionAttribute`, so it works even when the window is inactive. Corner rounding comes from DWM (about 8 px); corners stay square on Windows 10.
- **Shell integration.** Windows 11's XAML tray items (network, volume and battery quick settings, language bar) belong to Explorer, so the dock shows its own network, volume and battery icons and opens Windows' quick settings panel from them (on Windows 11 by sending Win+A, since newer versions changed the shell's internal interface). The per-app taskbar progress indicator may not appear for some apps, because the Windows key stays with Explorer.
- **Multiple monitors.** The tray icons live on the main dock. With *Show on all displays* the other displays get a dock with apps, and any widget can be moved to one of them; each widget sits on one dock only, and a widget whose display is disconnected waits on the main dock until it is back. The Windows taskbar is hidden on every display.
- **Language.** The interface is available in English, Turkish, German and Spanish (*Settings › General › Language*; System follows your Windows display language). Dates and numbers follow your Windows locale. Text that has no translation yet appears in English. Translations live in `src/CustomDock/Resources/Strings_<code>.json`, with the English text as the key; a test checks that every language has the same keys and placeholders.
- **Media notch and indicator (1.1 beta).** Windows does not let apps read other notifications, so the notch shows music and device notices only. Brightness changes are only reported by laptop screens. Hiding the Windows volume indicator may not work on newer Windows 11 versions.
