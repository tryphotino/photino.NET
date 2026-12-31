using System.Text.Json;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Photino.NET.Tests;

[TestClass]
public class WebObjectTests
{
    private static readonly Uri Origin = new("https://app.test:8443/");
    private const string Call = """{"object":"store","method":"add","args":[2,3]}""";

    [TestMethod]
    public void OnlyTheConfiguredOriginAndMethodCanInvokeTheInstance()
    {
        int calls = 0;
        var window = new PhotinoWindow().RegisterWebObject(Origin, "store", api =>
            api.Method<int, int, int>("add", (a, b) => { calls++; return a + b; }));
        foreach (var source in new[] { null, "null", "https://app.test/", "http://app.test:8443/", "https://other.test:8443/" })
            StringAssert.Contains(window.DispatchWebObjectCall(source, Call), "error");
        foreach (var request in new[] { Call.Replace("add", "ToString"), Call.Replace("2,3", "2"), "{", Call.Replace("2,3", "false,3") })
            StringAssert.Contains(window.DispatchWebObjectCall(Origin.AbsoluteUri, request), "error");
        Assert.AreEqual(0, calls);
        using var reply = JsonDocument.Parse(window.DispatchWebObjectCall(Origin + "index.html", Call));
        Assert.AreEqual(5, reply.RootElement.GetProperty("value").GetInt32());
        Assert.AreEqual(1, calls);
    }

    [TestMethod]
    public void HandlerFailuresAreReportedLocallyAndSanitizedForTheCaller()
    {
        var window = new PhotinoWindow();
        var failure = new InvalidOperationException("private details");
        List<Exception> errors = [];
        window.CallbackFailed += (_, error) => errors.Add(error);
        window.RegisterWebObject(Origin, "store", api =>
        {
            api.Method<int, int, int>("add", (_, _) => throw failure);
            api.Command<int, int>("save", (_, _) => throw failure);
        });

        window.DispatchWebObjectCall(Origin.AbsoluteUri, Call.Replace("2,3", "false,3"));
        window.DispatchWebObjectCall("https://other.test", Call);
        window.DispatchWebObjectCall(Origin.AbsoluteUri, "{");
        Assert.AreEqual(0, errors.Count);
        foreach (var request in new[] { Call, Call.Replace("add", "save") })
            Assert.AreEqual("""{"error":"Object call failed"}""", window.DispatchWebObjectCall(Origin.AbsoluteUri, request));
        Assert.AreEqual(2, errors.Count);
        Assert.IsTrue(errors.All(error => ReferenceEquals(error, failure)));
    }

    [TestMethod]
    public void RegistrationIsExplicitAndImmutable()
    {
        var window = new PhotinoWindow();
        PhotinoWebObject captured = null;
        window.RegisterWebObject(Origin, "store", api => captured = api);
        Assert.ThrowsExactly<InvalidOperationException>(() => captured.Command("late", () => { }));
        Assert.ThrowsExactly<ArgumentException>(() => window.RegisterWebObject(Origin, "store", _ => { }));
        Assert.ThrowsExactly<ArgumentException>(() => window.RegisterWebObject(new Uri(Origin, "path"), "store", _ => { }));
        Assert.ThrowsExactly<ArgumentException>(() => window.RegisterWebObject(Origin, "async", api => api.Method("go", () => Task.FromResult(1))));
    }
}
