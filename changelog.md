# Changelog

## 5.0.0-alpha.3

- Linux and macOS windows now release native resources on close and reject dispatch after shutdown. Use the matching Photino.Native build for lifecycle support and startup diagnostics.
- SetWidth, SetHeight and SetSize now take effect at startup without requiring SetUseOsDefaultSize(false). Explicitly enabling OS sizing still overrides the requested dimensions.
- Added .NET 10 and 11 support alongside .NET 8 and 9 and updated Photino.Native to 5.0.0-alpha.3.

## 4.1.0

- Added `PhotinoMenu` for JSON-defined Windows, Linux and macOS menus. Install it in the main window’s `WindowCreated` handler. Use `Add`, `Remove`, and `SetEnabled` on the UI thread to update the menu. Call `Uninstall` to remove custom menus (tryphotino/photino.Native#42, tryphotino/photino.Native#43, tryphotino/photino.Native#44).
- Call `SetSingleInstanceMode(true)` before `WaitForClose()` to skip duplicate launches. Supply a message to show a native warning, or an `instanceId` to distinguish apps or documents. Multi-instance launches remain enabled by default (tryphotino/photino.Native#111).
- Call `PhotinoWindow.FocusWindow()` after window creation to request focus from the UI thread or a background callback. Requires a Photino.Native build with `Photino_Focus` (tryphotino/photino.Native#158).
- Windows now reuses callbacks for cross-thread `Invoke` calls to limit native memory growth in long-running applications that send frequent web messages (tryphotino/photino.Native#171).
