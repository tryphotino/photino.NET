using System.Drawing;
using System.Runtime.InteropServices;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Threading.Tasks;

namespace Photino.NET;

public partial class PhotinoWindow
{
    //PRIVATE FIELDS
    /// <summary>
    /// Parameters sent to Photino.Native to start a new instance of a Photino.Native window.
    /// </summary>
    /// <param name="Resizable">Indicates whether the window is resizable.</param>
    /// <param name="ContextMenuEnabled">Specifies whether the context menu is enabled.</param>
    /// <param name="ZoomEnabled">Specifies whether the user zoom is enabled.</param>
    /// <param name="CustomSchemeNames">An array of strings representing custom scheme names.</param>
    /// <param name="DevToolsEnabled">Specifies whether developer tools are enabled.</param>
    /// <param name="GrantBrowserPermissions">Indicates whether browser permissions are granted.</param>
    /// <param name="TemporaryFilesPath">Defines the path for temporary files.</param>
    /// <param name="Title">Sets the title of the window.</param>
    /// <param name="UseOsDefaultLocation">Specifies whether the window should use the OS default location.</param>
    /// <param name="UseOsDefaultSize">Indicates whether the window should use the OS default size.</param>
    /// <param name="Zoom">Sets the zoom level for the window.</param>
    private PhotinoNativeParameters _startupParameters = new()
    {
        Resizable = true,   //These values can't be initialized within the struct itself. Set required defaults.
        ContextMenuEnabled = true,
        ZoomEnabled = true,
        CustomSchemeNames = new string[16],
        DevToolsEnabled = true,
        GrantBrowserPermissions = true,
        UserAgent = "Photino WebView",
        MediaAutoplayEnabled = true,
        FileSystemAccessEnabled = true,
        WebSecurityEnabled = true,
        JavascriptClipboardAccessEnabled = true,
        MediaStreamEnabled = true,
        SmoothScrollingEnabled = true,
        IgnoreCertificateErrorsEnabled = false,
        NotificationsEnabled = true,
        TemporaryFilesPath = IsWindowsPlatform
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Photino")
            : null,
        Title = "Photino",
        UseOsDefaultLocation = true,
        UseOsDefaultSize = true,
        Zoom = 100,
        MaxHeight = int.MaxValue,
        MaxWidth = int.MaxValue,
    };

    private bool _hasExplicitSizePolicy;

    //Pointers to the type and instance.
    private static IntPtr _nativeType = IntPtr.Zero;
    private IntPtr _nativeInstance;
    private InputDialogCallback _inputDialogCallback;
    private EventHandler<InputDialogEventArgs> _inputDialogHandlers;
    private string _singleInstanceName;
    private string _duplicateMessage;
    private readonly int _managedThreadId;

    //There can only be 1 message loop for all windows.
    [ThreadStatic] private static bool _messageLoopIsStarted;
    [ThreadStatic] private static List<PhotinoWindow> _windowsOnThread;
    private IntPtr _dispatchHandle;
    private InvokeCallback _childCleanup;
    private string _macApplicationIcon;
    private string _browserProfileKey;
    private bool _hasMacApplicationIcon;
    private readonly Dictionary<AutoFillCompletion, TaskCompletionSource> _pendingAutoFill = new();
    private static readonly Lazy<bool> _hasUnixLifetime = new(HasUnixLifetime);
    private static readonly Lazy<PhotinoCapabilities> _platformCapabilities = new(DiscoverPlatformCapabilities);
    private readonly Stack<WindowsDispatch> _availableDispatches = new();
    private volatile bool _closed;
    private bool _creating;

    internal static Monitor RequireMainMonitor(IReadOnlyList<Monitor> monitors) =>
        monitors.Count > 0 ? monitors[0] : throw new InvalidOperationException("No display monitors are currently available.");

    private void ThrowIfClosed() => ObjectDisposedException.ThrowIf(_closed, this);

    //READ ONLY PROPERTIES
    /// <summary>
    /// Indicates whether the current platform is Windows.
    /// </summary>
    /// <value>
    /// <c>true</c> if the current platform is Windows; otherwise, <c>false</c>.
    /// </value>
    public static bool IsWindowsPlatform => RuntimeInformation.IsOSPlatform(OSPlatform.Windows);

    /// <summary>
    /// Indicates whether the current platform is MacOS.
    /// </summary>
    /// <value>
    /// <c>true</c> if the current platform is MacOS; otherwise, <c>false</c>.
    /// </value>
    public static bool IsMacOsPlatform => RuntimeInformation.IsOSPlatform(OSPlatform.OSX);

    /// <summary>
    /// Indicates the version of MacOS
    /// </summary>
    public static Version MacOsVersion => IsMacOsPlatform ? Version.Parse(RuntimeInformation.OSDescription.Split(' ')[1]) : null;

    /// <summary>
    /// Indicates whether the current platform is Linux.
    /// </summary>
    /// <value>
    /// <c>true</c> if the current platform is Linux; otherwise, <c>false</c>.
    /// </value>
    public static bool IsLinuxPlatform => RuntimeInformation.IsOSPlatform(OSPlatform.Linux);

    /// <summary>
    /// Represents a property that gets the handle of the native window on a Windows platform. 
    /// </summary>
    /// <remarks>
    /// Only available on the Windows platform. 
    /// If this property is accessed from a non-Windows platform, a PlatformNotSupportedException will be thrown.
    /// If this property is accessed before the window is initialized, an ApplicationException will be thrown.
    /// </remarks>
    /// <value>
    /// The handle of the native window. The value is of type <see cref="IntPtr"/>.
    /// </value>
    /// <exception cref="System.ApplicationException">Thrown when the window is not initialized yet.</exception>
    /// <exception cref="System.PlatformNotSupportedException">Thrown when accessed from a non-Windows platform.</exception>
    public IntPtr WindowHandle
    {
        get
        {
            if (IsWindowsPlatform)
            {
                if (_nativeInstance == IntPtr.Zero)
                    throw new ApplicationException("The Photino window is not initialized yet");

                var handle = IntPtr.Zero;
                Invoke(() => handle = Photino_getHwnd_win32(_nativeInstance));
                return handle;
            }
            else
                throw new PlatformNotSupportedException($"{nameof(WindowHandle)} is only supported on Windows.");
        }
    }

    /// <summary>Backend support before creating a window. No browser or native window is created by this query.</summary>
    public static PhotinoCapabilities PlatformCapabilities => _platformCapabilities.Value;

    /// <summary>Returns a snapshot of feature support. Before creation this returns PlatformCapabilities.</summary>
    /// <remarks>Once open, the window checks the desktop and browser runtime on its UI thread. Query again after the browser is ready or the display changes.</remarks>
    public PhotinoCapabilities Capabilities
    {
        get
        {
            ThrowIfClosed();
            var platform = PlatformCapabilities;
            if (_nativeInstance == IntPtr.Zero || !platform.SupportsLiveQuery) return platform;
            return ReadWindowValue(instance => new PhotinoCapabilities(Photino_GetCapabilities_v1(instance), true));
        }
    }

    private static PhotinoCapabilities DiscoverPlatformCapabilities()
    {
        if (!NativeLibrary.TryLoad(DLL_NAME, typeof(PhotinoWindow).Assembly, null, out var library)) return new(PhotinoCapabilities.Feature.None);
        try
        {
            bool HasExport(string name) => NativeLibrary.TryGetExport(library, name, out _);
            if (HasExport(nameof(Photino_GetCapabilities_v1))) return new(Photino_GetCapabilities_v1(IntPtr.Zero), true);

            var platform = IsWindowsPlatform ? OSPlatform.Windows : IsLinuxPlatform ? OSPlatform.Linux : IsMacOsPlatform ? OSPlatform.OSX : default;
            var macMajor = OperatingSystem.IsMacOSVersionAtLeast(14) ? 14 : OperatingSystem.IsMacOSVersionAtLeast(11) ? 11 : 0;
            return PhotinoCapabilities.FromLegacyExports(platform, HasExport, macMajor);
        }
        finally
        {
            NativeLibrary.Free(library);
        }
    }

    /// <summary>Borrowed HWND on Windows, GtkWindow* on Linux or NSWindow* on macOS.</summary>
    /// <remarks>Use only on the window thread while the window is open. Do not release the native object. The Linux pointer is not an X11 or Wayland identifier.</remarks>
    public IntPtr NativeWindowHandle => ReadWindowValue(instance =>
    {
        var handle = IsWindowsPlatform ? Photino_getHwnd_win32(instance) : Photino_NativeWindowHandle_v1(instance);
        return handle != IntPtr.Zero ? handle : throw new ObjectDisposedException(nameof(PhotinoWindow));
    });

    /// <summary>Current window backing pixels per logical unit. A value of 1 means 100% scale. GTK 3 reports integer scale factors.</summary>
    public double DisplayScaleFactor => ReadWindowValue(instance =>
    {
        var scale = IsWindowsPlatform ? Photino_GetScreenDpi(instance) / 96d : Photino_DisplayScaleFactor_v1(instance);
        return scale > 0 && double.IsFinite(scale) ? scale : throw new InvalidOperationException("Display scale is unavailable.");
    });

    private T ReadWindowValue<T>(Func<IntPtr, T> read)
    {
        ThrowIfClosed();
        if (_nativeInstance == IntPtr.Zero) throw new InvalidOperationException("Create the window before reading native window information.");
        T result = default;
        Invoke(() => result = WithNativeFeature(() => read(_nativeInstance)));
        return result;
    }

    private static T WithNativeFeature<T>(Func<T> call)
    {
        try
        {
            return call();
        }
        catch (EntryPointNotFoundException error)
        {
            throw new PlatformNotSupportedException("This operation requires a newer Photino.Native library.", error);
        }
    }

    /// <summary>
    /// Gets list of information for each monitor from the native window.
    /// This property represents a list of Monitor objects associated to each display monitor.
    /// </summary>
    /// <remarks>
    /// If called when the native instance of the window is not initialized, it will throw an ApplicationException.
    /// </remarks>
    /// <exception cref="ApplicationException">Thrown when the native instance of the window is not initialized.</exception>
    /// <returns>
    /// A read-only list of Monitor objects representing information about each display monitor.
    /// </returns>
    public IReadOnlyList<Monitor> Monitors
    {
        get
        {
            if (_nativeInstance == IntPtr.Zero)
                throw new ApplicationException("The Photino window hasn't been initialized yet.");

            List<Monitor> monitors = new();

            int callback(in NativeMonitor monitor)
            {
                try
                {
                    monitors.Add(new Monitor(monitor));
                    return 1;
                }
                catch (Exception ex)
                {
                    ReportCallbackFailure(ex);
                    return 0;
                }
            }

            Invoke(() => Photino_GetAllMonitors(_nativeInstance, callback));

            return monitors;
        }
    }

    /// <summary>
    /// Retrieves the primary monitor information from the native window instance.
    /// </summary>
    /// <exception cref="ApplicationException"> Thrown when the window hasn't been initialized yet. </exception>
    /// <returns>
    /// Returns a Monitor object representing the main monitor. The main monitor is the first monitor in the list of available monitors.
    /// </returns>
    public Monitor MainMonitor
    {
        get
        {
            if (_nativeInstance == IntPtr.Zero)
                throw new ApplicationException("The Photino window hasn't been initialized yet.");

            return RequireMainMonitor(Monitors);
        }
    }

    /// <summary>
    /// Gets the dots per inch (DPI) for the primary display from the native window.
    /// </summary>
    /// <exception cref="ApplicationException">
    /// An ApplicationException is thrown if the window hasn't been initialized yet.
    /// </exception>
    public uint ScreenDpi
    {
        get
        {
            if (_nativeInstance == IntPtr.Zero)
                throw new ApplicationException("The Photino window hasn't been initialized yet.");

            uint dpi = 0;
            Invoke(() => dpi = Photino_GetScreenDpi(_nativeInstance));
            return dpi;
        }
    }

    /// <summary>
    /// Gets a unique GUID to identify the native window.
    /// </summary>
    /// <remarks>
    /// This property is not currently utilized by the Photino framework.
    /// </remarks>
    public Guid Id { get; } = Guid.NewGuid();

    //READ-WRITE PROPERTIES
    /// <summary>
    /// When true, the native window will appear centered on the screen. By default, this is set to false.
    /// </summary>
    /// <exception cref="ApplicationException">
    /// Thrown if trying to set value after native window is initalized.
    /// </exception>
    public bool Centered
    {
        get
        {
            if (_nativeInstance == IntPtr.Zero)
                return _startupParameters.CenterOnInitialize;
            return false;
        }
        set
        {
            ThrowIfClosed();
            if (_nativeInstance == IntPtr.Zero)
            {
                if (_startupParameters.CenterOnInitialize != value)
                    _startupParameters.CenterOnInitialize = value;
            }
            else if (value)
                Invoke(() => Photino_Center(_nativeInstance));
        }
    }

    /// <summary>
    /// Gets or sets a value indicating whether the native window should be chromeless.
    /// When true, the native window will appear without a title bar or border.
    /// By default, this is set to false.
    /// </summary>
    /// <exception cref="ApplicationException">
    /// Thrown if trying to set value after native window is initalized.
    /// </exception>
    /// <remarks>
    /// The user has to supply titlebar, border, dragging and resizing manually.
    /// </remarks>
    public bool Chromeless
    {
        get
        {
            return _startupParameters.Chromeless;
        }
        set
        {
            ThrowIfClosed();
            if (_nativeInstance == IntPtr.Zero)
            {
                if (_startupParameters.Chromeless != value)
                    _startupParameters.Chromeless = value;
            }
            else
                throw new ApplicationException("Chromeless can only be set before the native window is instantiated.");
        }
    }

    /// <summary>
    /// When true, the native window and browser control can be displayed with transparent background.
    /// Html document's body background must have alpha-based value.
    /// WebView2 on Windows can only be fully transparent or fully opaque.
    /// By default, this is set to false.
    /// </summary>
    /// <exception cref="PlatformNotSupportedException">The native runtime cannot change transparency for this window.</exception>
    public bool Transparent
    {
        get
        {
            if (_nativeInstance == IntPtr.Zero)
                return _startupParameters.Transparent;

            var enabled = false;
            Invoke(() => Photino_GetTransparentEnabled(_nativeInstance, out enabled));
            return enabled;
        }
        set
        {
            ThrowIfClosed();
            if (Transparent != value)
            {
                if (_nativeInstance == IntPtr.Zero)
                    _startupParameters.Transparent = value;
                else if (IsLinuxPlatform)
                    Invoke(() => Photino_SetTransparentEnabled(_nativeInstance, value));
                else
                    Invoke(() =>
                    {
                        if (WithNativeFeature(() => Photino_SetTransparent_v1(_nativeInstance, value ? 1 : 0)) == 0)
                            throw new PlatformNotSupportedException("Window transparency is unavailable on this desktop or browser runtime.");
                    });
            }
        }
    }

