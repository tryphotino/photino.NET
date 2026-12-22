namespace Photino.NET;

/// <summary>A web message and the origin reported by the native webview.</summary>
public sealed class PhotinoWebMessageReceivedEventArgs : EventArgs
{
    internal PhotinoWebMessageReceivedEventArgs(string message, string source)
    {
        Message = message;
        if (Uri.TryCreate(source, UriKind.Absolute, out var uri) && !uri.IsFile && uri.Host.Length > 0)
            Origin = new Uri(uri.GetComponents(UriComponents.SchemeAndServer, UriFormat.UriEscaped));
    }

    /// <summary>The message sent by the page.</summary>
    public string Message { get; }

#nullable enable
    /// <summary>The sender's scheme, host, and port, or null when the webview cannot establish an origin.</summary>
    public Uri? Origin { get; }
#nullable restore
}
