using System.Drawing;
using System.Runtime.InteropServices;

namespace Photino.NET;

public partial class PhotinoWindow
{
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate DialogAnswer InputDialogCallback(DialogKind kind, IntPtr message, IntPtr initial, out IntPtr response);

    [DllImport(DLL_NAME, CallingConvention = CallingConvention.Cdecl)]
    private static extern int Photino_SetInputDialogHandler_v1(IntPtr instance, InputDialogCallback callback);

    /// <summary>Raised synchronously for JavaScript alert, confirm and prompt requests from any frame. Treat the supplied text as untrusted.</summary>
    /// <remarks>On Windows, subscribe before opening the window. WebView2 applies changes to interception when the next document loads.</remarks>
    public event EventHandler<InputDialogEventArgs> InputDialogRequested
    {
        add => ChangeInputDialogHandlers(current => current + value);
        remove => ChangeInputDialogHandlers(current => current - value);
    }

    public EventHandler<InputDialogEventArgs> InputDialogRequestedHandler
    {
        get => _inputDialogHandlers;
        set => ChangeInputDialogHandlers(_ => value);
    }

    public PhotinoWindow RegisterInputDialogRequestedHandler(EventHandler<InputDialogEventArgs> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        InputDialogRequested += handler;
        return this;
    }

    private void ChangeInputDialogHandlers(Func<EventHandler<InputDialogEventArgs>, EventHandler<InputDialogEventArgs>> change)
    {
        void Change()
        {
            var handlers = change(_inputDialogHandlers);
            if (!_closed && _nativeInstance != IntPtr.Zero && (_inputDialogHandlers == null) != (handlers == null))
                ConfigureInputDialogs(handlers != null);

            _inputDialogHandlers = handlers;
        }

        if (_nativeInstance == IntPtr.Zero || _closed) Change();
        else Invoke(Change);
    }

    private void ConfigureInputDialogs(bool enabled)
    {
        _inputDialogCallback ??= DispatchInputDialog;
        if (WithNativeFeature(() => Photino_SetInputDialogHandler_v1(_nativeInstance, enabled ? _inputDialogCallback : null)) == 0)
            throw new InvalidOperationException("The web view could not change input dialog interception.");
    }

    internal DialogAnswer DispatchInputDialog(DialogKind kind, IntPtr message, IntPtr initial, out IntPtr response)
    {
        response = IntPtr.Zero;
        var handlers = _inputDialogHandlers;
        if (_closed || handlers == null) return DialogAnswer.Unhandled;

        try
        {
            var text = Marshal.PtrToStringAuto(message);
            var args = kind switch
            {
                DialogKind.Alert => new InputDialogEventArgs(this, text),
                DialogKind.Confirm => new ConfirmInputDialogEventArgs(this, text),
                DialogKind.Prompt => new PromptInputDialogEventArgs(this, text, Marshal.PtrToStringAuto(initial)),
                _ => null
            };
            if (args == null) return DialogAnswer.Unhandled;

            handlers(this, args);
            if (args is PromptInputDialogEventArgs prompt && args.Answer == DialogAnswer.Accept)
                response = Marshal.StringToCoTaskMemAuto(prompt.Input);

            return args.Answer;
        }
        catch (Exception error)
        {
            ReportCallbackFailure(error);
            return DialogAnswer.Unhandled;
        }
    }

    /// <summary>Reports synchronous application exceptions captured at a native callback boundary.</summary>
    public event EventHandler<Exception> CallbackFailed;

    private void ReportCallbackFailure(Exception error)
    {
        try
        {
            var handler = CallbackFailed;
            if (handler != null)
                handler(this, error);
            else
                WriteCallbackError(error);
        }
        catch (Exception observerError)
        {
            WriteCallbackError(error);
            WriteCallbackError(observerError);
        }
    }

    internal static void WriteCallbackError(Exception error)
    {
        try
        {
            Console.Error.WriteLine($"Photino callback failed ({error.GetType().Name}).{Environment.NewLine}{error.StackTrace}");
        }
        catch (Exception)
        {
            // A closed diagnostic stream cannot be allowed to unwind through native code.
        }
    }

    private void GuardCallback(Action callback)
    {
        try
        {
            callback();
        }
        catch (Exception ex)
        {
            ReportCallbackFailure(ex);
        }
    }

