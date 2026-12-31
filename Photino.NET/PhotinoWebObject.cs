using System.Runtime.InteropServices;
using System.Text.Json;

namespace Photino.NET;

public partial class PhotinoWindow
{
    private readonly PhotinoWebObjectRegistry _webObjects = new();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr WebObjectCallback(IntPtr source, IntPtr request);
    private WebObjectCallback _webObjectCallback;

    [DllImport(DLL_NAME, CallingConvention = CallingConvention.Cdecl)]
    private static extern void Photino_SetWebObjectHandler_v1(IntPtr instance, WebObjectCallback callback);

    /// <summary>Before opening the window, expose selected methods to one exact origin. Handlers run on the window thread.</summary>
    public PhotinoWindow RegisterWebObject(Uri origin, string name, Action<PhotinoWebObject> configure,
        JsonSerializerOptions jsonOptions = null)
    {
        if (_nativeInstance != IntPtr.Zero || _closed || Environment.CurrentManagedThreadId != _managedThreadId)
            throw new InvalidOperationException("Register web objects on the window thread before opening the window.");
        _webObjects.Register(origin, name, configure, jsonOptions, ReportCallbackFailure);
        _webObjectCallback ??= HandleWebObjectCall;
        return this;
    }

    private IntPtr HandleWebObjectCall(IntPtr source, IntPtr request)
    {
        try
        {
            var result = DispatchWebObjectCall(Marshal.PtrToStringUTF8(source), Marshal.PtrToStringUTF8(request));
            return Marshal.StringToCoTaskMemUTF8(result);
        }
        catch (Exception ex)
        {
            ReportCallbackFailure(ex);
            return IntPtr.Zero;
        }
    }

    internal string DispatchWebObjectCall(string source, string request) => _webObjects.DispatchWebObjectCall(source, request);
}
