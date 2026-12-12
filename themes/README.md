# DockHub themes

The theme store in DockHub (Settings › Appearance › Theme store) lists the themes in `index.json`.

A theme only changes the look: the theme (dark or light), Liquid Glass, the backdrop and tint, the size and layout
of the dock, the widget style, the running app indicator, the notch colors, and two colors (`tint`, the glass color
of the dock, and `accent`). Apps, widgets and other settings are never part of a theme.

## Share your theme

1. In DockHub, set the look you like and click **Share my theme** in Settings › Appearance.
2. It saves `your-theme.dockhub-theme` and a preview picture `your-theme.png`, and copies an entry for `index.json`.
3. Add both files to this folder, paste the entry into `index.json`, and open a pull request.

Anyone can also put a theme on without the store: **Load a theme file** in the same place.

## The file

```json
{
  "format": 1,
  "id": "midnight",
  "name": "Midnight",
  "author": "DockHub",
  "description": "Deep navy glass with a cool blue accent.",
  "settings": { "theme": "Dark", "backdrop": "Blur", "tintOpacity": 0.7 },
  "colors": { "tint": "#0E1630", "accent": "#6CA8FF" }
}
```

`id` is lower case letters, digits, dots and dashes, and must match the entry in `index.json`. Settings DockHub
doesn't know for themes are left out when it reads the file.
