# Changelog

## 5.0.0-alpha.6

*Alpha preview*

- Updated Photino.Native to 5.0.0-alpha.6 for smaller Windows, Linux and macOS runtime files. The managed API is unchanged.

## 5.0.0-alpha.5

*Alpha preview*

- Updated Photino.Native to 5.0.0-alpha.5 for Linux window decoration and drag fixes, Windows DPI and lifetime fixes, and macOS fullscreen stability. The managed API is unchanged.

## 5.0.0-alpha.4

*Alpha preview*

- Added `InputDialogRequested`, `RegisterInputDialogRequestedHandler` and `Capabilities.SupportsInputDialogInterception` for JavaScript alerts, confirmations and prompts. On Windows, unhandled requests use native fallback dialogs while subscribed.
- Check `PhotinoWindow.PlatformCapabilities` before startup or read `window.Capabilities` for a live window. For example, check `SupportsRuntimeTransparency` before calling `SetTransparent`. Support is independent of enabled settings and permissions. Read a fresh snapshot after browser startup or display changes. Older native libraries report estimated support from available exports.
- Added this changelog to Solution Items in Visual Studio.
- Call `SetBrowserProfile(applicationId)` before startup to opt into a persistent profile on Windows, Linux or macOS 14 and later. Children inherit the selection. The Windows path matches `SetWindowsBrowserProfile`. Existing data stays in place. Linux uses separate storage for different certificate policies.
- Check `PhotinoWindow.SupportsBrowserProfiles` and `PhotinoWindow.SupportsBrowserAutoFillClearing` for backend support. `TryClearBrowserAutoFillAsync()` returns false when selective clearing is unavailable, including on WebKit. Existing clearing methods retain their behavior.
- With an updated native build, `SetSmoothScrollingEnabled(false)` on macOS requests immediate CSS scrolling. Trackpad momentum and explicit JavaScript animations remain under system and page control.

- Read the current backing scale with `DisplayScaleFactor` and the borrowed HWND, GtkWindow* or NSWindow* with `NativeWindowHandle`. Use the handle on the UI thread only while the window is open. Existing `WindowHandle` and `ScreenDpi` behavior is unchanged.
- With matching native builds, toggle transparency on supported Windows and macOS desktops. Use a transparent HTML background. Set the macOS Dock icon with `SetMacApplicationIcon(path)` or pass null to restore the bundle icon.

- Linux window titles retain the full Unicode string. Disabled native notifications skip delivery on all desktop platforms.

- Use `SetWindowsBrowserProfile(applicationId)` to select a separate WebView2 folder. Existing defaults and explicit path settings remain available. No browser data is migrated.
- On Windows, `ClearBrowserAutoFillAsync()` awaits completion with a matching native build. The fluent method reports failures through `CallbackFailed` when supported and retains its original behavior with older native builds.
- Desktop web object handler failures raise `CallbackFailed` locally. JavaScript continues to receive a generic error.

- Closing handlers can safely call `Close()` without reentering the same close request. Windows child startup errors raise `CallbackFailed`.
- Cancellation skips queued work and preserves results once work begins. Windows rejects new custom schemes after startup while allowing additional handlers for registered schemes and built-in interception.
- File dialog filters reject empty names, delimiters and embedded null characters.

- Native callback failures now raise `CallbackFailed`. A failed close handler cancels closing. Startup errors retain their original cause, and default logs omit application content.
- Window creation rejects recursion, includes schemes registered in `WindowCreating` and validates final settings. Closed windows reject configuration changes.
- Async messages and dialogs run inline on the owning thread. Cancellation can prevent queued calls from starting. Native dialogs remain modal.
- Custom scheme registration is synchronized. Responses default to a 64 MiB limit per request, configurable with `MaxCustomSchemeResponseBytes`.
- Embedded icons use independent temporary files cleaned up on replacement or close. Missing monitors and invalid dialog filters now produce explicit errors.

- Linux and macOS windows now release native resources on close and reject dispatch after shutdown. Use the matching Photino.Native build for lifecycle support and startup diagnostics.
- SetWidth, SetHeight and SetSize now take effect at startup without requiring SetUseOsDefaultSize(false). Explicitly enabling OS sizing still overrides the requested dimensions.

<a id="410"></a>

- Added `PhotinoMenu` for JSON-defined Windows, Linux and macOS menus. Install it in the main window’s `WindowCreated` handler. Use `Add`, `Remove`, and `SetEnabled` on the UI thread to update the menu. Call `Uninstall` to remove custom menus (tryphotino/photino.Native#42, tryphotino/photino.Native#43, tryphotino/photino.Native#44).
- Call `SetSingleInstanceMode(true)` before `WaitForClose()` to skip duplicate launches. Supply a message to show a native warning, or an `instanceId` to distinguish apps or documents. Multi-instance launches remain enabled by default (tryphotino/photino.Native#111).
- Call `PhotinoWindow.FocusWindow()` after window creation to request focus from the UI thread or a background callback. Requires a Photino.Native build with `Photino_Focus` (tryphotino/photino.Native#158).
- Windows now reuses callbacks for cross-thread `Invoke` calls to limit native memory growth in long-running applications that send frequent web messages (tryphotino/photino.Native#171).

## 5.0.0-alpha.3

- Added .NET 10 and 11 support alongside .NET 8 and 9 and updated Photino.Native to 5.0.0-alpha.3.
