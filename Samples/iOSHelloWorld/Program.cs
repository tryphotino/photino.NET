using Foundation;
using UIKit;
using Photino.iOS;
using System.Text.Json.Serialization;

UIApplication.Main(args, null, typeof(AppDelegate));

[Register("AppDelegate")]
public sealed class AppDelegate : UIApplicationDelegate
{
    public override UIWindow Window { get; set; }

    public override bool FinishedLaunching(UIApplication application, NSDictionary options)
    {
        var host = new PhotinoViewController();
        var trusted = new Uri("photino://app/");
        var foreign = new Uri("photino://other/");
        var calls = 0;
        var step = 0;
        host.RegisterWebObject(trusted, "greeting", api => api.Method("hello", () =>
        {
            calls++;
            return "Hello, world! From .NET on iOS.";
        }), GreetingJson.Default.Options);
        host.AddPage(trusted, """
            <!doctype html><meta charset="utf-8"><meta name="viewport" content="width=device-width">
            <h1>Hello, world!</h1><button id="hello">Say hello from .NET</button><p id="reply"></p>
            <script type="module">
            /* photino */
            const button = document.querySelector("#hello");
            button.onclick = async () => {
                const greeting = await app.greeting.hello();
                document.querySelector("#reply").textContent = greeting;
                if (greeting === "Hello, world! From .NET on iOS.") window.external.sendMessage("trusted");
            };
            window.external.receiveMessage(value => {
                if (value === "pong ✓") button.click();
            });
            window.external.sendMessage("ping ✓");
            </script>
            """);
        host.AddPage(foreign, """
            <!doctype html><meta charset="utf-8"><h1>Checking origin</h1>
            <script type="module">
            /* photino */
            try {
                await app.greeting.hello();
                window.external.sendMessage("accepted");
            } catch (error) {
                window.external.sendMessage(error.message);
            }
            </script>
            """);
        var smoke = Environment.GetEnvironmentVariable("PHOTINO_SMOKE") == "1";
        host.WebMessageReceivedWithOrigin += (_, e) =>
        {
            Console.WriteLine($"Photino {e.Origin} {e.Message} calls={calls}");
            if (step == 0 && e.Origin == trusted && e.Message == "ping ✓")
            {
                step++;
                host.SendWebMessage("pong ✓");
            }
            else if (smoke && step == 1 && e.Origin == trusted && e.Message == "trusted" && calls == 1)
            {
                step++;
                host.Load(foreign);
            }
            else if (smoke && step == 2 && e.Origin == foreign && e.Message == "Method unavailable" && calls == 1)
                Console.WriteLine("PHOTINO_PASS");
            else if (smoke) Console.WriteLine("PHOTINO_FAIL");
        };
        Window = new UIWindow(UIScreen.MainScreen.Bounds) { RootViewController = host };
        Window.MakeKeyAndVisible();
        host.Load(trusted);
        return true;
    }
}

[JsonSerializable(typeof(string))]
internal partial class GreetingJson : JsonSerializerContext { }
