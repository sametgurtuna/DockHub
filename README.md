<div align="center">

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/images/logo-dark.png">
  <source media="(prefers-color-scheme: light)" srcset="docs/images/logo-light.png">
  <img alt="DockHub" src="docs/images/logo-light.png" width="340">
</picture>

**A modern, glassy dock for Windows and macOS.**<br>
Start menu, running apps, tray and 55 live widgets in one floating dock. No admin rights needed.

[![Release](https://img.shields.io/github/v/release/sametgurtuna/DockHub?style=flat-square&color=2EA043)](https://github.com/sametgurtuna/DockHub/releases/latest)
[![Windows 10 | 11](https://img.shields.io/badge/Windows-10%20%7C%2011-0078D4?style=flat-square&logo=windows11&logoColor=white)](#install)
[![macOS 15+](https://img.shields.io/badge/macOS-15%2B-000000?style=flat-square&logo=apple&logoColor=white)](#install)
[![Windows CI](https://img.shields.io/github/actions/workflow/status/sametgurtuna/DockHub/ci.yml?branch=master&style=flat-square&label=Windows%20CI)](https://github.com/sametgurtuna/DockHub/actions/workflows/ci.yml)
[![macOS CI](https://img.shields.io/github/actions/workflow/status/sametgurtuna/DockHub/macos.yml?branch=master&style=flat-square&label=macOS%20CI)](https://github.com/sametgurtuna/DockHub/actions/workflows/macos.yml)
[![Sponsor](https://img.shields.io/badge/Sponsor-GitHub-EA4AAA?style=flat-square&logo=githubsponsors&logoColor=white)](https://github.com/sponsors/sametgurtuna)

[**Download**](#install) · [**Live demo**](https://sametgurtuna.github.io/dockhub-website/) · [**Widgets**](docs/widgets.md) · [**Docs**](#documentation)

<img src="docs/images/dock-overview.jpg" alt="DockHub with pinned apps, a sticky note, media controls, clock, AI usage rings, an app folder and weather" width="100%">

</div>

## Why DockHub

- **Replaces the taskbar, keeps Windows intact.** The Start button opens the real Start menu; the Windows key, search and notification center work as before, and the network, volume and battery icons open quick settings like Windows' own.
- **55 widgets.** Clocks, calendar, meetings, habits, news, air quality, moon and sun, crypto, holidays, scores, a pixel pet, a drawing board, to-do, clipboard history, media, CPU/GPU/network, disk space, temperatures, Wi-Fi and IP, internet speed, device batteries, AI usage, weather, prayer times, system health, GitHub, Home Assistant and more. Add any widget as many times as you like. [Full list →](docs/widgets.md)
- **Media notch** *(new in 1.1)*. A small pill at the top of the screen shows what is playing; point at it for the song, click for the cover, controls, app volume, shuffle and repeat. Level bars follow the music, colors come from the cover, running timers, alarms and reminders live there, and devices you plug in, the charger and a low battery show as short notices. Turn it on in *Settings › Appearance*.
- **Volume and brightness indicator** *(new in 1.1)*. A pill in the notch's style grows out of the right edge of the screen when the volume, the brightness or the microphone changes; scroll or drag on it to adjust, and open the mixer for the volume of every app and the audio output.
- **Liquid Glass** *(new in 1.2)*. A clear, lit glass material for the dock, the top bar, the notch and popups, that moves like liquid: a drop of glass flows under the icons on springs with a trailing drop, light glides along the rim with the pointer, presses ripple and popups well up like jelly; optionally real refraction that bends the desktop behind the dock at its edges. *Settings › Appearance*.
- **Desktop widgets, control center and stage manager** *(new in 1.2)*. Put any widget on the desktop (Win+Alt+W brings them over your windows), open the quick settings in one panel (Win+Alt+C), and let stage manager keep the app you use in front while the others wait in a strip with live previews.
- **The Mac catches up** *(new in 1.7)*. Desktop widgets with sizes, stacks and an edit mode; Control+Option shortcuts and scenes that put windows in place; widgets in the menu bar and a control center; and releases signed with DockHub's own certificate, so the Accessibility permission survives updates. [More →](docs/release-notes/v1.7.0.md)
- **An assistant that runs DockHub** *(new in 1.6)*. Ask Claude, an OpenAI model or a model on your own PC (or, since 1.6.1, Claude Code, Codex, Gemini CLI or Antigravity with your own subscription and no API key) to move the dock, set the volume, pin an app, switch a profile or set a reminder; every change waits for your OK and can be undone. A summary of your day each morning in the notch, `?` in the quick launcher, and a chat widget. Off until you turn it on; keys stay in Credential Manager or the Keychain. [More →](docs/features.md#assistant)
- **New widgets and a livelier dock** *(new in 1.6)*. Prayer times, system health, GitHub and Home Assistant; adjustable magnification, icon packs and short sounds made by DockHub (off by default); and DockHub looks for updates every hour.
- **Desktop widgets 2.0** *(new in 1.5)*. Small, medium and large widgets on the desktop, large ones with their whole panel; stacks and smart stacks that bring forward what matters now; an edit mode that wiggles, resizes and adds; glass, solid or card-less looks; and widgets that keep clear of your desktop icons. [More →](docs/features.md#desktop-widgets)
- **Windows, scenes and themes** *(new in 1.4)*. Ctrl+Alt shortcuts and Shift-drag zones that put windows in place, scenes that bring back a whole desktop, lyrics in the notch, tasks and notes typed in plain words in the launcher, a theme store, and windows that wear the dock's glass.
- **Automations, focus and plugins** *(new in 1.3)*. Rules that react to apps, devices, Wi-Fi, the battery or the time; a focus mode that pauses distracting apps and sites and holds notifications, with screen time; launcher plugins from a store (GitHub, Color picker, Translate, Developer tools); and live activities in the notch from your own scripts and apps.
- **Live app buttons.** Window thumbnails, Jump Lists, badges, progress, and folders by drag and drop.
- **Any edge, any look.** Bottom, top or sides; floating or attached; glass, Acrylic or solid; light and dark.
- **Build your own widgets** in HTML, CSS and JavaScript.
- **Safe by design.** If DockHub exits or crashes, the Windows taskbar comes back.
- **Keyboard first.** Win+1…9 switch apps, Win+Alt+Space opens the quick launcher.
- **In your language:** English, Turkish, German and Spanish.

<table>
  <tr>
    <td width="50%"><img src="docs/images/groups-folder.jpg" alt="An app folder opened from the dock"><br><sub><b>Folders.</b> Drag apps together, click to fan them out.</sub></td>
    <td width="50%"><img src="docs/images/window-preview.jpg" alt="Live window thumbnail above the dock"><br><sub><b>Live previews.</b> Hover a running app for a real thumbnail.</sub></td>
  </tr>
  <tr>
    <td width="50%"><img src="docs/images/widget-gallery.jpg" alt="Widget gallery in settings"><br><sub><b>Widget gallery.</b> Live previews, one click to add.</sub></td>
    <td width="50%"><img src="docs/images/light-vertical.jpg" alt="Light theme, vertical dock"><br><sub><b>Vertical dock.</b> Widgets turn into compact tiles.</sub></td>
  </tr>
</table>

## Install

**Windows 11**, x64 or ARM64: DockHub 2.0

Download `DockHub-Setup-2.0.0-x64.exe` (or `-arm64.exe`) from the [2.0.0 release](https://github.com/sametgurtuna/DockHub/releases/tag/v2.0.0), or:

```powershell
winget install SametGurtuna.DockHub
```

The installer is per-user, bundles the .NET 10 runtime and starts DockHub with Windows (you can turn that off).

**Windows 10 (1809+)**, x64 or ARM64: DockHub 1.7

Download `DockHub-Setup-1.7.1-x64.exe` (or `-arm64.exe`) from the [1.7.1 release](https://github.com/sametgurtuna/DockHub/releases/tag/v1.7.1).

**macOS 15 Sequoia or newer**, Apple Silicon or Intel

Download `DockHub-1.7.1.dmg` from the [1.7.1 release](https://github.com/sametgurtuna/DockHub/releases/tag/v1.7.1), drag **DockHub.app** to Applications and launch it. DockHub can hide the native Dock while it runs (*Settings › General*). Since 1.5 the Mac app has the widgets of 1.4.2 and 1.4.3, a notch for alerts, music and timers, and updates itself; 1.6 brings the assistant, the new widgets, magnification, icon packs, sounds and a quick launcher (Option+Space) to it too, and 1.7 desktop widgets, window shortcuts and scenes, the menu bar and a control center.

DockHub looks for a new version every hour and installs it when you click the notice, or from *Settings › About*. Turn on *Get beta versions* there to try the next version's previews before they are final.

> [!TIP]
> **Taskbar missing?** Run `DockHub.exe --restore-taskbar` or use *Settings › General › Restore the Windows taskbar*. Don't run DockHub together with StartAllBack, ExplorerPatcher or RetroBar.

## DockHub 2.0

2.0 is a rewrite for Windows 11 in [`src/v2`](src/v2): a new design, DockHub's own Start menu and search, a notification center, workspaces, widgets in a process of their own, voice commands and a [phone link](docs/phone.md) for Android. Your 1.7 settings come along. Windows 10 and the Mac stay on 1.7.x. See the [release notes](docs/release-notes/v2.0.0.md), which also list what works differently from 1.7. The feature pages below describe 1.7; most of it is the same in 2.0.

## Build from source

```powershell
# Windows: .NET 10 SDK (DockHub 1.7; 2.0 is in src/v2/App/DockHub)
git clone https://github.com/sametgurtuna/DockHub.git
cd DockHub
dotnet run --project src/CustomDock -c Release
```

```bash
# macOS: Xcode 16 / Swift 6
cd macos && swift build -c release && .build/release/DockHub
```

Tests, the installer, DMG packaging and writing native widgets are covered in [docs/development.md](docs/development.md).

## Web widgets

Write a widget in HTML and JavaScript, pack it as a `.dockwidget` file and share it. Widgets use the stable `window.dockhub` API (SDK 1.0), follow the dock theme and can only reach the hosts they declare. See the [Widget SDK guide](docs/widget-sdk.md) and the [samples](samples/widgets). Community widgets can be added to the in-app gallery with a pull request.

## Launcher plugins

Add commands to the quick launcher with a `manifest.json` and one JavaScript file: the plugin answers with lists and forms that DockHub draws, so it needs no UI code. GitHub, Color picker, Translate and Developer tools come with DockHub, more install from the in-app store or a `.dockplugin` file. See the [plugin guide](docs/plugin-sdk.md) and the [shipped plugins](plugins).

## Privacy

No account and no telemetry. DockHub only goes online for the widgets you add (weather, exchange rates, stocks and so on) and a daily update check you can turn off. [Full list of hosts →](docs/configuration.md#permissions-and-privacy)

## Documentation

- [Features](docs/features.md): everything the taskbar replacement and the dock can do
- [Widgets](docs/widgets.md): all 50 widgets and their layouts
- [How it works](docs/how-it-works.md): hiding and restoring the taskbar, crash recovery, performance, known limitations
- [Configuration](docs/configuration.md): command line, data files, `config.json`, sync, permissions
- [Development](docs/development.md): building, tests, project structure, native widgets
- [Widget SDK](docs/widget-sdk.md): HTML/JavaScript widgets
- [Launcher plugins](docs/plugin-sdk.md): JavaScript commands for the quick launcher
- [Notch API](docs/notch-api.md): live activities from scripts and apps
- [Battery devices](docs/battery-devices.md): headsets, mice and receivers the Device batteries widget can read
- [Phone link](docs/phone.md): the Android app of DockHub 2.0, pairing, security and protocol
- [Release notes](docs/release-notes): what changed in each version

## Contributing

Bug reports, widget ideas and pull requests are welcome. For larger changes, please open an [issue](https://github.com/sametgurtuna/DockHub/issues) first. When reporting a bug, *Settings › About › Report a problem* fills in the details for you.

## License and credits

DockHub is free software under the [GNU General Public License v3.0](LICENSE): you may use, study, share and change it, and versions you share must stay under the same license.

Thanks to [@farukolmez22](https://github.com/farukolmez22) for testing and contributions to the macOS version. DockHub builds on [ManagedShell](https://github.com/cairoshell/ManagedShell) and techniques from [RetroBar](https://github.com/dremin/RetroBar) (both Apache-2.0), [Microsoft.Toolkit.Uwp.Notifications](https://github.com/CommunityToolkit/WindowsCommunityToolkit) (MIT), weather by [Open-Meteo](https://open-meteo.com/) (CC BY 4.0), and emoji data from [Unicode CLDR](https://cldr.unicode.org/) and [Emojibase](https://emojibase.dev/).

Windows is a trademark of Microsoft Corporation. DockHub is not affiliated with Microsoft.