    /// <summary>
    /// When true, the user can access the browser control's context menu.
    /// By default, this is set to true.
    /// </summary>
    public bool ContextMenuEnabled
    {
        get
        {
            if (_nativeInstance == IntPtr.Zero)
                return _startupParameters.ContextMenuEnabled;

            var enabled = false;
            Invoke(() => Photino_GetContextMenuEnabled(_nativeInstance, out enabled));
            return enabled;
        }
        set
        {
            ThrowIfClosed();
            if (ContextMenuEnabled != value)
            {
                if (_nativeInstance == IntPtr.Zero)
                    _startupParameters.ContextMenuEnabled = value;
                else
                    Invoke(() => Photino_SetContextMenuEnabled(_nativeInstance, value));
            }
        }
    }

    /// <summary>
    /// When true, the user can zoom.
    /// By default, this is set to true.
    /// </summary>
    public bool ZoomEnabled
    {
        get
        {
            if (_nativeInstance == IntPtr.Zero)
                return _startupParameters.ZoomEnabled;

            var enabled = false;
            Invoke(() => Photino_GetZoomEnabled(_nativeInstance, out enabled));
            return enabled;
        }
        set
        {
            ThrowIfClosed();
            if (ZoomEnabled != value)
            {
                if (_nativeInstance == IntPtr.Zero)
                    _startupParameters.ZoomEnabled = value;
                else
                    Invoke(() => Photino_SetZoomEnabled(_nativeInstance, value));
            }
        }
    }

    /// <summary>
    /// When true, the user can access the browser control's developer tools.
    /// By default, this is set to true.
    /// </summary>
    public bool DevToolsEnabled
    {
        get
        {
            if (_nativeInstance == IntPtr.Zero)
                return _startupParameters.DevToolsEnabled;

            var enabled = false;
            Invoke(() => Photino_GetDevToolsEnabled(_nativeInstance, out enabled));
            return enabled;
        }
        set
        {
            ThrowIfClosed();
            if (DevToolsEnabled != value)
            {
                if (_nativeInstance == IntPtr.Zero)
                    _startupParameters.DevToolsEnabled = value;
                else
                    Invoke(() => Photino_SetDevToolsEnabled(_nativeInstance, value));
            }
        }
    }

    public bool MediaAutoplayEnabled
    {
        get
        {
            if (_nativeInstance == IntPtr.Zero)
                return _startupParameters.MediaAutoplayEnabled;

            var enabled = false;
            Invoke(() => Photino_GetMediaAutoplayEnabled(_nativeInstance, out enabled));
            return enabled;
        }
        set
        {
            ThrowIfClosed();
            if (MediaAutoplayEnabled != value)
            {
                if (_nativeInstance == IntPtr.Zero)
                    _startupParameters.MediaAutoplayEnabled = value;
                else
                    throw new ApplicationException("MediaAutoplayEnabled can only be set before the native window is instantiated.");
            }
        }
    }

    public string UserAgent
    {
        get
        {
            if (_nativeInstance == IntPtr.Zero)
                return _startupParameters.UserAgent;

            var userAgent = string.Empty;
            Invoke(() =>
            {
                var ptr = Photino_GetUserAgent(_nativeInstance);
                userAgent = Marshal.PtrToStringAuto(ptr);
            });
            return userAgent;
        }
        set
        {
            ThrowIfClosed();
            if (UserAgent != value)
            {
                if (_nativeInstance == IntPtr.Zero)
                    _startupParameters.UserAgent = value;
                else
                    throw new ApplicationException("UserAgent can only be set before the native window is instantiated.");
            }
        }
    }

    public bool FileSystemAccessEnabled
    {
        get
        {
            if (_nativeInstance == IntPtr.Zero)
                return _startupParameters.FileSystemAccessEnabled;

            var enabled = false;
            Invoke(() => Photino_GetFileSystemAccessEnabled(_nativeInstance, out enabled));
            return enabled;
        }
        set
        {
            ThrowIfClosed();
            if (FileSystemAccessEnabled != value)
            {
                if (_nativeInstance == IntPtr.Zero)
                    _startupParameters.FileSystemAccessEnabled = value;
                else
                    throw new ApplicationException("FileSystemAccessEnabled can only be set before the native window is instantiated.");
            }
        }
    }

    public bool WebSecurityEnabled
    {
        get
        {
            if (_nativeInstance == IntPtr.Zero)
                return _startupParameters.WebSecurityEnabled;

            var enabled = true;
            Invoke(() => Photino_GetWebSecurityEnabled(_nativeInstance, out enabled));
            return enabled;
        }
        set
        {
            ThrowIfClosed();
            if (WebSecurityEnabled != value)
            {
                if (_nativeInstance == IntPtr.Zero)
                    _startupParameters.WebSecurityEnabled = value;
                else
                    throw new ApplicationException("WebSecurityEnabled can only be set before the native window is instantiated.");
            }
        }
    }

    public bool JavascriptClipboardAccessEnabled
    {
        get
        {
            if (_nativeInstance == IntPtr.Zero)
                return _startupParameters.JavascriptClipboardAccessEnabled;

            var enabled = true;
            Invoke(() => Photino_GetJavascriptClipboardAccessEnabled(_nativeInstance, out enabled));
            return enabled;
        }
        set
        {
            ThrowIfClosed();
            if (JavascriptClipboardAccessEnabled != value)
            {
                if (_nativeInstance == IntPtr.Zero)
                    _startupParameters.JavascriptClipboardAccessEnabled = value;
                else
                    throw new ApplicationException("JavascriptClipboardAccessEnabled can only be set before the native window is instantiated.");
            }
        }
    }

    public bool MediaStreamEnabled
    {
        get
        {
            if (_nativeInstance == IntPtr.Zero)
                return _startupParameters.MediaStreamEnabled;

            var enabled = true;
            Invoke(() => Photino_GetMediaStreamEnabled(_nativeInstance, out enabled));
            return enabled;
        }
        set
        {
            ThrowIfClosed();
            if (MediaStreamEnabled != value)
            {
                if (_nativeInstance == IntPtr.Zero)
                    _startupParameters.MediaStreamEnabled = value;
                else
                    throw new ApplicationException("MediaStreamEnabled can only be set before the native window is instantiated.");
            }
        }
    }

    public bool SmoothScrollingEnabled
    {
        get
        {
            if (_nativeInstance == IntPtr.Zero)
                return _startupParameters.SmoothScrollingEnabled;

            var enabled = false;
            Invoke(() => Photino_GetSmoothScrollingEnabled(_nativeInstance, out enabled));
            return enabled;
        }
        set
        {
            ThrowIfClosed();
            if (SmoothScrollingEnabled != value)
            {
                if (_nativeInstance == IntPtr.Zero)
                    _startupParameters.SmoothScrollingEnabled = value;
                else
                    throw new ApplicationException("SmoothScrollingEnabled can only be set before the native window is instantiated.");
            }
        }
    }

    public bool IgnoreCertificateErrorsEnabled
    {
        get
        {
            if (_nativeInstance == IntPtr.Zero)
                return _startupParameters.IgnoreCertificateErrorsEnabled;

            var enabled = false;
            Invoke(() => Photino_GetIgnoreCertificateErrorsEnabled(_nativeInstance, out enabled));
            return enabled;
        }
        set
        {
            ThrowIfClosed();
            if (IgnoreCertificateErrorsEnabled != value)
            {
                if (_nativeInstance == IntPtr.Zero)
                    _startupParameters.IgnoreCertificateErrorsEnabled = value;
                else
                    throw new ApplicationException("IgnoreCertificateErrorsEnabled can only be set before the native window is instantiated.");
            }
        }
    }

    public bool NotificationsEnabled
    {
        get
        {
            if (_nativeInstance == IntPtr.Zero || !IsWindowsPlatform)
                return _startupParameters.NotificationsEnabled;

            var enabled = false;
            Invoke(() => Photino_GetNotificationsEnabled(_nativeInstance, out enabled));
            return enabled;
        }
        set
        {
            ThrowIfClosed();
            if (NotificationsEnabled != value)
            {
                if (_nativeInstance == IntPtr.Zero)
                    _startupParameters.NotificationsEnabled = value;
                else
                    throw new ApplicationException("NotificationsEnabled can only be set before the native window is instantiated.");
            }
        }
    }


    /// <summary>
    /// This property returns or sets the fullscreen status of the window.
    /// When set to true, the native window will cover the entire screen, similar to kiosk mode.
    /// By default, this is set to false.
    /// </summary>
    public bool FullScreen
    {
        get
        {
            if (_nativeInstance == IntPtr.Zero)
                return _startupParameters.FullScreen;

            var fullScreen = false;
            Invoke(() => Photino_GetFullScreen(_nativeInstance, out fullScreen));
            return fullScreen;
        }
        set
        {
            ThrowIfClosed();
            if (FullScreen != value)
            {
                if (_nativeInstance == IntPtr.Zero)
                    _startupParameters.FullScreen = value;
                else
                    Invoke(() => Photino_SetFullScreen(_nativeInstance, value));
            }
        }
    }

    ///<summary>
    /// Gets or Sets whether the native browser control grants all requests for access to local resources
    /// such as the users camera and microphone. By default, this is set to true.
    /// </summary>
    /// <remarks>
    /// This only works on Windows.
    /// </remarks>
    public bool GrantBrowserPermissions
    {
        get
        {
            if (_nativeInstance == IntPtr.Zero)
                return _startupParameters.GrantBrowserPermissions;

            var grant = false;
            Invoke(() => Photino_GetGrantBrowserPermissions(_nativeInstance, out grant));
            return grant;
        }
        set
        {
            ThrowIfClosed();
            if (GrantBrowserPermissions != value)
            {
                if (_nativeInstance == IntPtr.Zero)
                    _startupParameters.GrantBrowserPermissions = value;
                else
                    throw new ApplicationException("GrantBrowserPermissions can only be set before the native window is instantiated.");
            }
        }
    }

    /// /// <summary>
    /// Gets or Sets the Height property of the native window in pixels. 
    /// Default value is 0.
    /// </summary>
    /// <seealso cref="UseOsDefaultSize" />
    public int Height
    {
        get => Size.Height;
        set
        {
            ThrowIfClosed();
            var currentSize = Size;
            if (currentSize.Height != value)
                Size = new Size(currentSize.Width, value);
        }
    }

    private string _iconFile;
    /// <summary>
    /// Gets or sets the icon file for the native window title bar.
    /// The file must be located on the local machine and cannot be a URL. The default is none.
    /// </summary>
    /// <remarks>
    /// This only works on Windows and Linux.
    /// </remarks>
    /// <value>
    /// The file path to the icon.
    /// </value>
    /// <exception cref="System.ArgumentException">Icon file: {value} does not exist.</exception>
    public string IconFile
    {
        get => _iconFile;
        set
        {
            ThrowIfClosed();
            if (_iconFile != value)
            {
                if (!File.Exists(value))
                {
                    var absolutePath = Path.GetFullPath(value, AppContext.BaseDirectory);
                    if (!File.Exists(absolutePath))
                        throw new ArgumentException($"Icon file: {value} does not exist.");
                    value = absolutePath;
                }

                ApplyIcon(value, null);
            }
        }
    }

    /// <summary>Sets the application-wide macOS Dock icon. Pass null to restore the bundle icon. Other platforms ignore this option.</summary>
    /// <remarks>Independent of IconFile. Before startup the image is loaded when the window is created.</remarks>
    public PhotinoWindow SetMacApplicationIcon(string iconFile)
    {
        ThrowIfClosed();
        if (!IsMacOsPlatform) return this;
        var path = iconFile == null ? null : Path.GetFullPath(iconFile, AppContext.BaseDirectory);
        if (path != null && !File.Exists(path)) throw new FileNotFoundException("Application icon not found.", path);
        if (_nativeInstance == IntPtr.Zero)
        {
            _macApplicationIcon = path;
            _hasMacApplicationIcon = true;
        }
        else
            Invoke(() => ApplyMacApplicationIcon(path));
        return this;
    }

    private static void ApplyMacApplicationIcon(string path)
    {
        if (WithNativeFeature(() => Photino_SetApplicationIcon_mac_v1(path)) == 0)
            throw new InvalidOperationException("AppKit could not apply the application icon.");
    }

    private void ApplyIcon(string path, TemporaryIcon icon)
    {
        void Apply()
        {
            ThrowIfClosed();
            if (_nativeInstance == IntPtr.Zero)
                _startupParameters.WindowIconFile = path;
            else
                Photino_SetIconFile(_nativeInstance, path);

            _iconFile = path;
            if (_temporaryIcon?.FileName == path) return;
            _temporaryIcon?.Dispose();
            _temporaryIcon = icon;
        }

        if (_nativeInstance == IntPtr.Zero)
            Apply();
        else
            Invoke(Apply);
    }

    /// <summary>
    /// Gets or sets the native window Left (X) and Top coordinates (Y) in pixels.
    /// Default is 0,0 which means the window will be aligned to the top left edge of the screen.
    /// </summary>
    /// <seealso cref="UseOsDefaultLocation" />
    public Point Location
    {
        get
        {
            if (_nativeInstance == IntPtr.Zero)
                return new Point(_startupParameters.Left, _startupParameters.Top);

            var left = 0;
            var top = 0;
            Invoke(() => Photino_GetPosition(_nativeInstance, out left, out top));
            return new Point(left, top);
        }
        set
        {
            ThrowIfClosed();
            if (Location != value)
            {
                if (_nativeInstance == IntPtr.Zero)
                {
                    _startupParameters.Left = value.X;
                    _startupParameters.Top = value.Y;
                }
                else
                    Invoke(() => Photino_SetPosition(_nativeInstance, value.X, value.Y));
            }
        }
    }

    /// <summary>
    /// Gets or sets the native window Left (X) coordinate in pixels.
    /// This represents the horizontal position of the window relative to the screen.
    /// Default value is 0 which means the window will be aligned to the left edge of the screen.
    /// </summary>
    /// <seealso cref="UseOsDefaultLocation" />
    public int Left
    {
        get => Location.X;
        set
        {
            ThrowIfClosed();
            if (Location.X != value)
                Location = new Point(value, Location.Y);
        }
    }

