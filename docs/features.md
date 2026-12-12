# Features

[← Back to the README](../README.md)

Everything the taskbar replacement and the dock can do on Windows.

## Taskbar replacement

- **Start button** opens the Windows Start menu (`IImmersiveLauncher`); a second click closes it. Right-click opens the Win+X menu.
- **The Windows key** works as usual. Start, search, the notification center and quick settings open in Windows' own panels.
- **Search** and **Task View** buttons, each of which can be toggled. The search button can open Windows Search or DockHub's quick launcher (*Settings › Taskbar › Search button opens*).
- **Quick launcher** (Win+Alt+Space, or the search button): type to find apps, open windows, DockHub and Windows settings pages, dock commands (auto-hide, mute, lock, new virtual desktop, switch profile...), recent files, quick math (`200*15%`, `sqrt(2)`) and a web search. Enter opens the first result, arrow keys move, Esc closes.
  - **Files:** files and folders in your user folder, by name or content, from the Windows Search index (AppData is left out). Enter opens one, Ctrl+Enter shows it in its folder. Turn it off in *Settings › Taskbar › Files in the quick launcher*; nothing is searched while Windows Search is turned off.
  - **Units:** `10 km to mi`, `20 c in f`, `5 GB in MB`, also in Turkish, German and Spanish (`10 km kaç mil`, `10 km in Meilen`, `10 km a millas`). Length, weight, temperature, volume, speed and data sizes; Enter copies the result.
  - **Currencies:** `100 usd to try`, `50 € in $`, `0.5 btc to eur`, at the same rates as the Exchange rates widget (ECB, CoinGecko for coins).
  - **Emoji:** type `:` and a name, `:heart` or `:kalp`, in your language or English; Enter copies the emoji.
- **Virtual desktops.** A number next to Task View shows which desktop you are on; scroll it to switch desktops, right-click to add or close one. *Apps from all desktops* lists windows of every desktop on the dock, and clicking one switches to its desktop.
- **Running apps**
  - Pinned apps are matched with their open windows, and windows of the same app are grouped into one button.
  - Other open apps are listed after a separator.
  - Active, attention-requesting and progress states (for example, download bars) are shown, along with taskbar-style badge counts.
  - Hovering a button shows a live thumbnail preview of its window(s), like the Windows taskbar. Resting the pointer on a thumbnail peeks at that window (Aero Peek), scrolling over the preview cycles through the app's windows, and apps that play media get a play/pause button in the preview.
  - Starting an app bounces its icon until the first window appears.
  - Right-click shows the window list, the app's Jump List (recent files and tasks, when the app provides one), plus *Run as administrator*, *Open file location*, *Pin/Unpin* and *Close all windows*.
  - Clicking brings a window to the front, minimizes it, or cycles through the app's windows. Shift+click or middle-click opens a new window.
  - Pin a running app by dragging it into the dock or with the *Pin to DockHub* command.
  - **One button per window:** set *Settings › Taskbar › Combine app buttons* to *Never*, like Windows' "Combine taskbar buttons: Never". Every window then gets a button of its own with its icon and title (just the icon on a side dock), and an app's windows stay side by side: a pinned app's button becomes its first window's, and its other windows follow right after it. Clicking a window's button brings that window forward or minimizes it, middle-click closes it, and its preview shows that window only. The icons don't grow under the pointer in this mode.
  - **Pin from File Explorer:** right-click an `.exe` or shortcut and choose *Pin to DockHub*. On Windows 11 the command appears under *Show more options* (or Shift+right-click), because the new compact menu only lists commands from packaged apps.
  - **Groups (folders):** drag an app or widget onto another to create a folder. Folders can be renamed, given a custom accent color, and open with a staggered fan animation.
