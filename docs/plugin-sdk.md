# DockHub launcher plugins

Launcher plugins add commands to the quick launcher (Win+Alt+Space by default). A plugin is a folder with a `manifest.json` and one JavaScript file. It answers with lists and forms that DockHub draws in the launcher, so a plugin looks like the rest of DockHub without any UI code. No C#, no build step.

DockHub 1.3 ships four: **GitHub** (`gh`), **Color picker** (`color`), **Translate** (`tl`) and **Developer tools** (`dev`, `pw`). Their source is in [`plugins/`](../plugins), and it is the best place to start.

**Plugin API 1** is `window.dockhub` with `apiVersion` 1 and the manifest below. Within DockHub 1.x nothing in it is removed or changes meaning; new methods and fields may be added.

## How it works

- Each command in the manifest appears among the launcher's results. A **view** command opens the plugin's own mode: a chip with the command's name sits before the text box. As the user types, DockHub calls the command's handler again with the text (after a 150 ms pause) and shows what it returns.
- An **alias** opens a view command straight away: type `gh dockhub` and the GitHub search opens with `dockhub` as its query.
- An **action** command just runs and the launcher closes.
- Enter runs a result's first action, Ctrl+Enter its second. Esc clears the text, then goes back. Backspace in an empty box also goes back.
- The script runs in a hidden Microsoft Edge WebView2 page that has no window and nothing to show. It starts when a command is first used and stops after three idle minutes, so keep anything you need between runs in `dockhub.storage`.

## Manifest

```json
{
  "id": "com.example.weather",
  "name": "Weather",
  "version": "1.0.0",
  "author": "You",
  "description": "The forecast for any city.",
  "icon": "E706",
  "entry": "index.js",
  "minDockHubVersion": "1.3.0",
  "commands": [
    { "id": "forecast", "title": "Weather forecast", "subtitle": "Type a city", "keywords": "weather rain", "alias": "wx", "placeholder": "City" },
    { "id": "here", "title": "Weather here", "mode": "action", "icon": "E81D" }
  ],
  "settings": [
    { "key": "units", "type": "choice", "label": "Units", "options": ["metric", "imperial"], "default": "metric" },
    { "key": "apiKey", "type": "secret", "label": "API key" }
  ],
  "permissions": { "network": ["api.example.com"], "clipboard": false, "notifications": false, "screen": false },
  "files": []
}
```

| Field | Meaning |
| --- | --- |
| `id` | Lower-case letters, digits, dots and dashes, 3 to 64 characters. Reverse domain names keep ids unique. |
| `name`, `description`, `author` | Shown in Settings › Launcher plugins and in the store. |
| `version` | Like `1.2.0`. The store offers an update when its version is newer. |
| `icon` | A [Segoe Fluent Icons](https://learn.microsoft.com/windows/apps/design/style/segoe-fluent-icons-font) code such as `E706`, or one emoji. Commands and results without their own use it. |
| `entry` | The script, a `.js` file in the folder. It is loaded as an ES module, so it can `import` other files of the plugin. |
| `minDockHubVersion` | Older DockHub versions refuse the plugin instead of running it half working. |
| `commands` | 1 to 20. `id` (letters, digits, `.`, `_`, `-`), `title` (up to 60 characters), and optionally `subtitle`, `keywords` (more words to find it by), `icon`, `mode` (`view`, the default, or `action`), `alias` (1 to 12 lower-case letters or digits) and `placeholder` (the hint in the empty text box). |
| `settings` | Shown under the plugin's **Settings** button. `type` is `text`, `number`, `toggle`, `choice` (with `options`) or `secret`. Secrets are kept encrypted for the Windows account (DPAPI) and can't have a default. |
| `permissions` | What the plugin may use; the user sees the list before installing. `network`: hosts `dockhub.http.request` may reach (https only; `*.example.com` also covers `example.com`). `clipboard`, `notifications`, `screen`: see the API below. |
| `files` | Other files to download when the plugin is installed from the store (the entry is always included). |

## The API

```js
// @ts-check
/// <reference path="dockhub-plugin.d.ts" />

dockhub.command('forecast', async ({ query }) => {
  if (!query.trim()) return { items: [], emptyText: 'Type a city.' };
  const { units, apiKey } = await dockhub.settings.get();
  const answer = await dockhub.http.request({
    url: `https://api.example.com/forecast?q=${encodeURIComponent(query)}&units=${units}`,
    headers: { Authorization: 'Bearer ' + apiKey },
  });
  if (!answer.ok) throw new Error('The weather service answered ' + answer.status + '.');
  const days = JSON.parse(answer.body).days;
  return {
    items: days.map((day) => ({
      title: `${day.name}: ${day.summary}`,
      subtitle: `${day.low}° to ${day.high}°`,
      icon: day.rain ? '🌧️' : '☀️',
      accessory: day.rain ? day.rain + ' mm' : '',
      actions: [
        { type: 'open', title: 'Open the forecast', url: day.link },
        { type: 'copy', title: 'Copy', text: `${day.name}: ${day.summary}` },
      ],
    })),
  };
});
```

| Call | What it does |
| --- | --- |
| `dockhub.command(id, handler)` | Handles a manifest command. `handler({ query })` returns a view, or nothing to close the launcher. Throwing shows the error's message in the launcher. |
| `dockhub.action(id, handler)` | Handles `run` actions (`handler(value)`) and form submits (`handler(undefined, form)`, where `form` maps field ids to values). Answers like a command. |
| `dockhub.settings.get()` | The settings with the user's values (secrets decrypted). |
| `dockhub.settings.onChange(handler)` | Called when the user changes a setting while the plugin runs. |
| `dockhub.storage.get(key)`, `.set(key, value)` | JSON values saved on this PC for the plugin, up to 256 KB in all. |
| `dockhub.http.request({ url, method, headers, body })` | An https request to a host in `permissions.network`. Answers `{ status, ok, contentType, headers, body }`: `headers` has lower-case names (since 1.3.2, never cookies) and the body is text, up to 1 MB. DockHub sends a `User-Agent` unless you set one. No cookies, no redirects, 15 second timeout. `fetch` also works for those hosts, but is subject to CORS. |
| `dockhub.clipboard.copy(text)` | Needs `permissions.clipboard`. Copy actions don't need it. |
| `dockhub.notify({ title, body })` | A Windows notification. Needs `permissions.notifications`. |
| `dockhub.openUrl(url)` | Opens an http or https link, at most one every two seconds. Open actions are usually simpler. |
| `dockhub.screen.pickColor()` | Lets the user click anywhere on the screen and answers the color as `#RRGGBB` (or `null` after Esc). Needs `permissions.screen`. The launcher closes while picking. |
| `dockhub.language` | DockHub's language: `en`, `tr`, `de` or `es`. |

