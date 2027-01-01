namespace Photino.NET;

/// <summary>A synchronous JavaScript alert, confirmation or prompt. Leave it unhandled to show the platform dialog.</summary>
public class InputDialogEventArgs : EventArgs
{
    internal InputDialogEventArgs(PhotinoWindow window, string message)
    {
        Window = window;
        Message = message ?? string.Empty;
    }

    public PhotinoWindow Window { get; }
    public string Message { get; }
    public bool Handled => Answer != DialogAnswer.Unhandled;
    internal DialogAnswer Answer { get; private protected set; }

    /// <summary>Suppress the alert, return false from confirm, or return null from prompt.</summary>
    public void DismissDialog() => Answer = DialogAnswer.Dismiss;
}

public sealed class ConfirmInputDialogEventArgs : InputDialogEventArgs
{
    internal ConfirmInputDialogEventArgs(PhotinoWindow window, string message) : base(window, message) { }

    public void SetDialogConfirmation(bool confirmation) => Answer = confirmation ? DialogAnswer.Accept : DialogAnswer.Dismiss;
}

public sealed class PromptInputDialogEventArgs : InputDialogEventArgs
{
    internal PromptInputDialogEventArgs(PhotinoWindow window, string message, string defaultInput) : base(window, message) => DefaultInput = defaultInput ?? string.Empty;

    public string DefaultInput { get; }
    internal string Input { get; private set; }

    /// <summary>Accept the prompt. A null input means an empty string. Use DismissDialog to cancel.</summary>
    public void SetDialogInput(string input)
    {
        if (input?.Contains('\0') == true) throw new ArgumentException("Dialog text cannot contain an embedded null.", nameof(input));

        Input = input ?? string.Empty;
        Answer = DialogAnswer.Accept;
    }
}

// Shared with ScriptKind and ScriptAnswer in Photino.h.
internal enum DialogKind { Alert, Confirm, Prompt }
internal enum DialogAnswer { Unhandled, Dismiss, Accept }
