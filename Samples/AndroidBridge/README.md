# Photino Android bridge sample

Build the sample with .NET 10, the Android workload, a compatible JDK, and the Android SDK. Start an Android emulator with a modern system WebView. Pass its adb serial to the smoke test:

```powershell
./Test-Emulator.ps1 -Serial emulator-5554 -Sdk $env:ANDROID_HOME -JavaSdk $env:JAVA_HOME
```

The Activity loads HTML and ES modules from the APK over a virtual HTTPS origin. Import `/photino-android.js` before using `window.external`, and import `app` from `/photino-objects.js` for explicitly registered methods. A WebMessagePort transferred to the main document with an exact target origin carries both string messages and object calls. The host retires the channel at navigation and dispatches against the origin bound to that channel.

The test installs the APK and checks for a result tied to that launch. Passing requires a Unicode string round trip, a successful settings object call, and a second bundled page at another HTTPS origin receiving a method denial. The Activity also checks that the denied call never entered the C# handler.