    /// <summary>
    /// Gets or sets whether the native window is maximized.
    /// Default is false.
    /// </summary>
    public bool Maximized
    {
        get
        {
            if (_nativeInstance == IntPtr.Zero)
                return _startupParameters.Maximized;

            bool maximized = false;
            Invoke(() => Photino_GetMaximized(_nativeInstance, out maximized));
            return maximized;
        }
        set
        {
            ThrowIfClosed();
            if (Maximized != value)
            {
                if (_nativeInstance == IntPtr.Zero)
                    _startupParameters.Maximized = value;
                else
                    Invoke(() => Photino_SetMaximized(_nativeInstance, value));
            }
        }
    }

    ///<summary>Gets or set the maximum size of the native window in pixels.</summary>
    public Point MaxSize
    {
        get => new Point(MaxWidth, MaxHeight);
        set
        {
            ThrowIfClosed();
            if (MaxSize == value)
                return;
            if (_nativeInstance != IntPtr.Zero)
                Invoke(() => Photino_SetMaxSize(_nativeInstance, value.X, value.Y));

            _startupParameters.MaxWidth = value.X;
            _startupParameters.MaxHeight = value.Y;
        }
    }

    public int MaxHeight
    {
        get => _startupParameters.MaxHeight;
        set => MaxSize = new Point(MaxWidth, value);
    }

    public int MaxWidth
    {
        get => _startupParameters.MaxWidth;
        set => MaxSize = new Point(value, MaxHeight);
    }

    /// <summary>
    /// Gets or sets whether the native window is minimized (hidden).
    /// Default is false.
    /// </summary>
    public bool Minimized
    {
        get
        {
            if (_nativeInstance == IntPtr.Zero)
                return _startupParameters.Minimized;

            bool minimized = false;
            Invoke(() => Photino_GetMinimized(_nativeInstance, out minimized));
            return minimized;
        }
        set
        {
            ThrowIfClosed();
            if (Minimized != value)
            {
                if (_nativeInstance == IntPtr.Zero)
                    _startupParameters.Minimized = value;
                else
                    Invoke(() => Photino_SetMinimized(_nativeInstance, value));
            }
        }
    }

    ///<summary>Gets or set the minimum size of the native window in pixels.</summary>
    public Point MinSize
    {
        get => new Point(MinWidth, MinHeight);
        set
        {
            ThrowIfClosed();
            if (MinSize == value)
                return;
            if (_nativeInstance != IntPtr.Zero)
                Invoke(() => Photino_SetMinSize(_nativeInstance, value.X, value.Y));

            _startupParameters.MinWidth = value.X;
            _startupParameters.MinHeight = value.Y;
        }
    }

    public int MinHeight
    {
        get => _startupParameters.MinHeight;
        set => MinSize = new Point(MinWidth, value);
    }

    public int MinWidth
    {
        get => _startupParameters.MinWidth;
        set => MinSize = new Point(value, MinHeight);
    }

    private readonly PhotinoWindow _dotNetParent;
    /// <summary>
    /// Gets the reference to parent PhotinoWindow instance.
    /// This property can only be set in the constructor and it is optional.
    /// </summary>
    public PhotinoWindow Parent { get { return _dotNetParent; } }

    /// <summary>
    /// Gets or sets whether the native window can be resized by the user.
    /// Default is true.
    /// </summary>
    public bool Resizable
    {
        get
        {
            if (_nativeInstance == IntPtr.Zero)
                return _startupParameters.Resizable;

            var resizable = false;
            Invoke(() => Photino_GetResizable(_nativeInstance, out resizable));
            return resizable;
        }
        set
        {
            ThrowIfClosed();
            if (Resizable != value)
            {
                if (_nativeInstance == IntPtr.Zero)
                    _startupParameters.Resizable = value;
                else
                    Invoke(() => Photino_SetResizable(_nativeInstance, value));
            }
        }
    }

    /// <summary>
    /// Gets or sets the native window Size. This represents the width and the height of the window in pixels.
    /// The default Size is 0,0.
    /// </summary>
    /// <seealso cref="UseOsDefaultSize"/>
    public Size Size
    {
        get
        {
            if (_nativeInstance == IntPtr.Zero)
                return new Size(_startupParameters.Width, _startupParameters.Height);

            var width = 0;
            var height = 0;
            Invoke(() => Photino_GetSize(_nativeInstance, out width, out height));
            return new Size(width, height);
        }
        set
        {
            ThrowIfClosed();
            if (Size != value)
            {
                if (_nativeInstance == IntPtr.Zero)
                {
                    _startupParameters.Height = value.Height;
                    _startupParameters.Width = value.Width;
                    if (!_hasExplicitSizePolicy) _startupParameters.UseOsDefaultSize = value.Width <= 0 && value.Height <= 0;
                }
                else
                    Invoke(() => Photino_SetSize(_nativeInstance, value.Width, value.Height));
            }
        }
    }

    /// <summary>
    /// Gets or sets platform specific initialization parameters for the native browser control on startup.
    /// Default is none.
    ///WINDOWS: WebView2 specific string. Space separated.
    ///https://peter.sh/experiments/chromium-command-line-switches/
    ///https://learn.microsoft.com/en-us/dotnet/api/microsoft.web.webview2.core.corewebview2environmentoptions.additionalbrowserarguments?view=webview2-dotnet-1.0.1938.49&viewFallbackFrom=webview2-dotnet-1.0.1901.177view%3Dwebview2-1.0.1901.177
    ///https://www.chromium.org/developers/how-tos/run-chromium-with-flags/        
    ///LINUX: Webkit2Gtk specific string. Enter parameter names and values as JSON string. 
    ///e.g. { "set_enable_encrypted_media": true }
    ///https://webkitgtk.org/reference/webkit2gtk/2.5.1/WebKitSettings.html
    ///https://lazka.github.io/pgi-docs/WebKit2-4.0/classes/Settings.html
    ///MAC: Webkit specific string. Enter parameter names and values as JSON string.
    ///e.g. { "minimumFontSize": 8 }
    ///https://developer.apple.com/documentation/webkit/wkwebviewconfiguration?language=objc
    ///https://developer.apple.com/documentation/webkit/wkpreferences?language=objc
    /// </summary>
    public string BrowserControlInitParameters
    {
        get
        {
            return _startupParameters.BrowserControlInitParameters;
        }
        set
        {
            ThrowIfClosed();
            if (_startupParameters.BrowserControlInitParameters != value)
            {
                if (_nativeInstance == IntPtr.Zero)
                    _startupParameters.BrowserControlInitParameters = value;
                else
                    throw new ApplicationException($"{nameof(BrowserControlInitParameters)} cannot be changed after Photino Window is initialized");
            }
        }
    }

    /// <summary>
    /// Gets or sets an HTML string that the browser control will render when initialized.
    /// Default is none.
    /// </summary>
    /// <remarks>
    /// Either StartString or StartUrl must be specified.
    /// </remarks>
    /// <seealso cref="StartUrl" />
    /// <exception cref="ApplicationException">
    /// Thrown if trying to set value after native window is initalized.
    /// </exception>
    public string StartString
    {
        get
        {
            return _startupParameters.StartString;
        }
        set
        {
            ThrowIfClosed();
            if (_startupParameters.StartString != value)
            {
                if (_nativeInstance != IntPtr.Zero)
                    throw new ApplicationException($"{nameof(StartString)} cannot be changed after Photino Window is initialized");
                LoadRawString(value);
            }
        }
    }

    /// <summary>
    /// Gets or sets an URL that the browser control will navigate to when initialized.
    /// Default is none.
    /// </summary>
    /// <remarks>
    /// Either StartString or StartUrl must be specified.
    /// </remarks>
    /// <seealso cref="StartString" />
    /// <exception cref="ApplicationException">
    /// Thrown if trying to set value after native window is initalized.
    /// </exception>
    public string StartUrl
    {
        get
        {
            return _startupParameters.StartUrl;
        }
        set
        {
            ThrowIfClosed();
            if (_startupParameters.StartUrl != value)
            {
                if (_nativeInstance != IntPtr.Zero)
                    throw new ApplicationException($"{nameof(StartUrl)} cannot be changed after Photino Window is initialized");
                Load(value);
            }
        }
    }

    /// <summary>
    /// Gets or sets the local path to store temp files for browser control.
    /// Default is the user's AppDataLocal folder.
    /// </summary>
    /// <remarks>
    /// Only available on Windows.
    /// </remarks>
    /// <exception cref="ApplicationException">
    /// Thrown if platform is not Windows.
    /// </exception>
    public string TemporaryFilesPath
    {
        get
        {
            return _startupParameters.TemporaryFilesPath;
        }
        set
        {
            ThrowIfClosed();
            var tfp = _startupParameters.TemporaryFilesPath;
            if (tfp != value)
            {
                if (_nativeInstance != IntPtr.Zero)
                    throw new ApplicationException($"{nameof(tfp)} cannot be changed after Photino Window is initialized");
                _startupParameters.TemporaryFilesPath = value;
                if (IsWindowsPlatform) _browserProfileKey = null;
            }
        }
    }

    /// <summary>
    /// Gets or sets the registration Id for doing toast notifications.
    /// Default is to use the window title.
    /// </summary>
    /// <remarks>
    /// Only available on Windows.
    /// </remarks>
    /// <exception cref="ApplicationException">
    /// Thrown if platform is not Windows.
    /// </exception>
    public string NotificationRegistrationId
    {
        get
        {
            return _startupParameters.NotificationRegistrationId;
        }
        set
        {
            ThrowIfClosed();
            var nri = _startupParameters.NotificationRegistrationId;
            if (nri != value)
            {
                if (_nativeInstance != IntPtr.Zero)
                    throw new ApplicationException($"{nameof(nri)} cannot be changed after Photino Window is initialized");
                _startupParameters.NotificationRegistrationId = value;
            }
        }
    }

    /// <summary>
    /// Gets or sets the native window title.
    /// Default is "Photino".
    /// </summary>
    public string Title
    {
        get
        {
            if (_nativeInstance == IntPtr.Zero)
                return _startupParameters.Title;

            var title = string.Empty;
            Invoke(() =>
            {
                var ptr = Photino_GetTitle(_nativeInstance);
                title = Marshal.PtrToStringAuto(ptr);
            });
            return title;
        }
        set
        {
            ThrowIfClosed();
            ArgumentNullException.ThrowIfNull(value);
            if (Title != value)
            {
                if (_nativeInstance == IntPtr.Zero)
                    _startupParameters.Title = value;
                else
                    Invoke(() => Photino_SetTitle(_nativeInstance, value));
            }
        }
    }

    /// <summary>
    /// Gets or sets the native window Top (Y) coordinate in pixels.
    /// Default is 0.
    /// </summary>
    /// <seealso cref="UseOsDefaultLocation"/>
    public int Top
    {
        get => Location.Y;
        set
        {
            ThrowIfClosed();
            if (Location.Y != value)
                Location = new Point(Location.X, value);
        }
    }

    /// <summary>
    /// Gets or sets whether the native window is always at the top of the z-order.
    /// Default is false.
    /// </summary>
    public bool Topmost
    {
        get
        {
            if (_nativeInstance == IntPtr.Zero)
                return _startupParameters.Topmost;

            var topmost = false;
            Invoke(() => Photino_GetTopmost(_nativeInstance, out topmost));
            return topmost;
        }
        set
        {
            ThrowIfClosed();
            if (Topmost != value)
            {
                if (_nativeInstance == IntPtr.Zero)
                    _startupParameters.Topmost = value;
                else
                    Invoke(() => Photino_SetTopmost(_nativeInstance, value));
            }
        }
    }

    /// <summary>
    /// When true the native window starts up at the OS Default location.
    /// Default is true.
    /// </summary>
    /// <remarks>
    /// Overrides Left (X) and Top (Y) properties.
    /// </remarks>
    /// <exception cref="ApplicationException">
    /// Thrown if trying to set value after native window is initalized.
    /// </exception>
    public bool UseOsDefaultLocation
    {
        get
        {
            return _startupParameters.UseOsDefaultLocation;
        }
        set
        {
            ThrowIfClosed();
            if (_nativeInstance == IntPtr.Zero)
            {
                if (UseOsDefaultLocation != value)
                    _startupParameters.UseOsDefaultLocation = value;
            }
            else
                throw new ApplicationException("UseOsDefaultLocation can only be set before the native window is instantiated.");
        }
    }

    /// <summary>
    /// When true the native window starts at the OS Default size.
    /// Default is true.
    /// </summary>
    /// <remarks>
    /// Setting a positive Width or Height disables automatic sizing unless UseOsDefaultSize is explicitly set to true.
    /// </remarks>
    /// <exception cref="ApplicationException">
    /// Thrown if trying to set value after native window is initalized.
    /// </exception>
    public bool UseOsDefaultSize
    {
        get
        {
            return _startupParameters.UseOsDefaultSize;
        }
        set
        {
            ThrowIfClosed();
            if (_nativeInstance == IntPtr.Zero)
            {
                _hasExplicitSizePolicy = true;
                _startupParameters.UseOsDefaultSize = value;
            }
            else
                throw new ApplicationException("UseOsDefaultSize can only be set before the native window is instantiated.");
        }
    }

    /// <summary>
    /// Gets or sets handlers for WebMessageReceived event.
    /// Set assigns a new handler to the event.
    /// </summary>
    /// <seealso cref="WebMessageReceived"/>
    public EventHandler<string> WebMessageReceivedHandler
    {
        get
        {
            return WebMessageReceived;
        }
        set
        {
            ThrowIfClosed();
            WebMessageReceived += value;
        }
    }

    /// <summary>
    /// Gets or Sets the native window width in pixels.
    /// Default is 0.
    /// </summary>
    /// <seealso cref="UseOsDefaultSize"/>
    public int Width
    {
        get => Size.Width;
        set
        {
            ThrowIfClosed();
            var currentSize = Size;
            if (currentSize.Width != value)
                Size = new Size(value, currentSize.Height);
        }
    }

    /// <summary>
    /// Gets or sets the handlers for WindowClosing event.
    /// Set assigns a new handler to the event.
    /// </summary>
    /// <seealso cref="WindowClosing" />
    public NetClosingDelegate WindowClosingHandler
    {
        get
        {
            return WindowClosing;
        }
        set
        {
            ThrowIfClosed();
            WindowClosing += value;
        }
    }