Every call that talks to DockHub returns a promise, and the whole API waits at most 20 seconds for a handler.

### Views

A **list**: `{ items, emptyText?, placeholder? }` (or with `type: 'list'`). Up to 200 items; each has a `title`, and optionally `subtitle`, `icon`, `accessory` (short text on the right) and up to 6 `actions`:

| Action | |
| --- | --- |
| `{ type: 'copy', text }` | Copies the text and closes the launcher. |
| `{ type: 'paste', text }` | Copies it, closes the launcher and presses Ctrl+V in the window behind it. |
| `{ type: 'open', url }` | Opens an http or https link. |
| `{ type: 'run', id, value? }` | Calls `dockhub.action(id)` with `value`; the launcher stays open and shows what it answers. |

Every action can have a `title`; without one the subtitle says "Copy", "Paste", "Open" or "Run".

A **form**: `{ type: 'form', title?, fields, submit, submitTitle? }`. Up to 12 fields of `type` `text` (the default), `textarea`, `choice` (with `options`) or `toggle`, each with an `id` and optionally a `label`, a `value` and a `placeholder`. Enter (Ctrl+Enter in a textarea) or the button calls `dockhub.action(submit)` with the values.

Returning `{ close: true }`, `null` or nothing closes the launcher.

## Safety

- The script can load only its own files. Other requests from the page are refused unless their host is in `permissions.network` (https and wss only).
- New windows, downloads and browser permissions (camera, location and so on) are always refused.
- Settings, storage and the plugin's on/off state are kept in `%AppData%\DockHub\plugins-data` on this PC. They are never synced or put in backups, so secrets stay on the PC.
- Before installing, DockHub shows what the plugin can use. An update asks again only when it wants something new.

## Trying and sharing a plugin

1. Open **Settings › Launcher plugins › Plugins folder › Open folder** and create a folder there (`%AppData%\DockHub\plugins\my-plugin`) with `manifest.json` and your script.
2. Click **Reload**. The plugin appears in the list and its commands in the launcher. After editing the script, click **Reload** again.
3. Copy [`sdk/types/dockhub-plugin.d.ts`](../sdk/types/dockhub-plugin.d.ts) next to the script for completion and type checks in VS Code.
4. To share it, zip the folder and rename the file to `.dockplugin`. Others install it with **Install from a file**.

To list a plugin in the store, open a pull request that adds its folder under [`plugins/`](../plugins) and an entry to [`plugins/index.json`](../plugins/index.json) (the same `id`, `name`, `version`, `description` and `icon`, and `folder`). The tests check that every folder there is valid and listed, and `node sdk/check-samples.mjs` type-checks the scripts. Plugins in the repository also ship with DockHub; a newer version from the store replaces the shipped one.
