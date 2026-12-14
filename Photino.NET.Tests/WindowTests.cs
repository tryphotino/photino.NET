using System.Drawing;
using System.Runtime.InteropServices;
using Microsoft.VisualStudio.TestTools.UnitTesting;

[assembly: Parallelize(Scope = ExecutionScope.MethodLevel)]

namespace Photino.NET.Tests;

[TestClass]
public class WindowTests
{
    [TestMethod]
    [DataRow("https://user:pass@example.com:8443/path?q=1#fragment", "https://example.com:8443/")]
    [DataRow("app://localhost/index.html", "app://localhost/")]
    [DataRow("file:///local.html", null)]
    [DataRow("about:blank", null)]
    [DataRow("null", null)]
    [DataRow(null, null)]
    public void MessageOriginContainsOnlyTheReportedAuthority(string source, string expected)
    {
        var args = new PhotinoWebMessageReceivedEventArgs("payload", source);
        Assert.AreEqual("payload", args.Message);
        Assert.AreEqual(expected, args.Origin?.AbsoluteUri);
    }
    [TestMethod]
    public void IndividualLimitsPreserveTheOtherDimension()
    {
        var window = new PhotinoWindow().SetMaxSize(800, 600).SetMaxHeight(700)
            .SetMinSize(320, 200).SetMinWidth(360);
        Assert.AreEqual(new Point(800, 700), window.MaxSize);
        Assert.AreEqual(new Point(360, 200), window.MinSize);
    }

    [TestMethod]
    public void LastStartupNavigationWinsIncludingCaseOnlyChanges()
    {
        var window = new PhotinoWindow().Load("HTTPS://localhost/Start").LoadRawString("<p>A</p>");
        Assert.IsNull(window.StartUrl);
        window.StartString = "<p>a</p>";
        Assert.AreEqual("<p>a</p>", window.StartString);
        window.Load("https://localhost/next");
        Assert.IsNull(window.StartString);
        Assert.AreEqual("https://localhost/next", window.StartUrl);
    }

    [TestMethod]
    public void EmptyResourceIsDistinctFromMissingResource()
    {
        var window = new PhotinoWindow();
        window.RegisterCustomSchemeHandler("app", (object sender, string scheme, string url, out string type) =>
        {
            type = "text/plain";
            return url.EndsWith("/empty") ? Stream.Null : null;
        });
        var buffer = window.OnCustomScheme("APP://localhost/empty", out int size, out var type);
        try
        {
            Assert.AreNotEqual(IntPtr.Zero, buffer);
            Assert.AreEqual(0, size);
            Assert.AreEqual("text/plain", type);
        }
        finally { Marshal.FreeCoTaskMem(buffer); }
        Assert.AreEqual(IntPtr.Zero, window.OnCustomScheme("app://localhost/missing", out size, out type));
        Assert.IsNull(type);
    }
}