- **System tray.** App icons live in the dock and receive clicks, right-clicks and hover. Hidden icons sit in the overflow menu, and you choose which icons are always visible. Your Windows tray preferences are imported on first launch.
- **Network, volume and battery icons.** DockHub draws its own status icons next to the tray (Windows 11 keeps its real ones inside Explorer). A click opens the same panel as Windows' own icon: quick settings on Windows 11; the network list, the volume slider or the power settings on Windows 10. Scroll the volume icon to change the volume, middle-click to mute, right-click to switch the output device; the battery icon only appears on devices with a battery.
- **Input language.** With more than one keyboard language installed, a short code (TUR, ENG...) sits next to the tray. Click or scroll it to switch, right-click for the list and language settings.
- **Microphone.** A microphone icon appears while an app records (like Windows), or always if you prefer; click it to mute or unmute, and give it a global shortcut. It lists which apps use the microphone.
- **Notifications and Do Not Disturb.** The clock shows how many notifications wait in the notification center, and a moon while Do Not Disturb or Focus is on.
- **Win+1…9 and Win+0** open, switch to or minimize the dock's first ten apps. Add Shift for a new window, Ctrl+Shift to run as administrator, Alt for the jump list. Hold Win to see the numbers on the dock. With one button per window, the numbers follow the buttons, so each window has its own number.

  <img src="images/tray-overflow.jpg" alt="Tray overflow flyout above the dock showing hidden tray icons" width="46%">
- **Clock.** Clicking it opens the notification center. Its context menu offers quick settings, date and time settings, and seconds and date options. A thin strip at the far end shows the desktop.
- **Reserved screen space.** Like the Windows taskbar, the dock keeps its band of the screen to itself: maximized windows stop at the dock instead of sliding under it, at any display scaling and on every display that has a dock.

## Media notch

A small pill at the top center of the main display (or the display you choose in *Notch display*) shows what is playing, from any player that reports to Windows' media controls (Spotify, browsers, Media Player, VLC and others). Turn it on in *Settings › Appearance › Media notch*; it is off by default.

- **Point at it** to see the song, the artist and the app; a title that does not fit slowly scrolls. **Click it** for the cover, a progress bar (click or drag to seek), previous / play / next, shuffle and repeat, and a volume row for the playing app.
- The **wheel** changes the volume of the playing app (or the system volume for players without an audio session of their own), and a **middle click** plays or pauses. With several players open, a chip in the open notch picks the one to follow.
- **Level bars** follow the sound of the playing app; *Simple level bars* goes back to a plain animation. **Colors** come from the album cover (or black, or the theme) and fade between songs.
- **Sizes:** small, medium and large. **Only on the desktop** shows the music only while no app window is in front.
- **Device notices:** plugging in or connecting a device shows for a moment: a phone, a USB stick, Bluetooth headphones, a mouse on its charging cable, a new audio output or the laptop charger, with the battery level of gear DockHub can read. They can be turned off.
- **Timers, alarms and reminders:** a running focus timer, countdown or stopwatch stays in the notch with its time; point at it for the time left, when it ends and a progress bar. Alarms show with *Dismiss* and reminders with *Snooze 10 minutes* and *Done*. *Timers and alarms in the notch* turns this off.
- **Activities from apps** *(1.3 beta)*: scripts (`DockHub.exe activity start --title "Build" --progress 40`), apps through a local HTTP API on this PC, and web widgets with the permission can show their own progress, countdown or alert in the notch. See [notch-api.md](notch-api.md). *Activities from apps and scripts* turns this off.
- **Battery:** the laptop battery falling to 20% and 10%, battery saver turning on or off, and the expected battery time when the charger comes out.
- It moves with springs at the display's refresh rate, turns around smoothly when you change your mind halfway, and hides when nothing plays, 30 seconds after pausing, and in full screen apps.

## Volume and brightness indicator

A tall pill in the notch's style slides out of the right edge of the screen, vertically centered, when the volume, the brightness or the microphone's mute state changes. Turn it on in *Settings › Appearance › Volume and brightness indicator*.

