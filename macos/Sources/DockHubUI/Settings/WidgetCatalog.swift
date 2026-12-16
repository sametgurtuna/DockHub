import Foundation
import DockHubCore

/// Galeride widget'larin aciklamasi ve simgesi.
/// Kayit defterinden (DockHubCore/WidgetRegistry) ayri tutuluyor: defter
/// config sozlesmesidir (kimlik, varyant), bu dosya yalniz sunum.
///
/// Aciklamalar Windows v0.6.1 WidgetRegistry.cs metinlerinden; macOS'ta
/// farkli calisan kisimlar durustce uyarlandi (medya yalniz Music ve
/// Spotify, cop kutusu Finder'dan bosaltilir, hatirlaticilar gunluk).
enum WidgetCatalog {
    struct Info {
        let summary: String
        let symbol: String
    }

    /// Windows'taki kategori sirasi; macOS'a ozgu ekler en sonda.
    static let categoryOrder = ["Clocks", "Reminders", "Productivity", "Sticky notes", "Media",
                                "System", "Weather", "Info", "Fun", "AI", "Extras", "Web widgets"]

    /// Aciklama arayuz dilinde (tablodaki Ingilizce metin ceviri anahtari).
    static func info(_ id: String) -> Info {
        if id.hasPrefix("web.") {
            let manifestId = String(id.dropFirst(4))
            if let manifest = WebWidgetCatalog.shared.findManifest(manifestId) {
                return Info(summary: manifest.description, symbol: "globe")
            }
        }
        guard let info = table[id] else { return Info(summary: "", symbol: "square.dashed") }
        return Info(summary: L.t(info.summary), symbol: info.symbol)
    }

    /// Aciklamanin Ingilizcesi (arama iki dilde de bulsun).
    static func englishSummary(_ id: String) -> String {
        if id.hasPrefix("web.") {
            let manifestId = String(id.dropFirst(4))
            if let manifest = WebWidgetCatalog.shared.findManifest(manifestId) {
                return manifest.description
            }
        }
        return table[id]?.summary ?? ""
    }

