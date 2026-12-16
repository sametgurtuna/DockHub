# Widgets

[← Back to the README](../README.md)

DockHub has 55 built-in widgets, and you can [write your own](widget-sdk.md) in HTML and JavaScript.

Every widget can be added more than once, and each copy has its own settings. Change a widget's layout from its right-click **Layout** menu or in *Settings › Dock items*.

| Category | Widget | Layouts | Notes |
|---|---|---|---|
| Clocks | **Clock** | Analog, Digital, Calendar | 12 or 24 hour format, seconds, date format. The calendar layout shows your next reminder. |
| | **World clock** | Single city, Multiple cities | Add and reorder cities; day and night dial. |
| | **Stopwatch** | Single | Click to start or pause, right-click to reset. |
| | **Focus timer** | Single | Pomodoro with focus and break lengths and a notification at the end. |
| | **Countdown** | Single | Presets, a label, and a notification at the end. |
| | **Alarm** | Single | Time, label, repeat daily. The alarm notification plays a sound and stays until dismissed. |
| | **Time progress** | Bar, Ring | How much of the day, week, month or year has passed. |
| Reminders | **Hydration** | Timer, Daily goal | Click to add a glass. Interval notifications include an "I drank" button. |
| | **Reminders** | List, Next, Count | Toast notifications with a "Snooze 10 min" action. |
| Notes | **Sticky note** | Single | A preview lives in the dock; clicking opens a large paper in six colors with adjustable text size. Saves automatically. |
| Media | **Now playing** | Full, Compact, Mini | Windows media controls (SMTC): Spotify, browsers, VLC and more. Cover art, progress, previous, play and next. |
| | **Audio device** | Compact, Slider | Switch between output devices, scroll to adjust volume, click to mute. |
| System | **CPU and memory** | Numbers, Rings, Bars | Refresh interval from 1 to 10 seconds. |
| | **Network** | Numbers only, With graph | Live download and upload speed. |
| | **Status** | Rings, Percentage ring, Icons only | Battery, disk, memory and processor. |
| | **Recycle bin** | Icon only, Detailed | Drag files onto it to delete them, click to open, right-click to empty. |
| | **Device batteries** | Single device, Multiple devices | Battery levels of connected Bluetooth (classic and Low Energy) headsets, mice, keyboards and controllers, Xbox and PlayStation controllers, and [USB receivers](battery-devices.md): Logitech (Unifying, Lightspeed, Bolt), Razer, HyperX, SteelSeries Arctis 7 and LAMZU Atlantis Mini. Click it to see every device and choose which one the dock shows. A notification warns when a device drops to 15% (adjustable or off in its settings). |
| | **GPU** | Numbers, Rings, Bars | Graphics card load and video memory from the Task Manager counters. |
| | **Brightness** | Slider, Icon only | Scroll to change the brightness of laptop screens and DDC/CI monitors; shows when night light is on. |
| | **Wi-Fi and Bluetooth** | Buttons, Icon only | Turn Wi-Fi and Bluetooth on or off in one click, like Quick Settings. |
| | **Ping** | Number, Chart | Round-trip time to 1.1.1.1 (or a server you choose) every 5 seconds, green, orange or red by quality; click for the average, fastest and slowest reply, jitter and packet loss. Pauses while the dock is hidden. |
| | **Power mode** | Icon only, Buttons | Best power efficiency, Balanced or Best performance in one click (the same setting as *Settings › System › Power*), and whether you run on battery with battery saver on. When your PC doesn't allow the change (another power plan), it shows the mode and opens the power settings. |
| | **Disk space** (new in 1.4.2) | Ring, Bar, All drives | How full your drives are, the fullest one (or one you choose) on the dock. Orange at 75%, red at 90%; no notification. Click for every drive, Disk Cleanup and Storage settings. |
| | **Temperatures** (new in 1.4.2) | Number, Chart | CPU thermal zones and NVIDIA graphics cards (with fan speed) without administrator rights, and a ten-minute chart of the hottest one. Some PCs share no temperatures this way; the widget says so. Celsius or Fahrenheit. |
| | **System health** (new in 1.6) | Ring, Icon only | The processor (over the last minute), memory, disk, the battery's wear and the time since a restart in one score out of 100, and what is worth a look in the panel (a full disk, a worn battery, two weeks without a restart). Measured on your PC. |
| | **Uptime** (new in 1.4.2) | Text, Detailed | How long the PC has been on and since you signed in, whether Windows waits for a restart, and how many updates are pending. Buttons for Windows Update and a restart (asked first). |
| | **Wi-Fi and IP** (new in 1.4.2) | Signal, Detailed | Network name, Wi-Fi signal, local IPv4 and IPv6, gateway, DNS, adapter and VPN. Your public address is asked from [ipify](https://www.ipify.org/) only when you open the panel. Click a row to copy it. |
| | **Internet speed** (new in 1.4.2) | Number, Detailed | Download, upload, ping and jitter measured with [speed.cloudflare.com](https://speed.cloudflare.com/) when you press **Start test** (about 15 seconds, at most around 100 MB), and the last results. |
| AI | **Assistant** (new in 1.6) | Status, Icon only | Chat with Claude, an OpenAI model or a model on your own PC (Ollama, LM Studio) and let it change DockHub for you: move or hide the dock, set the volume, open, pin or unpin apps, switch profiles, start focus, add reminders. Every change is summed up first and waits for **Allow**, and **Undo** takes it back. Summarize what you copied, or ask for your day. Off until you turn it on in *Settings › Assistant*; keys stay in Credential Manager. Type `?` and a question in the quick launcher to ask without the widget. |
| | **AI usage** | Numbers, Rings, Bars | Limits of Claude Code (5-hour and weekly, from its CLI), OpenAI Codex (5-hour and weekly, read from its session logs) or Gemini CLI (requests today against your daily limit). Checked every 5 to 60 minutes. |
| Weather | **Weather** | Current, Condition, Hourly forecast | [Open-Meteo](https://open-meteo.com/), no API key needed. Uses a city or your Windows location. Click for the panel: feels like, high and low, humidity, wind, the air quality, the next six hours and the next seven days (since 1.4.4). |
| Productivity | **Calendar** | Next event, Time until | Your next meeting from any iCal (.ics) link (Google, Outlook...), a **Join** button for Teams, Meet and Zoom, today's agenda and a reminder before events. |
| | **Meetings** (new in 1.4.2) | Ring, Timeline | The next meeting as a ring that fills in the hour before it, then the time left once it runs; today's timeline; **Join** buttons. Five minutes before, a countdown with **Join** appears in the notch. Reads the Calendar widgets' links and its own. |
| | **Habits** (new in 1.4.2) | Rings, List | Up to five daily habits as concentric rings that fill over the last seven days. Tick today, see streaks, the best streak and a year grid. Kept only on this PC. |
| | **Clipboard history** | Latest item, Icon only | The last 25 copied texts and images; click to copy again, pin favorites. Memory only; password managers are skipped. |
| | **Folder stack** | Stack, Detailed | Newest files of Downloads (or any folder); drag files out into other apps. |
| | **Exchange rates** | Single pair, Several pairs | Daily ECB rates via [Frankfurter](https://frankfurter.dev/) and crypto prices (BTC, ETH, SOL and 16 more) via [CoinGecko](https://www.coingecko.com/), with the change since the previous day and a two-week trend. Mix both in one list, for example `TRY, EUR, BTC`. |
| | **GitHub** (new in 1.6) | Status | Your unread notifications, your open pull requests with the state of their checks, and the pull requests waiting for your review; click a row to open it, mark all notifications read. Uses a classic personal access token (notifications and repo scopes) kept in Credential Manager. Checked every 5 minutes. |
| | **Home Assistant** (new in 1.6) | Favorite | One entity on the dock: a click on its icon toggles a light or a switch, runs a scene or locks a door. The panel has the lights, switches, scenes and sensors you tick in its settings. Needs your Home Assistant address and a long-lived access token (kept in Credential Manager); talks only to your Home Assistant. |
| | **To do** | List, Count | Today's tasks: a simple list kept on this PC or today's and overdue tasks from [Todoist](https://todoist.com/) (personal API token, stored encrypted). Tick to complete, type to add. |
| | **Control center** | Icon only | Opens and closes the control center next to it: Wi-Fi, Bluetooth, Do Not Disturb, stage manager, dark mode, brightness, sound with the output device and every app's volume, the microphone, the power mode and what is playing. Works on the dock, the top bar, in a folder and on the desktop. |
| | **Screenshot** | Icon only, Buttons | Opens the Windows snipping overlay, or saves every screen to *Pictures › Screenshots* and copies it, with an optional delay. |
| | **Stocks** | Single stock, Several stocks | Delayed prices from [Stooq](https://stooq.com/) (no API key) with the change since the previous close and a month's trend. US stocks by symbol (`AAPL, MSFT`), others with their market (`SAP.DE`), indexes with `^` (`^SPX`). Refreshed every 15 minutes while the dock is visible. |
| | **Do not disturb** | Icon only, Status | Shows whether Do Not Disturb or Focus is on and how many notifications wait. Windows has no public way for apps to switch it, so a click opens the notification center, where the bell does. |
| Info | **News** (new in 1.4.3) | Headlines, Icon only | Headlines from the sites and blogs you choose, taking turns on the dock; the last 20 in the panel. Give a feed (RSS or Atom) or just the site, and its feed is found. With no sites, suggestions in your language (technology, science, news, games). |
| | **Air quality** (new in 1.4.3) | Ring, Detailed | The European or US air quality index, PM2.5, PM10, ozone, nitrogen dioxide and pollen (Europe only) where you are, and the next 24 hours, from [Open-Meteo](https://open-meteo.com/) (no key). Uses the Weather widget's place or its own. The Weather widget's panel shows the index too. |
| | **Moon and sun** (new in 1.4.3) | Moon, Sun, Moon and sun | The moon's phase as a drawing, the next full and new moon, dawn, sunrise, the golden hour, sunset and dusk with the sun's arc, the day length and its change and a yearly chart, the bright planets up tonight, meteor showers and eclipses. Worked out on this PC, no internet. |
| | **Crypto** (new in 1.4.3) | Single coin, Several coins | Up to eight coins in dollars, euros or lira with the 24-hour change and a seven-day line from [CoinGecko](https://www.coingecko.com/), every 5 minutes. Price alarms (above or below a price) ring in the notch. |
| | **Prayer times** (new in 1.6) | Next time, Countdown | The day's prayer times where you are, worked out on your PC (no internet) with your country's method: Diyanet in Turkey, Umm al-Qura in Saudi Arabia, the Muslim World League, Egypt, Karachi, North America and others, or one you choose; Hanafi or standard Asr. The next time and a countdown on the dock, a short alert in the notch when a time comes. Uses the Weather widget's place or its own city. |
| | **Holidays** (new in 1.4.3) | Next day, Days only | The next public holidays in your country from [Nager.Date](https://date.nager.at/) and your own special days (birthdays, anniversaries, with the years counted if you like), with confetti in the notch on the day. Your days are kept only on this PC. |
| Fun | **Event countdown** (new in 1.4.3) | Next event, Ring | Days left to the things you look forward to, each with an emoji and a color and a ring that fills from the day you added it. On the day, a celebration in the notch. |
| | **Pet** (new in 1.4.3) | Pet, With its name | An original pixel cat or dog in five colors with the name you give it. Click to pet it (a heart, and a little sound if you turn it on); double-click for its panel. Now and then it walks along a horizontal dock, sits on one of your icons for a moment and comes back; never while motion is reduced, while a full-screen app is open or on the desktop. |
| | **Dice and wheel** (new in 1.4.3) | Dice, Last result | Roll one to three dice, flip a coin or spin a wheel of up to twelve of your own options. |
| | **Scores** (new in 1.4.3) | Score, Compact | Live scores and the next matches of the teams you follow in the Süper Lig, the big European leagues, the Champions League, the Europa League and the NBA (ESPN's public scoreboards), or the next Formula 1 race, the last podium and the standings ([Jolpica](https://github.com/jolpica/jolpica-f1)). A notch alert when a followed team scores and at full time (follow at least one team for it). Team names match with or without Turkish letters and by common nicknames (GS, FB, Man Utd, Köln). |
| | **Drawing board** (new in 1.4.3) | Drawing | A board to sketch on with eight colors, three pen sizes, a highlighter, an eraser and undo (Ctrl+Z); copy it or save it as a PNG. **Draw on the screen** (also a launcher command: type *draw*) lays a see-through sheet over each screen, with the tools on the screen the pointer is on; Esc ends it. |

To add a widget, open *Settings › Widget gallery* and press **Add** on its card or drag the card onto the dock (to a spot between items, into a folder, or onto the tray area to pin it to the right edge). Each widget has one card with its layouts to pick from, its width and how many are already on the dock; search by name in any language or filter by category. The newest widgets have a **New** badge and their own shelf at the top. You can also right-click an empty area of the dock and choose **Add widget**, or press the **+** tile in edit mode. Right-clicking a widget on the dock gives it its own actions, layouts and settings.

<p align="center">
  <img src="images/widget-menu.jpg" alt="Right-click menu of the hydration widget with drink a glass, reset today, appearance and widget settings" width="62%">
</p>

## On the Mac

*Since 1.6* DockHub for Mac has 52 widgets, with the Assistant, Prayer times, System health, GitHub and Home Assistant of 1.6 (keys and tokens in the Keychain). *Since 1.5* it has every widget of 1.4.2 and 1.4.3 (Meetings, Habits, News, Air quality, Moon and sun, Crypto, Holidays, Event countdown, Pet, Dice and wheel, Scores, Drawing board, Disk space, Temperatures, Uptime, Wi-Fi and IP, Internet speed) and the older ones, plus three of its own: **Battery**, **Shortcut** (runs one of your Shortcuts) and **AirDrop**. They use the same settings and data files as on Windows, so a synced or copied `config.json` brings them along.

What differs on the Mac:

- **Temperatures** shows how warm macOS says the system is (normal, warm, hot or critical); exact sensor readings need administrator rights on a Mac.
- **Meetings** reads the calendar links (.ics) of the widget or of your Calendar widgets.
- **Drawing board** keeps its drawing in a file of its own, as Windows ink can't be read on a Mac.
- Notch alerts (goals, price alarms, special days, meetings, updates) show around the real notch, or in a small pill at the top of a screen without one. Music and timers there are a setting in *Settings › General › Notch*.
- *Do not disturb*, *Control center*, *GPU*, *Brightness*, *Wi-Fi and Bluetooth* and *Power mode* are Windows only.
