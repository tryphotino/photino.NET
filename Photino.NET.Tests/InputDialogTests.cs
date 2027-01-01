using System.Runtime.InteropServices;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Photino.NET.Tests;

[TestClass]
public class InputDialogTests
{
    [TestMethod]
    public void OnlyExplicitAnswersOverridePlatformDialogs()
    {
        var window = new PhotinoWindow();
        Assert.AreEqual(DialogAnswer.Unhandled, Dispatch(window, DialogKind.Alert).Answer);

        InputDialogEventArgs observed = null;
        void Observe(object s, InputDialogEventArgs e) => observed = e;
        Assert.AreSame(window, window.RegisterInputDialogRequestedHandler(Observe));
        Assert.AreEqual(DialogAnswer.Unhandled, Dispatch(window, DialogKind.Alert).Answer);
        Assert.AreSame(window, observed.Window);
        Assert.AreEqual("Hello ✓", observed.Message);
        Assert.IsFalse(observed.Handled);

        window.InputDialogRequested -= Observe;
        window.InputDialogRequested += (_, e) => e.DismissDialog();
        Assert.AreEqual(DialogAnswer.Dismiss, Dispatch(window, DialogKind.Alert).Answer);
        Assert.AreEqual(DialogAnswer.Unhandled, Dispatch(window, (DialogKind)42).Answer);
        window.InputDialogRequestedHandler = null;
        Assert.AreEqual(DialogAnswer.Unhandled, Dispatch(window, DialogKind.Alert).Answer);
    }

    [TestMethod]
    public void ConfirmationAndPromptAnswersRoundTripWithoutTruncation()
    {
        var window = new PhotinoWindow();
        foreach (var choice in new[] { true, false })
        {
            window.InputDialogRequestedHandler = (_, e) => ((ConfirmInputDialogEventArgs)e).SetDialogConfirmation(choice);
            Assert.AreEqual(choice ? DialogAnswer.Accept : DialogAnswer.Dismiss, Dispatch(window, DialogKind.Confirm).Answer);
        }

        var suffix = new string('界', 65536) + "🌍";
        window.InputDialogRequestedHandler = (_, e) =>
        {
            var prompt = (PromptInputDialogEventArgs)e;
            prompt.SetDialogInput(prompt.DefaultInput + suffix);
        };
        Assert.AreEqual((DialogAnswer.Accept, "seed" + suffix), Dispatch(window, DialogKind.Prompt));

        window.InputDialogRequestedHandler = (_, e) => ((PromptInputDialogEventArgs)e).SetDialogInput(string.Empty);
        Assert.AreEqual((DialogAnswer.Accept, string.Empty), Dispatch(window, DialogKind.Prompt));
        window.InputDialogRequestedHandler = (_, e) => e.DismissDialog();
        Assert.AreEqual((DialogAnswer.Dismiss, (string)null), Dispatch(window, DialogKind.Prompt));
    }

    [TestMethod]
    public void HandlerExceptionsAreReportedAndFallBack()
    {
        var error = new InvalidOperationException();
        Exception reported = null;
        var window = new PhotinoWindow().RegisterInputDialogRequestedHandler((_, _) => throw error);
        window.CallbackFailed += (_, e) => reported = e;

        Assert.AreEqual(DialogAnswer.Unhandled, Dispatch(window, DialogKind.Prompt).Answer);
        Assert.AreSame(error, reported);
    }

    [TestMethod]
    public void OlderLibrariesDoNotAdvertiseInterception()
    {
        var legacy = PhotinoCapabilities.FromLegacyExports(OSPlatform.Windows, name => name == "Photino_ctor", 0);
        Assert.IsFalse(legacy.SupportsInputDialogInterception);
        Assert.IsTrue(new PhotinoCapabilities(PhotinoCapabilities.Feature.InputDialogs).SupportsInputDialogInterception);
    }

    private static (DialogAnswer Answer, string Response) Dispatch(PhotinoWindow window, DialogKind kind)
    {
        var message = Marshal.StringToCoTaskMemAuto("Hello ✓");
        var initial = Marshal.StringToCoTaskMemAuto("seed");
        var response = IntPtr.Zero;
        try
        {
            var answer = window.DispatchInputDialog(kind, message, initial, out response);
            return (answer, Marshal.PtrToStringAuto(response));
        }
        finally
        {
            Marshal.FreeCoTaskMem(message);
            Marshal.FreeCoTaskMem(initial);
            Marshal.FreeCoTaskMem(response);
        }
    }
}
