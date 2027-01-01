using System.Runtime.InteropServices;

namespace Photino.NET;

/// <summary>Scope of the browser's smooth scrolling setting.</summary>
public enum PhotinoSmoothScrollingSupport
{
    None,
    CssOnly,
    Native
}

/// <summary>Immutable snapshot of supported operations. Support is independent of whether a setting is enabled or permission has been granted.</summary>
public sealed class PhotinoCapabilities
{
    // Match the append-only native Photino_GetCapabilities_v1 contract.
    [Flags]
    internal enum Feature : uint
    {
        None = 0,
        RuntimeTransparency = 1 << 0,
        UserZoom = 1 << 1,
        AutoFill = 1 << 2,
        WebObjects = 1 << 3,
        Profiles = 1 << 4,
        ApplicationIcon = 1 << 5,
        RuntimeSchemes = 1 << 6,
        NativeScrolling = 1 << 7,
        CssScrolling = 1 << 8,
        NativeHandle = 1 << 9,
        DisplayScale = 1 << 10,
        Menus = 1 << 11,
        Autoplay = 1 << 12,
        Notifications = 1 << 13,
        WindowFocus = 1 << 14,
        InputDialogs = 1 << 15
    }

    private readonly Feature _features;

    internal PhotinoCapabilities(Feature features, bool supportsLiveQuery = false)
    {
        _features = features;
        SupportsLiveQuery = supportsLiveQuery;
    }

    internal bool SupportsLiveQuery { get; }

    /// <summary>Whether the window background can be changed after startup. The page must also allow transparency.</summary>
    public bool SupportsRuntimeTransparency => Has(Feature.RuntimeTransparency);

    /// <summary>Whether ZoomEnabled controls user input independently of programmatic zoom.</summary>
    public bool SupportsUserZoomControl => Has(Feature.UserZoom);

    /// <summary>Whether selective, awaitable browser autofill clearing is available.</summary>
    public bool SupportsBrowserAutoFillClearing => Has(Feature.AutoFill);

    public bool SupportsWebObjects => Has(Feature.WebObjects);
    public bool SupportsInputDialogInterception => Has(Feature.InputDialogs);
    public bool SupportsBrowserProfiles => Has(Feature.Profiles);
    public bool SupportsApplicationIcon => Has(Feature.ApplicationIcon);

    /// <summary>Whether entirely new custom schemes can be registered after window creation.</summary>
    public bool SupportsRuntimeCustomSchemes => Has(Feature.RuntimeSchemes);

    public PhotinoSmoothScrollingSupport SmoothScrollingSupport => Has(Feature.NativeScrolling)
        ? PhotinoSmoothScrollingSupport.Native
        : Has(Feature.CssScrolling) ? PhotinoSmoothScrollingSupport.CssOnly : PhotinoSmoothScrollingSupport.None;

    public bool SupportsSmoothScrollingControl => SmoothScrollingSupport != PhotinoSmoothScrollingSupport.None;
    public bool SupportsNativeWindowHandle => Has(Feature.NativeHandle);
    public bool SupportsDisplayScaleFactor => Has(Feature.DisplayScale);
    public bool SupportsMenus => Has(Feature.Menus);
    public bool SupportsMediaAutoplayControl => Has(Feature.Autoplay);
    public bool SupportsNotificationControl => Has(Feature.Notifications);
    public bool SupportsWindowFocus => Has(Feature.WindowFocus);

    private bool Has(Feature feature) => (_features & feature) != 0;

    // Some earlier Unix libraries exported setters that did nothing. Require a known implementation
    // marker for those features rather than inferring support from the presence of a setter alone.
    internal static PhotinoCapabilities FromLegacyExports(OSPlatform platform, Func<string, bool> has, int macMajor)
    {
        var windows = platform == OSPlatform.Windows;
        var linux = platform == OSPlatform.Linux;
        var mac = platform == OSPlatform.OSX;
        if ((!windows && !linux && !mac) || !has("Photino_ctor")) return new(Feature.None);

        var flags = Feature.None;
        if (has("Photino_SetInputDialogHandler_v1")) flags |= Feature.InputDialogs;
        var milestone2 = has("Photino_SetTransparent_v1");
        if (milestone2 || (linux && has("Photino_SetTransparentEnabled"))) flags |= Feature.RuntimeTransparency;
        if ((windows || milestone2) && has("Photino_SetZoomEnabled")) flags |= Feature.UserZoom;
        if (windows && has("Photino_ClearBrowserAutoFill_win32_v1")) flags |= Feature.AutoFill;
        if (windows || ((linux || macMajor >= 14) && has("Photino_ctor_profile_v1"))) flags |= Feature.Profiles;
        if (has("Photino_SetWebObjectHandler_v1") && (!mac || macMajor >= 11)) flags |= Feature.WebObjects;
        if (mac && has("Photino_SetApplicationIcon_mac_v1")) flags |= Feature.ApplicationIcon;
        if (linux && has("Photino_AddCustomSchemeName")) flags |= Feature.RuntimeSchemes;
        if (!mac && has("Photino_GetSmoothScrollingEnabled")) flags |= Feature.NativeScrolling;
        if (mac && has("Photino_ctor_profile_v1")) flags |= Feature.CssScrolling;
        if (has(windows ? "Photino_getHwnd_win32" : "Photino_NativeWindowHandle_v1")) flags |= Feature.NativeHandle;
        if (has(windows ? "Photino_GetScreenDpi" : "Photino_DisplayScaleFactor_v1")) flags |= Feature.DisplayScale;
        if (has(mac ? "Photino_SetMenu_mac" : "Photino_SetMenu")) flags |= Feature.Menus;
        if ((!mac || milestone2) && has("Photino_GetMediaAutoplayEnabled")) flags |= Feature.Autoplay;
        if (has("Photino_ShowNotification")) flags |= Feature.Notifications;
        if (has("Photino_Focus")) flags |= Feature.WindowFocus;
        return new(flags);
    }
}