    internal IntPtr HandleCustomScheme(string url, out int numBytes, out string contentType)
    {
        try
        {
            return OnCustomScheme(url, out numBytes, out contentType);
        }
        catch (Exception ex)
        {
            numBytes = 0;
            contentType = null;
            ReportCallbackFailure(ex);
            return IntPtr.Zero;
        }
    }

    //FLUENT EVENT HANDLER REGISTRATION
    public event EventHandler<Point> WindowLocationChanged;

    /// <summary>
    /// Registers user-defined handler methods to receive callbacks from the native window when its location changes.
    /// </summary>
    /// <returns>
    /// Returns the current <see cref="PhotinoWindow"/> instance.
    /// </returns>
    /// <param name="handler"><see cref="EventHandler"/></param>
    public PhotinoWindow RegisterLocationChangedHandler(EventHandler<Point> handler)
    {
        WindowLocationChanged += handler;
        return this;
    }

    /// <summary>
    /// Invokes registered user-defined handler methods when the native window's location changes.
    /// </summary>
    /// <param name="left">Position from left in pixels</param>
    /// <param name="top">Position from top in pixels</param>
    internal void OnLocationChanged(int left, int top)
    {
        try
        {
            var location = new Point(left, top);
            WindowLocationChanged?.Invoke(this, location);
        }
        catch (Exception ex)
        {
            ReportCallbackFailure(ex);
        }
    }

    public event EventHandler<Size> WindowSizeChanged;
    /// <summary>
    /// Registers user-defined handler methods to receive callbacks from the native window when its size changes.
    /// </summary>
    /// <returns>
    /// Returns the current <see cref="PhotinoWindow"/> instance.
    /// </returns>
    /// <param name="handler"><see cref="EventHandler"/></param>
    public PhotinoWindow RegisterSizeChangedHandler(EventHandler<Size> handler)
    {
        WindowSizeChanged += handler;
        return this;
    }

    /// <summary>
    /// Invokes registered user-defined handler methods when the native window's size changes.
    /// </summary>
    internal void OnSizeChanged(int width, int height)
    {
        try
        {
            var size = new Size(width, height);
            WindowSizeChanged?.Invoke(this, size);
        }
        catch (Exception ex)
        {
            ReportCallbackFailure(ex);
        }
    }

    public event EventHandler WindowFocusIn;

    /// <summary>
    /// Registers registered user-defined handler methods to receive callbacks from the native window when it is focused in.
    /// </summary>
    /// <returns>
    /// Returns the current <see cref="PhotinoWindow"/> instance.
    /// </returns>
    /// <param name="handler"><see cref="EventHandler"/></param>
    public PhotinoWindow RegisterFocusInHandler(EventHandler handler)
    {
        WindowFocusIn += handler;
        return this;
    }

    /// <summary>
    /// Invokes registered user-defined handler methods when the native window focuses in.
    /// </summary>
    internal void OnFocusIn() => GuardCallback(() => WindowFocusIn?.Invoke(this, EventArgs.Empty));

    public event EventHandler WindowMaximized;

    /// <summary>
    /// Registers user-defined handler methods to receive callbacks from the native window when it is maximized.
    /// </summary>
    /// <returns>
    /// Returns the current <see cref="PhotinoWindow"/> instance.
    /// </returns>
    /// <param name="handler"><see cref="EventHandler"/></param>
    public PhotinoWindow RegisterMaximizedHandler(EventHandler handler)
    {
        WindowMaximized += handler;
        return this;
    }

    /// <summary>
    /// Invokes registered user-defined handler methods when the native window is maximized.
    /// </summary>
    internal void OnMaximized() => GuardCallback(() => WindowMaximized?.Invoke(this, EventArgs.Empty));

    public event EventHandler WindowRestored;
    /// <summary>
    /// Registers user-defined handler methods to receive callbacks from the native window when it is restored.
    /// </summary>
    /// <returns>
    /// Returns the current <see cref="PhotinoWindow"/> instance.
    /// </returns>
    /// <param name="handler"><see cref="EventHandler"/></param>
    public PhotinoWindow RegisterRestoredHandler(EventHandler handler)
    {
        WindowRestored += handler;
        return this;
    }

    /// <summary>
    /// Invokes registered user-defined handler methods when the native window is restored.
    /// </summary>
    internal void OnRestored() => GuardCallback(() => WindowRestored?.Invoke(this, EventArgs.Empty));

