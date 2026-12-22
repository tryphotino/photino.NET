using Android.App;
using Bitmap = Android.Graphics.Bitmap;
using Android.OS;
using Android.Webkit;
using Photino.NET;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Photino.Android;

/// <summary>Hosts packaged web content. Each Activity instance owns its WebView and message channel.</summary>
public abstract class PhotinoActivity : Activity
{
    protected static readonly Uri AppOrigin = new("https://appassets.androidplatform.net/");
    private readonly PhotinoWebObjectRegistry _objects = new();
    private WebView _view;
    private WebMessagePort _port;
    private Listener _listener;

    // Keys are exact origins. Values name directories inside the APK's Assets folder.
    protected virtual IReadOnlyDictionary<Uri, string> AssetOrigins { get; } =
        new Dictionary<Uri, string> { [AppOrigin] = "wwwroot" };

    protected abstract void Configure();
    public event EventHandler<PhotinoWebMessageReceivedEventArgs> WebMessageReceivedWithOrigin;
    public event EventHandler<string> WebMessageReceived;

    public void RegisterWebObject(Uri origin, string name, Action<PhotinoWebObject> configure,
        JsonSerializerOptions options = null) => _objects.Register(origin, name, configure, options);

    protected override void OnCreate(Bundle savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        Configure();
        _view = new WebView(this);
        _view.Settings.JavaScriptEnabled = true;
        _view.Settings.AllowFileAccess = false;
        _view.Settings.AllowContentAccess = false;
        _view.SetWebViewClient(new Client(this));
        SetContentView(_view);
        var page = new Uri(AppOrigin, "index.html");
        if (Uri.TryCreate(savedInstanceState?.GetString("photino.page"), UriKind.Absolute, out var saved) &&
            AssetOrigins.ContainsKey(Origin(saved))) page = saved;
        _view.LoadUrl(page.AbsoluteUri);
    }

    protected void Load(Uri page)
    {
        if (!AssetOrigins.ContainsKey(Origin(page))) throw new ArgumentException("Page must belong to a configured asset origin.", nameof(page));
        _view.LoadUrl(page.AbsoluteUri);
    }

    public void SendWebMessage(string message)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (_port == null) throw new InvalidOperationException("The page has no active message channel.");
        Post(_port, new JsonObject { ["message"] = message });
    }

    private static Uri Origin(Uri page) => new(page.GetLeftPart(UriPartial.Authority));
    private static void Post(WebMessagePort port, JsonObject payload)
    {
        using var message = new WebMessage(payload.ToJsonString());
        port.PostMessage(message);
    }

    private void Connect(WebView view, string finishedUrl)
    {
        if (view != _view || view.Url != finishedUrl || !Uri.TryCreate(finishedUrl, UriKind.Absolute, out var page) ||
            page.Scheme != "https" || !AssetOrigins.ContainsKey(Origin(page))) return;
        Disconnect();
        var origin = Origin(page);
        var ports = view.CreateWebMessageChannel();
        _port = ports[0];
        _listener = new Listener(this, origin);
        _port.SetWebMessageCallback(_listener);
        // WebView transfers this capability only to a main document matching the exact target origin.
        using var target = global::Android.Net.Uri.Parse(origin.GetLeftPart(UriPartial.Authority));
        using var transfer = new WebMessage("photino.connect.v1", new[] { ports[1] });
        view.PostWebMessage(transfer, target);
        ports[1].Dispose();
    }

    private sealed class Listener(PhotinoActivity host, Uri origin) : WebMessagePort.WebMessageCallback
    {
        public override void OnMessage(WebMessagePort port, WebMessage message)
        {
            if (host._listener != this || message?.Data == null) return;
            try
            {
                using var doc = JsonDocument.Parse(message.Data);
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object) return;
                if (root.TryGetProperty("message", out var text) && text.ValueKind == JsonValueKind.String)
                {
                    var value = text.GetString();
                    host.WebMessageReceivedWithOrigin?.Invoke(host, new PhotinoWebMessageReceivedEventArgs(value, origin.AbsoluteUri));
                    host.WebMessageReceived?.Invoke(host, value);
                }
                else if (root.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.String &&
                         root.TryGetProperty("body", out var body) && body.ValueKind == JsonValueKind.String)
                {
                    var result = host._objects.DispatchWebObjectCall(origin.AbsoluteUri, body.GetString());
                    if (host._listener == this)
                        Post(host._port, new JsonObject { ["id"] = id.GetString(), ["body"] = result });
                }
            }
            catch (JsonException) { /* Ignore malformed page messages. */ }
        }
    }

    private sealed class Client(PhotinoActivity host) : WebViewClient
    {
        public override void OnPageStarted(WebView view, string url, Bitmap favicon) => host.Disconnect();
        public override void OnPageFinished(WebView view, string url) => host.Connect(view, url);

        public override WebResourceResponse ShouldInterceptRequest(WebView view, IWebResourceRequest request)
        {
            if (Uri.TryCreate(request.Url.ToString(), UriKind.Absolute, out var uri) && uri.Scheme == "https" &&
                host.AssetOrigins.TryGetValue(Origin(uri), out var directory) && request.Method == "GET")
            {
                var path = Uri.UnescapeDataString(uri.AbsolutePath.TrimStart('/'));
                if (path.Length == 0) path = "index.html";
                if (path.Split('/').All(part => part.Length > 0 && part != "." && part != "..") &&
                    path.IndexOfAny(new[] { '\\', '\0' }) < 0)
                {
                    if (path == "photino-objects.js")
                        return new WebResourceResponse("text/javascript", "utf-8",
                            typeof(PhotinoActivity).Assembly.GetManifestResourceStream(path));
                    var asset = path == "photino-android.js" ? path : directory + "/" + path;
                    var mime = path.EndsWith(".js", StringComparison.OrdinalIgnoreCase) ? "text/javascript" :
                        MimeTypeMap.Singleton.GetMimeTypeFromExtension(Path.GetExtension(path).TrimStart('.')) ?? "application/octet-stream";
                    try { return new WebResourceResponse(mime, null, host.Assets.Open(asset)); }
                    catch (Java.IO.FileNotFoundException) { }
                }
            }
            return new WebResourceResponse("text/plain", "utf-8", 404, "Not Found",
                new Dictionary<string, string>(), Stream.Null);
        }
    }

    private void Disconnect()
    {
        _listener = null;
        _port?.Close();
        _port?.Dispose();
        _port = null;
    }

    protected override void OnSaveInstanceState(Bundle state)
    {
        state.PutString("photino.page", _view.Url);
        base.OnSaveInstanceState(state);
    }

    public override void OnBackPressed()
    {
        if (_view.CanGoBack()) _view.GoBack();
        else base.OnBackPressed();
    }

    protected override void OnDestroy()
    {
        Disconnect();
        _view.StopLoading();
        _view.SetWebViewClient(null);
        ((global::Android.Views.ViewGroup)_view.Parent)?.RemoveView(_view);
        _view.Destroy();
        _view.Dispose();
        _view = null;
        base.OnDestroy();
    }
}