    private static let table: [String: Info] = [
        "clock": Info(summary: "Clock and date. Analog or digital view.", symbol: "clock"),
        "world-clock": Info(summary: "Clocks for different cities.", symbol: "globe"),
        "stopwatch": Info(summary: "Click to start/stop, right-click to reset.", symbol: "stopwatch"),
        "focus": Info(summary: "Pomodoro-style focus and break timer; sends notifications when time expires.", symbol: "timer"),
        "countdown": Info(summary: "Countdown timer; sends a notification when it finishes.", symbol: "hourglass"),
        "alarm": Info(summary: "Notification at a specific time (optional daily repeat).", symbol: "alarm"),
        "time-progress": Info(summary: "Elapsed progress of the day, week, month, or year.", symbol: "calendar"),
        "hydration": Info(summary: "Countdown to next water reminder and daily goal. Click to add a glass.", symbol: "drop"),
        "reminders": Info(summary: "Daily reminders; shows a notification at the set time.", symbol: "bell"),
        "notes": Info(summary: "A sticky note that saves automatically.", symbol: "note.text"),
        "media": Info(summary: "Track info and controls for Music and Spotify.", symbol: "music.note"),
        "audio": Info(summary: "Switch the output device, adjust the volume and mute.", symbol: "speaker.wave.2"),
        "system": Info(summary: "Live CPU and memory usage.", symbol: "cpu"),
        "network": Info(summary: "Real-time download and upload speeds.", symbol: "network"),
        "status": Info(summary: "Battery, disk, memory, and CPU usage rings.", symbol: "gauge.with.dots.needle.33percent"),
        "recycle-bin": Info(summary: "The Trash on your dock. Drag files onto it to delete them, click to open.", symbol: "trash"),
        "battery-devices": Info(summary: "Battery levels of connected Bluetooth mice, keyboards and headphones.", symbol: "headphones"),
        "weather": Info(summary: "Current weather from Open-Meteo (no API key required).", symbol: "cloud.sun"),
        "prayer": Info(summary: "The day's prayer times where you are and a countdown to the next, worked out on this Mac with your country's method (Diyanet in Turkey), and a short alert in the notch when a time comes.", symbol: "moon.stars"),
        "assistant": Info(summary: "Ask DockHub in your own words: move the dock, pin apps, set reminders, change the volume, summarize the clipboard. Uses your own AI key or a model on this Mac; changes are asked first and can be undone.", symbol: "sparkles"),
        "ai-usage": Info(summary: "Claude Code usage: 5-hour and weekly limits (via 'claude -p /usage').", symbol: "sparkles"),
        "calendar": Info(summary: "Your next meeting from Google, Outlook or any iCal (.ics) calendar link, with a Join button for Teams, Meet and Zoom and a reminder before it starts.", symbol: "calendar"),
        "clipboard": Info(summary: "The last 25 things you copied, text and images. Click to copy again, pin the ones you need. Kept only in memory; password managers are never recorded.", symbol: "doc.on.clipboard"),
        "stack": Info(summary: "The newest files of your Downloads (or any) folder. Click to browse, drag files straight into other apps.", symbol: "folder"),
        "currency": Info(summary: "Daily exchange rates from the European Central Bank and crypto prices (BTC, ETH and more) with the change since the previous day and a two-week trend.", symbol: "dollarsign.arrow.circlepath"),
        "stocks": Info(summary: "Stock and index prices with the change since the previous close and a month's trend. Delayed prices from Stooq, no API key needed.", symbol: "chart.line.uptrend.xyaxis"),
        "todo": Info(summary: "Today's tasks: a simple list on this Mac or today's and overdue tasks from Todoist. Tick to complete, add new ones from the panel.", symbol: "checklist"),
        "screenshot": Info(summary: "One click takes a screenshot of an area or a window; the other button saves every screen to Pictures/Screenshots and copies it.", symbol: "camera.viewfinder"),
        "ping": Info(summary: "How long a reply from a server takes (1.1.1.1 or one you choose), every five seconds, with packet loss and a trend line.", symbol: "wifi"),
        "disk": Info(summary: "How full your drives are. The ring turns orange at 75% and red at 90%; the panel lists every drive.", symbol: "internaldrive"),
        "temperatures": Info(summary: "How warm macOS says the system is: normal, warm, hot or critical. Detailed temperatures aren't available on a Mac.", symbol: "thermometer.medium"),
        "github": Info(summary: "Your unread GitHub notifications, your open pull requests with the state of their checks, and the ones waiting for your review. With your own token, kept in your Mac's keychain.", symbol: "chevron.left.forwardslash.chevron.right"),
        "home-assistant": Info(summary: "One Home Assistant entity on the dock, a click on its icon toggles it, and a panel with the lights, switches, scenes and sensors you pick. With your address and a long-lived access token, kept in your Mac's keychain.", symbol: "house"),
        "health": Info(summary: "The processor, memory, the startup disk, the battery's wear and the time since a restart in one ring, with what's worth a look in the panel. Measured on this Mac.", symbol: "heart.text.square"),
        "uptime": Info(summary: "How long the Mac has been on, and a nudge to restart after a week.", symbol: "power"),
        "network-info": Info(summary: "The network you're on, Wi-Fi signal, local address, gateway, DNS and VPN. Your public address is looked up only when you open the panel.", symbol: "wifi"),
        "speed-test": Info(summary: "Test download, upload, ping and jitter with speed.cloudflare.com, and keep your last results.", symbol: "speedometer"),
        "meetings": Info(summary: "A countdown ring to your next meeting and the time left in the one you're in, today's timeline, and a notch countdown with Join five minutes before.", symbol: "person.2"),
        "habits": Info(summary: "Up to five daily habits as rings that fill over the week, with streaks and a year grid. Kept only on this Mac.", symbol: "target"),
        "news": Info(summary: "Headlines from the news sites and blogs you choose (RSS and Atom, or just the site's address), taking turns on the dock; the last 20 in the panel.", symbol: "newspaper"),
        "air-quality": Info(summary: "The air quality index, PM2.5, ozone and pollen where you are, with the next day's trend (Open-Meteo, no key).", symbol: "aqi.medium"),
        "sky": Info(summary: "The moon's phase and the next full moon, sunrise, sunset and the golden hour, the length of the day, the planets up tonight, meteor showers and eclipses. Worked out on this Mac.", symbol: "moon.stars"),
        "crypto": Info(summary: "Bitcoin, Ethereum and more in dollars, euros or lira with the 24-hour change and a seven-day line (CoinGecko), and price alarms that ring in the notch.", symbol: "bitcoinsign.circle"),
        "holidays": Info(summary: "A countdown to the next public holiday in your country (Nager.Date) and to your own special days, like birthdays and anniversaries, with confetti in the notch on the day.", symbol: "gift"),
        "event-countdown": Info(summary: "Days left to the things you look forward to (a trip, a concert, an exam) with a progress ring, and a celebration in the notch on the day.", symbol: "star"),
        "pet": Info(summary: "A little pixel cat or dog that lives on your dock: pick its color and name, pet it for a heart, and now and then it takes a walk along the dock.", symbol: "pawprint"),
        "chance": Info(summary: "Roll dice, flip a coin or spin a wheel of your own options when you can't decide.", symbol: "dice"),
        "sports": Info(summary: "Live scores and the next match of the teams you follow (football and the NBA, from ESPN's public scoreboards) or the next Formula 1 race, with a notch alert for goals.", symbol: "sportscourt"),
        "drawing": Info(summary: "A small board to sketch on with colors, a highlighter, an eraser and undo; copy or save it as a PNG, or draw over the whole screen (Esc to finish).", symbol: "scribble.variable"),
        "battery": Info(summary: "Battery level and charging state of this Mac. macOS only.", symbol: "battery.75percent"),
        "shortcut": Info(summary: "Runs one of your Shortcuts with a click. macOS only.", symbol: "square.2.layers.3d"),
        "airdrop": Info(summary: "Drop files onto it to send them with AirDrop. macOS only.", symbol: "dot.radiowaves.up.forward"),
    ]
}