    /// <summary>
    /// Gets or sets handlers for WindowCreating event.
    /// Set assigns a new handler to the event.
    /// </summary>
    /// <seealso cref="WindowCreating"/>
    public EventHandler WindowCreatingHandler
    {
        get
        {
            return WindowCreating;
        }
        set
        {
            ThrowIfClosed();
            WindowCreating += value;
        }
    }

    /// <summary>
    /// Gets or sets handlers for WindowCreated event.
    /// Set assigns a new handler to the event.
    /// </summary>
    /// <seealso cref="WindowCreated"/>
    public EventHandler WindowCreatedHandler
    {
        get
        {
            return WindowCreated;
        }
        set
        {
            ThrowIfClosed();
            WindowCreated += value;
        }
    }

    /// <summary>
    /// Gets or sets handlers for WindowLocationChanged event.
    /// Set assigns a new handler to the event.
    /// </summary>
    /// <seealso cref="WindowLocationChanged"/>
    public EventHandler<Point> WindowLocationChangedHandler
    {
        get
        {
            return WindowLocationChanged;
        }
        set
        {
            ThrowIfClosed();
            WindowLocationChanged += value;
        }
    }

    /// <summary>
    /// Gets or sets handlers for WindowSizeChanged event.
    /// Set assigns a new handler to the event.
    /// </summary>
    /// <seealso cref="WindowSizeChanged"/>
    public EventHandler<Size> WindowSizeChangedHandler
    {
        get
        {
            return WindowSizeChanged;
        }
        set
        {
            ThrowIfClosed();
            WindowSizeChanged += value;
        }
    }

    /// <summary>
    /// Gets or sets handlers for WindowFocusIn event.
    /// Set assigns a new handler to the event.
    /// </summary>
    /// <seealso cref="WindowFocusIn"/>
    public EventHandler WindowFocusInHandler
    {
        get
        {
            return WindowFocusIn;
        }
        set
        {
            ThrowIfClosed();
            WindowFocusIn += value;
        }
    }

    /// <summary>
    /// Gets or sets handlers for WindowFocusOut event.
    /// Set assigns a new handler to the event.
    /// </summary>
    /// <seealso cref="WindowFocusOut"/>
    public EventHandler WindowFocusOutHandler
    {
        get
        {
            return WindowFocusOut;
        }
        set
        {
            ThrowIfClosed();
            WindowFocusOut += value;
        }
    }

    /// <summary>
    /// Gets or sets handlers for WindowMaximized event.
    /// Set assigns a new handler to the event.
    /// </summary>
    /// <seealso cref="WindowMaximized"/>
    public EventHandler WindowMaximizedHandler
    {
        get
        {
            return WindowMaximized;
        }
        set
        {
            ThrowIfClosed();
            WindowMaximized += value;
        }
    }

    /// <summary>
    /// Gets or sets handlers for WindowRestored event.
    /// Set assigns a new handler to the event.
    /// </summary>
    /// <seealso cref="WindowRestored"/>
    public EventHandler WindowRestoredHandler
    {
        get
        {
            return WindowRestored;
        }
        set
        {
            ThrowIfClosed();
            WindowRestored += value;
        }
    }

    /// <summary>
    /// Gets or sets handlers for WindowMinimized event.
    /// Set assigns a new handler to the event.
    /// </summary>
    /// <seealso cref="WindowMinimized"/>
    public EventHandler WindowMinimizedHandler
    {
        get
        {
            return WindowMinimized;
        }
        set
        {
            ThrowIfClosed();
            WindowMinimized += value;
        }
    }

    /// <summary>
    /// Gets or sets the native browser control <see cref="PhotinoWindow.Zoom"/>.
    /// Default is 100.
    /// </summary>
    /// <example>100 = 100%, 50 = 50%</example>
    public int Zoom
    {
        get
        {
            if (_nativeInstance == IntPtr.Zero)
                return _startupParameters.Zoom;

            var zoom = 0;
            Invoke(() => Photino_GetZoom(_nativeInstance, out zoom));
            return zoom;
        }
        set
        {
            ThrowIfClosed();
            if (Zoom != value)
            {
                if (_nativeInstance == IntPtr.Zero)
                    _startupParameters.Zoom = value;
                else
                    Invoke(() => Photino_SetZoom(_nativeInstance, value));
            }
        }
    }

    /// <summary>
    /// Gets or sets the logging verbosity to standard output (Console/Terminal).
    /// 0 = Critical Only
    /// 1 = Critical and Warning
    /// 2 = Verbose
    /// >2 = All Details
    /// Default is 2.
    /// </summary>
    public int LogVerbosity
    {
        get => _logVerbosity;
        set
        {
            ThrowIfClosed();
            _logVerbosity = value;
        }
    }

    private int _logVerbosity = 2;

    //CONSTRUCTOR
    /// <summary>
    /// Initializes a new instance of the PhotinoWindow class.
    /// </summary>
    /// <remarks>
    /// This class represents a native window with a native browser control taking up the entire client area.
    /// If a parent window is specified, this window will be created as a child of the specified parent window.
    /// </remarks>
    /// <param name="parent">The parent PhotinoWindow. This is optional and defaults to null.</param>
    public PhotinoWindow(PhotinoWindow parent = null)
    {
        _dotNetParent = parent;
        if (parent?._browserProfileKey != null)
        {
            _browserProfileKey = parent._browserProfileKey;
            if (IsWindowsPlatform) _startupParameters.TemporaryFilesPath = parent.TemporaryFilesPath;
        }
        _managedThreadId = Environment.CurrentManagedThreadId;


        //This only has to be done once
        if (_nativeType == IntPtr.Zero)
            _nativeType = NativeLibrary.GetMainProgramHandle();

        //Wire up handlers from C++ to C#
        _startupParameters.ClosingHandler = OnWindowClosing;
        _startupParameters.ResizedHandler = OnSizeChanged;
        _startupParameters.MaximizedHandler = OnMaximized;
        _startupParameters.RestoredHandler = OnRestored;
        _startupParameters.MinimizedHandler = OnMinimized;
        _startupParameters.MovedHandler = OnLocationChanged;
        _startupParameters.FocusInHandler = OnFocusIn;
        _startupParameters.FocusOutHandler = OnFocusOut;
        _startupParameters.WebMessageReceivedHandler = OnWebMessageReceived;
        _startupParameters.CustomSchemeHandler = HandleCustomScheme;
    }

    //FLUENT METHODS FOR INITIALIZING STARTUP PARAMETERS FOR NEW WINDOWS
    //CAN ALSO BE CALLED AFTER INITIALIZATION TO SET VALUES
    //ONE OF THESE 3 METHODS *MUST* BE CALLED PRIOR TO CALLING WAITFORCLOSE() OR CREATECHILDWINDOW()

    // Each delegate marshalled to native code needs a reverse P/Invoke thunk.
    // Reuse it only after synchronous dispatch returns, including for nested calls.
    private sealed class WindowsDispatch
    {
        public WindowsDispatch() => Callback = Run;

        public InvokeCallback Callback { get; }
        public Action Work { get; set; }

        private void Run() => Work();
    }

    private void InvokeOnWindows(Action dispatch)
    {
        WindowsDispatch slot;
        lock (_availableDispatches)
            slot = _availableDispatches.TryPop(out var available) ? available : new WindowsDispatch();

        try
        {
            slot.Work = dispatch;
            if (Photino_InvokeWindow_win32_v1(_dispatchHandle, _nativeInstance, slot.Callback) == 0)
                throw new ObjectDisposedException(nameof(PhotinoWindow));
        }
        finally
        {
            slot.Work = null;
            lock (_availableDispatches)
                _availableDispatches.Push(slot);
        }
    }

    /// <summary>
    /// Dispatches an Action to the UI thread if called from another thread.
    /// </summary>
    /// <returns>
    /// Returns the current <see cref="PhotinoWindow"/> instance.
    /// </returns>
    /// <param name="workItem">The delegate encapsulating a method / action to be executed in the UI thread.</param>
    public PhotinoWindow Invoke(Action workItem)
    {
        ArgumentNullException.ThrowIfNull(workItem);
        ObjectDisposedException.ThrowIf(_closed, this);
        // If we're already on the UI thread, no need to dispatch
        if (Environment.CurrentManagedThreadId == _managedThreadId)
        {
            if (_closed || (_nativeInstance != IntPtr.Zero && !IsNativeWindowOpen()))
                throw new ObjectDisposedException(nameof(PhotinoWindow));
            workItem();
        }
        else
        {
            if (_nativeInstance == IntPtr.Zero)
                throw new InvalidOperationException("The window must be initialized before dispatching to its UI thread.");

            ExceptionDispatchInfo failure = null;
            void Dispatch()
            {
                try { ObjectDisposedException.ThrowIf(_closed, this); workItem(); }
                catch (Exception ex) { failure = ExceptionDispatchInfo.Capture(ex); }
            }
            if (IsWindowsPlatform)
                InvokeOnWindows(Dispatch);
            else if (!_hasUnixLifetime.Value)
                Photino_Invoke(_nativeInstance, Dispatch);
            else if (Photino_InvokeWindow_unix_v1(_dispatchHandle, Dispatch) == 0)
                throw new ObjectDisposedException(nameof(PhotinoWindow));
            failure?.Throw();
        }
        return this;
    }

    /// <summary>
    /// Loads a specified <see cref="Uri"/> into the browser control.
    /// </summary>
    /// <returns>
    /// Returns the current <see cref="PhotinoWindow"/> instance.
    /// </returns>
    /// <remarks>
    /// Load() or LoadString() must be called before native window is initialized.
    /// </remarks>
    /// <param name="uri">A Uri pointing to the file or the URL to load.</param>
    public PhotinoWindow Load(Uri uri)
    {
        ThrowIfClosed();
        Log(".Load()");
        if (_nativeInstance == IntPtr.Zero)
        {
            _startupParameters.StartUrl = uri.ToString();
            _startupParameters.StartString = null;
        }
        else
            Invoke(() => Photino_NavigateToUrl(_nativeInstance, uri.ToString()));
        return this;
    }

    /// <summary>
    /// Loads a specified path into the browser control.
    /// </summary>
    /// <returns>
    /// Returns the current <see cref="PhotinoWindow"/> instance.
    /// </returns>
    /// <remarks>
    /// Load() or LoadString() must be called before native window is initialized.
    /// </remarks>
    /// <param name="path">A path pointing to the ressource to load.</param>
    public PhotinoWindow Load(string path)
    {
        ThrowIfClosed();
        Log(".Load()");

        ArgumentException.ThrowIfNullOrEmpty(path);
        if (Uri.TryCreate(path, UriKind.Absolute, out var url)
            && (url.Scheme == Uri.UriSchemeHttp || url.Scheme == Uri.UriSchemeHttps))
            return Load(url);

        // Open a file resource string path
        string absolutePath = Path.GetFullPath(path);

        // For bundled app it can be necessary to consider
        // the app context base directory. Check there too.
        if (File.Exists(absolutePath) == false)
        {
            absolutePath = Path.GetFullPath(path, AppContext.BaseDirectory);

            if (File.Exists(absolutePath) == false)
            {
                Log("File could not be found.");
                return this;
            }
        }

        return Load(new Uri(absolutePath, UriKind.Absolute));
    }

    /// <summary>
    /// Loads a raw string into the browser control.
    /// </summary>
    /// <returns>
    /// Returns the current <see cref="PhotinoWindow"/> instance.
    /// </returns>
    /// <remarks>
    /// Used to load HTML into the browser control directly.
    /// Load() or LoadString() must be called before native window is initialized.
    /// </remarks>
    /// <param name="content">Raw content (such as HTML)</param>
    public PhotinoWindow LoadRawString(string content)
    {
        ThrowIfClosed();
        ArgumentNullException.ThrowIfNull(content);
        Log(".LoadRawString()");
        if (_nativeInstance == IntPtr.Zero)
        {
            _startupParameters.StartString = content;
            _startupParameters.StartUrl = null;
        }
        else
            Invoke(() => Photino_NavigateToString(_nativeInstance, content));
        return this;
    }

    /// <summary>
    /// Centers the native window on the primary display.
    /// </summary>
    /// <remarks>
    /// If called prior to window initialization, overrides Left (X) and Top (Y) properties.
    /// </remarks>
    /// <returns>
    /// Returns the current <see cref="PhotinoWindow"/> instance.
    /// </returns>
    /// <seealso cref="UseOsDefaultLocation" />
    public PhotinoWindow Center()
    {
        ThrowIfClosed();
        Log(".Center()");
        Centered = true;
        return this;
    }

    /// <summary>
    /// Moves the native window to the specified location on the screen in pixels using a Point.
    /// </summary>
    /// <returns>
    /// Returns the current <see cref="PhotinoWindow"/> instance.
    /// </returns>
    /// <param name="location">Position as <see cref="Point"/></param>
    /// <param name="allowOutsideWorkArea">Whether the window can go off-screen (work area)</param>
    public PhotinoWindow MoveTo(Point location, bool allowOutsideWorkArea = false)
    {
        Log($".MoveTo({location}, {allowOutsideWorkArea})");

        if (LogVerbosity > 2)
        {
            Log($"  New location: {location}");
        }

        // If the window is outside of the work area,
        // recalculate the position and continue.
        //When window isn't initialized yet, cannot determine screen size.
        if (allowOutsideWorkArea == false && _nativeInstance != IntPtr.Zero)
        {
            var monitors = Monitors;
            if (monitors.Count > 0)
            {
                var target = monitors.FirstOrDefault(monitor => monitor.MonitorArea.Contains(location));
                var area = target.WorkArea.IsEmpty ? monitors[0].WorkArea : target.WorkArea;
                var size = Size;
                location.X = Math.Clamp(location.X, area.Left, Math.Max(area.Left, area.Right - size.Width));
                location.Y = Math.Clamp(location.Y, area.Top, Math.Max(area.Top, area.Bottom - size.Height));
            }
        }

        Location = location;

        return this;
    }

    /// <summary>
    /// Moves the native window to the specified location on the screen in pixels
    /// using <see cref="PhotinoWindow.Left"/> (X) and <see cref="PhotinoWindow.Top"/> (Y) properties.
    /// </summary>
    /// <returns>
    /// Returns the current <see cref="PhotinoWindow"/> instance.
    /// </returns>
    /// <param name="left">Position from left in pixels</param>
    /// <param name="top">Position from top in pixels</param>
    /// <param name="allowOutsideWorkArea">Whether the window can go off-screen (work area)</param>
    public PhotinoWindow MoveTo(int left, int top, bool allowOutsideWorkArea = false)
    {
        Log($".MoveTo({left}, {top}, {allowOutsideWorkArea})");
        return MoveTo(new Point(left, top), allowOutsideWorkArea);
    }