    public event EventHandler WindowFocusOut;

    /// <summary>
    /// Registers registered user-defined handler methods to receive callbacks from the native window when it is focused out.
    /// </summary>
    /// <returns>
    /// Returns the current <see cref="PhotinoWindow"/> instance.
    /// </returns>
    /// <param name="handler"><see cref="EventHandler"/></param>
    public PhotinoWindow RegisterFocusOutHandler(EventHandler handler)
    {
        WindowFocusOut += handler;
        return this;
    }

    /// <summary>
    /// Invokes registered user-defined handler methods when the native window focuses out.
    /// </summary>
    internal void OnFocusOut() => GuardCallback(() => WindowFocusOut?.Invoke(this, EventArgs.Empty));

    public event EventHandler WindowMinimized;

    /// <summary>
    /// Registers user-defined handler methods to receive callbacks from the native window when it is minimized.
    /// </summary>
    /// <returns>
    /// Returns the current <see cref="PhotinoWindow"/> instance.
    /// </returns>
    /// <param name="handler"><see cref="EventHandler"/></param>
    public PhotinoWindow RegisterMinimizedHandler(EventHandler handler)
    {
        WindowMinimized += handler;
        return this;
    }

    /// <summary>
    /// Invokes registered user-defined handler methods when the native window is minimized.
    /// </summary>
    internal void OnMinimized() => GuardCallback(() => WindowMinimized?.Invoke(this, EventArgs.Empty));

    /// <summary>Raised for a web message. Use WebMessageReceivedWithOrigin when the sender matters.</summary>
    public event EventHandler<string> WebMessageReceived;

    /// <summary>Raised with the native-reported origin, which can be null even when the message is delivered.</summary>
    public event EventHandler<PhotinoWebMessageReceivedEventArgs> WebMessageReceivedWithOrigin;

    /// <summary>Registers a handler for messages with origin information.</summary>
    public PhotinoWindow RegisterWebMessageReceivedWithOriginHandler(EventHandler<PhotinoWebMessageReceivedEventArgs> handler)
    {
        WebMessageReceivedWithOrigin += handler;
        return this;
    }

    /// <summary>
    /// Registers user-defined handler methods to receive callbacks from the native window when it sends a message.
    /// </summary>
    /// <returns>
    /// Returns the current <see cref="PhotinoWindow"/> instance.
    /// </returns>
    /// <remarks>
    /// Messages can be sent from JavaScript via <code>window.external.sendMessage(message)</code>
    /// </remarks>
    /// <param name="handler"><see cref="EventHandler"/></param>
    public PhotinoWindow RegisterWebMessageReceivedHandler(EventHandler<string> handler)
    {
        WebMessageReceived += handler;
        return this;
    }

    /// <summary>
    /// Invokes registered user-defined handler methods when the native window sends a message.
    /// </summary>
    internal void OnWebMessageReceived(string message)
    {
        try
        {
            var handler = WebMessageReceivedWithOrigin;
            if (handler != null)
            {
                var source = Marshal.PtrToStringUTF8(Photino_GetCurrentWebMessageSource_v1());
                handler(this, new PhotinoWebMessageReceivedEventArgs(message, source));
            }
            WebMessageReceived?.Invoke(this, message);
        }
        catch (Exception ex)
        {
            ReportCallbackFailure(ex);
        }
    }

    public delegate bool NetClosingDelegate(object sender, EventArgs e);

    public event NetClosingDelegate WindowClosing;

    /// <summary>
    /// Registers user-defined handler methods to receive callbacks from the native window when the window is about to close.
    /// Handler can return true to prevent the window from closing.
    /// </summary>
    /// <returns>
    /// Returns the current <see cref="PhotinoWindow"/> instance.
    /// </returns>
    /// <param name="handler"><see cref="NetClosingDelegate"/></param>
    public PhotinoWindow RegisterWindowClosingHandler(NetClosingDelegate handler)
    {
        WindowClosing += handler;
        return this;
    }

    /// <summary>
    /// Invokes registered user-defined handler methods when the native window is about to close.
    /// </summary>
    private volatile bool _closing;

    internal byte OnWindowClosing()
    {
        if (_closing) return 1;
        _closing = true;
        try
        {
            var handlers = WindowClosing;
            bool cancel = false;
            if (handlers != null)
                foreach (NetClosingDelegate handler in handlers.GetInvocationList())
                    cancel |= handler(this, EventArgs.Empty);
            return (byte)(cancel ? 1 : 0);
        }
        catch (Exception ex)
        {
            ReportCallbackFailure(ex);
            return 1;
        }
        finally
        {
            _closing = false;
        }
    }

