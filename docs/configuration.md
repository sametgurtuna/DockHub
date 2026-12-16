# Configuration

[← Back to the README](../README.md)

## Command line

| Command | Description |
|---|---|
| `DockHub.exe` | Starts the dock. If it is already running, brings the settings window to the front. |
| `DockHub.exe --exit` | Closes the running instance cleanly (the taskbar comes back). |
| `DockHub.exe --pin "<file>"` | Pins an app to the dock (used by the File Explorer command). Starts the dock if needed. |
| `DockHub.exe --install-widget "<file>"` | Asks to install a `.dockwidget` package (used when you open one in File Explorer). Starts the dock if needed. |
| `DockHub.exe --restore-taskbar` | **Emergency:** restores the Windows taskbar under any circumstances. |
| `DockHub.exe --startup` | Used by the autostart entry. |
| `DockHub.exe --restarted-after-crash` | Used by Windows when it restarts DockHub after a crash. |
| `DockHub.exe --measure-startup "<file>"` | Measures the startup (to the first dock frame), the processor use in the ten seconds after it and the memory, writes them to the file as JSON and quits. CI runs it on a fresh profile; use it with `DOCKHUB_HOME` so your own settings stay out of it. |
| `DockHub.exe --crash-test` | Only with `"debugLogging": true`: crashes on purpose 65 seconds after starting, to try out the restart and the crash notice. |

The `DOCKHUB_HOME` environment variable changes the settings and data folder, which is useful for portable use or testing, for example `set DOCKHUB_HOME=D:\DockTest`.

## Configuration and data