    /// <summary>
    /// Moves the native window relative to its current location on the screen
    /// using a <see cref="Point"/>.
    /// </summary>
    /// <returns>
    /// Returns the current <see cref="PhotinoWindow"/> instance.
    /// </returns>
    /// <param name="offset">Relative offset</param>
    public PhotinoWindow Offset(Point offset)
    {
        Log($".Offset({offset})");
        var location = Location;
        int left = location.X + offset.X;
        int top = location.Y + offset.Y;
        return MoveTo(left, top);
    }

    /// <summary>
    /// Moves the native window relative to its current location on the screen in pixels
    /// using <see cref="PhotinoWindow.Left"/> (X) and <see cref="PhotinoWindow.Top"/> (Y) properties.
    /// </summary>
    /// <returns>
    /// Returns the current <see cref="PhotinoWindow"/> instance.
    /// </returns>
    /// <param name="left">Relative offset from left in pixels</param>
    /// <param name="top">Relative offset from top in pixels</param>
    public PhotinoWindow Offset(int left, int top)
    {
        Log($".Offset({left}, {top})");
        return Offset(new Point(left, top));
    }

    /// <summary>
    /// When true, the native window will appear without a title bar or border.
    /// By default, this is set to false.
    /// </summary>
    /// <remarks>
    /// The user has to supply titlebar, border, dragging and resizing manually.
    /// </remarks>
    /// <returns>
    /// Returns the current <see cref="PhotinoWindow"/> instance.
    /// </returns>
    /// <param name="chromeless">Whether the window should be chromeless</param>
    public PhotinoWindow SetChromeless(bool chromeless)
    {
        Log($".SetChromeless({chromeless})");
        if (_nativeInstance != IntPtr.Zero)
            throw new ApplicationException("Chromeless can only be set before the native window is instantiated.");

        _startupParameters.Chromeless = chromeless;
        return this;
    }

    /// <summary>
    /// When true, the native window can be displayed with transparent background.
    /// Chromeless must be set to true. Html document's body background must have alpha-based value.
    /// By default, this is set to false.
    /// </summary>
    public PhotinoWindow SetTransparent(bool enabled)
    {
        Log($".SetTransparent({enabled})");
        Transparent = enabled;
        return this;
    }

    /// <summary>
    /// When true, the user can access the browser control's context menu.
    /// By default, this is set to true.
    /// </summary>
    /// <returns>
    /// Returns the current <see cref="PhotinoWindow"/> instance.
    /// </returns>
    /// <param name="enabled">Whether the context menu should be available</param>
    public PhotinoWindow SetContextMenuEnabled(bool enabled)
    {
        Log($".SetContextMenuEnabled({enabled})");
        ContextMenuEnabled = enabled;
        return this;
    }

    /// <summary>
    /// When true, the user can zoom.
    /// By default, this is set to true.
    /// </summary>
    /// <returns>
    /// Returns the current <see cref="PhotinoWindow"/> instance.
    /// </returns>
    /// <param name="enabled">Whether the zoom should be available</param>
    public PhotinoWindow SetZoomEnabled(bool enabled)
    {
        Log($".SetZoomEnabled({enabled})");
        ZoomEnabled = enabled;
        return this;
    }

    /// <summary>
    /// When true, the user can access the browser control's developer tools.
    /// By default, this is set to true.
    /// </summary>
    /// <returns>
    /// Returns the current <see cref="PhotinoWindow"/> instance.
    /// </returns>
    /// <param name="enabled">Whether developer tools should be available</param>
    public PhotinoWindow SetDevToolsEnabled(bool enabled)
    {
        Log($".SetDevTools({enabled})");
        DevToolsEnabled = enabled;
        return this;
    }

    /// <summary>
    /// When set to true, the native window will cover the entire screen, similar to kiosk mode.
    /// By default, this is set to false.
    /// </summary>
    /// <returns>
    /// Returns the current <see cref="PhotinoWindow"/> instance.
    /// </returns>
    /// <param name="fullScreen">Whether the window should be fullscreen</param>
    public PhotinoWindow SetFullScreen(bool fullScreen)
    {
        Log($".SetFullScreen({fullScreen})");
        FullScreen = fullScreen;
        return this;
    }

    ///<summary>
    /// When set to true, the native browser control grants all requests for access to local resources
    /// such as the users camera and microphone. By default, this is set to true.
    /// </summary>
    /// <remarks>
    /// This only works on Windows.
    /// </remarks>
    /// <returns>
    /// Returns the current <see cref="PhotinoWindow"/> instance.
    /// </returns>
    /// <param name="grant">Whether permissions should be automatically granted.</param>
    public PhotinoWindow SetGrantBrowserPermissions(bool grant)
    {
        Log($".SetGrantBrowserPermission({grant})");
        GrantBrowserPermissions = grant;
        return this;
    }

    /// <summary>
    /// Sets <see cref="PhotinoWindow.UserAgent"/>. Sets the user agent on the browser control at initialization.
    /// </summary>
    /// <param name="userAgent"></param>
    /// <returns>Returns the current <see cref="PhotinoWindow"/> instance.</returns>
    public PhotinoWindow SetUserAgent(string userAgent)
    {
        Log(".SetUserAgent()");
        UserAgent = userAgent;
        return this;
    }

    /// <summary>
    /// Sets <see cref="PhotinoWindow.BrowserControlInitParameters"/> platform specific initialization parameters for the native browser control on startup.
    /// Default is none.
    /// <remarks>
    /// WINDOWS: WebView2 specific string. Space separated.
    /// https://peter.sh/experiments/chromium-command-line-switches/
    /// https://learn.microsoft.com/en-us/dotnet/api/microsoft.web.webview2.core.corewebview2environmentoptions.additionalbrowserarguments?view=webview2-dotnet-1.0.1938.49&viewFallbackFrom=webview2-dotnet-1.0.1901.177view%3Dwebview2-1.0.1901.177
    /// https://www.chromium.org/developers/how-tos/run-chromium-with-flags/        
    /// LINUX: Webkit2Gtk specific string. Enter parameter names and values as JSON string. 
    /// e.g. { "set_enable_encrypted_media": true }
    /// https://webkitgtk.org/reference/webkit2gtk/2.5.1/WebKitSettings.html
    /// https://lazka.github.io/pgi-docs/WebKit2-4.0/classes/Settings.html
    /// MAC: Webkit specific string. Enter parameter names and values as JSON string.
    /// e.g. { "minimumFontSize": 8 }
    /// https://developer.apple.com/documentation/webkit/wkwebviewconfiguration?language=objc
    /// https://developer.apple.com/documentation/webkit/wkpreferences?language=objc
    /// </remarks>
    /// <param name="parameters"></param>
    /// <returns>Returns the current <see cref="PhotinoWindow"/> instance.</returns>
    /// </summary>
    public PhotinoWindow SetBrowserControlInitParameters(string parameters)
    {
        Log(".SetBrowserControlInitParameters()");
        BrowserControlInitParameters = parameters;
        return this;
    }

    /// <summary>
    /// Sets the registration id for toast notifications. 
    /// </summary>
    /// <remarks>
    /// Only available on Windows.
    /// Defaults to window title if not specified.
    /// </remarks>
    /// <exception cref="ApplicationException">
    /// Thrown if platform is not Windows.
    /// </exception>
    /// <param name="notificationRegistrationId"></param>
    /// <returns>Returns the current <see cref="PhotinoWindow"/> instance.</returns>
    public PhotinoWindow SetNotificationRegistrationId(string notificationRegistrationId)
    {
        Log(".SetNotificationRegistrationId()");
        NotificationRegistrationId = notificationRegistrationId;
        return this;
    }

    /// <summary>
    /// Sets <see cref="PhotinoWindow.MediaAutoplayEnabled"/> on the browser control at initialization.
    /// </summary>
    /// <param name="enable"></param>
    /// <returns>Returns the current <see cref="PhotinoWindow"/> instance.</returns>
    public PhotinoWindow SetMediaAutoplayEnabled(bool enable)
    {
        Log($".SetMediaAutoplayEnabled({enable})");
        MediaAutoplayEnabled = enable;
        return this;
    }

    /// <summary>
    /// Sets <see cref="PhotinoWindow.FileSystemAccessEnabled"/> on the browser control at initialization.
    /// </summary>
    /// <param name="enable"></param>
    /// <returns>Returns the current <see cref="PhotinoWindow"/> instance.</returns>
    public PhotinoWindow SetFileSystemAccessEnabled(bool enable)
    {
        Log($".SetFileSystemAccessEnabled({enable})");
        FileSystemAccessEnabled = enable;
        return this;
    }

    /// <summary>
    /// Sets <see cref="PhotinoWindow.WebSecurityEnabled"/> on the browser control at initialization.
    /// </summary>
    /// <param name="enable"></param>
    /// <returns>Returns the current <see cref="PhotinoWindow"/> instance.</returns>
    public PhotinoWindow SetWebSecurityEnabled(bool enable)
    {
        Log($".SetWebSecurityEnabled({enable})");
        WebSecurityEnabled = enable;
        return this;
    }

    /// <summary>
    /// Sets <see cref="PhotinoWindow.JavascriptClipboardAccessEnabled"/> on the browser control at initialization.
    /// </summary>
    /// <param name="enable"></param>
    /// <returns>Returns the current <see cref="PhotinoWindow"/> instance.</returns>
    public PhotinoWindow SetJavascriptClipboardAccessEnabled(bool enable)
    {
        Log($".SetJavascriptClipboardAccessEnabled({enable})");
        JavascriptClipboardAccessEnabled = enable;
        return this;
    }

    /// <summary>
    /// Sets <see cref="PhotinoWindow.MediaStreamEnabled"/> on the browser control at initialization.
    /// </summary>
    /// <param name="enable"></param>
    /// <returns>Returns the current <see cref="PhotinoWindow"/> instance.</returns>
    public PhotinoWindow SetMediaStreamEnabled(bool enable)
    {
        Log($".SetMediaStreamEnabled({enable})");
        MediaStreamEnabled = enable;
        return this;
    }

    /// <summary>
    /// Sets <see cref="PhotinoWindow.SmoothScrollingEnabled"/> on the browser control at initialization.
    /// On macOS, disabling smooth scrolling overrides page CSS scroll behavior. Native trackpad momentum is unaffected.
    /// </summary>
    /// <param name="enable"></param>
    /// <returns>Returns the current <see cref="PhotinoWindow"/> instance.</returns>
    public PhotinoWindow SetSmoothScrollingEnabled(bool enable)
    {
        Log($".SetSmoothScrollingEnabled({enable})");
        SmoothScrollingEnabled = enable;
        return this;
    }

    /// <summary>
    /// Sets <see cref="PhotinoWindow.IgnoreCertificateErrorsEnabled"/> on the browser control at initialization.
    /// </summary>
    /// <param name="enable"></param>
    /// <returns>Returns the current <see cref="PhotinoWindow"/> instance.</returns>
    public PhotinoWindow SetIgnoreCertificateErrorsEnabled(bool enable)
    {
        Log($".SetIgnoreCertificateErrorsEnabled({enable})");
        IgnoreCertificateErrorsEnabled = enable;
        return this;
    }

    /// <summary>
    /// Configures native notifications before window creation. Enabled by default.
    /// </summary>
    /// <param name="enable">When false, SendNotification skips delivery.</param>
    /// <returns>Returns the current <see cref="PhotinoWindow"/> instance.</returns>
    public PhotinoWindow SetNotificationsEnabled(bool enable)
    {
        Log($".SetNotificationsEnabled({enable})");
        NotificationsEnabled = enable;
        return this;
    }

    /// <summary>
    /// Sets the native window <see cref="PhotinoWindow.Height"/> in pixels.
    /// Default is 0.
    /// </summary>
    /// <returns>
    /// Returns the current <see cref="PhotinoWindow"/> instance.
    /// </returns>
    /// <seealso cref="UseOsDefaultSize"/>
    /// <param name="height">Height in pixels</param>
    public PhotinoWindow SetHeight(int height)
    {
        Log($".SetHeight({height})");
        Height = height;
        return this;
    }

    /// <summary>
    /// Sets the icon file for the native window title bar.
    /// The file must be located on the local machine and cannot be a URL. The default is none.
    /// </summary>
    /// <remarks>
    /// This only works on Windows and Linux.
    /// </remarks>
    /// <returns>
    /// Returns the current <see cref="PhotinoWindow"/> instance.
    /// </returns>
    /// <exception cref="System.ArgumentException">Icon file: {value} does not exist.</exception>
    /// <param name="iconFile">The file path to the icon.</param>
    public PhotinoWindow SetIconFile(string iconFile)
    {
        ThrowIfClosed();
        Log(".SetIconFile()");
        IconFile = iconFile;
        return this;
    }

