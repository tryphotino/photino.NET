# Changelog

## 4.1.0

- Added `PhotinoMenu` for JSON-defined Windows, Linux and macOS menus. Install it in the main window’s `WindowCreated` handler. Use `Add`, `Remove`, and `SetEnabled` on the UI thread to update the menu. Call `Uninstall` to remove custom menus (tryphotino/photino.Native#42, tryphotino/photino.Native#43, tryphotino/photino.Native#44).
