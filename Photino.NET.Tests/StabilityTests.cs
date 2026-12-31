using System.Runtime.InteropServices;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Photino.NET.Tests;

[TestClass]
public class StabilityTests
{
    [TestMethod]
    public void NativeCallbacksReportOriginalExceptionsAndVetoFailedClose()
    {
        var window = new PhotinoWindow();
        var failure = new InvalidOperationException();
        List<Exception> errors = [];
        window.CallbackFailed += (_, error) => errors.Add(error);
        window.WindowFocusIn += (_, _) => throw failure;
        window.WindowClosing += (_, _) => throw failure;
        window.WebMessageReceived += (_, _) => throw failure;
        window.RegisterCustomSchemeHandler("app", (object _, string _, string _, out string type) => throw failure);

        window.OnFocusIn();
        window.OnWebMessageReceived("test");
        Assert.AreEqual((byte)1, window.OnWindowClosing());
        Assert.AreEqual(IntPtr.Zero, window.HandleCustomScheme("app://host", out var length, out var mime));
        Assert.AreEqual(0, length);
        Assert.IsNull(mime);
        Assert.AreEqual(4, errors.Count);
        Assert.IsTrue(errors.All(error => ReferenceEquals(error, failure)));
    }

    [TestMethod]
    public void CreationRejectsRecursionAndValidatesAfterHandlers()
    {
        var window = new PhotinoWindow();
        var calls = 0;
        window.WindowCreating += (_, _) =>
        {
            Assert.AreEqual(1, ++calls);
            Assert.ThrowsExactly<InvalidOperationException>(() => window.WaitForClose());
        };

        Assert.ThrowsExactly<ArgumentException>(() => window.WaitForClose());
        Assert.AreEqual(1, calls);
    }

    [TestMethod]
    public void OwnerDispatchCompletesInlineAndHonorsCancellation()
    {
        var window = new PhotinoWindow();
        var task = window.RunOnWindowAsync(() => Environment.CurrentManagedThreadId, CancellationToken.None);
        Assert.IsTrue(task.IsCompletedSuccessfully);
        Assert.AreEqual(Environment.CurrentManagedThreadId, task.Result);
        var canceled = new CancellationToken(true);
        Assert.IsTrue(window.SendWebMessageAsync("test", canceled).IsCanceled);
        Assert.IsTrue(window.ShowOpenFileAsync(canceled).IsCanceled);
    }

    [TestMethod]
    public void ParallelSchemeRegistrationsPreserveEveryHandler()
    {
        var window = new PhotinoWindow();
        var calls = 0;
        Parallel.For(0, 64, i => window.RegisterCustomSchemeHandler(i % 2 == 0 ? "app" : "APP", (object _, string _, string _, out string type) =>
        {
            Interlocked.Increment(ref calls);
            type = null;
            return null;
        }));

        Assert.AreEqual(IntPtr.Zero, window.OnCustomScheme("app://host", out _, out _));
        Assert.AreEqual(64, calls);
    }

    private sealed class ForwardStream(byte[] data) : MemoryStream(data)
    {
        public override bool CanSeek => false;
    }

    [TestMethod]
    public void SchemeLimitIncludesExactBoundaryAndDisposesRejectedStreams()
    {
        var window = new PhotinoWindow { MaxCustomSchemeResponseBytes = 3 };
        var stream = new ForwardStream([1, 2, 3]);
        window.RegisterCustomSchemeHandler("app", (object _, string _, string _, out string type) =>
        {
            type = "application/octet-stream";
            return stream;
        });

        var pointer = window.OnCustomScheme("app://host", out var length, out _);
        try
        {
            Assert.AreEqual(3, length);
            Assert.AreEqual((byte)3, Marshal.ReadByte(pointer, 2));
            Assert.IsFalse(stream.CanRead);
        }
        finally
        {
            Marshal.FreeCoTaskMem(pointer);
        }

        stream = new ForwardStream([1, 2, 3, 4]);
        Assert.ThrowsExactly<InvalidDataException>(() => window.OnCustomScheme("app://host", out _, out _));
        Assert.IsFalse(stream.CanRead);
    }

    [TestMethod]
    public void IconCopiesAreIndependentAndReplacementPreservesCallerFiles()
    {
        var first = new PhotinoWindow().SetIconFile("test.svg", "Icons");
        var second = new PhotinoWindow().SetIconFile("test.svg", "Icons");
        var path = first.IconFile;
        var other = second.IconFile;
        var callerFile = typeof(StabilityTests).Assembly.Location;
        Assert.AreNotEqual(path, other);
        Assert.AreEqual(File.ReadAllText(path), File.ReadAllText(other));
        first.SetIconFile(callerFile);
        Assert.IsFalse(File.Exists(path));
        Assert.IsTrue(File.Exists(other));
        second.SetIconFile(callerFile);
        Assert.IsFalse(File.Exists(other));
    }

    [TestMethod]
    [DoNotParallelize]
    public void DefaultLogOmitsApplicationData()
    {
        var original = Console.Out;
        using var log = new StringWriter();
        try
        {
            Console.SetOut(log);
            var window = new PhotinoWindow().SetTitle("secret").Load("https://example.org/?secret").LoadRawString("secret");
            Assert.ThrowsExactly<ApplicationException>(() => window.SendWebMessage("secret"));
            Assert.ThrowsExactly<ApplicationException>(() => window.SendNotification("secret", "secret"));
        }
        finally
        {
            Console.SetOut(original);
        }

        Assert.IsTrue(log.ToString().Contains(".Load("));
        Assert.IsFalse(log.ToString().Contains("secret"));
    }

    [TestMethod]
    public void MissingMonitorHasExplicitFailure() =>
        Assert.ThrowsExactly<InvalidOperationException>(() => PhotinoWindow.RequireMainMonitor([]));

    [TestMethod]
    public void DialogFiltersRejectInvalidGroupsAndAcceptWildcards()
    {
        Assert.ThrowsExactly<ArgumentException>(() => PhotinoWindow.GetNativeFilters([("Images", null)]));
        Assert.ThrowsExactly<ArgumentException>(() => PhotinoWindow.GetNativeFilters([("Images", [])]));
        Assert.ThrowsExactly<ArgumentException>(() => PhotinoWindow.GetNativeFilters([("Images", [" "])]));
        Assert.AreEqual(0, PhotinoWindow.GetNativeFilters([]).Length);
        Assert.AreEqual(1, PhotinoWindow.GetNativeFilters([("All", ["*.*"])]).Length);
    }
}