    /// <summary>
    /// Sets the icon file for the native window title bar from an embedded resource.
    /// The resource file is extracted to a temporary file, and its path is then set as the icon.
    /// </summary>
    /// <remarks>
    /// This only works on Windows and Linux.
    /// The resource file is expected to be embedded in the assembly from the `wwwroot` folder, and the provided namespace is used to locate the resource.
    /// </remarks>
    /// <returns>
    /// Returns the current <see cref="PhotinoWindow"/> instance.
    /// </returns>
    /// <param name="resourceFileName">The name of the embedded resource file (e.g., "favicon.ico").</param>
    /// <param name="resourceNamespace">
    /// The namespace in which the embedded resource is located (e.g., "MyApp" or "MyCompany.MyApp").
    /// This allows for specifying the custom namespace where the resource is embedded.
    /// </param>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    public PhotinoWindow SetIconFile(string resourceFileName, string resourceNamespace)
    {
        ThrowIfClosed();
        ArgumentException.ThrowIfNullOrWhiteSpace(resourceFileName);
        var name = $"{resourceNamespace}.wwwroot.{resourceFileName}";
        using var resource = Assembly.GetCallingAssembly().GetManifestResourceStream(name) ?? Assembly.GetExecutingAssembly().GetManifestResourceStream(name);
        if (resource == null)
        {
            Log("Embedded icon resource was not found.");
            return this;
        }

        var icon = new TemporaryIcon(resource, Path.GetExtension(resourceFileName));
        try
        {
            ApplyIcon(icon.FileName, icon);
            return this;
        }
        catch
        {
            icon.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Sets the native window to a new <see cref="PhotinoWindow.Left"/> (X) coordinate in pixels.
    /// Default is 0.
    /// </summary>
    /// <seealso cref="UseOsDefaultLocation" />
    /// <returns>
    /// Returns the current <see cref="PhotinoWindow"/> instance.
    /// </returns>
    /// <param name="left">Position in pixels from the left (X).</param>
    public PhotinoWindow SetLeft(int left)
    {
        Log($".SetLeft({left})");
        Left = left;
        return this;
    }

    /// <summary>
    /// Sets whether the native window can be resized by the user.
    /// Default is true.
    /// </summary>
    /// <returns>
    /// Returns the current <see cref="PhotinoWindow"/> instance.
    /// </returns>
    /// <param name="resizable">Whether the window is resizable</param>
    public PhotinoWindow SetResizable(bool resizable)
    {
        Log($".SetResizable({resizable})");
        Resizable = resizable;
        return this;
    }

    /// <summary>
    /// Sets the native window Size. This represents the <see cref="PhotinoWindow.Width"/> and the <see cref="PhotinoWindow.Height"/> of the window in pixels.
    /// The default Size is 0,0.
    /// </summary>
    /// <seealso cref="UseOsDefaultSize"/>
    /// <returns>
    /// Returns the current <see cref="PhotinoWindow"/> instance.
    /// </returns>
    /// <param name="size">Width &amp; Height</param>
    public PhotinoWindow SetSize(Size size)
    {
        Log($".SetSize({size})");
        Size = size;
        return this;
    }

    /// <summary>
    /// Sets the native window Size. This represents the <see cref="PhotinoWindow.Width"/> and the <see cref="PhotinoWindow.Height"/> of the window in pixels.
    /// The default Size is 0,0.
    /// </summary>
    /// <seealso cref="UseOsDefaultSize"/>
    /// <returns>
    /// Returns the current <see cref="PhotinoWindow"/> instance.
    /// </returns>
    /// <param name="width">Width in pixels</param>
    /// <param name="height">Height in pixels</param>
    public PhotinoWindow SetSize(int width, int height)
    {
        Log($".SetSize({width}, {height})");
        Size = new Size(width, height);
        return this;
    }

    /// <summary>
    /// Sets the native window <see cref="PhotinoWindow.Left"/> (X) and <see cref="PhotinoWindow.Top"/> coordinates (Y) in pixels.
    /// Default is 0,0 which means the window will be aligned to the top left edge of the screen.
    /// </summary>
    /// <seealso cref="UseOsDefaultLocation" />
    /// <returns>
    /// Returns the current <see cref="PhotinoWindow"/> instance.
    /// </returns>
    /// <param name="location">Location as a <see cref="Point"/></param>
    public PhotinoWindow SetLocation(Point location)
    {
        Log($".SetLocation({location})");
        Location = location;
        return this;
    }

    /// <summary>
    /// Sets the logging verbosity to standard output (Console/Terminal).
    /// 0 = Critical Only
    /// 1 = Critical and Warning
    /// 2 = Verbose
    /// >2 = All Details
    /// Default is 2.
    /// </summary>
    /// <returns>
    /// Returns the current <see cref="PhotinoWindow"/> instance.
    /// </returns>
    /// <param name="verbosity">Verbosity as integer</param>
    public PhotinoWindow SetLogVerbosity(int verbosity)
    {
        Log($".SetLogVerbosity({verbosity})");
        LogVerbosity = verbosity;
        return this;
    }

    /// <summary>
    /// Sets whether the native window is maximized.
    /// Default is false.
    /// </summary>
    /// <returns>
    /// Returns the current <see cref="PhotinoWindow"/> instance.
    /// </returns>
    /// <param name="maximized">Whether the window should be maximized.</param>
    public PhotinoWindow SetMaximized(bool maximized)
    {
        Log($".SetMaximized({maximized})");
        Maximized = maximized;
        return this;
    }

    ///<summary>Native window maximum Width and Height in pixels.</summary>
    public PhotinoWindow SetMaxSize(int maxWidth, int maxHeight)
    {
        Log($".SetMaxSize({maxWidth}, {maxHeight})");
        MaxSize = new Point(maxWidth, maxHeight);
        return this;
    }

    ///<summary>Native window maximum Height in pixels.</summary>
    public PhotinoWindow SetMaxHeight(int maxHeight)
    {
        Log($".SetMaxHeight({maxHeight})");
        MaxHeight = maxHeight;
        return this;
    }

    ///<summary>Native window maximum Width in pixels.</summary>
    public PhotinoWindow SetMaxWidth(int maxWidth)
    {
        Log($".SetMaxWidth({maxWidth})");
        MaxWidth = maxWidth;
        return this;
    }

    /// <summary>
    /// Sets whether the native window is minimized (hidden).
    /// Default is false.
    /// </summary>
    /// <returns>
    /// Returns the current <see cref="PhotinoWindow"/> instance.
    /// </returns>
    /// <param name="minimized">Whether the window should be minimized.</param>
    public PhotinoWindow SetMinimized(bool minimized)
    {
        Log($".SetMinimized({minimized})");
        Minimized = minimized;
        return this;
    }

    ///<summary>Native window maximum Width and Height in pixels.</summary>
    public PhotinoWindow SetMinSize(int minWidth, int minHeight)
    {
        Log($".SetMinSize({minWidth}, {minHeight})");
        MinSize = new Point(minWidth, minHeight);
        return this;
    }

    ///<summary>Native window maximum Height in pixels.</summary>
    public PhotinoWindow SetMinHeight(int minHeight)
    {
        Log($".SetMinHeight({minHeight})");
        MinHeight = minHeight;
        return this;
    }

    ///<summary>Native window maximum Width in pixels.</summary>
    public PhotinoWindow SetMinWidth(int minWidth)
    {
        Log($".SetMinWidth({minWidth})");
        MinWidth = minWidth;
        return this;
    }

    /// <summary>Selects a persistent, named browser profile before window creation. Child windows inherit this selection.</summary>
    /// <remarks>
    /// Windows uses the same folder as SetWindowsBrowserProfile. Linux separates profiles by certificate policy.
    /// Requires a matching native library on Linux and macOS, and macOS 14 or newer. No existing data is migrated.
    /// </remarks>
    public PhotinoWindow SetBrowserProfile(string applicationId)
    {
        ThrowIfClosed();
        ArgumentException.ThrowIfNullOrWhiteSpace(applicationId);
        if (_nativeInstance != IntPtr.Zero) throw new InvalidOperationException("Select a browser profile before window creation.");
        if (IsMacOsPlatform && !OperatingSystem.IsMacOSVersionAtLeast(14))
            throw new PlatformNotSupportedException("Named WebKit profiles require macOS 14 or later.");

        if (IsWindowsPlatform) SetWindowsBrowserProfile(applicationId);
        _browserProfileKey = BrowserProfileKey(applicationId);
        return this;
    }

    internal static string BrowserProfileKey(string applicationId) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(applicationId)));

    /// <summary>Opts into a separate Windows WebView2 data folder for a stable application identifier.</summary>
    /// <remarks>Call before startup. This replaces the current folder without moving existing data. Other platforms ignore this option.</remarks>
    public PhotinoWindow SetWindowsBrowserProfile(string applicationId)
    {
        ThrowIfClosed();
        ArgumentException.ThrowIfNullOrWhiteSpace(applicationId);
        if (IsWindowsPlatform) TemporaryFilesPath = WindowsBrowserProfilePath(applicationId);
        return this;
    }

    internal static string WindowsBrowserProfilePath(string applicationId)
    {
        var folder = BrowserProfileKey(applicationId);
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Photino.Profiles", folder);
    }

    /// <summary>
    /// Sets the local path to store temp files for browser control.
    /// Default is the user's AppDataLocal folder.
    /// </summary>
    /// <remarks>
    /// Only available on Windows.
    /// </remarks>
    /// <exception cref="ApplicationException">
    /// Thrown if platform is not Windows.
    /// </exception>
    /// <returns>
    /// Returns the current <see cref="PhotinoWindow"/> instance.
    /// </returns>
    /// <param name="tempFilesPath">Path to temp files directory.</param>
    public PhotinoWindow SetTemporaryFilesPath(string tempFilesPath)
    {
        Log(".SetTemporaryFilesPath()");
        TemporaryFilesPath = tempFilesPath;
        return this;
    }

    /// <summary>
    /// Sets the native window <see cref="PhotinoWindow.Title"/>.
    /// Default is "Photino".
    /// </summary>
    /// <returns>
    /// Returns the current <see cref="PhotinoWindow"/> instance.
    /// </returns>
    /// <param name="title">Window title</param>
    public PhotinoWindow SetTitle(string title)
    {
        Log(".SetTitle()");
        Title = title;
        return this;
    }

    /// <summary>
    /// Sets the native window <see cref="PhotinoWindow.Top"/> (Y) coordinate in pixels.
    /// Default is 0.
    /// </summary>
    /// <returns>
    /// Returns the current <see cref="PhotinoWindow"/> instance.
    /// </returns>
    /// <seealso cref="UseOsDefaultLocation"/>
    /// <param name="top">Position in pixels from the top (Y).</param>
    public PhotinoWindow SetTop(int top)
    {
        Log($".SetTop({top})");
        Top = top;
        return this;
    }

    /// <summary>
    /// Sets whether the native window is always at the top of the z-order.
    /// Default is false.
    /// </summary>
    /// <returns>
    /// Returns the current <see cref="PhotinoWindow"/> instance.
    /// </returns>
    /// <param name="topMost">Whether the window is at the top</param>
    public PhotinoWindow SetTopMost(bool topMost)
    {
        Log($".SetTopMost({topMost})");
        Topmost = topMost;
        return this;
    }

    /// <summary>
    /// Sets the native window width in pixels.
    /// Default is 0.
    /// </summary>
    /// <returns>
    /// Returns the current <see cref="PhotinoWindow"/> instance.
    /// </returns>
    /// <seealso cref="UseOsDefaultSize"/>
    /// <param name="width">Width in pixels</param>
    public PhotinoWindow SetWidth(int width)
    {
        Log($".SetWidth({width})");
        Width = width;
        return this;
    }

    /// <summary>
    /// Sets the native browser control <see cref="PhotinoWindow.Zoom"/>.
    /// Default is 100.
    /// </summary>
    /// <returns>
    /// Returns the current <see cref="PhotinoWindow"/> instance.
    /// </returns>
    /// <param name="zoom">Zoomlevel as integer</param>
    /// <example>100 = 100%, 50 = 50%</example>
    public PhotinoWindow SetZoom(int zoom)
    {
        Log($".SetZoom({zoom})");
        Zoom = zoom;
        return this;
    }

    /// <summary>
    /// When true the native window starts up at the OS Default location.
    /// Default is true.
    /// </summary>
    /// <remarks>
    /// Overrides <see cref="PhotinoWindow.Left"/> (X) and <see cref="PhotinoWindow.Top"/> (Y) properties.
    /// </remarks>
    /// <returns>
    /// Returns the current <see cref="PhotinoWindow"/> instance.
    /// </returns>
    /// <param name="useOsDefault">Whether the OS Default should be used.</param>
    public PhotinoWindow SetUseOsDefaultLocation(bool useOsDefault)
    {
        Log($".SetUseOsDefaultLocation({useOsDefault})");
        UseOsDefaultLocation = useOsDefault;
        return this;
    }

    /// <summary>
    /// When true the native window starts at the OS Default size.
    /// Default is true.
    /// </summary>
    /// <remarks>
    /// Overrides <see cref="PhotinoWindow.Height"/> and <see cref="PhotinoWindow.Width"/> properties.
    /// </remarks>
    /// <returns>
    /// Returns the current <see cref="PhotinoWindow"/> instance.
    /// </returns>
    /// <param name="useOsDefault">Whether the OS Default should be used.</param>
    public PhotinoWindow SetUseOsDefaultSize(bool useOsDefault)
    {
        Log($".SetUseOsDefaultSize({useOsDefault})");
        UseOsDefaultSize = useOsDefault;
        return this;
    }

    /// <summary>
    /// Set runtime path for WebView2 so that developers can use Photino on Windows using the "Fixed Version" deployment module of the WebView2 runtime.
    /// </summary>
    /// <remarks>
    /// This only works on Windows.
    /// </remarks>
    /// <returns>
    /// Returns the current <see cref="PhotinoWindow"/> instance.
    /// </returns>
    /// <seealso href="https://docs.microsoft.com/en-us/microsoft-edge/webview2/concepts/distribution" />
    /// <param name="data">Runtime path for WebView2</param>
    public PhotinoWindow Win32SetWebView2Path(string data)
    {
        ThrowIfClosed();
        if (IsWindowsPlatform)
            Invoke(() => Photino_setWebView2RuntimePath_win32(_nativeType, data));
        else
            Log("Win32SetWebView2Path is only supported on the Windows platform");

        return this;
    }

    /// <summary>
    /// Clears the auto-fill data in the browser control.
    /// </summary>
    /// <remarks>
    /// This method is only supported on the Windows platform.
    /// </remarks>
    /// <returns>
    /// Returns the current <see cref="PhotinoWindow"/> instance.
    /// </returns>
    public PhotinoWindow ClearBrowserAutoFill()
    {
        if (IsWindowsPlatform)
        {
            if (_nativeInstance == IntPtr.Zero)
                throw new InvalidOperationException("The window must be initialized before clearing browser autofill.");
            Invoke(() => BeginAutoFillClear(null));
        }
        else
            Log("ClearBrowserAutoFill is only supported on the Windows platform");

        return this;
    }

    /// <summary>Whether the installed Photino backend exposes selective, awaitable autofill clearing.</summary>
    public static bool SupportsBrowserAutoFillClearing => IsWindowsPlatform && HasNativeExport(nameof(Photino_ClearBrowserAutoFill_win32_v1));

    /// <summary>Whether the installed backend can select persistent named profiles.</summary>
    public static bool SupportsBrowserProfiles => IsWindowsPlatform ||
        ((IsLinuxPlatform || OperatingSystem.IsMacOSVersionAtLeast(14)) && HasNativeExport(nameof(Photino_ctor_profile_v1)));

