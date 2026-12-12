# Notch activities for apps and scripts

Since DockHub 1.3, other apps, scripts and web widgets can show their own **live activities** in the notch: a title, a line of detail, a progress bar, a countdown or a stopwatch, and up to two buttons. They can also raise a short **alert**. Users turn this off with *Settings › Appearance › Media notch › Activities from apps and scripts*.

There are three ways in:

| Way | For | Needs |
|---|---|---|
| Command line | Scripts, build tools, scheduled tasks | DockHub running |
| Local HTTP API | Apps in any language | *Local notch API* on, and the token |
| Web widget API | DockHub web widgets | `permissions.activities` in the manifest |

## What an activity holds

| Field | Meaning |
|---|---|
| `id` | Letters, digits, `.`, `_` and `-`, up to 64 characters. Starting an activity with an id that already exists updates it. |
| `title` | Up to 60 characters. Required when starting. |
| `detail` | A second line, up to 140 characters. |
| `icon` | A Segoe Fluent Icons code such as `E7C3` (E000 to F8FF), or one character such as an emoji. |
| `progress` | 0 to 100. Shown as a bar and a percentage. |
| `countdown` | Seconds, up to 7 days. The notch counts down to zero. |
| `stopwatch` | `true` counts up from the moment it starts. An activity is a countdown or a stopwatch, not both. |
| `seconds` (or `ttl`) | How long the activity stays without updates: 2 hours by default, at most 24 hours. For an alert, how long it shows (8 seconds by default). |
| `buttons` | Up to two `{ "label", "url" }` pairs. Labels up to 24 characters; links must be `http` or `https`. |
| `source` | The app's name, shown to the user. |

Updates only change the fields they send: an update with `progress` keeps the title, detail and countdown. At most eight activities from apps are kept; the oldest goes first. Countdowns come first in the notch, then the activity updated last, then stopwatches.

## Command line

```bash
DockHub.exe activity start --id build --title "Building" --detail "Release, x64" --icon E7C3 --progress 0
DockHub.exe activity update --id build --progress 60
DockHub.exe activity end --id build
DockHub.exe activity alert --title "Build finished" --detail "No errors" --button "Open log=https://ci.example.com/run/42"
```

Other options: `--countdown 300`, `--stopwatch`, `--seconds 600`, `--source "My script"`. Without `--id`, activities use `default` (and alerts `alert`).

The command hands the request to the running DockHub and exits with:

- `0`: shown;
- `1`: the request is wrong (the reason is printed);
- `2`: DockHub isn't running.

## Local HTTP API

Turn on *Settings › Appearance › Media notch › Local notch API* and press *Copy token*. The server listens on `http://127.0.0.1:47821` only (never the network); the port can be changed with `notchApiPort` in the settings file. *New token* makes a new one, and apps with the old one stop working.

Every request needs the token, as `Authorization: Bearer <token>` or `X-DockHub-Token: <token>`. Send your app's name in `X-DockHub-Source`. Bodies are JSON, up to 16 KB.

| Request | Does |
|---|---|
| `POST /v1/activities` | Starts an activity, or updates it if the id exists. |
| `PATCH /v1/activities/{id}` | Updates an activity. `404` if there is none. |
| `DELETE /v1/activities/{id}` | Ends an activity. |
| `POST /v1/alerts` | Shows an alert. |
| `GET /v1/activities` | Lists the activities apps show now. |

Answers are `{ "ok": true }` with `200`, or `{ "error": "…" }` with `400` (wrong request), `401` (no or wrong token), `403` (activities are turned off, or the `Host` header isn't local) or `404`.

```bash
curl -X POST http://127.0.0.1:47821/v1/activities \
  -H "Authorization: Bearer $DOCKHUB_TOKEN" -H "X-DockHub-Source: Backup" \
  -d '{"id":"backup","title":"Backing up","detail":"Photos","progress":10}'
```

```bash
curl -X PATCH http://127.0.0.1:47821/v1/activities/backup -H "Authorization: Bearer $DOCKHUB_TOKEN" -d '{"progress":75}'
```

```powershell
$headers = @{ Authorization = "Bearer $env:DOCKHUB_TOKEN" }
Invoke-RestMethod -Method Post -Uri http://127.0.0.1:47821/v1/alerts -Headers $headers `
  -ContentType application/json -Body '{"title":"Tests passed","seconds":6}'
```

## Web widgets

Add `"activities": true` to the manifest's `permissions`; the install prompt says *Show live activities in the notch*. See [`widget-sdk.md`](widget-sdk.md#notch-activities). A widget's ids are its own: two widgets (or two copies of one) can both use `main`. Its activities end when the widget is removed.

## Safety

- Buttons only open web links in the default browser. DockHub checks the link again when the button is pressed.
- The HTTP server only accepts connections from `127.0.0.1` with a local `Host` header, so a web page can't reach it through DNS tricks, and it never reads cookies.
- The token is stored in `%AppData%\DockHub\notch-api-token.txt` and isn't synced to other PCs.
