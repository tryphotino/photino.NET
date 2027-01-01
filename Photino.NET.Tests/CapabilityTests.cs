using System.Runtime.InteropServices;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Photino.NET.Tests;

[TestClass]
public class CapabilityTests
{
    [TestMethod]
    public void StartupQueriesAreIndependentOfWindowSettings()
    {
        var platform = PhotinoWindow.PlatformCapabilities;
        var window = new PhotinoWindow().SetZoomEnabled(false).SetNotificationsEnabled(false).SetSmoothScrollingEnabled(false);
        Assert.AreSame(platform, window.Capabilities);
        Assert.AreSame(platform, new PhotinoWindow().Capabilities);
        Assert.IsFalse(window.ZoomEnabled);
        Assert.IsFalse(window.NotificationsEnabled);
        Assert.IsFalse(window.SmoothScrollingEnabled);
    }

    [TestMethod]
    public void MissingOrUnrelatedLibrariesReportNoSupport()
    {
        var missing = PhotinoCapabilities.FromLegacyExports(OSPlatform.Windows, name => name != "Photino_ctor", 0);
        Assert.IsFalse(missing.SupportsRuntimeTransparency);
        Assert.IsFalse(missing.SupportsBrowserProfiles);
        Assert.IsFalse(missing.SupportsNativeWindowHandle);
        Assert.IsFalse(missing.SupportsBrowserAutoFillClearing);
        Assert.IsFalse(missing.SupportsSmoothScrollingControl);
    }

    [TestMethod]
    public void LegacyUnixStubsDoNotAdvertiseUnsupportedSettings()
    {
        HashSet<string> exports = ["Photino_ctor", "Photino_SetZoomEnabled", "Photino_SetTransparentEnabled", "Photino_GetSmoothScrollingEnabled",
            "Photino_GetMediaAutoplayEnabled", "Photino_ClearBrowserAutoFill", "Photino_SetMenu_mac"];
        var mac = PhotinoCapabilities.FromLegacyExports(OSPlatform.OSX, exports.Contains, 14);
        Assert.IsFalse(mac.SupportsRuntimeTransparency);
        Assert.IsFalse(mac.SupportsUserZoomControl);
        Assert.IsFalse(mac.SupportsMediaAutoplayControl);
        Assert.IsFalse(mac.SupportsBrowserAutoFillClearing);
        Assert.IsFalse(mac.SupportsSmoothScrollingControl);
        Assert.IsTrue(mac.SupportsMenus);

        var linux = PhotinoCapabilities.FromLegacyExports(OSPlatform.Linux, exports.Contains, 0);
        Assert.IsTrue(linux.SupportsRuntimeTransparency);
        Assert.IsFalse(linux.SupportsUserZoomControl);
        Assert.IsFalse(linux.SupportsMenus);
        Assert.AreEqual(PhotinoSmoothScrollingSupport.Native, linux.SmoothScrollingSupport);
    }

    [TestMethod]
    public void PreviousMacBuildRespectsOsVersionAndCssScope()
    {
        var older = PhotinoCapabilities.FromLegacyExports(OSPlatform.OSX, _ => true, 13);
        var current = PhotinoCapabilities.FromLegacyExports(OSPlatform.OSX, _ => true, 14);
        Assert.IsFalse(older.SupportsBrowserProfiles);
        Assert.IsTrue(current.SupportsBrowserProfiles);
        Assert.IsTrue(current.SupportsRuntimeTransparency);
        Assert.IsTrue(current.SupportsUserZoomControl);
        Assert.IsTrue(current.SupportsApplicationIcon);
        Assert.AreEqual(PhotinoSmoothScrollingSupport.CssOnly, current.SmoothScrollingSupport);
        Assert.IsFalse(current.SupportsRuntimeCustomSchemes);
    }

    [TestMethod]
    public void PreviousWindowsBuildRequiresSpecificExports()
    {
        HashSet<string> exports = ["Photino_ctor", "Photino_getHwnd_win32", "Photino_GetScreenDpi", "Photino_SetZoomEnabled", "Photino_SetTransparentEnabled"];
        var legacy = PhotinoCapabilities.FromLegacyExports(OSPlatform.Windows, exports.Contains, 0);
        Assert.IsTrue(legacy.SupportsNativeWindowHandle);
        Assert.IsTrue(legacy.SupportsDisplayScaleFactor);
        Assert.IsTrue(legacy.SupportsUserZoomControl);
        Assert.IsFalse(legacy.SupportsRuntimeTransparency);
        Assert.IsFalse(legacy.SupportsBrowserAutoFillClearing);
        Assert.IsFalse(legacy.SupportsApplicationIcon);
    }
}
