# DockHub widget store

The widgets in DockHub 2.0's store are designs made in its no-code widget designer, listed in `widgets.json`.
A design is data, never code: one public JSON address to read and up to six lines that show values from it.

To add yours:

1. Make the widget in DockHub (Settings, Widgets, Designer) and copy its share code, or its JSON.
2. Add an entry to `widgets.json`: a unique `id` (letters, digits and `-`), `name`, `author`, a one-line
   `description` and the `design`.
3. Open a pull request. The address must be a public https API that needs no key and allows the refresh time you set.

DockHub checks every entry when it loads the store: addresses on this computer or the home network are refused,
and an entry that isn't a valid design is left out.
