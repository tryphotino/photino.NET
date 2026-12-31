# Changelog

## 4.1.0

- Call `PhotinoWindow.FocusWindow()` after window creation to request focus from the UI thread or a background callback. Requires a Photino.Native build with `Photino_Focus` (tryphotino/photino.Native#158).