| File | Contents |
|---|---|
| `%AppData%\DockHub\config.json` | All settings and dock items (order, layout, per-item settings) |
| `%AppData%\DockHub\data\notes-<item>.json` | Text of each sticky note |
| `%AppData%\DockHub\data\reminders.json` | Pending reminders |
| `%AppData%\DockHub\data\hydration.json` | Daily water counter |
| `%AppData%\DockHub\data\weather-cache.json` | Latest weather per location, for an instant first paint |
| `%AppData%\DockHub\data\trash\` | Data of removed widgets (for example sticky notes), kept for 7 days |
| `%AppData%\DockHub\session.json` | Taskbar restore information, whether the last session ended cleanly, recent crashes and the last crash report |
| `%AppData%\DockHub\pin-requests.txt`, `widget-requests.txt` | Pending pin and widget install requests from File Explorer (temporary) |
| `%AppData%\DockHub\log.txt` | Log file (rotates at 512 KB) |
| `%AppData%\DockHub\backups\` | A copy of `config.json` from each of the last 7 days, plus the state saved before an import |
| `%AppData%\DockHub\widgets\` | Installed web widgets, one folder each |
| `%AppData%\DockHub\data\todo-<item>.json` | Tasks of a local To do widget |
| `%AppData%\DockHub\data\assistant-chat.json` | The assistant's chat history (*since 1.6*); the trash button in its panel deletes it |
| `%AppData%\DockHub\data\assistant-summary.json` | When the daily summary last came, so it comes once a day |
| `%AppData%\DockHub\data\iconpacks\` | Icon packs imported from `.dockicons` files, one folder each (*since 1.6*) |
| `%AppData%\DockHub\data\assistant-cli\` | The empty folder the assistant's command lines (Claude Code, Codex, Gemini CLI, Antigravity) run in (*since 1.6.1*), so no project's settings are picked up |
| Windows Credential Manager, `DockHub/<name>` | The assistant's API keys and the GitHub and Home Assistant tokens (*since 1.6*). Never in `config.json`, a backup or the sync folder. The Mac keeps them in the Keychain. |
| `%AppData%\DockHub\battery-devices.json` | Optional: extra devices for the Device batteries widget ([format](battery-devices.md#adding-a-device)) |

- Files are written to a temporary file first and then moved into place, so an interrupted write never corrupts them.
- A corrupt `config.json` is backed up as `config.json.corrupt-<date>` and DockHub loads the newest daily backup (and tells you); only without one does it start with defaults.
- *Settings › Backup and troubleshooting* exports everything (dock, widgets, notes, reminders) to a `.zip` and imports it again.
- **Sync between PCs:** in *Settings › Backup and troubleshooting*, choose a folder that syncs itself between your PCs (OneDrive, Dropbox, a network share). DockHub writes `DockHub-sync.json` there two seconds after you change something and takes the file when another PC wrote a newer one; the last change wins, and taking another PC's settings is one step that *Undo* reverts. Shared: the look, dock items and widget settings, profiles, automations, presets and shortcuts. Kept on each PC: the display the dock is on and display sizes, the tray, starting with Windows, how the taskbar is replaced, the language, and which display each widget is on. Saved tokens (such as Todoist's, stored encrypted) are never written to the folder. Notes, reminders and other widget data aren't synced. It is off by default, and nothing is written anywhere while it is off.
- Removing items, deleting folders and applying a layout preset can be undone for a few seconds from the toast next to the dock, from the dock's right-click menu, or with Ctrl+Z in Settings.
- Settings from the project's previous name (`%AppData%\CustomDock`, `CUSTOMDOCK_HOME`) are migrated automatically on first launch.
- Version 1 `config.json` files are upgraded to version 2 automatically.

<details>
<summary>Example <code>config.json</code> (shortened)</summary>

```json
{
  "version": 2,
  "taskbarMode": "Replace",
  "hideOnFullscreen": true,
  "startWithWindows": true,
  "showStartButton": true,
  "showSearchButton": true,
  "showRunningApps": true,
  "showTray": true,
  "pinnedTrayIcons": ["c:\\program files\\spotify\\spotify.exe"],
  "edge": "Bottom",
  "autoHide": false,
  "theme": "Dark",
  "backdrop": "Blur",
  "tintOpacity": 0.35,
  "size": "Small",
  "layout": "Floating",
  "widthMode": "Full",
  "alignment": "Center",
  "edgeMargin": 6,
  "items": [
    { "id": "e0e4424de2", "kind": "App", "path": "C:\\WINDOWS\\explorer.exe" },
    { "id": "d09f6ec024", "kind": "Separator" },
    { "id": "521927ad3f", "kind": "Widget", "widget": "clock", "variant": "analog",
      "settings": { "use24Hour": true, "showSeconds": false, "dateFormat": "Short" } },
    { "id": "2f50f40ec4", "kind": "Widget", "widget": "weather", "variant": "hourly",
      "settings": { "locationMode": "City", "cityName": "Istanbul", "latitude": 41.0138, "longitude": 28.9497 } }
  ]
}
```

An app item's `path` can be an `.exe`, an `.lnk` shortcut, any file, or a Store or PWA app in the form `shell:AppsFolder\<AUMID>` (*Settings › Dock items › Add app* lists these).

</details>

## Permissions and privacy

- **File Explorer command.** *Pin to DockHub* is registered under `HKCU\Software\Classes\exefile\shell` and `lnkfile\shell`. No admin rights are needed, turning the setting off removes the keys, and the path is updated if the app moves.
- **Autostart.** `HKCU\Software\Microsoft\Windows\CurrentVersion\Run\DockHub`, toggled from *Settings › General*.
- **Location** (weather set to *Automatic*). Both location services and *Let desktop apps access your location* must be on in *Windows Settings › Privacy & security › Location*. Otherwise the widget asks for a city.
- **Notifications.** No extra permission. The app registers its AUMID under HKCU on first use. With *Do not disturb* on, notifications collect in the notification center; if a toast cannot be shown, a tray balloon is used instead.
- **Media (SMTC).** No permission or account. The player only needs to support Windows media controls.
- **Media notch and device notices.** The song, cover and audio levels come from Windows on your PC, and device notices from Windows' device lists; nothing is sent anywhere.
- **Microphone indicator.** DockHub reads which apps use the microphone from the same Windows privacy records as the Windows microphone icon; it never opens the microphone itself.
- **Icon cache.** The icons of pinned apps are saved in `%LocalAppData%\DockHub\cache\icons` (in `cache` under a custom `DOCKHUB_HOME`), so the dock shows them right away after sign-in. It holds only pictures, can be deleted at any time and is not part of backups.
- **Real refraction (Liquid Glass).** With *Settings › Appearance › Liquid Glass › Real refraction* on, the dock reads the part of the screen right behind it about 30 times a second, bends it at the edges like a glass lens and draws it as the dock's background. The pictures stay in memory on your PC and are never saved or sent anywhere. The dock asks Windows to leave it out of screen captures, so it never reads itself; where Windows refuses that, refraction stays off. It pauses on battery power and is off by default.
- **Stage manager.** Only minimizes and restores windows of the apps on your taskbar (on the display and virtual desktop you are using), and shows live previews of them through the same Windows thumbnails as the taskbar. Turning it off, or quitting DockHub, restores every window it minimized. Off by default.
- **Control center.** Uses the same Windows APIs as the widgets (radios, audio, brightness, power mode, media controls). Windows lets no app switch *Do not disturb*, so its tile shows the state and opens the notification center.
- **Performance figures.** DockHub reads its own processor time and memory every 30 seconds and keeps the last 20 minutes in memory; a summary goes to `log.txt` every half hour. They are shown under *Settings › About* and never leave your PC.
- **Automatic theme and rain heads-up.** Both use the forecast the weather widget already gets (sunrise, sunset and the 15-minute rain forecast); they make no requests of their own.
- **Notification count.** Read from the Windows notification database of your account (read-only), only while the option is on.
- **Wi-Fi and Bluetooth widget.** Uses the Windows radio API; if Windows doesn't allow it, the buttons open the matching Settings page instead.
- **Network.** DockHub itself only contacts `api.open-meteo.com` (weather), `geocoding-api.open-meteo.com` (city search), `api.frankfurter.dev` and, for crypto symbols, `api.coingecko.com` (only with the Exchange rates widget, or when you convert a currency in the quick launcher), `stooq.com` (only with the Stocks widget), the server the Ping widget pings (1.1.1.1 unless you choose another), the calendar links you enter (Calendar and Meetings widgets), `api.ipify.org` when you open the panel of the Wi-Fi and IP widget (to show your public address), `speed.cloudflare.com` when you start a test in the Internet speed widget, and, only with the widgets that need them: `air-quality-api.open-meteo.com` (Air quality), `api.coingecko.com` (Crypto), `date.nager.at` (Holidays), `site.api.espn.com` and `api.jolpi.ca` (Scores) and the news sites you choose (News; with no sites, the suggested ones), and, every hour unless you turn it off, `api.github.com` to look for a newer release. With the assistant on (*Settings › Assistant*, off by default), your questions and what the tools need go only to the provider you choose: `api.anthropic.com`, `api.openai.com`, or a server on your own PC (Ollama, LM Studio); with Claude Code, Codex, Gemini CLI or Antigravity CLI (*since 1.6.1*) DockHub starts that program on your PC and it talks to its own service with your login; the daily summary sends your calendar, tasks and reminders for the day the same way, and nothing at all with a local model. The *GitHub* widget talks to `api.github.com` with your token, and the *Home Assistant* widget only to the address you give it. The *AI usage* widget, if you add it, runs your locally installed Claude CLI (`claude -p /usage`) at the interval you choose, and that CLI talks to Anthropic with your own login; for Codex and Gemini CLI it only reads the logs those tools keep in your user folder (`~/.codex/sessions`, `~/.gemini/tmp`). The *To do* widget talks to `api.todoist.com` only when you set it to Todoist, installing a web widget from a link downloads it from that link, and while *Settings › Widget gallery* is open DockHub fetches the community widget list from `raw.githubusercontent.com` (at most once a day). Web widgets reach only the hosts they declare, or a server address you enter in their settings. There is no telemetry.
