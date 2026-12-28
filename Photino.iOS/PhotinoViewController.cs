using Foundation;
using UIKit;
using WebKit;
using Photino.NET;
using System.Text.Json;

namespace Photino.iOS;

public sealed class PhotinoViewController : UIViewController
{
    private readonly PhotinoWebObjectRegistry objects = new();
    private readonly Dictionary<Uri, string> pages = new();
    private WKWebView web;
    public event EventHandler<PhotinoWebMessageReceivedEventArgs> WebMessageReceivedWithOrigin;
    public event EventHandler<string> WebMessageReceived;

    public void RegisterWebObject(Uri origin, string name, Action<PhotinoWebObject> configure,
        JsonSerializerOptions options = null) => objects.Register(origin, name, configure, options);

    public void AddPage(Uri origin, string html)
    {
        if (origin.Scheme != "photino" || origin.Host.Length == 0 || origin.Port != -1 ||
            origin.AbsolutePath != "/" || origin.Query != "" || origin.Fragment != "" || origin.UserInfo != "")
            throw new ArgumentException("Expected photino://host/", nameof(origin));
        pages.Add(origin, html);
    }

    public override void LoadView()
    {
        var config = new WKWebViewConfiguration();
        var bridge = new Bridge(this);
        config.SetUrlSchemeHandler(bridge, "photino");
        foreach (var name in new[] { "photinoObjectCall", "photinoMessage" })
            config.UserContentController.AddScriptMessageHandler(bridge, WKContentWorld.Page, name);
        web = new WKWebView(CoreGraphics.CGRect.Empty, config);
        View = web;
    }

    public void Load(Uri origin)
    {
        if (!pages.ContainsKey(origin)) throw new ArgumentException("Unknown page.", nameof(origin));
        LoadViewIfNeeded();
        web.LoadRequest(new NSUrlRequest(new NSUrl(origin.AbsoluteUri)));
    }

    public void SendWebMessage(string message)
    {
        var json = JsonSerializer.Serialize(message, StringJson.Default.String);
        web.EvaluateJavaScript($"window.dispatchEvent(new CustomEvent('photino-message', {{detail:{json}}}))", null);
    }

    private sealed class Bridge(PhotinoViewController owner) : NSObject, IWKUrlSchemeHandler, IWKScriptMessageHandlerWithReply
    {
        private readonly WeakReference<PhotinoViewController> host = new(owner);

        public void StartUrlSchemeTask(WKWebView view, IWKUrlSchemeTask task)
        {
            var url = task.Request.Url;
            if (!host.TryGetTarget(out var controller) ||
                !controller.pages.TryGetValue(new Uri(url.AbsoluteString), out var html))
            {
                task.DidFailWithError(new NSError(new NSString("Photino"), 404));
                return;
            }
            using var stream = typeof(Bridge).Assembly.GetManifestResourceStream("photino-objects.js");
            using var reader = new StreamReader(stream);
            var script = """
                window.external = {
                    sendMessage: text => window.webkit.messageHandlers.photinoMessage.postMessage(text),
                    receiveMessage: callback => window.addEventListener("photino-message", e => callback(e.detail))
                };
                """ + "\n" + reader.ReadToEnd();
            using var data = NSData.FromString(html.Replace("/* photino */", script));
            task.DidReceiveResponse(new NSUrlResponse(url, "text/html", (nint)data.Length, "utf-8"));
            task.DidReceiveData(data);
            task.DidFinish();
        }

        public void StopUrlSchemeTask(WKWebView view, IWKUrlSchemeTask task) { }

        public void DidReceiveScriptMessage(WKUserContentController content, WKScriptMessage message,
            Action<NSObject, NSString> reply)
        {
            var source = message.FrameInfo.SecurityOrigin;
            if (!host.TryGetTarget(out var controller) || !message.FrameInfo.MainFrame ||
                source.Protocol != "photino" || source.Port != 0 || message.Body is not NSString body ||
                !Uri.TryCreate($"photino://{source.Host}/", UriKind.Absolute, out var origin) ||
                !controller.pages.ContainsKey(origin))
            {
                reply(null, new NSString("Untrusted frame"));
                return;
            }
            if (message.Name == "photinoObjectCall")
            {
                reply(new NSString(controller.objects.DispatchWebObjectCall(origin.AbsoluteUri, body.ToString())), null);
                return;
            }
            var value = body.ToString();
            reply(NSNull.Null, null);
            controller.WebMessageReceivedWithOrigin?.Invoke(controller, new(value, origin.AbsoluteUri));
            controller.WebMessageReceived?.Invoke(controller, value);
        }
    }
}

[System.Text.Json.Serialization.JsonSerializable(typeof(string))]
internal partial class StringJson : System.Text.Json.Serialization.JsonSerializerContext { }
