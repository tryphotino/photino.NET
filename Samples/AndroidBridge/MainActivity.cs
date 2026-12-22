using Android.App;
using Android.Util;
using Android.OS;
using Photino.Android;
using System.Text.Json.Serialization;

namespace AndroidBridge;

[Activity(Name = "org.tryphotino.androidbridge.MainActivity", Label = "Photino Android bridge", MainLauncher = true, Exported = true)]
public sealed class MainActivity : PhotinoActivity
{
    private static readonly Uri Foreign = new("https://other.example/");
    protected override IReadOnlyDictionary<Uri, string> AssetOrigins { get; } =
        new Dictionary<Uri, string> { [AppOrigin] = "wwwroot", [Foreign] = "foreign" };
    private int _calls;
    private bool _echoed, _trustedPassed;

    private string RunId => Intent?.GetStringExtra("photino.run") ?? "interactive";

    protected override void OnCreate(Bundle state)
    {
        _calls = state?.GetInt("sample.calls") ?? 0;
        _echoed = state?.GetBoolean("sample.echoed") ?? false;
        _trustedPassed = state?.GetBoolean("sample.trusted") ?? false;
        base.OnCreate(state);
    }

    protected override void OnSaveInstanceState(Bundle state)
    {
        state.PutInt("sample.calls", _calls);
        state.PutBoolean("sample.echoed", _echoed);
        state.PutBoolean("sample.trusted", _trustedPassed);
        base.OnSaveInstanceState(state);
    }

    protected override void Configure()
    {
        RegisterWebObject(AppOrigin, "settings", api => api.Method("load", () =>
        {
            _calls++;
            return "dark";
        }), BridgeJson.Default.Options);
        WebMessageReceivedWithOrigin += (_, args) =>
        {
            if (args.Origin == AppOrigin && args.Message == "ping ✓")
            {
                _calls = 0;
                _trustedPassed = false;
                _echoed = true;
                SendWebMessage("pong ✓");
            }
            else if (args.Origin == AppOrigin && args.Message == "trusted passed" && _echoed && _calls == 1)
            {
                _trustedPassed = true;
                Load(new Uri(Foreign, "index.html"));
            }
            else if (args.Origin == Foreign && args.Message == "foreign denied" && _trustedPassed && _calls == 1)
            {
                Log.Info("PhotinoSmoke", $"PASS {RunId} string round trip, object call, foreign origin denied");
                SendWebMessage("PASS");
            }
            else Log.Error("PhotinoSmoke", $"FAIL {RunId} unexpected bridge result: {args.Message}");
        };
    }
}

[JsonSerializable(typeof(string))]
internal partial class BridgeJson : JsonSerializerContext { }