    /// <summary>Returns false if selective clearing is unavailable. Never substitutes broader website data removal.</summary>
    public async Task<bool> TryClearBrowserAutoFillAsync()
    {
        ThrowIfClosed();
        if (!SupportsBrowserAutoFillClearing) return false;
        try
        {
            await ClearBrowserAutoFillAsync();
            return true;
        }
        catch (InvalidCastException error) when (error.HResult == unchecked((int)0x80004002))
        {
            // Older WebView2 runtimes may lack the profile interface even with a current native library.
            return false;
        }
    }

    /// <summary>Completes when WebView2 finishes clearing autofill and saved passwords. Requires a matching Windows native build.</summary>
    public async Task ClearBrowserAutoFillAsync()
    {
        ThrowIfClosed();
        if (!IsWindowsPlatform) throw new PlatformNotSupportedException("Clearing browser autofill requires Windows.");
        if (_nativeInstance == IntPtr.Zero) throw new InvalidOperationException("Initialize the window before clearing browser autofill.");

        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Invoke(() => BeginAutoFillClear(completion));
        await completion.Task;
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate void AutoFillCompletion(int result);

    [DllImport(DLL_NAME, CallingConvention = CallingConvention.Cdecl)]
    private static extern int Photino_ClearBrowserAutoFill_win32_v1(IntPtr instance, AutoFillCompletion callback);

    private void BeginAutoFillClear(TaskCompletionSource completion)
    {
        try
        {
            StartAutoFillRequest(completion, callback => Photino_ClearBrowserAutoFill_win32_v1(_nativeInstance, callback));
        }
        catch (EntryPointNotFoundException) when (completion == null)
        {
            // Published native builds only support the original fire-and-forget operation.
            Photino_ClearBrowserAutoFill(_nativeInstance);
        }
    }

    internal void StartAutoFillRequest(TaskCompletionSource completion, Func<AutoFillCompletion, int> start)
    {
        AutoFillCompletion callback = null;
        callback = result => GuardCallback(() =>
        {
            if (!_pendingAutoFill.Remove(callback)) return;
            var error = Marshal.GetExceptionForHR(result, new IntPtr(-1));
            if (error == null)
                completion?.TrySetResult();
            else if (completion != null)
                completion.TrySetException(error);
            else
                ReportCallbackFailure(error);
        });

        // Keep each delegate alive until WebView2 reports completion or native shutdown disables callbacks.
        _pendingAutoFill.Add(callback, completion);
        try
        {
            var result = start(callback);
            if (result < 0) callback(result);
        }
        catch
        {
            _pendingAutoFill.Remove(callback);
            throw;
        }
    }

    internal void FinishAutoFillShutdown()
    {
        foreach (var completion in _pendingAutoFill.Values)
            completion?.TrySetException(new ObjectDisposedException(nameof(PhotinoWindow)));
        _pendingAutoFill.Clear();
    }

    /// <summary>
    /// Limits the main window to one running instance per user and session. Disabled by default.
    /// </summary>
    /// <param name="enabled">Whether to check for a duplicate before creating the main window.</param>
    /// <param name="message">Optional native warning text. Omit it to return silently from WaitForClose.</param>
    /// <param name="instanceId">Stable application identifier. Defaults to the entry assembly name.</param>
    public PhotinoWindow SetSingleInstanceMode(bool enabled, string message = null, string instanceId = null)
    {
        ThrowIfClosed();
        if (_creating || _nativeInstance != IntPtr.Zero) throw new InvalidOperationException("Configure single-instance mode before window creation.");
        _singleInstanceName = null;
        _duplicateMessage = null;
        if (!enabled) return this;

        var id = instanceId ?? Assembly.GetEntryAssembly()?.GetName().Name ?? AppContext.BaseDirectory;
        ArgumentException.ThrowIfNullOrWhiteSpace(id, nameof(instanceId));
        var bytes = System.Text.Encoding.UTF8.GetBytes($"{Environment.UserName}\\{id}");
        _singleInstanceName = "Photino." + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes));
        _duplicateMessage = message;
        return this;
    }

    private Mutex ReserveInstance(out bool first)
    {
        first = true;
        if (_singleInstanceName == null || _messageLoopIsStarted || _dotNetParent != null) return null;

        // Existence is the reservation. No thread owns the mutex or waits for another process.
        var reservation = new Mutex(false, _singleInstanceName, out first);
        if (first) return reservation;

        reservation.Dispose();
        if (!string.IsNullOrWhiteSpace(_duplicateMessage))
            Photino_ShowStartupWarning(_startupParameters.Title ?? string.Empty, _duplicateMessage);
        return null;
    }

    //NON-FLUENT METHODS - CAN ONLY BE CALLED AFTER WINDOW IS INITIALIZED
    //ONE OF THESE 2 METHODS *MUST* BE CALLED TO CREATE THE WINDOW

    /// <summary>
    /// Responsible for the initialization of the primary native window and remains in operation until the window is closed.
    /// This method is also applicable for initializing child windows, but in this case, it does not inhibit operation.
    /// </summary>
    /// <remarks>
    /// The operation of the message loop is exclusive to the main native window only.
    /// </remarks>
    public void WaitForClose()
    {
        ThrowIfClosed();
        if (Environment.CurrentManagedThreadId != _managedThreadId) throw new InvalidOperationException("Create the native window on its owning thread.");
        if (_creating || _nativeInstance != IntPtr.Zero) throw new InvalidOperationException("Window creation has already started.");

        _creating = true;
        try
        {
            using var reservation = ReserveInstance(out var first);
            if (!first) return;
            OnWindowCreating();
            CreateAndRunWindow();
        }
        finally
        {
            _creating = false;
            lock (_schemeLock) _schemesFrozen = false;
        }
    }

    private void CreateAndRunWindow()
    {
        lock (_schemeLock)
        {
            _schemesFrozen = true;
            Array.Clear(_startupParameters.CustomSchemeNames);
            _customSchemes.Keys.CopyTo(_startupParameters.CustomSchemeNames, 0);
        }

        _startupParameters.NativeParent = _dotNetParent == null
            ? IntPtr.Zero
            : _dotNetParent._nativeInstance;

        var errors = _startupParameters.GetParamErrors();
        if (errors.Count == 0)
        {
            try
            {
                _nativeType = NativeLibrary.GetMainProgramHandle();

                if (IsWindowsPlatform)
                    Invoke(() => Photino_register_win32(_nativeType));
                else if (IsMacOsPlatform && !_hasUnixLifetime.Value)
                    Photino_register_mac();

                if (_inputDialogHandlers != null && !HasNativeExport(nameof(Photino_SetInputDialogHandler_v1)))
                    throw new PlatformNotSupportedException("Input dialog interception requires a newer Photino.Native library.");
                if (_webObjectCallback != null)
                    Photino_SetWebObjectHandler_v1(IntPtr.Zero, null); // Check the native ABI before allocating the window.
                Invoke(() => _nativeInstance = _browserProfileKey != null && !IsWindowsPlatform
                    ? WithNativeFeature(() => Photino_ctor_profile_v1(ref _startupParameters, _browserProfileKey))
                    : Photino_ctor(ref _startupParameters));
                if (_nativeInstance == IntPtr.Zero)
                {
                    if (IsWindowsPlatform)
                        Marshal.ThrowExceptionForHR(Marshal.GetLastPInvokeError());
                    var detail = !IsWindowsPlatform && _hasUnixLifetime.Value ? Marshal.PtrToStringUTF8(Photino_GetStartupError_v1()) : null;
                    throw new InvalidOperationException(detail ?? "Photino.Native rejected the window initialization parameters.");
                }
                if (_inputDialogHandlers != null) ConfigureInputDialogs(true);
                if (_webObjectCallback != null)
                    Photino_SetWebObjectHandler_v1(_nativeInstance, _webObjectCallback);
                if (IsWindowsPlatform)
                    _dispatchHandle = Photino_getHwnd_win32(_nativeInstance);
                else if (_hasUnixLifetime.Value)
                {
                    if (_messageLoopIsStarted) _childCleanup = () => GuardCallback(ReleaseClosedChild);
                    _dispatchHandle = Photino_BindWindow_unix_v1(_nativeInstance, _childCleanup);
                    if (_dispatchHandle == IntPtr.Zero) throw new InvalidOperationException("Window closed during initialization.");
                }

                if (_hasMacApplicationIcon) ApplyMacApplicationIcon(_macApplicationIcon);
                (_windowsOnThread ??= new()).Add(this);
            }
            catch (Exception ex)
            {
                if (_nativeInstance != IntPtr.Zero) ReleaseNativeInstance();
                Log($"Native operation failed ({ex.GetType().Name}).");
                throw new ApplicationException($"Native window initialization failed. {ex.Message}", ex);
            }
            if (!_messageLoopIsStarted)
            {
                _messageLoopIsStarted = true;
                try
                {
                    OnWindowCreated();
                    if (IsWindowsPlatform)
                    {
                        Photino_WaitForExit_win32_v1(_nativeInstance, () => GuardCallback(ReleaseClosedChildren));
                        Marshal.ThrowExceptionForHR(Photino_GetStartupResult_win32_v1(_nativeInstance));
                    }
                    else
                        Photino_WaitForExit(_nativeInstance);
                }
                catch (Exception ex)
                {
                    Log($"Native operation failed ({ex.GetType().Name}).");
                    throw new ApplicationException($"Native window startup or event processing failed. {ex.Message}", ex);
                }
                finally
                {
                    _messageLoopIsStarted = false;
                    var windows = _windowsOnThread;
                    _windowsOnThread = null;
                    foreach (var window in windows) window._closed = true;

                    for (var index = windows.Count - 1; index >= 0; index--)
                        windows[index].ReleaseNativeInstance();

                    GC.KeepAlive(this);
                }
            }
            else
            {
                try
                {
                    OnWindowCreated();
                }
                catch
                {
                    ReleaseClosedChild();
                    throw;
                }
            }
        }
        else
        {
            var formattedErrors = "\n";
            foreach (var error in errors)
                formattedErrors += error + "\n";

            throw new ArgumentException($"Startup Parameters Are Not Valid: {formattedErrors}");
        }
    }

    // The previously published native package predates cancellable Unix dispatch.
    private static bool HasUnixLifetime() => HasNativeExport(nameof(Photino_BindWindow_unix_v1));

    private static bool HasNativeExport(string name)
    {
        if (!NativeLibrary.TryLoad(DLL_NAME, typeof(PhotinoWindow).Assembly, null, out var library)) return false;
        try
        {
            return NativeLibrary.TryGetExport(library, name, out _);
        }
        finally
        {
            NativeLibrary.Free(library);
        }
    }

    private bool IsNativeWindowOpen()
    {
        if (IsWindowsPlatform) return Photino_getHwnd_win32(_nativeInstance) != IntPtr.Zero;
        return !_hasUnixLifetime.Value || Photino_WindowOpen_unix_v1(_dispatchHandle) != 0;
    }

    private void ReleaseClosedChild()
    {
        if (_closed) return;
        _windowsOnThread.Remove(this);
        var failure = IsWindowsPlatform ? Marshal.GetExceptionForHR(Photino_GetStartupResult_win32_v1(_nativeInstance), new IntPtr(-1)) : null;
        ReleaseNativeInstance();
        if (failure != null) ReportCallbackFailure(failure);
    }

    private void ReleaseClosedChildren()
    {
        // A failure handler can open or close other windows during cleanup.
        if (_windowsOnThread.Count < 2) return;
        for (var i = _windowsOnThread.Count - 1; i >= 0; i--)
        {
            if (i >= _windowsOnThread.Count) continue;
            var window = _windowsOnThread[i];
            if (window == this || Photino_getHwnd_win32(window._nativeInstance) != IntPtr.Zero)
                continue;
            window.ReleaseClosedChild();
        }
    }

    private void ReleaseNativeInstance()
    {
        _closed = true;
        _temporaryIcon?.Dispose();
        _temporaryIcon = null;
        var instance = _nativeInstance;
        _dispatchHandle = IntPtr.Zero;
        _nativeInstance = IntPtr.Zero;
        // Older AppKit builds release the NSWindow on close and cannot safely run their destructor again.
        if (!IsMacOsPlatform || _hasUnixLifetime.Value) Photino_dtor(instance);
        FinishAutoFillShutdown();
        GC.KeepAlive(_childCleanup);
        _childCleanup = null;
    }

    /// <summary>
    /// Requests keyboard focus for this window, restoring it if minimized.
    /// </summary>
    /// <remarks>
    /// Call after window creation, for example when browser sign-in completes.
    /// The desktop may decline a request to bring a background application forward.
    /// </remarks>
    public void FocusWindow()
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        if (_nativeInstance == IntPtr.Zero) throw new InvalidOperationException("Create the window before requesting focus.");
        Invoke(() => Photino_Focus(_nativeInstance));
    }

    /// <summary>
    /// Closes the native window.
    /// </summary>
    /// <exception cref="ApplicationException">
    /// Thrown when the window is not initialized.
    /// </exception>
    public void Close()
    {
        if (_closing) return;
        Log(".Close()");
        if (_nativeInstance == IntPtr.Zero)
            throw new ApplicationException("Close cannot be called until after the Photino window is initialized.");
        Invoke(() => Photino_Close(_nativeInstance));
    }

    /// <summary>
    /// Send a message to the native window's native browser control's JavaScript context.
    /// </summary>
    /// <remarks>
    /// In JavaScript, messages can be received via <code>window.external.receiveMessage(message)</code>
    /// </remarks>
    /// <exception cref="ApplicationException">
    /// Thrown when the window is not initialized.
    /// </exception>
    /// <param name="message">Message as string</param>
    public void SendWebMessage(string message)
    {
        Log(".SendWebMessage()");
        if (_nativeInstance == IntPtr.Zero)
            throw new ApplicationException("SendWebMessage cannot be called until after the Photino window is initialized.");
        Invoke(() => Photino_SendWebMessage(_nativeInstance, message));
    }

    public Task SendWebMessageAsync(string message) => SendWebMessageAsync(message, CancellationToken.None);

    public Task SendWebMessageAsync(string message, CancellationToken cancellationToken) =>
        RunOnWindowAsync(() =>
        {
            SendWebMessage(message);
            return true;
        }, cancellationToken);

    // Cancellation prevents queued work from starting. An open native dialog owns its own lifetime.
    internal Task<T> RunOnWindowAsync<T>(Func<T> work, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested) return Task.FromCanceled<T>(cancellationToken);
        if (_closed) return Task.FromException<T>(new ObjectDisposedException(nameof(PhotinoWindow)));

        // A caller on the owning thread must never wait for a worker to dispatch back to it.
        if (Environment.CurrentManagedThreadId == _managedThreadId)
        {
            try
            {
                return Task.FromResult(work());
            }
            catch (Exception ex)
            {
                return Task.FromException<T>(ex);
            }
        }

        return QueueWindowWork(action => Invoke(action), work, cancellationToken);
    }

    internal static Task<T> QueueWindowWork<T>(Action<Action> dispatch, Func<T> work, CancellationToken cancellationToken)
    {
        var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var registration = cancellationToken.Register(() => completion.TrySetCanceled(cancellationToken));

        // The native dispatcher blocks until the UI thread processes the request.
        _ = Task.Run(() =>
        {
            try
            {
                if (completion.Task.IsCompleted) return;
                dispatch(() =>
                {
                    // Unregister before starting. Dispose waits for any racing cancellation callback.
                    registration.Dispose();
                    if (completion.Task.IsCompleted) return;
                    completion.TrySetResult(work());
                });

                // A synchronous dispatcher may drop a queued call during shutdown.
                if (!completion.Task.IsCompleted) completion.TrySetException(new ObjectDisposedException(nameof(PhotinoWindow)));
            }
            catch (Exception ex)
            {
                completion.TrySetException(ex);
            }
            finally
            {
                registration.Dispose();
            }
        });

        return completion.Task;
    }

    /// <summary>
    /// Sends a native notification to the OS.
    /// Sometimes referred to as Toast notifications.
    /// </summary>
    /// <exception cref="ApplicationException">
    /// Thrown when the window is not initialized.
    /// </exception>
    /// <param name="title">The title of the notification</param>
    /// <param name="body">The text of the notification</param>
    public void SendNotification(string title, string body)
    {
        Log(".SendNotification()");
        if (_nativeInstance == IntPtr.Zero)
            throw new ApplicationException("SendNotification cannot be called until after the Photino window is initialized.");
        if (!_startupParameters.NotificationsEnabled) return;
        Invoke(() => Photino_ShowNotification(_nativeInstance, title, body));
    }

    /// <summary>
    /// Show an open file dialog native to the OS.
    /// </summary>
    /// <remarks>
    /// Filter names are not used on macOS. Use async version for Photino.Blazor as syncronous version crashes.
    /// </remarks>
    /// <exception cref="ApplicationException">
    /// Thrown when the window is not initialized.
    /// </exception>
    /// <param name="title">Title of the dialog</param>
    /// <param name="defaultPath">Default path. Defaults to <see cref="Environment.SpecialFolder.MyDocuments"/></param>
    /// <param name="multiSelect">Whether multiple selections are allowed</param>
    /// <param name="filters">Array of <see cref="Extensions"/> for filtering.</param>
    /// <returns>Array of file paths as strings</returns>
    public string[] ShowOpenFile(string title = "Choose file", string defaultPath = null, bool multiSelect = false, (string Name, string[] Extensions)[] filters = null) => ShowOpenDialog(false, title, defaultPath, multiSelect, filters);

    /// <summary>
    /// Async version is required for Photino.Blazor
    /// </summary>
    /// <remarks>
    /// Filter names are not used on macOS. Use async version for Photino.Blazor as syncronous version crashes.
    /// </remarks>
    /// <exception cref="ApplicationException">
    /// Thrown when the window is not initialized.
    /// </exception>
    /// <param name="title">Title of the dialog</param>
    /// <param name="defaultPath">Default path. Defaults to <see cref="Environment.SpecialFolder.MyDocuments"/></param>
    /// <param name="multiSelect">Whether multiple selections are allowed</param>
    /// <param name="filters">Array of <see cref="Extensions"/> for filtering.</param>
    /// <returns>Array of file paths as strings</returns>
    public Task<string[]> ShowOpenFileAsync(string title = "Choose file", string defaultPath = null, bool multiSelect = false, (string Name, string[] Extensions)[] filters = null) =>
        ShowOpenFileAsync(CancellationToken.None, title, defaultPath, multiSelect, filters);

    public Task<string[]> ShowOpenFileAsync(
        CancellationToken cancellationToken,
        string title = "Choose file",
        string defaultPath = null,
        bool multiSelect = false,
        (string Name, string[] Extensions)[] filters = null) =>
        RunOnWindowAsync(() => ShowOpenFile(title, defaultPath, multiSelect, filters), cancellationToken);

    /// <summary>
    /// Show an open folder dialog native to the OS.
    /// </summary>
    /// <exception cref="ApplicationException">
    /// Thrown when the window is not initialized.
    /// </exception>
    /// <param name="title">Title of the dialog</param>
    /// <param name="defaultPath">Default path. Defaults to <see cref="Environment.SpecialFolder.MyDocuments"/></param>
    /// <param name="multiSelect">Whether multiple selections are allowed</param>
    /// <returns>Array of folder paths as strings</returns>
    public string[] ShowOpenFolder(string title = "Select folder", string defaultPath = null, bool multiSelect = false) => ShowOpenDialog(true, title, defaultPath, multiSelect, null);

    /// <summary>
    /// Async version is required for Photino.Blazor
    /// </summary>
    /// <exception cref="ApplicationException">
    /// Thrown when the window is not initialized.
    /// </exception>
    /// <param name="title">Title of the dialog</param>
    /// <param name="defaultPath">Default path. Defaults to <see cref="Environment.SpecialFolder.MyDocuments"/></param>
    /// <param name="multiSelect">Whether multiple selections are allowed</param>
    /// <returns>Array of folder paths as strings</returns>
    public Task<string[]> ShowOpenFolderAsync(string title = "Choose file", string defaultPath = null, bool multiSelect = false) =>
        ShowOpenFolderAsync(CancellationToken.None, title, defaultPath, multiSelect);

    public Task<string[]> ShowOpenFolderAsync(CancellationToken cancellationToken, string title = "Choose file", string defaultPath = null, bool multiSelect = false) =>
        RunOnWindowAsync(() => ShowOpenFolder(title, defaultPath, multiSelect), cancellationToken);

    // Older Photino.Native packages do not export the allocator-matched dialog cleanup functions.
    private static readonly Lazy<bool> CanFreeDialogResults = new(() =>
    {
        try
        {
            Photino_FreeDialogString(IntPtr.Zero);
            return true;
        }
        catch (EntryPointNotFoundException)
        {
            return false;
        }
    });

    /// <summary>
    /// Show an save folder dialog native to the OS.
    /// </summary>
    /// <remarks>
    /// Filter names are not used on macOS.
    /// </remarks>
    /// <exception cref="ApplicationException">
    /// Thrown when the window is not initialized.
    /// </exception>
    /// <param name="title">Title of the dialog</param>
    /// <param name="defaultPath">Default path. Defaults to <see cref="Environment.SpecialFolder.MyDocuments"/></param>
    /// <param name="filters">Array of <see cref="Extensions"/> for filtering.</param>
    /// <returns></returns>
    public string ShowSaveFile(string title = "Save file", string defaultPath = null, (string Name, string[] Extensions)[] filters = null, string defaultFileName = null)
    {
        if (_nativeInstance == IntPtr.Zero)
            throw new ApplicationException("The window must be initialized before showing a dialog.");
        defaultPath ??= Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        filters ??= Array.Empty<(string, string[])>();
        defaultFileName ??= string.Empty;

        string result = null;
        var nativeFilters = GetNativeFilters(filters);

        Invoke(() =>
        {
            var ptrResult = NativeShowSaveFile(_nativeInstance, title, defaultPath, nativeFilters, nativeFilters.Length, defaultFileName);
            try
            {
                result = Marshal.PtrToStringAuto(ptrResult);
            }
            finally
            {
                if (ptrResult != IntPtr.Zero && CanFreeDialogResults.Value)
                    Photino_FreeDialogString(ptrResult);
            }
        });

        return result;
    }

    /// <summary>
    /// Async version is required for Photino.Blazor
    /// </summary>
    /// <remarks>
    /// Filter names are not used on macOS.
    /// </remarks>
    /// <exception cref="ApplicationException">
    /// Thrown when the window is not initialized.
    /// </exception>
    /// <param name="title">Title of the dialog</param>
    /// <param name="defaultPath">Default path. Defaults to <see cref="Environment.SpecialFolder.MyDocuments"/></param>
    /// <param name="filters">Array of <see cref="Extensions"/> for filtering.</param>
    /// <returns></returns>
    public Task<string> ShowSaveFileAsync(string title = "Choose file", string defaultPath = null, (string Name, string[] Extensions)[] filters = null, string defaultFileName = null) =>
        ShowSaveFileAsync(CancellationToken.None, title, defaultPath, filters, defaultFileName);

    public Task<string> ShowSaveFileAsync(
        CancellationToken cancellationToken,
        string title = "Choose file",
        string defaultPath = null,
        (string Name, string[] Extensions)[] filters = null,
        string defaultFileName = null) =>
        RunOnWindowAsync(() => ShowSaveFile(title, defaultPath, filters, defaultFileName), cancellationToken);

    /// <summary>
    /// Show a message dialog native to the OS.
    /// </summary>
    /// <exception cref="ApplicationException">
    /// Thrown when the window is not initialized.
    /// </exception>
    /// <param name="title">Title of the dialog</param>
    /// <param name="text">Text of the dialog</param>
    /// <param name="buttons">Available interaction buttons <see cref="PhotinoDialogButtons"/></param>
    /// <param name="icon">Icon of the dialog <see cref="PhotinoDialogButtons"/></param>
    /// <returns><see cref="PhotinoDialogResult" /></returns>
    public PhotinoDialogResult ShowMessage(string title, string text, PhotinoDialogButtons buttons = PhotinoDialogButtons.Ok, PhotinoDialogIcon icon = PhotinoDialogIcon.Info)
    {
        if (_nativeInstance == IntPtr.Zero)
            throw new ApplicationException("The window must be initialized before showing a dialog.");
        var result = PhotinoDialogResult.Cancel;
        Invoke(() => result = NativeShowMessage(_nativeInstance, title, text, buttons, icon));
        return result;
    }

    /// <summary>
    /// Show a native open dialog.
    /// </summary>
    /// <param name="foldersOnly">Whether files are hidden</param>
    /// <param name="title">Title of the dialog</param>
    /// <param name="defaultPath">Default path. Defaults to <see cref="Environment.SpecialFolder.MyDocuments"/></param>
    /// <param name="multiSelect">Whether multiple selections are allowed</param>
    /// <param name="filters">Array of <see cref="Extensions"/> for filtering.</param>
    /// <returns>Array of paths</returns>
    private string[] ShowOpenDialog(bool foldersOnly, string title, string defaultPath, bool multiSelect, (string Name, string[] Extensions)[] filters)
    {
        if (_nativeInstance == IntPtr.Zero)
            throw new ApplicationException("The window must be initialized before showing a dialog.");
        defaultPath ??= Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        filters ??= Array.Empty<(string, string[])>();

        var results = Array.Empty<string>();
        var nativeFilters = GetNativeFilters(filters, foldersOnly);

        Invoke(() =>
        {
            var ptrResults = foldersOnly ?
                NativeShowOpenFolder(_nativeInstance, title, defaultPath, multiSelect, out var resultCount) :
                NativeShowOpenFile(_nativeInstance, title, defaultPath, multiSelect, nativeFilters, nativeFilters.Length, out resultCount);
            if (ptrResults == IntPtr.Zero) return;

            try
            {
                results = new string[resultCount];
                for (var i = 0; i < resultCount; i++)
                    results[i] = Marshal.PtrToStringAuto(Marshal.ReadIntPtr(ptrResults, i * IntPtr.Size));
            }
            finally
            {
                if (CanFreeDialogResults.Value)
                    Photino_FreeDialogResults(ptrResults, resultCount);
            }
        });

        return results;
    }

    /// <summary>
    /// Logs a message.
    /// </summary>
    /// <param name="message">Log message</param>
    private void Log(string message)
    {
        if (LogVerbosity < 1) return;
        try
        {
            Console.WriteLine($"Photino.NET {message}");
        }
        catch (Exception)
        {
            // Logging must not replace the exception being reported or require a live native window.
        }
    }

    /// <summary>
    /// Returns an array of strings for native filters
    /// </summary>
    /// <param name="filters"></param>
    /// <param name="empty"></param>
    /// <returns>String array of filters</returns>
    internal static string[] GetNativeFilters((string Name, string[] Extensions)[] filters, bool empty = false)
    {
        if (empty || filters == null || filters.Length == 0) return [];

        List<string> native = [];
        foreach (var (name, extensions) in filters)
        {
            if (string.IsNullOrWhiteSpace(name) || name.IndexOfAny(['|', ';', '\0']) >= 0)
                throw new ArgumentException("Filter names must be nonempty and cannot contain delimiters or null characters.", nameof(filters));
            if (extensions == null || extensions.Length == 0) throw new ArgumentException("Each filter needs at least one extension.", nameof(filters));

            List<string> patterns = [];
            foreach (var extension in extensions)
            {
                var suffix = extension?.Trim();
                if (suffix != null && suffix.IndexOfAny(['|', ';', '\0']) >= 0)
                    throw new ArgumentException("Filter extensions cannot contain delimiters or null characters.", nameof(filters));
                if (suffix == "*.*") suffix = "*";
                if (suffix != "*") suffix = suffix?.TrimStart('*', '.');
                if (string.IsNullOrWhiteSpace(suffix)) throw new ArgumentException("Filter extensions cannot be empty.", nameof(filters));

                if (IsMacOsPlatform)
                    native.Add(suffix);
                else
                    patterns.Add(suffix == "*" ? "*" : $"*.{suffix}");
            }

            if (!IsMacOsPlatform) native.Add($"{name}|{string.Join(';', patterns)}");
        }

        return native.ToArray();
    }

    private TemporaryIcon _temporaryIcon;

    private sealed class TemporaryIcon : IDisposable
    {
        public string FileName { get; private set; }

        public TemporaryIcon(Stream resource, string extension)
        {
            var path = Path.Combine(Path.GetTempPath(), $"photino-{Guid.NewGuid():N}{extension}");
            try
            {
                using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
                FileName = path;
                resource.CopyTo(output);
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        ~TemporaryIcon() => Delete();

        public void Dispose()
        {
            Delete();
            if (FileName == null) GC.SuppressFinalize(this);
        }

        private void Delete()
        {
            if (FileName == null) return;
            try
            {
                File.Delete(FileName);
                FileName = null;
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