- Scroll or drag on it to adjust. It stays 2.5 seconds, and as long as the pointer is on it. Pointing at the middle of the right edge shows a thin line, then the indicator.
- **Volume mixer:** the button on the indicator opens a panel to the left with every app that has sound: its icon, name, slider, mute button and live level, the ones playing right now first. A chip at the top switches the audio output.
- **Hide the Windows volume indicator** keeps Windows' own one away while DockHub's indicator is on (some newer Windows 11 versions do not allow it). It comes back when you turn the option off or DockHub closes.
- Brightness changes are only reported by laptop screens.

## The dock

- **Look:** blurred glass, Acrylic, transparent or solid background with adjustable tint; dark, light or system theme; Windows accent color.
- **Size:** small (48 DIP, the same height as the Windows taskbar), medium (56 DIP) or large (66 DIP).
- **Shape:** *floating* (inset from the screen edges with rounded corners) or *attached* (a classic taskbar).
- **Width and alignment:** full width or fit to content; items centered or aligned to the start.
- **Position:** bottom, top, left or right. On vertical docks, widgets become compact tiles showing an icon or ring with a short value. Clicking a tile opens the full widget in a side panel, and timers, the water tracker and reminders run their main action directly.
- **Scrolling:** when items don't fit, the edge where more items wait fades out. The mouse wheel or touchpad scrolls smoothly and stops where an item begins, so nothing at the leading edge is cut in half; an item you drag to a faded edge scrolls the dock that way.
- **Auto-hide:** the dock slides off the edge and returns when the pointer reaches it, also when something covers the edge strip or the pointer was already resting there. With *Only hide when a window overlaps*, it stays up over the desktop and small windows and slides away only while the active window covers it.
- **Profiles:** save your setup as a profile (Work, Gaming, Laptop...) with its own items and look, and switch from the dock menu or a shortcut. *Automate…* next to a profile makes an automation that switches to it by itself, for example while an app runs or during set hours.
- **Automations** *(1.3 beta)*: "when this happens, if these hold, do that" rules in *Settings › Automations*. They start when an app opens or closes, at a set time or during set hours, when a device connects or disconnects, when the PC joins or leaves Wi-Fi, when the battery falls to a level, the charger is plugged in or out, the number of displays changes, a focus session starts or ends, a shortcut is pressed, or DockHub starts. Conditions (hours, an open app, Wi-Fi, the battery, displays, focus) narrow them down. They can switch the profile, open an app, a link or a settings page, set the volume, mute, change the sound output or the power mode, switch dark or light mode, turn the stage manager on or off and show an alert in the notch. *Undo it when this ends* puts things back when a lasting trigger ends (the profile you had when the game closes). The profile rules of 1.2 move into automations by themselves.
- **Focus mode** *(1.3 beta)*: start it from *Settings › Focus and screen time*, the control center, the quick launcher, a shortcut or an automation, for 25, 50 or 90 minutes or until you end it; the notch shows the time left. *Focus with the focus timer* turns it on for every session of a Focus timer widget. While it is on, the apps you chose (by executable name) and the sites you chose (by the words browsers show in the tab title) are minimized when they come to the front, with *Allow 5 minutes* in the notch; DockHub's notifications, device notices and alerts from apps wait and are listed when focus ends (alarms and reminders still ring); and the dock can hide at its edge. Windows lets no app turn on Do Not Disturb, so its own notifications follow your Windows setting.
- **Screen time** *(1.3 beta)*: with *Keep screen time* on, DockHub counts how long each app is in front while you use the PC (not while it is idle or locked) and your time in focus, and shows today's apps and the last seven days as bars. It stays on this PC in `screen-time.json` for 60 days and is never synced or sent anywhere. Off by default; *Clear* deletes it.
- **Open app indicator:** a line that widens for the active app and several windows, one dot per window, or none.
- **Hide in full screen:** the dock steps aside for games, videos and F11 mode.
- **Top bar:** a second, thin bar on the main display for widgets and a clock, like the menu bar on a Mac, for example widgets on top and apps below. Turn it on in *Settings › Appearance › Top bar* (or on the Overview), then move widgets there from their right-click menu (*Show on › Top bar*), by dragging them over in edit mode or from the gallery, or in *Settings › Dock items*. It has its own edge (never the dock's), size, shape, backdrop, auto-hide and clock, reserves its own screen space, and steps aside in full screen like the dock. Turning it off brings its widgets back to the dock. Profiles keep the bar; presets and theme files leave it alone.
- **Multi-monitor and DPI:** choose the monitor for the dock; per-monitor DPI (PerMonitorV2) is supported. With *Show on all displays*, every other display gets a dock too, with its own size, position, auto-hide and shape (or the main dock's); move a widget to one of them from its right-click menu (*Show on*) or in *Settings › Dock items*.
- **Drag and drop:** reorder apps, widgets and separators on the dock. Dropping an `.exe` or `.lnk` from File Explorer pins it.
- **Edit mode:** right-click an empty area of the dock (or any widget) and choose **Edit dock**, press the *Edit the dock* shortcut, or use *Settings › Dock items › Edit on the dock*. The items wiggle; drag them to reorder, press **×** to remove one, and drag the handle on a widget's edge to switch it to a narrower or wider layout. The **+** tile at the end adds a widget, a separator or an app. Press **Done**, Esc or Enter, or click outside DockHub (or on another dock) to finish. Everything you changed is one step that *Undo* reverts; leaving without a change leaves no step behind. With the keyboard, the arrow keys move the focus, Ctrl+arrow keys move the item, Delete removes it and + or - resize it. Start, search, the tray and the clock stay put, and with reduced motion the items don't wiggle.
- **Smooth motion:** scrolling, auto-hide and flyouts use frame-synchronized transitions at your display's refresh rate, including above 60 Hz. Hover highlights fade in, app icons grow slightly under the pointer, new items grow into place, and widget/folder popups open with macOS-style genie, zoom and shrink animations.
- **Accessibility:** *Settings › Appearance › Animations* reduces motion to short fades (or turns it off), following Windows' animation effects by default. Windows contrast themes are picked up automatically. Screen readers get names and states for every dock item, and *Move focus to the dock* (Win+Alt+T) lets you use the dock with the arrow keys, Enter, Shift+Enter (new window), the menu key and Esc.
- **Global shortcuts:** show the dock (Ctrl+Alt+D by default), open the quick launcher (Win+Alt+Space), open settings, edit the dock, pin an app, toggle auto-hide, mute the sound or the microphone, change the volume, switch profile, all configurable in *Settings › Keyboard shortcuts*. Shortcuts another app already uses are flagged there.
- **Text size:** *Settings › Appearance › Text size* scales the text of settings, widget panels and menus (System follows Windows' text size).
- **Widget style:** *Cards* puts every widget on a card of its own; *Seamless* sets widgets right on the dock with a thin line between two of them (sticky notes and the water tracker keep a fainter color). *Settings › Appearance › Widget style*; theme files, saved presets and profiles keep it.
- **Even widget widths:** widget cards round their width up to a common grid and are at least a tile, a standard card or a wide card wide, depending on the layout, so the dock keeps an even rhythm. The widget sits centered in its card; nothing is cut off (on by default, *Settings › Appearance*).
- **Theme files:** *Settings › Appearance › Theme file* exports your dock's look (colors, glass, size, shape) to a `.dockhub-theme` file that anyone can import. *Save current layout as a preset* keeps your look and widgets as a preset you can apply again later. Presets and themes never move the dock: the screen edge stays where you put it.
- **Menus:** context menus and widget panels always open outside the dock, next to the pointer or the item.
- **Settings window:** a grouped menu (Dock, Widgets, System, About) that opens on an *Overview*: a live preview of your dock, the settings you change most (theme, backdrop, size, edge, widget style), shortcuts to add a widget, edit the dock, undo or switch profile, and the state of updates, backups and profiles. *Ctrl+F* searches every setting and widget.
- **Dock menu** (right-click an empty area): Undo, Edit dock, Add widget, Pin app, Add separator, Task Manager, Quick settings, Auto-hide, Hide Windows taskbar, Position, Settings, Exit.
