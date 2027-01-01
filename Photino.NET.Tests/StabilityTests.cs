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
    public void ClosingRejectsNestedRequestsAndAllowsRetry()
    {
        var window = new PhotinoWindow();
        var calls = 0;
        byte nested = 0;
        window.WindowClosing += (_, _) =>
        {
            if (++calls != 1) return false;
            window.Close();
            nested = window.OnWindowClosing();
            return true;
        };

        Assert.AreEqual((byte)1, window.OnWindowClosing());
        Assert.AreEqual((byte)1, nested);
        Assert.AreEqual((byte)0, window.OnWindowClosing());
        Assert.AreEqual(2, calls);
    }

    [TestMethod]
    public async Task CancellationWhileQueuedSkipsWork()
    {
        using var cancellation = new CancellationTokenSource();
        var dispatched = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        var task = PhotinoWindow.QueueWindowWork(action =>
        {
            cancellation.Cancel();
            action();
            dispatched.SetResult();
        }, () => ++calls, cancellation.Token);
        await dispatched.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.IsTrue(task.IsCanceled);
        Assert.AreEqual(0, calls);
    }

    [TestMethod]
    public async Task DroppedDispatchCompletesWithShutdownError()
    {
        var task = PhotinoWindow.QueueWindowWork(_ => { }, () => 42, CancellationToken.None);
        await Assert.ThrowsExactlyAsync<ObjectDisposedException>(() => task.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [TestMethod]
    public async Task CancellationDuringExecutionPreservesResult()
    {
        using var cancellation = new CancellationTokenSource();
        var task = PhotinoWindow.QueueWindowWork(action => action(), () =>
        {
            cancellation.Cancel();
            return 42;
        }, cancellation.Token);
        Assert.AreEqual(42, await task.WaitAsync(TimeSpan.FromSeconds(5)));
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
    public void BrowserProfilesPreserveDefaultsAndWindowsFolderMapping()
    {
        var window = new PhotinoWindow();
        var original = window.TemporaryFilesPath;
        Assert.IsTrue(window.SmoothScrollingEnabled);
        Assert.ThrowsExactly<ArgumentException>(() => window.SetBrowserProfile(" "));
        Assert.AreEqual(original, window.TemporaryFilesPath);
        if (OperatingSystem.IsMacOS() && !OperatingSystem.IsMacOSVersionAtLeast(14))
        {
            Assert.ThrowsExactly<PlatformNotSupportedException>(() => window.SetBrowserProfile("test"));
            return;
        }

        const string profile = "../Photino ✓";
        var key = PhotinoWindow.BrowserProfileKey(profile);
        Assert.AreEqual(64, key.Length);
        Assert.IsTrue(key.All(char.IsAsciiHexDigit));
        Assert.AreNotEqual(key, PhotinoWindow.BrowserProfileKey("other"));
        Assert.AreEqual(key, Path.GetFileName(PhotinoWindow.WindowsBrowserProfilePath(profile)));
        Assert.AreSame(window, window.SetBrowserProfile(profile));
        Assert.AreEqual(OperatingSystem.IsWindows() ? PhotinoWindow.WindowsBrowserProfilePath(profile) : original, window.TemporaryFilesPath);
        window.SetIgnoreCertificateErrorsEnabled(true);
        var child = new PhotinoWindow(window);
        Assert.IsFalse(child.IgnoreCertificateErrorsEnabled);
        Assert.AreEqual(window.TemporaryFilesPath, child.TemporaryFilesPath);
        Assert.IsFalse(child.SetSmoothScrollingEnabled(false).SmoothScrollingEnabled);
        Assert.IsTrue(window.SmoothScrollingEnabled);
    }

    [TestMethod]
    public async Task SelectiveAutofillDoesNotSubstituteBroaderClearing()
    {
        var window = new PhotinoWindow();
        if (PhotinoWindow.SupportsBrowserAutoFillClearing)
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => window.TryClearBrowserAutoFillAsync());
        else
            Assert.IsFalse(await window.TryClearBrowserAutoFillAsync());

        if (!OperatingSystem.IsWindows())
        {
            Assert.IsFalse(PhotinoWindow.SupportsBrowserAutoFillClearing);
            Assert.AreSame(window, window.ClearBrowserAutoFill());
            await Assert.ThrowsExactlyAsync<PlatformNotSupportedException>(() => window.ClearBrowserAutoFillAsync());
        }
    }

    [TestMethod]
    public void WindowsProfileIsolationRequiresExplicitSelection()
    {
        var window = new PhotinoWindow();
        var root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var original = OperatingSystem.IsWindows() ? Path.Combine(root, "Photino") : null;
        Assert.AreEqual(original, window.TemporaryFilesPath);
        Assert.IsTrue(window.GrantBrowserPermissions);
        Assert.IsTrue(window.MediaStreamEnabled);
        Assert.IsFalse(window.IgnoreCertificateErrorsEnabled);
        var first = PhotinoWindow.WindowsBrowserProfilePath("../first");
        Assert.AreEqual(Path.Combine(root, "Photino.Profiles"), Path.GetDirectoryName(first));
        Assert.AreNotEqual(first, PhotinoWindow.WindowsBrowserProfilePath("second"));
        window.SetWindowsBrowserProfile("../first");
        Assert.AreEqual(OperatingSystem.IsWindows() ? first : original, window.TemporaryFilesPath);
        window.SetTemporaryFilesPath(root);
        Assert.AreEqual(root, window.TemporaryFilesPath);
        Assert.ThrowsExactly<ArgumentException>(() => window.SetWindowsBrowserProfile(" "));
    }

    [TestMethod]
    public async Task AutoFillReportsImmediateAndDeferredFailuresAndIgnoresDuplicateCallbacks()
    {
        var window = new PhotinoWindow();
        const int invalidArgument = unchecked((int)0x80070057);
        var immediate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        window.StartAutoFillRequest(immediate, _ => invalidArgument);
        await Assert.ThrowsExactlyAsync<ArgumentException>(() => immediate.Task);

        PhotinoWindow.AutoFillCompletion finish = null;
        List<Exception> errors = [];
        window.CallbackFailed += (_, error) => errors.Add(error);
        window.StartAutoFillRequest(null, callback =>
        {
            finish = callback;
            return 0;
        });
        Assert.AreEqual(0, errors.Count);
        finish(invalidArgument);
        finish(invalidArgument);
        Assert.AreEqual(1, errors.Count);
        Assert.AreEqual(invalidArgument, errors[0].HResult);
    }

    [TestMethod]
    public async Task AutoFillShutdownSettlesOutstandingRequests()
    {
        var window = new PhotinoWindow();
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        window.StartAutoFillRequest(completion, _ => 0);
        Assert.IsFalse(completion.Task.IsCompleted);
        window.FinishAutoFillShutdown();
        await Assert.ThrowsExactlyAsync<ObjectDisposedException>(() => completion.Task);
    }

    [TestMethod]
    public void DesktopDefaultsAndExplicitSettingsRemainIndependent()
    {
        var window = new PhotinoWindow();
        Assert.IsTrue(window.ZoomEnabled);
        Assert.IsTrue(window.MediaAutoplayEnabled);
        Assert.IsTrue(window.NotificationsEnabled);

        const string title = "Photino window title longer than thirty-one characters ✓ — 日本語";
        window.SetTitle(title).SetZoomEnabled(false).SetZoom(125).SetMediaAutoplayEnabled(false).SetNotificationsEnabled(false);
        Assert.AreEqual(title, window.Title);
        Assert.IsFalse(window.ZoomEnabled);
        Assert.AreEqual(125, window.Zoom);
        Assert.IsFalse(window.MediaAutoplayEnabled);
        Assert.IsFalse(window.NotificationsEnabled);
        Assert.IsTrue(window.MediaStreamEnabled);
        Assert.IsTrue(window.GrantBrowserPermissions);
        window.SetZoomEnabled(true);
        Assert.AreEqual(125, window.Zoom);
    }

    [TestMethod]
    public void NativeWindowInformationRequiresAnOpenWindow()
    {
        var window = new PhotinoWindow();
        Assert.ThrowsExactly<InvalidOperationException>(() => _ = window.NativeWindowHandle);
        Assert.ThrowsExactly<InvalidOperationException>(() => _ = window.DisplayScaleFactor);
        if (OperatingSystem.IsWindows())
            Assert.ThrowsExactly<ApplicationException>(() => _ = window.WindowHandle);
        else
            Assert.ThrowsExactly<PlatformNotSupportedException>(() => _ = window.WindowHandle);
    }

    [TestMethod]
    public void ApplicationIconAndTransparencyAreOptIn()
    {
        var window = new PhotinoWindow();
        var icon = window.IconFile;
        Assert.IsFalse(window.Transparent);
        Assert.AreSame(window, window.SetTransparent(true));
        Assert.IsTrue(window.Transparent);
        Assert.IsFalse(window.SetTransparent(false).Transparent);
        Assert.AreSame(window, window.SetMacApplicationIcon(null));
        if (OperatingSystem.IsMacOS())
            Assert.ThrowsExactly<FileNotFoundException>(() => window.SetMacApplicationIcon(Guid.NewGuid().ToString()));
        else
            Assert.AreSame(window, window.SetMacApplicationIcon("ignored.png"));
        Assert.AreEqual(icon, window.IconFile);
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
        foreach (var invalid in new[] { "a;b", "a|b", "a\0b" })
        {
            Assert.ThrowsExactly<ArgumentException>(() => PhotinoWindow.GetNativeFilters([(invalid, ["png"])]));
            Assert.ThrowsExactly<ArgumentException>(() => PhotinoWindow.GetNativeFilters([("Images", [invalid])]));
        }

        Assert.AreEqual(0, PhotinoWindow.GetNativeFilters([]).Length);
        Assert.AreEqual(1, PhotinoWindow.GetNativeFilters([("All", ["*.*"])]).Length);
    }
}