    public event EventHandler WindowCreating;

    /// <summary>
    /// Registers user-defined handler methods to receive callbacks before the native window is created.
    /// </summary>
    /// <returns>
    /// Returns the current <see cref="PhotinoWindow"/> instance.
    /// </returns>
    /// <param name="handler"><see cref="EventHandler"/></param>
    public PhotinoWindow RegisterWindowCreatingHandler(EventHandler handler)
    {
        WindowCreating += handler;
        return this;
    }

    /// <summary>
    /// Invokes registered user-defined handler methods before the native window is created.
    /// </summary>
    internal void OnWindowCreating()
    {
        WindowCreating?.Invoke(this, null);
    }

    public event EventHandler WindowCreated;

    /// <summary>
    /// Registers user-defined handler methods to receive callbacks after the native window is created.
    /// </summary>
    /// <returns>
    /// Returns the current <see cref="PhotinoWindow"/> instance.
    /// </returns>
    /// <param name="handler"><see cref="EventHandler"/></param>
    public PhotinoWindow RegisterWindowCreatedHandler(EventHandler handler)
    {
        WindowCreated += handler;
        return this;
    }

    /// <summary>
    /// Invokes registered user-defined handler methods after the native window is created.
    /// </summary>
    internal void OnWindowCreated()
    {
        WindowCreated?.Invoke(this, null);
    }


    //NOTE: There is 1 callback from C++ to C# which is automatically registered. The .NET callback appropriate for the custom scheme is handled in OnCustomScheme().

    public delegate Stream NetCustomSchemeDelegate(object sender, string scheme, string url, out string contentType);
    private int _maxCustomSchemeResponseBytes = 64 * 1024 * 1024;

    /// <summary>Maximum bytes per custom resource, including non-seekable responses. Defaults to 64 MiB.</summary>
    public int MaxCustomSchemeResponseBytes
    {
        get => _maxCustomSchemeResponseBytes;
        set
        {
            ThrowIfClosed();
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            _maxCustomSchemeResponseBytes = value;
        }
    }

    private readonly object _schemeLock = new();
    private readonly Dictionary<string, NetCustomSchemeDelegate> _customSchemes = new(StringComparer.OrdinalIgnoreCase);
    private bool _schemesFrozen;

    /// <summary>
    /// Registers user-defined custom schemes (other than 'http', 'https' and 'file') and handler methods to receive callbacks
    /// when the native browser control encounters them.
    /// </summary>
    /// <remarks>
    /// Only 16 custom schemes can be registered before initialization. Windows and macOS require new custom schemes before initialization. Existing schemes can receive additional handlers at runtime.
    /// </remarks>
    /// <returns>
    /// Returns the current <see cref="PhotinoWindow"/> instance.
    /// </returns>
    /// <param name="scheme">The custom scheme</param>
    /// <param name="handler"><see cref="EventHandler"/></param>
    /// <exception cref="ArgumentException">Thrown if no scheme or handler was provided</exception>
    /// <exception cref="ApplicationException">Thrown if more than 16 custom schemes were set</exception>
    public PhotinoWindow RegisterCustomSchemeHandler(string scheme, NetCustomSchemeDelegate handler)
    {
        if (string.IsNullOrWhiteSpace(scheme))
            throw new ArgumentException("A scheme must be provided. (for example 'app' or 'custom'");

        if (handler == null)
            throw new ArgumentException("A handler (method) with a signature matching NetCustomSchemeDelegate must be supplied.");

        ThrowIfClosed();
        if (!Uri.CheckSchemeName(scheme)) throw new ArgumentException("Invalid URL scheme.", nameof(scheme));
        scheme = scheme.ToLowerInvariant();

        if (_nativeInstance != IntPtr.Zero)
            Invoke(() => AddSchemeHandler(scheme, handler, true));
        else
            AddSchemeHandler(scheme, handler, false);

        return this;
    }

    private static bool IsBuiltInWindowsScheme(string scheme) => scheme is "http" or "https" or "file" or "data" or "about" or "blob" or "ws" or "wss" or "ftp";

