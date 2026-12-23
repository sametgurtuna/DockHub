# Development

[← Back to the README](../README.md)

## Build from source

### Windows (.NET 10)

#### Prerequisites

- Windows 10 1809 or later (x64 or ARM64)
- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) or newer
- Optional: [Inno Setup 6](https://jrsoftware.org/isinfo.php) to build the installer (`winget install JRSoftware.InnoSetup`)

NuGet dependencies are restored automatically:

- [`ManagedShell`](https://www.nuget.org/packages/ManagedShell) 0.0.372: task list, system tray, AppBar and full screen detection (Apache-2.0)
- [`Microsoft.Toolkit.Uwp.Notifications`](https://www.nuget.org/packages/Microsoft.Toolkit.Uwp.Notifications) 7.1.3: toast notifications (MIT)

#### Build and run

```powershell
git clone https://github.com/sametgurtuna/DockHub.git
cd DockHub
dotnet build CustomDock.sln -c Release
dotnet run --project src/CustomDock -c Release
```

You can also open `CustomDock.sln` in Visual Studio 2026 and press F5.

#### Running tests

```powershell
dotnet test CustomDock.sln
```

The unit tests (`tests/CustomDock.Tests`) cover config loading and migration, dock item operations, app matching and pin repair, and parsing. They use a throwaway `DOCKHUB_HOME`, so your own settings are never touched.

#### Portable folder

```powershell
dotnet publish src/CustomDock -c Release -r win-x64 --self-contained false -o publish
```

`publish\DockHub.exe` runs as is. Use `--self-contained true` to bundle the .NET runtime.

#### Windows installer

```powershell
pwsh installer/build.ps1                     # x64
pwsh installer/build.ps1 -Runtime win-arm64  # ARM64
```

The script publishes a self-contained ReadyToRun build to `artifacts/publish/win-x64` (or `win-arm64`) and compiles [`installer/DockHub.iss`](../installer/DockHub.iss) into `installer/Output/DockHub-Setup-<version>-x64.exe` (or `-arm64.exe`). The version comes from `src/CustomDock/CustomDock.csproj`.

| | |
|---|---|
| Install scope | Per user under `%LocalAppData%\Programs\DockHub` (admin install available from dialog) |
| Autostart | `HKCU\...\Run\DockHub` = `"...\DockHub.exe" --startup`, enabled by default |
| Upgrades | Closes the running dock with `--exit` before replacing files |
| Uninstall | Runs `--exit` and `--restore-taskbar`, then removes autostart and File Explorer verbs |
| Languages | English, Turkish, German, Spanish |

---

### DockHub 2.0 (`src/v2`)

WinUI 3 without `.xaml` files. Core, the widgets and their tests build and run on any OS; the app itself runs on Windows 11.

```powershell
dotnet test src/v2/Core/DockHub.Core.Tests -c Release
dotnet test src/v2/Widgets/DockHub.Widgets.Tests -c Release
pwsh installer/build-v2.ps1
```

The installer has the same app id as 1.x and upgrades it in place. A `v2.*` tag runs `release-v2.yml`; other tags run 1.x's `release.yml`. The Android app is in [`android/`](../android/README.md).

### macOS (Swift 6 & SPM)

#### Prerequisites

- macOS 15.0 Sequoia or newer
- Xcode 16.0+ or Command Line Tools with Swift 6.0+

#### Build and run

```bash
cd macos
swift build -c release
.build/release/DockHub
```

#### Running tests

```bash
cd macos
swift test
```

The macOS test suite (`macos/Tests/DockHubCoreTests`) runs 88 tests covering cross-platform `config.json` serialization, widget data models, SDK 1.0 bridge validation, and dock editing commands with full Swift 6 strict concurrency checks.

#### DMG package creation

```bash
cd macos
./Scripts/package-dmg.sh release
```

This compiles the release binary, creates the standalone `DockHub.app` bundle, sets up the volume styling and `/Applications` symlink, and writes `DockHub.dmg` (the release workflow names it after the version).

Releases are signed with DockHub's own certificate so the Accessibility permission survives updates; see [Signing the Mac app](mac-signing.md).

## Project structure

```text
CustomDock.sln                   Visual Studio solution for Windows .NET 10 build
installer/
├── DockHub.iss                  Inno Setup script (per-user install, autostart, clean uninstall)
└── build.ps1                    Publishes the app and compiles the installer
macos/                           Native macOS 15 Sequoia AppKit & SwiftUI implementation (Swift 6)
├── Package.swift                Swift Package Manager definition (DockHubCore, DockHubApp, tests)
├── Sources/
│   ├── DockHub/                 Application entry point (main.swift, AppDelegate, AppState, DockConcealer)
│   └── DockHubCore/             Business logic, Config, Native bridge, Services, Widgets, Web host
├── Tests/
│   ├── DockHubCoreTests/        Unit & integration test suites (88 tests covering config, widgets, SDK)
│   └── DockHubAppTests/         App lifecycle tests
└── Scripts/
    └── package-dmg.sh           DMG packaging automation script
src/CustomDock/                  Produces DockHub.exe (Windows WPF / Win32)
├── App.xaml(.cs)                Entry point: single instance, --exit / --restore-taskbar, crash safety, shell and dock setup
├── app.manifest                 PerMonitorV2 DPI, asInvoker
├── Assets/DockHub.ico           App and tray icon (generated by tools/generate-icon.ps1)
├── Core/                        AppConfig (v2 item model), ConfigService (v1 to v2 migration), JSON storage, theme, log
├── Native/                      P/Invoke, DWM and glass effects, monitors, high resolution shell icons
├── Shell/                       ManagedShell integration
│   ├── ShellHost.cs             Tasks, tray, Start, search and notification center commands
│   ├── TaskbarController.cs     Hiding and restoring the Windows taskbar, crash recovery
│   ├── StartMenuLauncher.cs     Start menu through IImmersiveLauncher
│   ├── RunningAppsService.cs    Grouping windows by app
│   ├── JumpListService.cs       Reads an app's Jump List (recent/pinned tasks) for the right-click menu
│   └── AppKeys.cs, TrayPreferences.cs, DefaultItems.cs
├── Services/                    Clock, system, GPU and network monitors, media (SMTC), weather (with WeatherHub cache),
│                                notifications, reminders, hydration, app launcher, keyboard layouts, microphone,
│                                notification center, virtual desktops, brightness, radios, AI usage, Todoist,
│                                Battery/ (device batteries: Bluetooth, HID protocols, device catalog)
├── Dock/                        DockWindow (zones, scrolling, drag and drop, position, auto-hide), AppButton,
│                                WidgetItemView (card, vertical tile and panel), GroupItemView (folders),
│                                WindowPreviewWindow (live thumbnails), GenieEffectHelper, PopupAnimationHelper,
│                                TrayIconView, SpaceReserver, EdgeTriggerWindow, TrayIconManager, LauncherWindow
│                                (quick launcher), keyboard language, microphone and virtual desktop indicators
├── Controls/                    WidgetCard, DockZonesPanel, RingGauge, AnalogClock, WeatherIcon, TickBar, Sparkline,
│                                Glyphs, SettingRow
├── Settings/                    Settings window (Mica), widget gallery, app picker, widget settings templates
├── Notch/                       Media notch (MediaNotchWindow), device notices, volume and brightness indicator
│                                with the app mixer (SideIndicatorWindow), springs and cover colors (NotchVisuals)
├── Themes/                      Dark.xaml, Light.xaml (colors), Controls.xaml (styles)
└── Widgets/                     WidgetBase, WidgetRegistry, CompactTile and one folder per widget
    ├── Clock/  WorldClock/  Timers/ (stopwatch, focus, countdown, alarm)  TimeProgress/
    ├── Hydration/  Reminders/  Notes/  Media/  Audio/
    ├── System/ (CPU and memory, network, status)  Gpu/  Display/ (brightness)  Radios/  RecycleBin/  BatteryDevices/
    ├── Calendar/  Clipboard/  Stack/  Currency/  Todo/  Screenshot/
    └── AI/ (AI usage)  Weather/  Web/ (HTML/JavaScript widgets, link installs)
packaging/winget/                winget manifest templates (submitted by .github/workflows/winget.yml)
packaging/signing/               Optional code signing of releases (Azure Artifact Signing) and how to set it up
samples/widgets/                 Web widget examples (hello-world, github-stars, github-pulls, github-actions, home-assistant)
                                 and index.json, the community list shown in the gallery
sdk/                             Widget SDK: TypeScript types (types/dockhub.d.ts) and the samples' type check
tools/dockhub-widget/            Widget developer tool: create, validate and pack (Node.js, no dependencies)
tools/generate-icon.ps1          Renders Assets/DockHub.ico
tools/measure-idle.ps1           Idle CPU, memory and start-up measurement
docs/                            Features, widgets, configuration, development, Widget SDK, battery devices, release notes;
                                 images/ holds the README artwork
```

## Writing a native widget

1. Add `Widgets/Sample/SampleWidget.xaml`. The root element must be `w:WidgetBase`. Use elements named `Layout_<variant>` for different layouts:

   ```xml
   <w:WidgetBase x:Class="CustomDock.Widgets.SampleWidget"
                 xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                 xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                 xmlns:w="clr-namespace:CustomDock.Widgets">
       <Grid>
           <TextBlock x:Name="Layout_big" Style="{StaticResource ValueText}" VerticalAlignment="Center" />
           <TextBlock x:Name="Layout_small" Style="{StaticResource TitleText}" VerticalAlignment="Center" />
       </Grid>
   </w:WidgetBase>
   ```

2. Implement the lifecycle in code-behind. Subscribe to services in `OnAttached`, unsubscribe in `OnDetached`, and fill in `UpdateCompact` for vertical docks:

   ```csharp
   public sealed class SampleSettings : ObservableObject
   {
       private string _text = "Hello";
       public string Text { get => _text; set => Set(ref _text, value); }
   }

   public partial class SampleWidget : WidgetBase
   {
       private SampleSettings _settings = new();

       public SampleWidget() => InitializeComponent();

       protected override void OnAttached()
       {
           _settings = GetSettings<SampleSettings>();     // per-item settings in config.json, saved on change
           _settings.PropertyChanged += (_, _) => Render();
           AppServices.Clock.MinuteTick += OnTick;       // shared, aligned timer
       }

       protected override void OnDetached() => AppServices.Clock.MinuteTick -= OnTick;

       protected override void OnVariantChanged()        // on first attach and whenever the layout changes
       {
           ShowLayout(Layout_big, Layout_small);
           Render();
       }

       private void OnTick(object? s, DateTime now) => Render();

       private void Render()
       {
           Layout_big.Text = Layout_small.Text = _settings.Text;
           RefreshCompact();                             // keep the vertical tile in sync
       }

       protected override void UpdateCompact(CompactTile tile)
       {
           tile.ShowGlyph(Descriptor.Icon, Descriptor.AccentKey);
           tile.Text = _settings.Text[..Math.Min(4, _settings.Text.Length)];
       }
   }
   ```

3. Register the widget in `Widgets/WidgetRegistry.cs`:

   ```csharp
   new()
   {
       Id = "sample", Name = "Sample", Category = WidgetCategories.Notes, Description = "...",
       IconPath = "M4,4 H20 V20 H4 Z", AccentKey = "AccentGreenBrush",
       Variants = new[] { new WidgetVariant("big", "Big"), new WidgetVariant("small", "Small") },
       Factory = () => new SampleWidget(), SettingsType = typeof(SampleSettings),
   },
   ```

4. Optionally, add a `DataTemplate` with `DataType="{x:Type w:SampleSettings}"` to `Settings/WidgetSettingsTemplates.xaml` for its settings UI. For richer UIs, return a `UserControl` from `SettingsViewFactory` (see `WeatherSettingsView`).

The widget then shows up in the gallery automatically. Other helpers:

- **Popups:** `OpenPopup(popup)` opens a popup on the correct side of the dock, pauses auto-hide while it is open, and aligns to the tile on vertical docks.
- **Hiding:** a widget that sets its own `Visibility` to `Collapsed` is removed from the dock as well.
- **Tile clicks:** if `OnCompactClick` returns `true`, clicking the tile on a vertical dock runs that action instead of opening the panel.
