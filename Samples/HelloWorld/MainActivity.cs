using Android.App;
using Photino.Android;
using System.Text.Json.Serialization;

namespace HelloWorld;

[Activity(Name = "org.tryphotino.helloworld.MainActivity", Label = "Photino Hello World", MainLauncher = true, Exported = true)]
public sealed class MainActivity : PhotinoActivity
{
    protected override void Configure() =>
        RegisterWebObject(AppOrigin, "greeting", api =>
            api.Method("hello", () => "Hello, world! From .NET on Android."), GreetingJson.Default.Options);
}

[JsonSerializable(typeof(string))]
internal partial class GreetingJson : JsonSerializerContext { }