    private void AddSchemeHandler(string scheme, NetCustomSchemeDelegate handler, bool running)
    {
        lock (_schemeLock)
        {
            ThrowIfClosed();
            if (!running && (_schemesFrozen || _nativeInstance != IntPtr.Zero))
                throw new InvalidOperationException("Window creation is in progress. Register schemes in WindowCreating or after WindowCreated.");

            if (_customSchemes.TryGetValue(scheme, out var existing))
            {
                _customSchemes[scheme] = existing + handler;
                return;
            }

            if (!running && _customSchemes.Count >= _startupParameters.CustomSchemeNames.Length)
                throw new ApplicationException("No more than 16 custom schemes can be set prior to initialization.");
            if (running && (IsMacOsPlatform || (IsWindowsPlatform && !IsBuiltInWindowsScheme(scheme))))
                throw new InvalidOperationException("Register new custom URL schemes before window creation completes.");

            _customSchemes.Add(scheme, handler);
            if (!running) return;
            try
            {
                Photino_AddCustomSchemeName(_nativeInstance, scheme);
            }
            catch
            {
                _customSchemes.Remove(scheme);
                throw;
            }
        }
    }

    /// <summary>
    /// Invokes registered user-defined handler methods for user-defined custom schemes (other than 'http','https', and 'file')
    /// when the native browser control encounters them.
    /// </summary>
    /// <param name="url">URL of the Scheme</param>
    /// <param name="numBytes">Number of bytes of the response</param>
    /// <param name="contentType">Content type of the response</param>
    /// <returns><see cref="IntPtr"/></returns>
    /// <exception cref="ApplicationException">
    /// Thrown when the URL does not contain a colon.
    /// </exception>
    /// <exception cref="ApplicationException">
    /// Thrown when no handler is registered.
    /// </exception>
    public IntPtr OnCustomScheme(string url, out int numBytes, out string contentType)
    {
        var colonPos = url.IndexOf(':');

        if (colonPos < 0)
            throw new ApplicationException($"URL: '{url}' does not contain a colon.");

        var scheme = url.Substring(0, colonPos).ToLowerInvariant();

        ThrowIfClosed();
        NetCustomSchemeDelegate handlers;
        lock (_schemeLock)
            if (!_customSchemes.TryGetValue(scheme, out handlers))
                throw new ApplicationException($"A handler for the custom scheme '{scheme}' has not been registered.");

        Stream responseStream = null;
        contentType = null;
        foreach (NetCustomSchemeDelegate handler in handlers.GetInvocationList())
        {
            responseStream = handler(this, scheme, url, out contentType);
            if (responseStream != null)
                break;
        }
        if (responseStream == null)
        {
            numBytes = 0;
            contentType = null;
            return IntPtr.Zero;
        }

        var limit = MaxCustomSchemeResponseBytes;
        var buffer = IntPtr.Zero;
        numBytes = 0;
        try
        {
            using (responseStream)
            {
                if (responseStream.CanSeek && responseStream.Length - responseStream.Position > limit)
                    throw new InvalidDataException($"Custom resource exceeds the {limit} byte limit.");

                // Grow the native response directly so large streams need no second full-size copy.
                var chunk = new byte[Math.Min(81920, limit)];
                var capacity = 0;
                while (true)
                {
                    var remaining = limit - numBytes;
                    var count = responseStream.Read(chunk, 0, remaining < chunk.Length ? remaining + 1 : chunk.Length);
                    if (count == 0) break;
                    if (count < 0 || count > remaining || count > chunk.Length)
                        throw new InvalidDataException($"Invalid custom resource read or response exceeds the {limit} byte limit.");

                    if (numBytes + count > capacity)
                    {
                        capacity = (int)Math.Min(limit, Math.Max(numBytes + count, capacity * 2L));
                        buffer = buffer == IntPtr.Zero ? Marshal.AllocCoTaskMem(capacity) : Marshal.ReAllocCoTaskMem(buffer, capacity);
                    }

                    Marshal.Copy(chunk, 0, IntPtr.Add(buffer, numBytes), count);
                    numBytes += count;
                }
            }

            // A non-null pointer distinguishes a zero-byte response from a missing resource.
            return buffer == IntPtr.Zero ? Marshal.AllocCoTaskMem(1) : buffer;
        }
        catch
        {
            Marshal.FreeCoTaskMem(buffer);
            numBytes = 0;
            contentType = null;
            throw;
        }
    }
}
