# Changelog

## 4.1.0

- Call `SetSingleInstanceMode(true)` before `WaitForClose()` to skip duplicate launches. Supply a message to show a native warning, or an `instanceId` to distinguish apps or documents. Multi-instance launches remain enabled by default (tryphotino/photino.Native#111).
- Call `PhotinoWindow.FocusWindow()` after window creation to request focus from the UI thread or a background callback. Requires a Photino.Native build with `Photino_Focus` (tryphotino/photino.Native#158).
- Windows now reuses callbacks for cross-thread `Invoke` calls to limit native memory growth in long-running applications that send frequent web messages (tryphotino/photino.Native#171).
